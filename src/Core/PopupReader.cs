using System.Drawing;

namespace Assistant.Core;

// Keep one entry per visible row. A failed read must never shift click indices.
public static class PopupReader
{
    // Captured videos can include a hand pointer on the empty end of the
    // row. Only clip a detached shape extending to the very bottom, never
    // a suffix on the text baseline.
    private static Rectangle TextArea(Frame frame, Rectangle row)
    {
        int gap = 0;
        bool started = false;
        for (int x = row.Left; x < row.Right; x++)
        {
            if (!frame.HasInk(new(x, row.Y, 1, row.Height), 1))
            {
                if (started) gap++;
                continue;
            }
            if (gap > row.Height)
            {
                var tail = frame.InkBounds(Rectangle.FromLTRB(x, row.Top, row.Right, row.Bottom));
                if (tail.Bottom == row.Bottom && tail.Width < row.Height)
                    return Rectangle.FromLTRB(row.Left, row.Top, x - gap / 2, row.Bottom);
            }
            started = true;
            gap = 0;
        }
        return row;
    }

    // Three separate, vertically aligned small dots at the row end can
    // collapse into one token or disappear from the model output.
    private static bool EndsInDots(Frame frame, Rectangle ink, double glyph)
    {
        int runs = 0, top = ink.Bottom, bottom = ink.Top;
        bool previous = false;
        for (int x = ink.Right - 1; x >= Math.Max(ink.Left, ink.Right - glyph); x--)
        {
            var column = frame.InkBounds(new(x, ink.Top, 1, ink.Height));
            if (column.IsEmpty)
            {
                if (runs == 3) return true;
                previous = false;
                continue;
            }
            top = Math.Min(top, column.Top);
            bottom = Math.Max(bottom, column.Bottom);
            if (bottom - top > glyph * .30) return false;
            if (!previous) runs++;
            previous = true;
        }
        return runs == 3;
    }

    // The small dots may decode as a single middle dot, or no text.
    // Reconstruct punctuation only, never guess missing characters.
    private static string NormalizeClip(string text, string target, Rectangle ink, double glyph, bool clipped)
    {
        if (!clipped) return text;
        string stem = text.TrimEnd('…', '.', '·', '。');
        if (stem == target + "__智能" && target.All(c => c is >= '\u3400' and <= '\u9fff') &&
            Math.Abs(ink.Width / glyph - target.Length - 3.4) < .27)
            stem = target + "_智能";
        return stem + "…";
    }

    public static async Task<Candidate[]> Read(
        Frame frame, Popup popup, string target, Func<Rectangle, Reading> recognize,
        Func<Rectangle, Point, Task<string?>> fallback, CancellationToken token,
        Func<Rectangle, Point, string?>? browserName = null, PromptGlyphs? prompt = null)
    {
        var rows = new List<Candidate>();
        bool han = target.All(c => c is >= '\u3400' and <= '\u9fff');
        double glyph = popup.Bounds.Width * (14.0 / 240);
        foreach (var row in popup.Rows)
        {
            token.ThrowIfCancellationRequested();
            var area = TextArea(frame, row);
            var ink = frame.InkBounds(area);
            if (ink.Height < 5 || ink.Width < 4)
            {
                rows.Add(new("", new Point(row.Left + row.Width / 4, row.Top + row.Height / 2), true));
                continue;
            }

            var point = new Point(ink.Left + ink.Width / 2, ink.Top + ink.Height / 2);
            // Full-width Han characters make an extra suffix visible even if
            // some words in that longer row cannot be transcribed.
            bool longer = han && ink.Width > glyph * (target.Length + .65);
            var reading = recognize(area);
            bool clipped = row.Right - ink.Right <= glyph * 1.6 && EndsInDots(frame, ink, glyph);
            string Normalize(string value) => NormalizeClip(MarkerResolver.Clean(value), target, ink, glyph, clipped);
            string model = Normalize(reading.Text);
            string text = model;
            // An accessible full title can disambiguate identical prefixes
            // and must veto a different name even when the visible part fits.
            // Also check an apparent exact match: OCR may have dropped
            // the costume qualifier, punctuation or a trailing digit.
            string? full = browserName?.Invoke(row, point);
            if (!string.IsNullOrWhiteSpace(full))
            {
                full = MarkerResolver.Clean(full);
                if (!clipped || !text.EndsWith('…') || full != text[..^1]) text = full;
            }
            else
            {
                double minimum = target.Length <= 3 && text == target ? .90 : .82;
                if (reading.Confidence < minimum || string.IsNullOrWhiteSpace(text) ||
                    (References.Rank(target, text) == 0 && !longer && !clipped))
                {
                    string? alternate = await fallback(row, point);
                    if (!string.IsNullOrWhiteSpace(alternate)) text = Normalize(alternate);
                    else if (reading.Confidence < minimum) text = "";
                }
                if (References.VisiblePrefix(text) is { } prefix &&
                    (!clipped || Math.Abs(ink.Width / glyph - References.DisplayUnits(prefix) / 2.0 - 1) > 1.2))
                    text = "";
                if (text == target && !han && ink.Width / glyph > References.DisplayUnits(target) / 2.0 + 1.2)
                    text = "";
            }
            string? visualReading = null;
            if (prompt != null && !longer && !clipped && References.VisiblePrefix(text) == null)
                (text, visualReading) = prompt.Verify(frame, ink, target, text, model,
                    !string.IsNullOrWhiteSpace(full), reading.Confidence < .82);
            // Keep visibly different clipped outfits in the list. They
            // are not unreadable rows and cannot become the base name.
            if (string.IsNullOrWhiteSpace(text) || (text == target && longer &&
                (!clipped || ink.Width / glyph > target.Length + 2))) text = "";
            rows.Add(new(text, point, text.Length == 0 && !longer, visualReading));
        }
        return rows.ToArray();
    }
}
