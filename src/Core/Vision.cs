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
    public Rectangle Area => new(0, 0, width, height);

    // Connected components on a half-resolution grid. Sampling alternate pixels
    // keeps the scratch buffers small even on a 4K display.
    private IEnumerable<Rectangle> Components(int low, int high, Rectangle clip)
    {
        var roi = Rectangle.Intersect(Area, clip);
        int w = roi.Width / 2, h = roi.Height / 2;
        var mask = new bool[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int v = gray[(roi.Y + y * 2) * width + roi.X + x * 2];
                mask[y * w + x] = v >= low && v <= high;
            }
        var queue = new Queue<int>();
        for (int i = 0; i < mask.Length; i++)
        {
            if (!mask[i]) continue;
            int l = w, t = h, r = 0, b = 0, count = 0;
            void Visit(int k)
            {
                if (mask[k]) { mask[k] = false; queue.Enqueue(k); }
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
            if (count >= 350 && count > (r - l) * (b - t) * 0.35)
                yield return Rectangle.FromLTRB(roi.X + 2 * l, roi.Y + 2 * t, roi.X + 2 * r + 2, roi.Y + 2 * b + 2);
        }
    }

    public Rectangle Editor()
    {
        var panels = Components(24, 34, Area)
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

    public Popup? Menu(Point caret, bool requireInk = true)
    {
        var nearby = new Rectangle(caret.X - 800, caret.Y - 1200, 1600, 2400);
        var menus = new List<Popup>();
        foreach (var blob in Components(35, 68, nearby))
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
            int rows = (int)Math.Round((box.Height / s - 36) / 52);
            if (rows is < 1 or > 12 || Math.Abs(box.Height / s - 36 - rows * 52) > 12) continue;
            int gap = Math.Max(box.Top - caret.Y, caret.Y - box.Bottom);
            if (gap < 0 || gap > 50 * s || !Area.Contains(box)) continue;
            var labels = Enumerable.Range(0, rows).Select(i => new Rectangle(
                box.X + (int)(48 * s), box.Y + (int)((41 + 52 * i) * s),
                (int)(184 * s), (int)(38 * s))).ToArray();
            if (labels.All(r => box.Contains(r) && (!requireInk || HasInk(r))))
                menus.Add(new(box, labels));
        }
        return menus.Count == 1 ? menus[0] : null;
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
            if (HasInk(new(x + h / 5 + 1, y0, Math.Max(2, h / 4), h), 1)) continue;
            if (!HasInk(new(x - h, y0, h - h / 5, h))) continue;
            return new Point(x - Math.Max(1, h / 7), estimate.Y);
        }
        return null;
    }

    public Rectangle InkBounds(Rectangle region)
    {
        if (!Area.Contains(region)) return Rectangle.Empty;
        int top = region.Bottom, bottom = region.Top, left = region.Right, right = region.Left;
        for (int y = region.Top; y < region.Bottom; y++)
            for (int x = region.Left; x < region.Right; x++)
            {
                if (gray[y * width + x] < 125) continue;
                left = Math.Min(left, x); right = Math.Max(right, x + 1);
                top = Math.Min(top, y); bottom = Math.Max(bottom, y + 1);
            }
        return left >= right ? Rectangle.Empty : Rectangle.FromLTRB(left, top, right, bottom);
    }

    public bool HasInk(Rectangle region, int minimum = 5)
    {
        int count = 0;
        if (!Area.Contains(region)) return false;
        for (int y = region.Top; y < region.Bottom; y++)
            for (int x = region.Left; x < region.Right; x++)
                if (gray[y * width + x] > 138 && ++count >= minimum) return true;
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
