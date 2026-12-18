using System.Text;

namespace PckMerge.Core;

public sealed record LineEdit(int Start, int Removed, IReadOnlyList<string> Added)
{
    public string Location => Removed == 0 ? $"inserção após linha {Start}" :
        Removed == 1 ? $"linha {Start + 1}" : $"linhas {Start + 1}–{Start + Removed}";
}

public sealed record TextMergeResult(byte[]? Content, string Message,
    IReadOnlyList<LineEdit> CustomChanges, IReadOnlyList<LineEdit> OfficialChanges)
{
    public bool CanMerge => Content is not null;
}

// Changes are anchored to the old original, rather than comparing current line numbers.
// Line endings are part of each token, so re-encoding preserves every accepted byte.
public static class TextLineMerge
{
    public const int MaxBytes = 1024 * 1024;
    const int MaxLines = 100_000;
    const int MaxTraceCells = 2_000_000;

    public static TextMergeResult Compare(byte[] baseline, byte[] custom, byte[] official, CancellationToken ct = default)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            var b = Decode(baseline); var c = Decode(custom); var n = Decode(official);
            if (b.Format != c.Format || b.Format != n.Format)
                return new(null, "Codificações ou BOM diferentes. Exporte as versões para revisão manual.", [], []);
            var mine = Diff(b.Lines, c.Lines, ct); var next = Diff(b.Lines, n.Lines, ct);
            var combined = new List<LineEdit>(mine);
            var overlaps = new List<string>();
            foreach (var change in next)
            {
                ct.ThrowIfCancellationRequested();
                var identical = false;
                foreach (var other in mine)
                {
                    if (change.Start == other.Start && change.Removed == other.Removed && change.Added.SequenceEqual(other.Added))
                    { identical = true; continue; }
                    if (Overlaps(change, other))
                    {
                        if (overlaps.Count < 8) overlaps.Add(change.Location + " / " + other.Location);
                    }
                }
                if (!identical) combined.Add(change);
            }
            if (overlaps.Count != 0)
                return new(null, "Conflito no mesmo trecho do original antigo: " + string.Join("; ", overlaps) + ".", mine, next);
            var result = new StringBuilder(); var position = 0;
            foreach (var edit in combined.OrderBy(x => x.Start))
            {
                ct.ThrowIfCancellationRequested();
                while (position < edit.Start) result.Append(b.Lines[position++]);
                foreach (var line in edit.Added) result.Append(line);
                position = edit.Start + edit.Removed;
            }
            while (position < b.Lines.Length) result.Append(b.Lines[position++]);
            var payload = b.Encoding.GetBytes(result.ToString());
            var output = new byte[b.Preamble.Length + payload.Length];
            b.Preamble.CopyTo(output, 0); payload.CopyTo(output, b.Preamble.Length);
            return new(output, "Alterações compatíveis. Mesclar linhas preserva as mudanças das duas versões.", mine, next);
        }
        catch (InvalidDataException ex) { return new(null, ex.Message, [], []); }
        catch (DecoderFallbackException) { return new(null, "Texto fora de UTF-8/UTF-16 válido. Exporte para revisão manual.", [], []); }
    }

    static bool Overlaps(LineEdit a, LineEdit b)
    {
        // Insertions touching an edited boundary are deliberately left for manual review.
        if (a.Removed == 0) return a.Start >= b.Start && a.Start <= b.Start + b.Removed;
        if (b.Removed == 0) return b.Start >= a.Start && b.Start <= a.Start + a.Removed;
        return a.Start < b.Start + b.Removed && b.Start < a.Start + a.Removed;
    }

    sealed record Document(string[] Lines, Encoding Encoding, byte[] Preamble, string Format);
    static Document Decode(byte[] bytes)
    {
        if (bytes.Length > MaxBytes) throw new InvalidDataException("Mesclagem por linhas limitada a 1 MiB por versão. Exporte para revisão manual.");
        Encoding encoding = new UTF8Encoding(false, true); var skip = 0; var format = "utf8";
        if (bytes.AsSpan().StartsWith(new byte[] { 0xff, 0xfe, 0, 0 }) || bytes.AsSpan().StartsWith(new byte[] { 0, 0, 0xfe, 0xff }))
            throw new InvalidDataException("UTF-32 não é suportado para mesclagem por linhas.");
        if (bytes.AsSpan().StartsWith(new byte[] { 0xff, 0xfe })) { encoding = new UnicodeEncoding(false, false, true); skip = 2; format = "utf16le-bom"; }
        else if (bytes.AsSpan().StartsWith(new byte[] { 0xfe, 0xff })) { encoding = new UnicodeEncoding(true, false, true); skip = 2; format = "utf16be-bom"; }
        else if (bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) { skip = 3; format = "utf8-bom"; }
        var text = encoding.GetString(bytes, skip, bytes.Length - skip);
        if (text.Any(ch => char.IsControl(ch) && ch is not '\t' and not '\r' and not '\n'))
            throw new InvalidDataException("Conteúdo binário ou caracteres de controle. Mesclagem por linhas indisponível.");
        var lines = new List<string>(); var start = 0;
        for (var i = 0; i < text.Length; ++i)
        {
            if (text[i] is not '\r' and not '\n') continue;
            if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') ++i;
            lines.Add(text[start..(i + 1)]); start = i + 1;
            if (lines.Count > MaxLines) throw new InvalidDataException("Muitas linhas para mesclagem. Exporte para revisão manual.");
        }
        if (start < text.Length) lines.Add(text[start..]);
        if (lines.Count > MaxLines) throw new InvalidDataException("Muitas linhas para mesclagem. Exporte para revisão manual.");
        return new(lines.ToArray(), encoding, bytes[..skip], format);
    }

    // Bounded Myers diff; no quadratic line matrix for large, mostly unchanged STF/XML.
    static List<LineEdit> Diff(string[] baseline, string[] target, CancellationToken ct)
    {
        var prefix = 0;
        while (prefix < baseline.Length && prefix < target.Length && baseline[prefix] == target[prefix]) ++prefix;
        var suffix = 0;
        while (suffix < baseline.Length - prefix && suffix < target.Length - prefix &&
            baseline[^(suffix + 1)] == target[^(suffix + 1)]) ++suffix;
        var n = baseline.Length - prefix - suffix; var m = target.Length - prefix - suffix;
        if (n == 0 && m == 0) return [];
        if (n == 0 || m == 0) return [new(prefix, n, target.Skip(prefix).Take(m).ToArray())];
        var trace = new List<int[]>(); var cells = 0;
        for (var d = 0; d <= n + m; ++d)
        {
            ct.ThrowIfCancellationRequested();
            cells += 2 * d + 1;
            if (cells > MaxTraceCells) throw new InvalidDataException("Diferenças extensas demais para mesclagem por linhas. Exporte para revisão manual.");
            var row = new int[2 * d + 1];
            for (var k = -d; k <= d; k += 2)
            {
                var x = d == 0 ? 0 : k == -d || k != d && At(trace[d - 1], k - 1) < At(trace[d - 1], k + 1)
                    ? At(trace[d - 1], k + 1) : At(trace[d - 1], k - 1) + 1;
                var y = x - k;
                while (x < n && y < m && baseline[prefix + x] == target[prefix + y]) { ++x; ++y; }
                row[k + d] = x;
                if (x >= n && y >= m)
                {
                    trace.Add(row);
                    return Backtrack(trace, target, prefix, n, m);
                }
            }
            trace.Add(row);
        }
        throw new InvalidDataException("Não foi possível alinhar as linhas.");
    }

    static int At(int[] row, int k) => row[k + (row.Length - 1) / 2];
    static List<LineEdit> Backtrack(List<int[]> trace, string[] target, int prefix, int x, int y)
    {
        var operations = new List<char>();
        for (var d = trace.Count - 1; d > 0; --d)
        {
            var k = x - y; var prev = trace[d - 1];
            var prevK = k == -d || k != d && At(prev, k - 1) < At(prev, k + 1) ? k + 1 : k - 1;
            var prevX = At(prev, prevK); var prevY = prevX - prevK;
            while (x > prevX && y > prevY) { operations.Add('='); --x; --y; }
            if (x == prevX) { operations.Add('+'); --y; } else { operations.Add('-'); --x; }
        }
        while (x > 0 && y > 0) { operations.Add('='); --x; --y; }
        operations.Reverse();
        var edits = new List<LineEdit>(); var baseIndex = prefix; var targetIndex = prefix;
        for (var i = 0; i < operations.Count;)
        {
            if (operations[i] == '=') { ++baseIndex; ++targetIndex; ++i; continue; }
            var start = baseIndex; var added = new List<string>();
            while (i < operations.Count && operations[i] != '=')
            {
                if (operations[i++] == '-') ++baseIndex; else added.Add(target[targetIndex++]);
            }
            edits.Add(new(start, baseIndex - start, added));
        }
        return edits;
    }
}
