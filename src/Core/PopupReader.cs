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

    public static async Task<Candidate[]> Read(
        Frame frame, Popup popup, string target, Func<Rectangle, Reading> recognize,
        Func<Rectangle, Point, Task<string?>> fallback, CancellationToken token)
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
            string text = MarkerResolver.Clean(reading.Text);
            if (reading.Confidence < .82 || string.IsNullOrWhiteSpace(text) ||
                text.Contains('…') || (text != target && !longer))
            {
                string? alternate = await fallback(row, point);
                if (!string.IsNullOrWhiteSpace(alternate)) text = MarkerResolver.Clean(alternate);
                else if (reading.Confidence < .82) text = "";
            }
            if (text.Contains('…') || text.Contains("...") || string.IsNullOrWhiteSpace(text)
                || (text == target && longer))
                text = "";
            rows.Add(new(text, point, text.Length == 0 && !longer));
        }
        return rows.ToArray();
    }
}
