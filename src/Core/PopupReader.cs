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

    // OCR often mixes baseline and middle dots. Require a visible ellipsis
    // at the narrow edge and never repair a missing part of the base name.
    private static string NormalizeClip(Frame frame, string text, string target, Rectangle ink, Rectangle row, double glyph)
    {
        string stem = text.TrimEnd('…', '.', '·', '。');
        if (row.Right - ink.Right > glyph * 1.6 || !stem.StartsWith(target + "_", StringComparison.Ordinal) ||
            !EndsInDots(frame, ink, glyph)) return text;
        // A single wide underline can decode twice. Only collapse if the
        // measured width fits one separator and a single ellipsis cell.
        if (stem == target + "__智能" && target.All(c => c is >= '\u3400' and <= '\u9fff') &&
            Math.Abs(ink.Width / glyph - target.Length - 3.4) < .27)
            stem = target + "_智能";
        return stem + "…";
    }

    public static async Task<Candidate[]> Read(
        Frame frame, Popup popup, string target, Func<Rectangle, Reading> recognize,
        Func<Rectangle, Point, Task<string?>> fallback, CancellationToken token,
        Func<Rectangle, Point, string?>? browserName = null)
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
            string text = NormalizeClip(frame, MarkerResolver.Clean(reading.Text), target, ink, row, glyph);
            // A browser may expose the full title even when the row displays
            // only a prefix. Its full value vetoes an unrelated suffix.
            string? full = longer || text != target || reading.Confidence < .82 ? browserName?.Invoke(row, point) : null;
            if (!string.IsNullOrWhiteSpace(full))
            {
                full = MarkerResolver.Clean(full);
                if (References.Rank(target, text) != 1 || full != text.TrimEnd('…', '.')) text = full;
            }
            else if (reading.Confidence < .82 || string.IsNullOrWhiteSpace(text) ||
                (References.Rank(target, text) == 0 && !longer))
            {
                string? alternate = await fallback(row, point);
                if (!string.IsNullOrWhiteSpace(alternate)) text = MarkerResolver.Clean(alternate);
                else if (reading.Confidence < .82) text = "";
            }
            if (string.IsNullOrWhiteSpace(text) || (text == target && longer) ||
                ((text.Contains('…') || text.Contains("...")) && References.Rank(target, text) != 1))
                text = "";
            rows.Add(new(text, point, text.Length == 0 && !longer));
        }
        return rows.ToArray();
    }
}
