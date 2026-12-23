using System.Drawing;

namespace Assistant.Core;

// The model can be confident about a wrong character. Check both the entire
// label and the disputed part in a smaller context. No spelling-only matches.
internal static class CharacterReview
{
    // Directional errors from the reported case and all six passes of
    // tests/fixtures/study.py. These change the crop strategy, not equality.
    private static readonly HashSet<string> OftenMisread = [
        "媳娘", "凖准", "孳擎", "幔慢", "悶問", "旸肠", "晁显", "曰日", "柩枢", "泱决",
        "溫温", "疸痘", "祙袜", "祼裸", "耱糖", "艶艷", "踉跟", "迂迁", "闱闹"
    ];

    private static bool Layout(string target, string observed, Rectangle ink, double glyph, out int split)
    {
        split = target.AsSpan().IndexOfAny(References.Separators);
        if (target.Length is < 2 or > 12 || observed.Length != target.Length || glyph < 9 ||
            ink.Height < glyph * .70 || ink.Height > glyph * 1.30) return false;
        double cells = ink.Width / glyph;
        if (split < 0 ? Math.Abs(cells - target.Length) > .45 :
            split == 0 || split == target.Length - 1 || observed[split] != target[split] ||
            cells < target.Length - .95 || cells > target.Length + .25) return false;
        for (int i = 0; i < target.Length; i++)
            if (i != split && (target[i] is < '\u3400' or > '\u9fff' || observed[i] is < '\u3400' or > '\u9fff'))
                return false;
        return true;
    }

    internal static bool OneDifference(string target, string observed) =>
        target.Length == observed.Length && target.Zip(observed).Count(p => p.First != p.Second) == 1;

    // An average score can hide one ambiguous cell. Only accept the
    // runner-up from that exact cell, never a global edit-distance guess.
    internal static bool Plausible(string target, Reading reading, Rectangle ink, double glyph)
    {
        if (reading.Confidence is not (>= .70 and <= 1) ||
            !Layout(target, reading.Text, ink, glyph, out int split)) return false;
        if (reading.Text == target) return true;
        if (reading.Alternatives.Length != target.Length || !OneDifference(target, reading.Text)) return false;
        int index = 0;
        while (target[index] == reading.Text[index]) index++;
        int start = index > split ? split + 1 : 0;
        int length = (index < split ? split : target.Length) - start;
        // Short names often differ only by surname. Ordinals and direction
        // words are also intentionally different labels.
        const string qualifiers = "甲乙丙丁戊己庚辛壬癸一二三四五六七八九十上下左右前后男女春夏秋冬";
        return length >= 3 && !(index == start && length <= 4) &&
            !qualifiers.Contains(target[index]) && !qualifiers.Contains(reading.Text[index]) &&
            reading.Alternatives[index] == target[index];
    }

    internal static bool Confirm(string target, string observed, Rectangle area, Rectangle ink,
        double glyph, Func<Rectangle, int, Reading> read, CancellationToken token)
    {
        if (target == observed || !Layout(target, observed, ink, glyph, out int split)) return false;
        // Anchor at opposite edges so a variable-width separator does not
        // offset the cells. A two-character costume or name must stay exact.
        int left = -1, right = -1;
        for (int i = 0; i < target.Length; i++)
        {
            if (i == split) continue;
            if (target[i] == observed[i]) continue;
            if (split < 0 || i < split)
            {
                if (left >= 0 || (split < 0 ? target.Length : split) < 3) return false;
                left = i;
            }
            else
            {
                if (right >= 0 || target.Length - split - 1 < 3) return false;
                right = i;
            }
        }

        bool known = (left < 0 || OftenMisread.Contains($"{target[left]}{observed[left]}")) &&
                     (right < 0 || OftenMisread.Contains($"{target[right]}{observed[right]}"));
        int votes = 0;
        // More surrounding whitespace can change a high-confidence
        // substitution. A contradictory spelling always vetoes recovery.
        ReadOnlySpan<double> margins = known ? [.32, .42, .25] : [.25, .36];
        foreach (var fraction in margins)
        {
            if (votes == 2) break;
            token.ThrowIfCancellationRequested();
            var vote = read(area, (int)Math.Round(glyph * fraction));
            string value = MarkerResolver.Clean(vote.Text);
            if (value.Length > 0 && value != target) return false;
            if (value == target && vote.Confidence >= .94) votes++;
        }
        if (votes < 2) return false;

        bool CheckPart(int index, int start, int end)
        {
            if (index < 0) return true;
            token.ThrowIfCancellationRequested();
            // Preserve context on long words, but always omit at least
            // one character from the full row for the independent check.
            int count = Math.Min(known ? 4 : 2, Math.Min(end - start, target.Length - 1));
            int first = Math.Clamp(index - count / 2, start, end - count);
            int x = start == 0 ? ink.Left + (int)Math.Round(first * glyph)
                : ink.Right - (int)Math.Round((end - first) * glyph);
            var crop = Rectangle.Intersect(ink, new(x, ink.Top, (int)Math.Round(count * glyph), ink.Height));
            var part = read(crop, (int)Math.Round(glyph * (known ? .32 : .20)));
            return part.Confidence >= .95 && MarkerResolver.Clean(part.Text) == target.Substring(first, count);
        }
        return CheckPart(left, 0, split < 0 ? target.Length : split) &&
            CheckPart(right, split + 1, target.Length);
    }
}
