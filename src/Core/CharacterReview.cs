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

    internal static bool Confirm(string target, string observed, Rectangle area, Rectangle ink,
        double glyph, Func<Rectangle, int, Reading> read, CancellationToken token)
    {
        if (target.Length is < 3 or > 12 || target.Length != observed.Length || target == observed ||
            glyph < 9 || ink.Height < glyph * .70 || ink.Height > glyph * 1.30) return false;

        // Anchor at opposite edges so a variable-width separator does not
        // offset the cells. A two-character costume or name must stay exact.
        int split = target.IndexOfAny(['·', '-', '_']);
        double cells = ink.Width / glyph;
        if (split < 0 ? Math.Abs(cells - target.Length) > .45 :
            split == 0 || split == target.Length - 1 || observed[split] != target[split] ||
            cells < target.Length - .95 || cells > target.Length + .25) return false;
        int left = -1, right = -1;
        for (int i = 0; i < target.Length; i++)
        {
            if (i == split) continue;
            if (target[i] is < '\u3400' or > '\u9fff' || observed[i] is < '\u3400' or > '\u9fff') return false;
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
