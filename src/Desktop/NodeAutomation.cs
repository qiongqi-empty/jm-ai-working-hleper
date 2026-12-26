using System.Diagnostics;
using System.Drawing;
using Assistant.Core;
using System.Windows.Automation;

namespace Assistant;

internal sealed partial class JimengCanvas
{
    internal nint WindowHandle => handle;
    private EpisodeGroup Group => WorkflowPack.Active.Group;
    private Rectangle videoRow;
    private bool firstMenu = true;

    internal static async Task<JimengCanvas> AwaitCanvas(CancellationToken token, Action<string> log)
    {
        log("请切到即梦画布，双击第一段的空白位置。");
        while (true)
        {
            await Task.Delay(400, token);
            var handle = Native.GetForegroundWindow();
            if (!Browser.Supported(handle) || Browser.Current(handle) == null || Native.GetForegroundWindow() != handle) continue;
            return new JimengCanvas(token, log);
        }
    }

    private string Read(Frame frame, Rectangle region)
    {
        var r = Recognition.ReadLocal(frame, region, WarnOnce);
        return r.Confidence >= .72 ? r.Text.Replace(" ", "") : "";
    }

    private async Task<Rectangle> WaitStable(Func<Frame, Rectangle?> locate, int limit, string error)
    {
        var clock = Stopwatch.StartNew();
        Rectangle? previous = null;
        while (clock.ElapsedMilliseconds < limit)
        {
            await Task.Delay(160, token);
            Guard();
            var frame = Recognition.Capture(window);
            var rect = locate(frame);
            if (rect is { } region && rect == previous && snapshot!.Stable(frame, region))
            {
                snapshot = frame;
                return region;
            }
            snapshot = frame;
            previous = rect;
        }
        throw new InvalidOperationException(error);
    }

    public async Task WaitForMenu()
    {
        beforeOpen = null;
        popup = null;
        checkLateOverlay = false;
        videoRow = await WaitStable(f => f.VideoRow(r => Read(f, r)), firstMenu ? 180000 : Group.PanelTimeoutMs,
            "未确认新建节点菜单中的「视频」和相邻选项。请检查网页缩放及遮挡。");
        firstMenu = false;
        idleSince ??= Native.InputTime() ?? throw new OperationCanceledException();
    }

    public async Task CreateVideo()
    {
        await Click(new(videoRow.Left + videoRow.Width / 3, videoRow.Top + videoRow.Height / 2), videoRow);
        progress("已选择视频，等待空白视频输入框。");
    }

    private void CheckPointer(Point point)
    {
        Guard();
        if (!Native.GetCursorPos(out var pos) || pos != point ||
            Native.GetAncestor(Native.WindowFromPoint(point), 2) != handle)
            throw new OperationCanceledException();
    }

    private void Chord(byte key)
    {
        Guard();
        if (new[] { 1, 2, 16, 17, 18, 91, 92 }.Any(k => Native.GetAsyncKeyState(k) < 0))
            throw new OperationCanceledException();
        Native.keybd_event(17, 0, 0, 0);
        try { Native.keybd_event(key, 0, 0, 0); Native.keybd_event(key, 0, 2, 0); }
        finally { Native.keybd_event(17, 0, 2, 0); }
    }

    private async Task OwnInput()
    {
        await Task.Delay(65, token);
        idleSince = Native.InputTime() ?? throw new OperationCanceledException();
        Guard();
    }

