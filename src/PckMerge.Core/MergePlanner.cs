namespace PckMerge.Core;

public static class MergePlanner
{
    public static bool Equal(Entry? a, Entry? b) => a is null ? b is null :
        b is not null && a.Size == b.Size && a.Sha256 == b.Sha256;
    public static List<MergeItem> Compare(Package baseline, Package custom, Package official)
    {
        var b = Catalog(baseline); var c = Catalog(custom); var n = Catalog(official);
        return b.Keys.Concat(c.Keys).Concat(n.Keys).Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal).Select(path =>
            {
                b.TryGetValue(path, out var old); c.TryGetValue(path, out var mine); n.TryGetValue(path, out var next);
                var item = new MergeItem { Path = path, Base = old, Custom = mine, Official = next };
                if (Equal(mine, old))
                {
                    item.Choice = Choice.Official;
                    item.Status = Equal(next, old) ? "Sem alteração" : next is null ? "Removido pelo jogo" : old is null ? "Adicionado pelo jogo" : "Alterado pelo jogo";
                }
                else if (Equal(next, old))
                {
                    item.Choice = Choice.Custom;
                    item.Status = mine is null ? "Removido por você" : old is null ? "Adicionado por você" : "Alterado por você";
                }
                else if (Equal(mine, next))
                {
                    item.Choice = Choice.Official; item.Status = mine is null ? "Removido em ambos" : "Alteração idêntica";
                }
                else
                {
                    item.Choice = Choice.Pending; item.Conflict = true;
                    item.Status = mine is null || next is null ? "Remoção × alteração" : old is null ? "Adições diferentes" : "Alterado em ambos";
                }
                return item;
            }).ToList();
    }
    public static Dictionary<string, Entry> Catalog(Package package)
    {
        var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        var windows = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in package.Entries)
        {
            var path = Paths.Internal(entry.Path);
            if (path != entry.Path || !windows.Add(path) || !entries.TryAdd(path, entry))
                throw new InvalidDataException("Caminho duplicado ou ambíguo: " + entry.Path);
            if (entry.Size < 0 || entry.Sha256.Length != 64 || !entry.Sha256.All(Uri.IsHexDigit))
                throw new InvalidDataException("Metadados inválidos: " + path);
        }
        return entries;
    }
    public static List<Entry> Expected(Session session)
    {
        var original = Compare(session.Base, session.Custom, session.Official).ToDictionary(x => x.Path, StringComparer.Ordinal);
        if (original.Count != session.Items.Count || session.Items.Select(x => x.Path).Distinct(StringComparer.Ordinal).Count() != original.Count ||
            session.Items.Any(x => !original.TryGetValue(x.Path, out var row) || !Equal(x.Base, row.Base) ||
                !Equal(x.Custom, row.Custom) || !Equal(x.Official, row.Official) || !Enum.IsDefined(x.Choice) ||
                (x.Choice == Choice.Imported && (x.Imported is null || x.Imported.Path != x.Path || x.ImportedPath is null))))
            throw new InvalidDataException("O plano salvo não corresponde aos catálogos de origem. Refaça a análise.");
        if (session.Pending > 0) throw new InvalidOperationException($"Resolva os {session.Pending} conflitos pendentes antes de gerar.");
        var result = session.Items.Select(x => x.Expected).Where(x => x is not null).Cast<Entry>().ToList();
        Catalog(new Package { Entries = result });
        var names = result.Select(x => x.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in result)
        {
            var segments = entry.Path.Split('/');
            for (var i = 1; i < segments.Length; ++i)
                if (names.Contains(string.Join('/', segments.Take(i))))
                    throw new InvalidDataException("Conflito entre arquivo e pasta: " + entry.Path);
        }
        return result;
    }
    public static void Validate(IEnumerable<Entry> expected, Package actual)
    {
        var a = Catalog(actual); var e = Catalog(new Package { Entries = expected.ToList() });
        if (a.Count != e.Count || e.Any(x => !a.TryGetValue(x.Key, out var found) || !Equal(x.Value, found)))
            throw new InvalidDataException("O pacote gerado não corresponde ao plano de mesclagem. Resultado bloqueado.");
    }
}
public static class Paths
{
    public static string Internal(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 255 || value[0] is '/' or '\\')
            throw new InvalidDataException("Caminho interno inválido: " + value);
        var normalized = value.Replace('\\', '/');
        foreach (var part in normalized.Split('/'))
        {
            var name = part.Split('.')[0].ToUpperInvariant();
            if (part.Length == 0 || part is "." or ".." || part.EndsWith(' ') || part.EndsWith('.') ||
                part.Any(ch => ch < 32 || "<>:\"|?*".Contains(ch)) || name is "CON" or "PRN" or "AUX" or "NUL" ||
                (name.Length == 4 && (name.StartsWith("COM") || name.StartsWith("LPT")) && name[3] is >= '1' and <= '9'))
                throw new InvalidDataException("Caminho interno não pode ser exportado com segurança: " + value);
        }
        return normalized;
    }
    public static string Inside(string root, string path)
    {
        var full = Path.GetFullPath(path);
        var parent = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(parent, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Caminho fora da sessão: " + path);
        for (var current = full; current.Length >= parent.Length; current = Path.GetDirectoryName(current)!)
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Links não são permitidos na área de trabalho: " + current);
        return full;
    }
}
