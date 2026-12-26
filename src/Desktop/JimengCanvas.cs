using System.Drawing;
using Assistant.Core;

namespace Assistant;

internal sealed partial class JimengCanvas : IEpisodeCanvas
{
    private readonly nint handle;
    private readonly Rectangle window;
    private readonly Browser.Page page;
    private readonly List<int> unreadable = [];
    public IReadOnlyList<int> Unreadable => unreadable;
    internal bool AllowSingleOption { get; set; }
    internal bool Clicked { get; private set; }
    internal string Url => page.Url;
    private uint? idleSince;
    private readonly CancellationToken token;
    private readonly Action<string> progress;
    private bool warned;
    private Frame? snapshot;
    private Popup? popup;
    private Frame? beforeOpen;
    private Rectangle editor;
    private Point caret, anchor;
    private bool checkLateOverlay;

    internal JimengCanvas(CancellationToken cancellation, Action<string> report, bool monitor = false)
    {
        token = cancellation;
        progress = report;
        handle = Native.GetForegroundWindow();
        if (!Browser.Supported(handle))
            throw new InvalidOperationException("前台不是支持的浏览器。请切到 Edge 或 Chrome 的即梦画布。");
        if (monitor)
        {
            idleSince = Native.InputTime();
            if (!Native.Idle() || idleSince == null) throw new OperationCanceledException();
        }
        window = Native.Bounds(handle);
        page = Browser.Current(handle) ?? throw new InvalidOperationException(
            "无法确认即梦画布网址。全屏时浏览器可能隐藏网址，请按 F11 退出全屏，点回提示词输入框。");
    }

    private void Guard()
    {
        token.ThrowIfCancellationRequested();
        if (idleSince != null && Native.InputTime() != idleSince) throw new OperationCanceledException();
        if (Native.GetForegroundWindow() != handle || Native.Bounds(handle) != window || !page.Valid(handle))
            throw new InvalidOperationException("前台窗口、页面或位置已改变。请将即梦画布放回前台再试。");
    }

    private async Task Click(Point target, Rectangle check, Func<Frame, bool>? stillValid = null)
    {
        Guard();
        Point screen = new(target.X + window.X, target.Y + window.Y);
        for (int attempt = 0; ; attempt++)
        {
            Guard();
            bool covered = Native.GetAncestor(Native.WindowFromPoint(screen), 2) != handle;
            if (!covered && snapshot != null)
            {
                var now = Recognition.Capture(window);
                if (stillValid != null && !stillValid(now)) return;
                if (snapshot.Stable(now, check)) break;
            }
            if (attempt >= 4) throw new InvalidOperationException(covered
                ? "点击位置被其他窗口遮挡，请移开录屏浮条或悬浮窗。"
                : "点击位置连续多帧发生变化。请等页面停止滚动，检查录屏标记是否覆盖文字。");
            await Task.Delay(100, token);
        }
        if (new[] { 1, 2, 16, 17, 18, 91, 92 }.Any(k => Native.GetAsyncKeyState(k) < 0))
            throw new InvalidOperationException("检测到按键或鼠标仍按下，请松开后再试。");
        Guard();
        if (!Native.SetCursorPos(screen.X, screen.Y)) throw new InvalidOperationException("无法定位鼠标。");
        if (Native.GetForegroundWindow() != handle || Native.GetAncestor(Native.WindowFromPoint(screen), 2) != handle)
            throw new InvalidOperationException("目标不在前台。");
        token.ThrowIfCancellationRequested();
        Clicked = true;
        Native.mouse_event(2, 0, 0, 0, 0);
        Native.mouse_event(4, 0, 0, 0, 0);
        if (idleSince != null)
        {
            // Allow Windows to account for our injected input before arming
            // the idle check for the next row.
            await Task.Delay(60, token);
            if (!Native.GetCursorPos(out var position) || position != screen) throw new OperationCanceledException();
            idleSince = Native.InputTime() ?? throw new OperationCanceledException();
        }
    }

    public async Task<Target[]> Scan(string[] ignore)
    {
        if (checkLateOverlay && beforeOpen != null)
        {
            Guard();
            if (Recognition.Capture(window).Overlay(anchor, beforeOpen, editor.Width) != null)
                await Dismiss();
            checkLateOverlay = false;
        }
        for (int attempt = 0; ; attempt++)
        {
            Guard();
            snapshot = Recognition.Capture(window);
            unreadable.Clear();
            try
            {
                var result = await Recognition.Targets(snapshot, window.Location, ignore, unreadable.Add, WarnOnce, token);
                Guard();
                return result;
            }
            catch (PanelUnavailableException) when (attempt < 2)
            {
                // Let transient overlays or a repaint clear before abandoning the batch.
                await Task.Delay(150, token);
            }
        }
    }

