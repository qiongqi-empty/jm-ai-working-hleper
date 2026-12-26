namespace Assistant.Core;

internal enum OptionMatch { Inconclusive, Majority, OneEdit, Sole }

// Value equality matters: PopupSearch compares consecutive snapshots of the menu.
internal sealed record OptionReview(OptionMatch Match, string First, string Second, string Third)
{
    internal IEnumerable<string> Names => [First, Second, Third];
    internal string Description => string.Join("、", Names.Select(s => s.Length == 0 ? "未读清" : s));

    internal static bool OneEdit(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0 || a.Any(char.IsSurrogate) || b.Any(char.IsSurrogate)) return false;
        if (a.Length == b.Length) return CharacterReview.OneDifference(a, b);
        if (a.Length < b.Length) (a, b) = (b, a);
        if (a.Length != b.Length + 1) return false;
        int i = 0;
        while (i < b.Length && a[i] == b[i]) i++;
        return a.AsSpan(i + 1).SequenceEqual(b.AsSpan(i));
    }

    // Evaluate each row independently. Only after all rows have been
    // processed may one of the one-edit proposals become a selection.
    internal static Candidate Evaluate(Candidate row, string target, Reading[] votes, double cells,
        bool single, bool allowSingleOption, bool bound, out Candidate? proposal)
    {
        proposal = null;
        string[] names = votes.Select(v => MarkerResolver.Clean(v.Text).Trim()).ToArray();
        var review = new OptionReview(OptionMatch.Inconclusive, names[0], names[1], names[2]);
        if (References.Rank(target, row.Name) > 0) return row;
        row = row with { Review = review };
        int[] valid = Enumerable.Range(0, 3).Where(i => votes[i].Confidence is > .30 and <= 1 &&
            names[i].Any(char.IsLetterOrDigit)).ToArray();
        if (valid.Length < 2 || names.Any(n => References.VisiblePrefix(n) != null)) return row;

        Candidate Accept(OptionMatch match) =>
            new(target, row.Center, VisualReading: names[0].Length == 0 ? "未读清" : names[0])
                { Review = review with { Match = match } };

        bool fits = Math.Abs(cells - References.DisplayUnits(target) / 2.0) <= .45;
        var strong = valid.Where(i => votes[i].Confidence >= RecognitionPolicy.Current.Minimum)
            .Select(i => names[i]).ToArray();
        // Preserve the actual suffix so an original still wins and multiple
        // exports stay ambiguous, including when the separator was dropped.
        var export = strong.FirstOrDefault(n => References.Rank(target, n) == 2 && strong.Count(s => s == n) >= 2);
        if (export != null) return new(export, row.Center, VisualReading: review.First)
            { Review = review with { Match = OptionMatch.Majority } };
        // Existing same-length substitutions still need their independent
        // glyph checks in strict mode. A fragment such as 川 can recover via
        // two full reads of 叶海川, but the extra width of 叶海川1 matters.
        if (fits && (names[0].Length != target.Length || names[0] == target) &&
            strong.Count(n => n == target) >= 2) return Accept(OptionMatch.Majority);
        if (bound) return row;
        if (single)
        {
            if (!allowSingleOption) return row;
            int close = valid.Count(i => names[i] == target || OneEdit(target, names[i]));
            return Accept(valid.Count(i => names[i] == target) >= 2 ? OptionMatch.Majority :
                close >= 2 ? OptionMatch.OneEdit : OptionMatch.Sole);
        }

        // A repeatable non-target reading can clear an unreadable flag
        // without becoming the target (e.g. 川1 beside 叶海川).
        if (row.Uncertain && strong.Length >= 2 && strong.All(n => n == strong[0]) &&
            References.Rank(target, strong[0]) == 0 && (!fits || OneEdit(target, strong[0])))
            row = row with { Name = strong[0], Uncertain = false };
        if (fits && target.Length >= 3 &&
            strong.Count(n => n == target || OneEdit(target, n)) >= 2 &&
            strong.Any(n => n.Length != target.Length && OneEdit(target, n)) &&
            !strong.Any(n => Numbered(n, target) || Numbered(target, n)))
            proposal = Accept(OptionMatch.OneEdit);
        return row;
    }

    private static bool Numbered(string longer, string shorter) => longer.Length == shorter.Length + 1 &&
        char.IsDigit(longer[^1]) && longer.StartsWith(shorter, StringComparison.Ordinal);
}
