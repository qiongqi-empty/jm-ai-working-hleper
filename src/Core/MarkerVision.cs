using System.Drawing;

namespace Assistant.Core;

public record Marker(Rectangle Label, Point Caret, string? ConfirmedName = null, int? AtX = null)
{
    public bool Near(Target t) =>
        Math.Abs(Caret.X - t.Caret.X) <= Math.Max(4, Label.Height / 2) &&
        Math.Abs(Caret.Y - t.Caret.Y) <= Label.Height / 2;
}

public sealed partial class Frame
{
    public string? ReadMarkerName(Marker marker, Rectangle editor, Func<int?, Reading> read)
    {
        string? text = marker.ConfirmedName ?? MarkerResolver.Local(marker, editor, read);
        return text != null && text.Contains('一') ? ReviewDash(InkBounds(marker.Label), editor.Width / 47.5, text) : text;
    }

    // OCR can decode a long dash as 一. Only reinterpret a single low
    // horizontal stroke on an otherwise full-width grid. Browser text
    // and ordinary string comparisons never use this correction.
    internal string ReviewDash(Rectangle ink, double glyph, string text)
    {
        int i = text.IndexOf('一');
        if (text.Length is < 5 or > 12 || i < 2 || i > text.Length - 3 || i != text.LastIndexOf('一') ||
            Math.Abs(ink.Width / glyph - text.Length) > .38 || ink.Height < glyph * .8 ||
            ink.Height > glyph * 1.25 || !text.All(c => c is >= '\u3400' and <= '\u9fff')) return text;

        int left = ink.Left + (int)Math.Round(ink.Width * (i + .27) / text.Length);
        int right = ink.Left + (int)Math.Round(ink.Width * (i + .73) / text.Length);
        double inkSum = 0, moment = 0;
        for (int x = left; x < right; x++)
        {
            int strokes = 0;
            for (int y = 0; y < ink.Height; y++)
            {
                int pixel = Gray[(ink.Top + y) * Width + x];
                if (pixel > 125) strokes++;
                int weight = Math.Max(0, pixel - 80);
                inkSum += weight;
                moment += weight * (y + .5);
            }
            if (strokes == 0 || strokes > Math.Ceiling(glyph * .23)) return text;
        }
        double center = moment / inkSum / ink.Height;
        return center is >= .54 and <= .69 ? text[..i] + "—" + text[(i + 1)..] : text;
    }

    // A normalized @ shape. It has a central stem and an open bottom-right
    // counter, which distinguish it from the round heads of similar glyphs.
    private static readonly string[] AtShape =
    [
        "....#####...",
        "..###...###.",
        ".##......###",
        ".##..####.##",
        "##..##.##..#",
        "##.##..##..#",
        "##.##..##..#",
        "##.##..##.##",
        "##.########.",
        ".##.........",
        ".###....#...",
        "...######..."
    ];

    private int AtErrors(int left, int top, int size, int threshold = 135)
    {
        if (!Area.Contains(new Rectangle(left, top, size, size))) return 144;
        int errors = 0;
        for (int y = 0; y < 12; y++)
            for (int x = 0; x < 12; x++)
            {
                int px = left + (2 * x + 1) * size / 24;
                int py = top + (2 * y + 1) * size / 24;
                if ((gray[py * width + px] > threshold) != (AtShape[y][x] == '#')) errors++;
            }
        return errors;
    }

