using System.Text;
using PckMerge.Core;

static class TextLineMergeTests
{
    public static void Run(Action<bool, string> check)
    {
        byte[] B(string text) => Encoding.UTF8.GetBytes(text);
        TextMergeResult Merge(string b, string c, string n) => TextLineMerge.Compare(B(b), B(c), B(n));
        void Expect(string b, string c, string n, string expected, string name)
        {
            var result = Merge(b, c, n);
            check(result.Content is not null && result.Content.SequenceEqual(B(expected)), name);
        }
        Expect("a\nb\nc\n", "A\nb\nc\n", "a\nb\nC\n", "A\nb\nC\n", "merge disjoint line replacements");
        Expect("a\nb\nc\n", "A\nb\nc\n", "a\nB\nc\n", "A\nB\nc\n", "adjacent changed lines can merge");
        Expect("a\nb\nc\nd\n", "intro\na\nb\nc\nd\n", "a\nb\nC\nd\n", "intro\na\nb\nC\nd\n", "insertions shift line numbers without losing game changes");
        Expect("a\nb\nc\nd\n", "a\nc\nd\n", "a\nb\nc\nD\n", "a\nc\nD\n", "deletion and separate replacement merge");
        Expect("a\nb\nc\n", "a\nb\nc\ncustom\n", "game\na\nb\nc\n", "game\na\nb\nc\ncustom\n", "independent insertions merge");
        Expect("a\nb\nc\nd\n", "A\nb\nc\nd\n", "A\nb\nc\nD\n", "A\nb\nc\nD\n", "identical overlapping change included once");
        Expect("a\nb\nc", "A\nb\nc", "a\nB\nc", "A\nB\nc", "missing final newline is preserved");
        Expect("a\r\nb\r\nc\r\n", "A\r\nb\r\nc\r\n", "a\r\nb\r\nC\r\n", "A\r\nb\r\nC\r\n", "CRLF bytes preserved");
        Expect("", "insert", "", "insert", "empty baseline remains distinct from missing version");
        check(!Merge("a\nb\n", "A\nb\n", "other\nb\n").CanMerge, "different edits on same line stay pending");
        check(!Merge("a\nb\nc\n", "a\nc\n", "a\nB\nc\n").CanMerge, "delete versus modify conflicts");
        check(!Merge("a\nb\n", "a\nx\nb\n", "a\ny\nb\n").CanMerge, "different insertions at same position conflict");
        Expect("a\nb\n", "a\nx\nb\n", "a\nx\nb\n", "a\nx\nb\n", "identical insertions deduplicated");
        check(!Merge("a\nb\n", "a\nx\nb\n", "a\nB\n").CanMerge, "insertion touching edit boundary requires review");
        var changes = Merge("a\nb\nc\nd\n", "a\nB\nc\nd\n", "a\nb\nc\nD\n");
        check(changes.CustomChanges.Single().Start == 1 && changes.OfficialChanges.Single().Start == 3,
            "changed line positions refer to old original");
        var conflict = Merge("a\nb\n", "a\nB\n", "a\nother\n");
        check(conflict.Message.Contains("linha 2"), "conflict message identifies original line");
        foreach (var encoding in new Encoding[] { new UTF8Encoding(true, true), new UnicodeEncoding(false, true, true), new UnicodeEncoding(true, true, true) })
        {
            byte[] Encode(string text) => encoding.GetPreamble().Concat(encoding.GetBytes(text)).ToArray();
            var result = TextLineMerge.Compare(Encode("a\r\nb\r\nc"), Encode("A\r\nb\r\nc"), Encode("a\r\nb\r\nC"));
            check(result.Content is not null && result.Content.SequenceEqual(Encode("A\r\nb\r\nC")), "encoding, BOM and newline roundtrip " + encoding.WebName);
        }
        check(!TextLineMerge.Compare([0, 255], [0, 254], [0, 253]).CanMerge, "binary rejected");
        check(!TextLineMerge.Compare([255], B("a"), B("b")).CanMerge, "invalid UTF-8 rejected");
        check(!TextLineMerge.Compare([255, 254, 0], B("a"), B("b")).CanMerge, "invalid UTF-16 rejected");
        check(!TextLineMerge.Compare([255, 254, 0, 0], B("a"), B("b")).CanMerge, "UTF-32 rejected");
        check(!TextLineMerge.Compare(B("a"), new byte[] { 239, 187, 191, 97 }, B("b")).CanMerge, "BOM changes require manual review");
        check(!TextLineMerge.Compare(new byte[TextLineMerge.MaxBytes + 1], [], []).CanMerge, "large files rejected safely");
        check(!Merge(new string('\n', 100_000) + "tail", "", "").CanMerge, "line limit includes last line without newline");
        var manyA = string.Concat(Enumerable.Range(0, 2000).Select(i => $"a{i}\n"));
        var manyB = string.Concat(Enumerable.Range(0, 2000).Select(i => $"b{i}\n"));
        check(!Merge(manyA, manyB, manyA).CanMerge, "extensive diff stops within bounded trace budget");
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        var wasCanceled = false;
        try { TextLineMerge.Compare(B("a"), B("b"), B("c"), canceled.Token); }
        catch (OperationCanceledException) { wasCanceled = true; }
        check(wasCanceled, "line comparison honors cancellation");

        // Repeated lines stress alignment/backtracking; an unchanged second side must reproduce exact bytes.
        var random = new Random(1718);
        for (var trial = 0; trial < 300; ++trial)
        {
            string Text() => string.Concat(Enumerable.Range(0, random.Next(25)).Select(_ => $"{random.Next(5)}\n"));
            var baseline = Text(); var target = Text();
            var result = Merge(baseline, target, baseline);
            var reverse = Merge(baseline, baseline, target);
            var same = Merge(baseline, target, target);
            check(result.Content is not null && result.Content.SequenceEqual(B(target)) &&
                reverse.Content is not null && reverse.Content.SequenceEqual(B(target)) &&
                same.Content is not null && same.Content.SequenceEqual(B(target)), "diff roundtrip with repeated lines " + trial);
        }
        for (var trial = 0; trial < 100; ++trial)
        {
            var lines = Enumerable.Range(0, 40).Select(i => $"line{i}\n").ToArray();
            var mine = (string[])lines.Clone(); var game = (string[])lines.Clone(); var expected = (string[])lines.Clone();
            for (var i = 0; i < lines.Length; ++i)
                if (random.Next(3) == 0)
                {
                    if (random.Next(2) == 0) expected[i] = mine[i] = $"custom{i}\n";
                    else expected[i] = game[i] = $"official{i}\n";
                }
            Expect(string.Concat(lines), string.Concat(mine), string.Concat(game), string.Concat(expected), "random disjoint edits " + trial);
        }
    }
}
