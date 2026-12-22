using System.Drawing;

namespace Assistant.Core;

public record Marker(Rectangle Label, Point Caret)
{
    public bool Near(Target t) =>
        Math.Abs(Caret.X - t.Caret.X) <= Math.Max(4, Label.Height / 2) &&
        Math.Abs(Caret.Y - t.Caret.Y) <= Label.Height / 2;
}

public sealed partial class Frame
{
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

    private int AtErrors(int left, int top, int size)
    {
        if (!Area.Contains(new Rectangle(left, top, size, size))) return 144;
        int errors = 0;
        for (int y = 0; y < 12; y++)
            for (int x = 0; x < 12; x++)
            {
                int px = left + (2 * x + 1) * size / 24;
                int py = top + (2 * y + 1) * size / 24;
                if ((gray[py * width + px] > 135) != (AtShape[y][x] == '#')) errors++;
            }
        return errors;
    }

    // Inspect the first glyph of each line independently of UIA/OCR. In
    // particular the Windows OCR tokenizer can omit @ or return ASCII ':'.
    public IEnumerable<Marker> LeadingMarkers(Rectangle editor)
    {
        int font = Math.Clamp((int)Math.Round(editor.Width / 47.5), 9, 60);
        int top = 0, left = editor.Right;
        for (int y = editor.Top; y <= editor.Bottom; y++)
        {
            int x = editor.Left;
            if (y < editor.Bottom)
                while (x < editor.Right && gray[y * width + x] <= 135) x++;
            else x = editor.Right;
            if (x < editor.Right)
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
                        if (error >= best) continue;
                        best = error;
                        glyph = new(start + dx, top + dy, size, size);
                    }
            if (best > 33) continue;
            int center = top + h / 2;
            for (int col = glyph.Right + font / 2; col < editor.Right; col += Math.Max(2, font / 2))
            {
                if (BeforeColon(new(col, center), font) is not { } caret || !editor.Contains(caret)) continue;
                int end = caret.X + Math.Max(1, font / 7);
                if (end - glyph.Right < font / 2 || HasInk(new(end - 1, top, 1, h), 1)) continue;
                if (end + font / 2 >= editor.Right) break;
                var label = Rectangle.FromLTRB(glyph.Right, top, end - 1, y);
                if (editor.Contains(label) && HasInk(label))
                    yield return new(label, caret);
                break;
            }
        }
    }
}

public static class MarkerResolver
{
    public static string Clean(string text) => text.Replace("\u200B", "").Replace("\uFEFF", "");

    // The visual bounds already confirm the punctuation. A text provider may
    // insert zero-width separators between the @, the label and the colon.
    public static string? FromLine(string text)
    {
        var line = Clean(text).TrimStart();
        if (!line.StartsWith('@')) return null;
        var hits = References.Parse(line, []).ToArray();
        return hits.Length == 1 && hits[0].Offset == 0 ? hits[0].Name : null;
    }

    public static async Task<Target[]> Combine(IEnumerable<Target> ranges, IEnumerable<Marker> markers,
        Func<Marker, Task<string?>> readLabel, string[] ignore)
    {
        var targets = ranges.ToList();
        int unreadable = 0;
        foreach (var marker in markers)
        {
            if (targets.Any(marker.Near)) continue;
            string? name = await readLabel(marker);
            if (string.IsNullOrWhiteSpace(name) || name.Contains('…') ||
                !References.Parse("@" + name + "：", []).Any(m => m.Name == name))
            {
                unreadable++;
                continue;
            }
            targets.Add(new(name, marker.Caret));
        }
        if (unreadable > 0)
            throw new InvalidOperationException($"定位到 {unreadable} 个 @ 标记，但未能读清名称。请将网页缩放调至 100%，检查简体中文 OCR 后重试。");
        return targets.Where(t => !ignore.Contains(t.Name, StringComparer.Ordinal))
            .OrderBy(t => t.Caret.Y).ThenBy(t => t.Caret.X).ToArray();
    }
}