    // Inspect the first glyph of each line independently of UIA/OCR. In
    // particular the Windows OCR tokenizer can omit @ or return ASCII ':'.
    public IEnumerable<Marker> LeadingMarkers(Rectangle editor, Func<Rectangle, Reading>? confirm = null)
    {
        int font = Math.Clamp((int)Math.Round(editor.Width / 47.5), 9, 60);
        // Segment only the leading columns. A bright recording bar or
        // selection at the right edge must not connect several text lines.
        int limit = Math.Min(editor.Right, editor.Left + 5 * font);
        int top = 0, left = editor.Right;
        for (int y = editor.Top; y <= editor.Bottom; y++)
        {
            int x = editor.Left;
            if (y < editor.Bottom)
                while (x < limit && gray[y * width + x] <= 135) x++;
            else x = editor.Right;
            if (x < limit)
            {
                if (left == editor.Right) top = y;
                left = Math.Min(left, x);
                continue;
            }
            if (left == editor.Right) continue;
            int start = left;
            left = editor.Right;
            int h = y - top;
            if (h < font * .6 || h > font * 1.45 || start > editor.Left + font * 3) continue;

            int best = 145;
            Rectangle glyph = default;
            for (int size = Math.Max(8, (int)(h * .65)); size <= h + 1; size++)
                for (int dy = -1; dy <= h - size + 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int error = AtErrors(start + dx, top + dy, size);
                        // Small blurred @ strokes can fall below the normal
                        // threshold. Require literal @name OCR even if the
                        // lower threshold produces a perfect shape.
                        if (confirm != null && font <= 14 && error > 46 && best > 46 &&
                            AtErrors(start + dx, top + dy, size, 115) <= 33) error = 46;
                        if (error >= best) continue;
                        best = error;
                        glyph = new(start + dx, top + dy, size, size);
                    }
            // At small and fractional zoom the lighter @ can miss the
            // template by a few pixels. Require independent evidence from
            // the whole @name crop before admitting a borderline shape.
            if (best > 46 || (best > 33 && confirm == null)) continue;
            int center = top + h / 2;
            for (int col = glyph.Right + font / 2; col < editor.Right; col += Math.Max(2, font / 2))
            {
                if (BeforeColon(new(col, center), font) is not { } caret || !editor.Contains(caret)) continue;
                int end = caret.X + Math.Max(1, font / 7);
                // At fractional zoom the first antialiased column of
                // the colon may have only one of its two dots.
                int trim = 0;
                while (trim < font / 5 && HasInk(new(end - 1, top, 1, h), 1))
                {
                    trim++;
                    end--;
                }
                if (end - glyph.Right < font / 2 || HasInk(new(end - 1, top, 1, h), 1)) continue;
                caret.X -= trim;
                if (end + font / 2 >= editor.Right) break;
                var label = Rectangle.FromLTRB(glyph.Right, top, end - 1, y);
                if (!editor.Contains(label) || !HasInk(label)) continue;
                var marker = new Marker(label, caret);
                if (best > 33)
                {
                    var crop = Rectangle.FromLTRB(start, top, label.Right, y);
                    var read = confirm!(crop);
                    string text = MarkerResolver.Clean(read.Text);
                    if (!text.StartsWith('@') || MarkerResolver.FromLine(text + "：") != text[1..]) break;
                    if (read.Confidence < .90)
                    {
                        // A short crop can be uncertain. Include the colon and
                        // adjacent context, requiring the same literal @name.
                        if (read.Confidence < .82 || text.Length != 3) break;
                        var wider = Rectangle.FromLTRB(start, top, Math.Min(editor.Right, label.Right + 3 * font), y);
                        var retry = confirm(wider);
                        if (retry.Confidence < .90 || MarkerResolver.FromLine(retry.Text) != text[1..]) break;
                    }
                    if (MarkerResolver.Fits(marker, editor, text[1..]))
                        marker = marker with { ConfirmedName = text[1..], AtX = start };
                    else if (MarkerResolver.MissingCell(marker, editor, text[1..]))
                        marker = marker with { AtX = start }; // Name-only OCR must resolve the missing cell.
                    else break;
                }
                yield return marker;
                break;
            }
        }
    }
}

public static class MarkerResolver
{
    public static string Clean(string text)
    {
        static bool Invisible(char c) => char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format;
        return text.Any(Invisible) ? new string(text.Where(c => !Invisible(c)).ToArray()) : text;
    }

    // The visual bounds already confirm the punctuation. A text provider may
    // insert zero-width separators between the @, the label and the colon.
    public static string? FromLine(string text)
    {
        var line = Clean(text).TrimStart();
        if (!line.StartsWith('@')) return null;
        var hits = References.Parse(line, []).ToArray();
        return hits.Length == 1 && hits[0].Offset == 0 ? hits[0].Name : null;
    }

    private static bool HanOrSeparator(string value) =>
        value.All(c => References.Separators.Contains(c) || c is >= '\u3400' and <= '\u9fff');

