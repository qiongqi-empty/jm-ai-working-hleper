using System.Drawing;
using System.Windows.Automation;
using Assistant.Core;

namespace Assistant;

internal sealed class JimengCanvas : ICanvas
{
    private readonly nint handle;
    private readonly Rectangle window;
    private readonly AutomationElement address;
    private readonly string url;
    private readonly CancellationToken token;
    private Frame? snapshot;
    private Popup? popup;
    private Point caret;

    internal JimengCanvas(CancellationToken cancellation)
    {
        token = cancellation;
        handle = Native.GetForegroundWindow();
        if (!Browser.Supported(handle) || Browser.Address(handle) is not { } bar)
            throw new InvalidOperationException("请切到即梦 AI 画布，保持地址栏可见后再试。");
        window = Native.Bounds(handle);
        address = bar;
        url = Browser.Url(bar);
        if (!References.IsCanvas(url)) throw new InvalidOperationException("当前页面不是即梦 AI 画布。");
    }

    private void Guard()
    {
        token.ThrowIfCancellationRequested();
        if (Native.GetForegroundWindow() != handle || Native.Bounds(handle) != window ||
            address.Current.IsOffscreen || address.Current.HasKeyboardFocus || Browser.Url(address) != url)
            throw new InvalidOperationException("窗口、地址栏或页面已变化，操作已停止。");
    }

    private void Click(Point target, Rectangle check)
    {
        Guard();
        Point screen = new(target.X + window.X, target.Y + window.Y);
        if (snapshot == null || !snapshot.Stable(Recognition.Capture(window), check) ||
            Native.GetAncestor(Native.WindowFromPoint(screen), 2) != handle ||
            new[] { 1, 2, 16, 17, 18 }.Any(k => Native.GetAsyncKeyState(k) < 0))
            throw new InvalidOperationException("画面有变化、遮挡或按键未松开，已停止。");
        Guard();
        if (!Native.SetCursorPos(screen.X, screen.Y)) throw new InvalidOperationException("无法定位鼠标。");
        if (Native.GetForegroundWindow() != handle || Native.GetAncestor(Native.WindowFromPoint(screen), 2) != handle)
            throw new InvalidOperationException("目标不在前台。");
        token.ThrowIfCancellationRequested();
        Native.mouse_event(2, 0, 0, 0, 0);
        Native.mouse_event(4, 0, 0, 0, 0);
    }

    public async Task<Target[]> Scan(string[] ignore)
    {
        Guard();
        snapshot = Recognition.Capture(window);
        return await Recognition.Targets(snapshot, window.Location, ignore);
    }

    public async Task<MenuResult> Open(Target item)
    {
        caret = item.Caret;
        if (snapshot!.Menu(caret) != null) throw new InvalidOperationException("请先关闭已有的素材弹窗。");
        // Only check the text immediately left of the caret, avoiding its blink.
        Click(caret, new(caret.X - 22, caret.Y - 6, 20, 12));
        var before = snapshot;
        string? readError = null;
        var result = await PopupSearch.Wait(item.Name, async () =>
        {
            Guard();
            var after = Recognition.Capture(window);
            popup = after.Menu(caret, requireInk: false);
            if (popup == null || before.Stable(after, popup.Bounds))
            {
                popup = null;
                return null;
            }
            snapshot = after;
            if (popup.Rows.Any(r => !after.HasInk(r))) return [];
            try
            {
                var labels = await Recognition.Labels(after, popup, window.Location);
                readError = null;
                return labels;
            }
            catch (InvalidOperationException ex)
            {
                // An empty/loading row may have no accessibility name yet.
                readError = ex.Message;
                return [];
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or
                System.Runtime.InteropServices.COMException or NotSupportedException)
            {
                // Chromium can replace an accessibility node as results load.
                return [];
            }
        }, token);
        if (result.Candidates.Length == 0 && popup != null) Dismiss();
        return result.Candidates.Length == 0 && readError != null ? result with { Reason = readError } : result;
    }

    public async Task Choose(Candidate candidate)
    {
        if (popup == null || !popup.Rows.Any(r => r.Contains(candidate.Center)))
            throw new InvalidOperationException("候选项不在素材列表中。");
        var now = Recognition.Capture(window);
        foreach (var r in popup.Rows)
            if (!snapshot!.Stable(now, r))
                throw new InvalidOperationException("候选列表已变化，请重试。");
        Click(candidate.Center, popup.Rows.Single(r => r.Contains(candidate.Center)));
        await Task.Delay(450, token);
        Guard();
        if (Recognition.Capture(window).Menu(caret) != null)
            throw new InvalidOperationException("列表仍打开，未确认选择结果。");
        popup = null;
    }

    public void Dismiss()
    {
        Guard();
        if (popup == null || Recognition.Capture(window).Menu(caret, requireInk: false)?.Bounds != popup.Bounds)
            throw new InvalidOperationException("素材列表已变化，已停止。");
        Guard();
        Native.keybd_event(0x1B, 0, 0, 0);
        Native.keybd_event(0x1B, 0, 2, 0);
        Thread.Sleep(220);
        Guard();
        if (Recognition.Capture(window).Menu(caret) != null)
            throw new InvalidOperationException("请手动关闭素材列表。");
        popup = null;
    }
}