    private void WarnOnce(string message)
    {
        if (warned) return;
        warned = true;
        progress(message);
    }

    public async Task<MenuResult> Open(Target item, int timeoutSeconds)
    {
        caret = item.Caret;
        beforeOpen = snapshot!;
        editor = beforeOpen.Editor();
        anchor = beforeOpen.PopupAnchor(item, editor);
        if (beforeOpen.Menu(anchor) != null) throw new InvalidOperationException("请先关闭已有的素材弹窗。");
        // A renamed binding needs its own reference, independent of the prompt crop.
        var binding = item.Name == item.PopupName ? null : new BoundGlyphs(item.PopupName, Recognition.RenderLabel);
        var prompt = item.Name == item.PopupName ? PromptGlyphs.Capture(beforeOpen, editor, item) : null;
        // Only check the text immediately left of the caret, avoiding its blink.
        await Click(caret, new(caret.X - 22, caret.Y - 6, 20, 12));
        string? locationIssue = null;
        var result = await PopupSearch.Wait(item.PopupName, async () =>
        {
            Guard();
            var after = Recognition.Capture(window);
            popup = after.OpenedMenu(anchor, beforeOpen, editor.Width, out var issue);
            if (popup == null)
            {
                locationIssue = issue ?? locationIssue;
                return null;
            }
            locationIssue = null;
            snapshot = after;
            return await Recognition.Labels(after, popup, window.Location, item.PopupName, prompt, WarnOnce, token, binding, AllowSingleOption);
        }, token, timeoutSeconds: timeoutSeconds);
        if (result.Candidates.Length == 0 && popup == null)
        {
            Guard();
            if (Recognition.Capture(window).Overlay(anchor, beforeOpen, editor.Width) != null)
                return new([], "已检测到素材窗口，但无法确认完整行数，请移开遮挡或将输入框移至窗口中间");
            if (locationIssue != null) return new([], locationIssue);
        }
        return result;
    }

    private Popup? CurrentMenu(Frame frame) =>
        beforeOpen == null ? null : frame.OpenedMenu(anchor, beforeOpen, editor.Width, out _);

    public async Task<bool> Choose(Candidate candidate)
    {
        if (popup == null || !popup.Rows.Any(r => r.Contains(candidate.Center)))
            throw new InvalidOperationException("候选项不在素材列表中。");
        for (int attempt = 0; ; attempt++)
        {
            Guard();
            var now = Recognition.Capture(window);
            if (CurrentMenu(now) is { } visible && visible.Bounds == popup.Bounds && visible.Rows.SequenceEqual(popup.Rows) &&
                popup.Rows.All(r => snapshot!.Stable(now, r))) break;
            if (attempt == 4) return false;
            await Task.Delay(100, token);
        }
        await Click(candidate.Center, popup.Rows.Single(r => r.Contains(candidate.Center)));
        for (int attempt = 0; ; attempt++)
        {
            await Task.Delay(attempt == 0 ? 350 : 150, token);
            Guard();
            if (Recognition.Capture(window).Overlay(anchor, beforeOpen!, editor.Width) == null) break;
            if (attempt == 10) return false;
        }
        popup = null;
        return true;
    }

    public async Task Dismiss()
    {
        if (beforeOpen == null) return;
        var recovery = new PopupRecovery(beforeOpen, editor, anchor, caret);
        Frame Capture()
        {
            Guard();
            return Recognition.Capture(window);
        }

        async Task ClickBlank(Frame frame, Rectangle patch)
        {
            snapshot = frame;
            var target = new Point(patch.Left + patch.Width / 2, patch.Top + patch.Height / 2);
            var expected = frame.Overlay(anchor, beforeOpen, editor.Width);
            await Click(target, patch, now => expected != null &&
                now.Overlay(anchor, beforeOpen, editor.Width) == expected &&
                PopupRecovery.Blank(now, patch));
        }

        async Task Escape()
        {
            Guard();
            if (new[] { 1, 2, 16, 17, 18, 91, 92 }.Any(k => Native.GetAsyncKeyState(k) < 0))
                throw new InvalidOperationException("检测到按键或鼠标仍按下，已停止收起弹窗。");
            Native.keybd_event(0x1B, 0, 0, 0);
            Native.keybd_event(0x1B, 0, 2, 0);
            await Task.Delay(60, token);
            if (idleSince != null) idleSince = Native.InputTime() ?? throw new OperationCanceledException();
        }

        if (await recovery.Close(Capture, ClickBlank, Escape, token))
            progress("已收起残留素材弹窗，将重新定位后续标记。");
        Guard();
        popup = null;
        checkLateOverlay = true;
    }
}
