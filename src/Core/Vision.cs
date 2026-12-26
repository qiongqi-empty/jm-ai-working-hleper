using System.Drawing;

namespace Assistant.Core;

public sealed class PanelUnavailableException(int count) : InvalidOperationException(count == 0
    ? "未定位到提示词面板，请展开深色输入框，移开录屏浮条等遮挡。"
    : $"检测到 {count} 个可能的提示词面板，请只保留一个展开的输入框。");

// All geometry uses physical pixels relative to the captured browser client.
public sealed record Popup(Rectangle Bounds, Rectangle[] Rows);

public sealed partial class Frame(int width, int height, byte[] gray)
{
    public int Width => width;
    public int Height => height;
    public byte[] Gray => gray;
    // Preserve luminance for OCR and motion checks. Dark, saturated images
    // can have the same luminance as the editor or menu and join its outline.
    private System.Collections.BitArray? coloured;
    public static Frame FromBgra(int width, int height, ReadOnlySpan<byte> pixels)
    {
        var frame = new Frame(width, height, new byte[width * height]);
        for (int i = 0; i < frame.Gray.Length; i++)
        {
            int b = pixels[4 * i], g = pixels[4 * i + 1], r = pixels[4 * i + 2];
            byte value = (byte)((r + 2 * g + b) / 4);
            frame.Gray[i] = value;
            if (value is >= 24 and <= 68 && Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) > 24)
                (frame.coloured ??= new(frame.Gray.Length))[i] = true;
        }
        return frame;
    }
    public Rectangle Area => new(0, 0, width, height);

    // Connected components on a half-resolution grid. Sampling alternate pixels
    // keeps the scratch buffers small even on a 4K display.
    private IEnumerable<Rectangle> Components(int low, int high, Rectangle clip, Frame? before = null, int minimumChange = 0, bool separateShades = false, int minimumArea = 350, bool neutralOnly = false)
    {
        var roi = Rectangle.Intersect(Area, clip);
        int w = roi.Width / 2, h = roi.Height / 2;
        var mask = new bool[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int offset = (roi.Y + y * 2) * width + roi.X + x * 2;
                int v = gray[offset];
                mask[y * w + x] = v >= low && v <= high && (!neutralOnly || coloured?[offset] != true) &&
                    (before == null || Math.Abs(v - before.Gray[offset]) >= minimumChange);
            }
        var queue = new Queue<int>();
        for (int i = 0; i < mask.Length; i++)
        {
            if (!mask[i]) continue;
            byte shade = gray[(roi.Y + i / w * 2) * width + roi.X + i % w * 2];
            int l = w, t = h, r = 0, b = 0, count = 0;
            void Visit(int k)
            {
                if (!mask[k]) return;
                if (separateShades && gray[(roi.Y + k / w * 2) * width + roi.X + k % w * 2] != shade) return;
                mask[k] = false;
                queue.Enqueue(k);
            }
            Visit(i);
            while (queue.TryDequeue(out int p))
            {
                int x = p % w, y = p / w;
                l = Math.Min(x, l); r = Math.Max(x, r);
                t = Math.Min(y, t); b = Math.Max(y, b);
                count++;
                if (x > 0) Visit(p - 1);
                if (x + 1 < w) Visit(p + 1);
                if (y > 0) Visit(p - w);
                if (y + 1 < h) Visit(p + w);
            }
            if (count >= minimumArea && count > (r - l) * (b - t) * 0.35)
                yield return Rectangle.FromLTRB(roi.X + 2 * l, roi.Y + 2 * t, roi.X + 2 * r + 2, roi.Y + 2 * b + 2);
        }
    }

    public Rectangle Editor()
    {
        var panels = Components(24, 34, Area, neutralOnly: true)
            .Where(p => p.Width >= 325 && p.Height >= 110 && p.Width > p.Height &&
                        p.Width < p.Height * 6 && p.Top > 0 && p.Bottom < height)
            .ToList();
        if (panels.Count != 1)
            throw new PanelUnavailableException(panels.Count);
        var box = panels[0];
        // Exclude the bottom action strip, including the submit button.
        int pad = Math.Max(4, box.Width / 80);
        return Rectangle.FromLTRB(box.Left + pad, box.Top + pad, box.Right - pad, box.Bottom - box.Width * 7 / 100);
    }

    // The list is centered on @, not the insertion point at the colon.
    // The two can be hundreds of pixels apart on a long location name.
    public Point PopupAnchor(Target item, Rectangle editor)
    {
        double font = editor.Width / 47.5;
        int? x = item.AtX;
        if (x == null || x < editor.Left || x >= item.Caret.X)
        {
            var marker = LeadingMarkers(editor).FirstOrDefault(m => m.Near(item));
            x = marker == null
                ? item.Caret.X - (int)Math.Round(font * (1 + References.DisplayUnits(item.Name) / 2.0))
                : marker.Label.Left - (int)Math.Round(font);
        }
        return new(Math.Clamp(x.Value, editor.Left, editor.Right - 1), item.Caret.Y);
    }

    public Popup? Menu(Point caret, bool requireInk = true) =>
        Menus(caret, requireInk, null).Take(2).ToArray() is [var popup] ? popup : null;

    // A gray canvas connector can join a popup to an unrelated panel in
    // the threshold mask. Remove unchanged pixels BEFORE finding components.
    // Only use the unfiltered mask if the popup shares its background color
    // with part of the canvas and the difference mask could not isolate it.
    public Popup? OpenedMenu(Point caret, Frame before, int editorWidth, out string? issue) =>
        Locate(caret, before, editorWidth, out issue, false);

    // Cleanup can recognize a heading on a spinner, a partially loaded menu
    // or a custom-height list. These bounds must never be used for selection.
    public Rectangle? Overlay(Point anchor, Frame before, int editorWidth) =>
        Locate(anchor, before, editorWidth, out _, true)?.Bounds;

    private Popup? Locate(Point caret, Frame before, int editorWidth, out string? issue, bool cleanup)
    {
        issue = null;
        if (before.Area != Area || editorWidth <= 0) return null;
        // A focus repaint, shadow or video node can change at the same time
        // as the popup. Separate touching gray surfaces by their actual shade
        // when the broad change mask merges them. Still require a new header.
        foreach (var (threshold, separate) in new[] { (0, true), (1, false), (7, false), (0, false) })
        {
            Popup? found = null;
            foreach (var menu in Menus(caret, false, threshold == 0 ? null : before, threshold, cleanup, separate))
            {
                var box = menu.Bounds;
                if (Math.Abs(box.Width - editorWidth * (240.0 / 666)) > box.Width * (cleanup ? .20 : .10) ||
                    !NewHeader(before, box))
                {
                    issue = $"附近的 {box.Width}×{box.Height} 区域与素材弹窗的宽度或标题不符，请移开遮挡";
                    continue;
                }
                if (found != null)
                {
                    if (cleanup) throw new InvalidOperationException("多个弹窗同时遮挡提示词，无法安全收起，请手动关闭后重试。");
                    issue = "检测到多个可能的素材弹窗，无法确认点击位置";
                    return null;
                }
                found = menu;
            }
            if (found != null)
            {
                issue = null;
                return found;
            }
        }
        return null;
    }

    private bool NewHeader(Frame before, Rectangle box)
    {
        // The dim "输入 @ 引用素材" caption occupies the left half of
        // the 36 px heading. The right half stays dark, even on hover.
        double scale = box.Width / 240.0;
        int dark = 0, count = 0, caption = 0, changed = 0;
        for (int y = (int)(5 * scale); y < (int)(34 * scale); y++)
            for (int x = (int)(9 * scale); x < (int)(230 * scale); x++)
            {
                int i = (box.Y + y) * width + box.X + x;
                byte value = gray[i];
                count++;
                if (value is >= 33 and <= 68) dark++;
                if (x < 130 * scale && value is >= 75 and <= 170 &&
                    Math.Abs(value - before.Gray[i]) >= 12) caption++;
                if (Math.Abs(value - before.Gray[i]) >= 4) changed++;
            }
        return dark > count * .70 && caption >= Math.Max(5, 18 * scale * scale) &&
            changed > count * .12;
    }

    private IEnumerable<Popup> Menus(Point caret, bool requireInk, Frame? before, int threshold = 0, bool cleanup = false, bool separateShades = false, int minimumArea = 350, bool neutralOnly = false)
    {
        var nearby = new Rectangle(caret.X - 800, caret.Y - 1200, 1600, 2400);
        foreach (var blob in Components(35, separateShades ? 48 : 68, nearby, before, threshold, separateShades, neutralOnly: true))
        {
            // In the captured UI the menu is 240 CSS px wide, with a 36 px
            // heading and 52 px per result. Infer scale from the measured width.
            if (blob.Width < 120 || blob.Height < 40) continue;
            // Discard thin connections to shadows, canvas links or thumbnails.
            var xs = new int[blob.Width];
            var ys = new int[blob.Height];
            for (int y = 0; y < blob.Height; y++)
                for (int x = 0; x < blob.Width; x++)
                    if (gray[(blob.Y + y) * width + blob.X + x] is >= 35 and <= 68) { xs[x]++; ys[y]++; }
            var box = Rectangle.FromLTRB(
                blob.X + Array.FindIndex(xs, n => n > blob.Height * .48),
                blob.Y + Array.FindIndex(ys, n => n > blob.Width * .48),
                blob.X + Array.FindLastIndex(xs, n => n > blob.Height * .48) + 1,
                blob.Y + Array.FindLastIndex(ys, n => n > blob.Width * .48) + 1);
            double s = box.Width / 240.0;
            if (s < .55 || s > 3 || caret.X < box.Left || caret.X > box.Right) continue;
            int gap = Math.Max(box.Top - caret.Y, caret.Y - box.Bottom);
            if (gap < 0 || gap > (cleanup ? 75 : 50) * s || !Area.Contains(box)) continue;
            if (cleanup)
            {
                if (box.Height >= 36 * s && box.Height <= 700 * s) yield return new(box, []);
                continue;
            }
            int rows = (int)Math.Round((box.Height / s - 36) / 52);
            if (rows is < 1 or > 12 || Math.Abs(box.Height / s - 36 - rows * 52) > 12) continue;
            var labels = Enumerable.Range(0, rows).Select(i => new Rectangle(
                box.X + (int)(48 * s), box.Y + (int)((41 + 52 * i) * s),
                (int)(184 * s), (int)(38 * s))).ToArray();
            if (labels.All(r => box.Contains(r) && (!requireInk || HasInk(r))))
                yield return new(box, labels);
        }
    }

    // OCR boxes enclose ink, not character cells. Look for the colon's
    // two dots followed by the blank right side of its full-width cell.
    public Point? BeforeColon(Point estimate, double fontHeight)
    {
        int h = Math.Clamp((int)Math.Round(fontHeight), 8, 64);
        int y0 = estimate.Y - h / 2;
        if (y0 < 0 || y0 + h >= height) return null;
        int first = Math.Max(2, estimate.X - h / 3);
        int last = Math.Min(width - h, estimate.X + h * 2 / 3);
        for (int x = first; x <= last; x++)
        {
            int top = -1, bottom = -1, runs = 0;
            bool prev = false;
            for (int dy = 0; dy < h; dy++)
            {
                bool ink = gray[(y0 + dy) * width + x] > 138;
                if (ink)
                {
                    if (!prev) runs++;
                    if (top == -1) top = dy;
                    bottom = dy;
                }
                prev = ink;
            }
            if (runs != 2 || bottom - top < h * .28 || bottom - top > h * .72 ||
                Math.Abs(top + bottom - h) > h * .35) continue;
            if (HasInk(new(x + h / 5 + 1, y0, Math.Max(2, h * 2 / 5), h), 1)) continue;
            if (!HasInk(new(x - h, y0, h - h / 5, h))) continue;
            return new Point(x - Math.Max(1, h / 7), estimate.Y);
        }
        return null;
    }

    public Rectangle InkBounds(Rectangle region, byte threshold = 125)
    {
        if (!Area.Contains(region)) return Rectangle.Empty;
        int top = region.Bottom, bottom = region.Top, left = region.Right, right = region.Left;
        for (int y = region.Top; y < region.Bottom; y++)
            for (int x = region.Left; x < region.Right; x++)
            {
                if (gray[y * width + x] < threshold) continue;
                left = Math.Min(left, x); right = Math.Max(right, x + 1);
                top = Math.Min(top, y); bottom = Math.Max(bottom, y + 1);
            }
        return left >= right ? Rectangle.Empty : Rectangle.FromLTRB(left, top, right, bottom);
    }

    public bool HasInk(Rectangle region, int minimum = 5, byte threshold = 139)
    {
        int count = 0;
        if (!Area.Contains(region)) return false;
        for (int y = region.Top; y < region.Bottom; y++)
            for (int x = region.Left; x < region.Right; x++)
                if (gray[y * width + x] >= threshold && ++count >= minimum) return true;
        return false;
    }

    public bool Stable(Frame other, Rectangle region)
    {
        if (other.Width != width || other.Height != height || !Area.Contains(region)) return false;
        int changes = 0;
        for (int y = region.Top; y < region.Bottom; y++)
            for (int x = region.Left; x < region.Right; x++)
            {
                int i = y * width + x;
                if (Math.Abs(gray[i] - other.Gray[i]) > 32 && ++changes > 3) return false;
            }
        return true;
    }
}
