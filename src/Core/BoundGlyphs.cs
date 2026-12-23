using System.Drawing;

namespace Assistant.Core;

// A chosen filename is authoritative text, but has no source pixels in the editor.
// Render it at the menu's scale, and compare the disputed character against BOTH
// readings. A font mismatch or a tie is insufficient evidence to change a name.
public sealed class BoundGlyphs(string name, Func<string, int, IEnumerable<Frame>> render)
{
    private readonly Dictionary<(string, int), Frame[]> cache = [];

    private Frame[] Templates(string text, int size)
    {
        if (!cache.TryGetValue((text, size), out var result))
            cache[(text, size)] = result = render(text, size).SelectMany(Variants).ToArray();
        return result;
    }

    // Fractional scaling softens browser strokes. Preserve the sharp sample
    // and apply the same small separable blur to both competing spellings.
    private static IEnumerable<Frame> Variants(Frame source)
    {
        yield return source;
        int w = source.Width, h = source.Height;
        var tmp = new int[w * h];
        for (int pass = 0; pass < 2; pass++)
        {
            var pixels = source.Gray;
            var result = (byte[])pixels.Clone();
            for (int i = 1; i < pixels.Length - 1; i++)
                tmp[i] = pixels[i - 1] + 2 * pixels[i] + pixels[i + 1];
            for (int y = 1; y < h - 1; y++)
                for (int i = y * w + 1; i < (y + 1) * w - 1; i++)
                    result[i] = (byte)((tmp[i - w] + 2 * tmp[i] + tmp[i + w] + 8) / 16);
            source = new(w, h, result);
            yield return source;
        }
    }

    public bool Confirms(Frame frame, Rectangle ink, double glyph, string target, string observed)
    {
        if (name != target || target.Length is < 3 or > 12 || glyph is < 10 or > 32 ||
            ink.Height < glyph * .7 || ink.Height > glyph * 1.3 || !frame.Area.Contains(ink)) return false;
        int split = target.AsSpan().IndexOfAny(References.Separators);
        if (split == 0 || split == target.Length - 1) return false;
        for (int i = 0; i < target.Length; i++)
            if (i != split && target[i] is < '\u3400' or > '\u9fff') return false;

        int disputed = PromptGlyphs.MissingIndex(target, observed);
        bool missing = disputed >= 0;
        if (!missing)
        {
            if (!CharacterReview.OneDifference(target, observed)) return false;
            disputed = 0;
            while (target[disputed] == observed[disputed]) disputed++;
            if (disputed == split || observed[disputed] is < '\u3400' or > '\u9fff') return false;
        }
        int size = (int)Math.Round(glyph);
        double Score(string value, bool requireContext)
        {
            double best = -1;
            foreach (var sample in Templates(value, size))
            {
                var label = sample.InkBounds(sample.Area);
                if (Math.Abs(label.Width - ink.Width) > 2 || Math.Abs(label.Height - ink.Height) > 2) continue;
                double worst = 1, sum = 0, disputedScore = 0;
                int count = 0;
                for (int i = 0; i < target.Length; i++)
                {
                    if (i == split || (!requireContext && i != disputed)) continue;
                    // Anchor either side of a variable-width divider independently.
                    int start = split >= 0 && i > split ? label.Width - (target.Length - i) * size : i * size;
                    int left = Math.Max(0, start), right = Math.Min(label.Width, start + size);
                    if (right - left < size - 3) { worst = 0; break; }
                    var cell = new Rectangle(label.Left + left, label.Top, right - left, label.Height);
                    double match = 0;
                    for (int y = -1; y <= 1; y++)
                        for (int x = -1; x <= 1; x++)
                            match = Math.Max(match, PromptGlyphs.Score(sample, frame, cell, ink.Left + left + x, ink.Top + y));
                    worst = Math.Min(worst, match);
                    sum += match;
                    count++;
                    if (i == disputed) disputedScore = match;
                }
                if (requireContext && (worst < .82 || sum < .90 * count || (missing && worst < .992))) continue;
                best = Math.Max(best, disputedScore);
            }
            return best;
        }
        double agreement = Score(target, true);
        if (agreement < .90) return false;
        if (missing) return true;
        double rival = Score(observed, false);
        // A pixel-identical reference can distinguish even a single stroke.
        // Otherwise require a much clearer advantage over the competing glyph.
        return rival >= 0 && agreement - rival >= (agreement >= .9999 ? .015 : .08);
    }
}
