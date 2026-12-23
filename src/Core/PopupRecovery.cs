using System.Drawing;

namespace Assistant.Core;

// Only dismiss a newly appeared reference overlay. Recovery does not need
// readable row labels, but must never use the relaxed geometry to select one.
public sealed class PopupRecovery(Frame before, Rectangle editor, Point anchor, Point caret)
{
    private Rectangle? BlankArea(Frame now, Rectangle overlay)
    {
        int font = Math.Max(8, (int)Math.Round(editor.Width / 47.5));
        var avoid = Rectangle.Inflate(overlay, font / 2, font / 2);
        // Stay in the original text band, away from attachment and submit
        // controls. Prefer blank space to the right of the active marker.
        foreach (int y in new[] { caret.Y, caret.Y + font * 6 / 7, caret.Y - font * 6 / 7 })
            for (int x = editor.Right - 2 * font; x > editor.Left + font; x -= font)
            {
                var patch = new Rectangle(x - font / 2, y - 2, font, 5);
                if (!editor.Contains(patch) || avoid.IntersectsWith(patch) ||
                    (x > anchor.X - font && x < caret.X + font * 2)) continue;
                if (Blank(before, patch) && Blank(now, patch)) return patch;
            }
        return null;
    }

    public static bool Blank(Frame frame, Rectangle patch)
    {
        if (!frame.Area.Contains(patch)) return false;
        for (int y = patch.Top; y < patch.Bottom; y++)
            for (int x = patch.Left; x < patch.Right; x++)
                if (frame.Gray[y * frame.Width + x] is < 23 or > 34) return false;
        return true;
    }

    public async Task<bool> Close(Func<Frame> capture, Func<Frame, Rectangle, Task> click,
        Func<Task> escape, CancellationToken token, Func<int, CancellationToken, Task>? delay = null)
    {
        delay ??= Task.Delay;
        bool clicked = false, escaped = false;
        int clear = 0;
        Rectangle? previous = null;
        for (int attempt = 0; attempt < 14; attempt++)
        {
            if (attempt > 0) await delay(100, token);
            token.ThrowIfCancellationRequested();
            var now = capture();
            var overlay = now.Overlay(anchor, before, editor.Width);
            if (overlay == null)
            {
                if (++clear == 2) return clicked || escaped;
                previous = null;
                continue;
            }
            clear = 0;
            if (overlay != previous)
            {
                previous = overlay;
                continue;
            }
            token.ThrowIfCancellationRequested();
            if (!clicked && !escaped && BlankArea(now, overlay.Value) is { } patch)
            {
                await click(now, patch);
                clicked = true;
                previous = null;
            }
            else if (!escaped && (!clicked || attempt >= 5))
            {
                await escape();
                escaped = true;
            }
        }
        throw new InvalidOperationException("素材弹窗仍遮挡提示词，无法安全恢复。请关闭弹窗后重试。");
    }
}