    public async Task PasteAndReturnToTop(string text)
    {
        var region = await WaitStable(f => f.EmptyVideoEditor(Read), Group.PanelTimeoutMs,
            "未能确认新视频的空白提示词区域，未粘贴。请检查面板位置或已有文字。");
        int editorWidth = snapshot!.Editor().Width;
        var target = new Point(region.Left + region.Width / 3, region.Top + region.Height / 2);
        var screen = new Point(target.X + window.X, target.Y + window.Y);
        progress("已确认空白视频输入框，正在核对输入焦点。");
        await Click(target, region);
        await Task.Delay(170, token);
        CheckPointer(screen);
        var focused = AutomationElement.FocusedElement;
        if (focused == null || focused.Current.IsPassword || focused.Current.IsOffscreen ||
            !focused.Current.BoundingRectangle.Contains(screen.X, screen.Y) ||
            (focused.Current.ControlType != ControlType.Edit && focused.Current.ControlType != ControlType.Document &&
             !focused.TryGetCurrentPattern(TextPattern.Pattern, out _)))
            throw new InvalidOperationException("未确认输入焦点，已停止粘贴。");
        if (Recognition.Capture(window).EmptyVideoEditor(Read) != region)
            throw new InvalidOperationException("输入框内容或位置改变，已停止粘贴。");
        await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
        {
            token.ThrowIfCancellationRequested();
            System.Windows.Clipboard.SetText(text);
        });
        CheckPointer(screen);
        if (!Automation.Compare(focused, AutomationElement.FocusedElement))
            throw new InvalidOperationException("焦点已切换，未粘贴。");
        Chord(0x56);
        await OwnInput();
        // A slow render must not cause another Ctrl+V. Wait for bright body
        // text, not merely for the placeholder OCR to stop matching.
        progress("已发送粘贴，等待提示词正文显示。");
        await WaitStable(frame =>
        {
            Rectangle input;
            try { input = frame.Editor(); } catch (PanelUnavailableException) { return null; }
            if (Math.Abs(input.Width - editorWidth) > 4)
                throw new InvalidOperationException("粘贴后输入框宽度改变，已暂停。");
            return frame.HasVideoText(input) ? input : null;
        }, Group.PanelTimeoutMs, "未确认粘贴，已保留当前节点，请检查剪贴板和输入框。");
        CheckPointer(screen);
        if (!Automation.Compare(focused, AutomationElement.FocusedElement))
            throw new InvalidOperationException("粘贴后焦点已切换，已停止。");
        Chord(0x24); // Ctrl+Home moves the caret into the first line, without submitting.
        await OwnInput();
        await Task.Delay(200, token);
        CheckPointer(screen);
        await ScrollEditor(Group.ScrollTicks);
        progress("已粘贴并回到顶部，开始核对素材。");
    }

    public Task ScrollReferences() => ScrollEditor(-1);

    private async Task ScrollEditor(int ticks)
    {
        Guard();
        var edit = Recognition.Capture(window).Editor();
        var inside = new Point(window.X + edit.Left + edit.Width / 2, window.Y + edit.Top + edit.Height * 2 / 3);
        if (Native.GetAncestor(Native.WindowFromPoint(inside), 2) != handle || !Native.SetCursorPos(inside.X, inside.Y))
            throw new InvalidOperationException("输入区域被遮挡。");
        await OwnInput();
        CheckPointer(inside);
        if (Recognition.Capture(window).Editor() != edit || new[] { 1, 2, 16, 17, 18, 91, 92 }.Any(k => Native.GetAsyncKeyState(k) < 0))
            throw new OperationCanceledException();
        Guard();
        Native.mouse_event(0x0800, 0, 0, unchecked((uint)(120 * ticks)), 0);
        await OwnInput();
        await Task.Delay(400, token);
        Guard();
    }

    public async Task DoubleClickNext(NodeOffset offset)
    {
        Guard();
        var frame = Recognition.Capture(window);
        var node = frame.SelectedVideo(frame.Editor()) ??
            throw new InvalidOperationException("无法唯一定位上一视频节点，请调整画布后从下一段继续。");
        var target = frame.NextBlank(node, offset) ??
            throw new InvalidOperationException("右侧空间不足或有其他节点。请平移画布，再从下一段开始。");
        var screen = new Point(window.X + target.X, window.Y + target.Y);
        Guard();
        if (Native.GetAncestor(Native.WindowFromPoint(screen), 2) != handle || !Native.SetCursorPos(screen.X, screen.Y))
            throw new InvalidOperationException("下一节点位置被遮挡。");
        await OwnInput();
        CheckPointer(screen);
        var now = Recognition.Capture(window);
        if (now.SelectedVideo(now.Editor()) != node || now.NextBlank(node, offset) != target)
            throw new InvalidOperationException("画布已移动，未双击。");
        for (int i = 0; i < 2; i++)
        {
            CheckPointer(screen);
            Native.mouse_event(2, 0, 0, 0, 0);
            Native.mouse_event(4, 0, 0, 0, 0);
            await OwnInput();
        }
    }
}