    public static bool Fits(Marker marker, Rectangle editor, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Contains('…')) return false;
        if (!HanOrSeparator(name)) return true;
        double cells = marker.Label.Width / (editor.Width / 47.5);
        // Outfit separators may be narrow or full width.
        return cells >= name.Length - .65 - .65 * name.Count(References.Separators.Contains) && cells <= name.Length + .65;
    }

    internal static bool MissingCell(Marker marker, Rectangle editor, string name) =>
        name.Length >= 2 && HanOrSeparator(name) &&
        Math.Abs(marker.Label.Width / (editor.Width / 47.5) - name.Length - 1) <= .5;

    public static string? Local(Marker marker, Rectangle editor, Func<int?, Reading> read)
    {
        var first = read(null);
        if (first.Confidence >= .95 && Fits(marker, editor, first.Text)) return first.Text;
        var second = read(Math.Max(2, (marker.Label.Height + 2) / 5));
        var result = new[] { first, second }.Where(r => r.Confidence >= (r.Text.Length <= 2 ? .94 : .85) && Fits(marker, editor, r.Text))
            .OrderByDescending(r => r.Confidence).FirstOrDefault()?.Text;
        if (result != null) return result;
        if (first.Text.Length == 2 && first.Text.All(c => c is >= '\u3400' and <= '\u9fff') &&
            first.Confidence >= .84 && Fits(marker, editor, first.Text) &&
            (second.Text == first.Text || !Fits(marker, editor, second.Text)))
        {
            var wider = read(Math.Max(5, (int)Math.Round(marker.Label.Height * .28)));
            if (wider.Confidence >= .84 && wider.Text == first.Text) return first.Text;
        }
        // A high token score does not account for a character omitted by
        // both crops. Retry only if the measured label has an extra cell.
        double font = editor.Width / 47.5;
        int cells = (int)Math.Round(marker.Label.Width / font);
        if (cells is < 3 or > 12 || (first.Text.Length != cells - 1 && second.Text.Length != cells - 1)) return null;
        var third = read((int)Math.Round(font * .36));
        if (third.Confidence < .80 || third.Text.Length != cells || !Fits(marker, editor, third.Text)) return null;
        if (third.Confidence < .85)
        {
            // For a weak restored glyph, require three full transcriptions
            // with different margins, in addition to the measured cell count.
            if (second.Confidence < .80 || second.Text != third.Text) return null;
            var last = read((int)Math.Round(font * .36) + 1);
            if (last.Confidence < .82 || last.Text != third.Text) return null;
        }
        return PromptGlyphs.MissingIndex(third.Text, first.Text) >= 0 ||
            PromptGlyphs.MissingIndex(third.Text, second.Text) >= 0 ? third.Text : null;
    }

    public static async Task<Target[]> Combine(IEnumerable<Target> ranges, IEnumerable<Marker> markers,
        Func<Marker, Task<string?>> readLabel, string[] ignore, Action<int>? unreadable = null)
    {
        var targets = ranges.Select(t => t with { Name = Clean(t.Name) })
            .Where(t => References.Valid(t.Name)).ToList();
        int index = 0;
        foreach (var marker in markers)
        {
            index++;
            if (targets.Any(marker.Near)) continue;
            string? name = await readLabel(marker) is { } raw ? Clean(raw) : null;
            if (string.IsNullOrWhiteSpace(name) || name.Contains('…') ||
                !References.Parse("@" + name + "：", []).Any(m => m.Name == name))
            {
                unreadable?.Invoke(index);
                continue;
            }
            targets.Add(new(name, marker.Caret, marker.AtX) { BrowserText = false });
        }
        var excluded = ignore.Select(Clean).ToHashSet(StringComparer.Ordinal);
        return targets.Where(t => !excluded.Contains(t.Name))
            .OrderBy(t => t.Caret.Y).ThenBy(t => t.Caret.X).ToArray();
    }

    // Merge before filtering ignored rows. Even an excluded browser range
    // owns its position and must not reappear as a near-name OCR reading.
    public static Target[] MergeInline(Target[] primary, Marker[] markers, IEnumerable<Target> inline,
        string[] ignore, int editorWidth)
    {
        var all = primary.ToList();
        foreach (var item in inline)
        {
            var target = item with { Name = Clean(item.Name) };
            if (!References.Valid(target.Name) || markers.Any(m => m.Near(target)) ||
                all.Any(t => Math.Abs(t.Caret.Y - target.Caret.Y) < editorWidth / 80 &&
                             Math.Abs(t.Caret.X - target.Caret.X) < editorWidth / 45)) continue;
            all.Add(target);
        }
        var excluded = ignore.Select(Clean).ToHashSet(StringComparer.Ordinal);
        return all.Where(t => !excluded.Contains(t.Name)).OrderBy(t => t.Caret.Y).ThenBy(t => t.Caret.X).ToArray();
    }
}
