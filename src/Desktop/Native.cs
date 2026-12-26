using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using Assistant.Core;

namespace Assistant;

internal static class Native
{
    internal delegate bool Callback(nint handle, nint data);
    [DllImport("user32")] internal static extern bool EnumWindows(Callback callback, nint data);
    [DllImport("user32")] internal static extern bool IsWindowVisible(nint h);
    [DllImport("user32")] internal static extern uint GetWindowThreadProcessId(nint h, out int pid);
    [DllImport("user32", CharSet = CharSet.Unicode)] internal static extern int GetWindowText(nint h, StringBuilder text, int max);
    [DllImport("user32")] internal static extern nint GetForegroundWindow();
    [DllImport("user32")] internal static extern nint WindowFromPoint(Point point);
    [DllImport("user32")] internal static extern nint GetAncestor(nint h, uint mode);
    [DllImport("user32")] internal static extern bool GetClientRect(nint h, out RECT rect);
    [DllImport("user32")] internal static extern bool ClientToScreen(nint h, ref Point point);
    [StructLayout(LayoutKind.Sequential)] internal struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32")] internal static extern bool GetCursorPos(out Point point);
    [DllImport("user32")] internal static extern bool SetCursorPos(int x, int y);
    [DllImport("user32")] internal static extern void mouse_event(uint flags, int dx, int dy, uint data, nuint extra);
    [DllImport("user32")] internal static extern uint GetClipboardSequenceNumber();
    [DllImport("user32")] internal static extern void keybd_event(byte key, byte scan, uint flags, nuint extra);
    [DllImport("user32")] internal static extern short GetAsyncKeyState(int key);
    [DllImport("user32")] internal static extern bool RegisterHotKey(nint h, int id, uint mods, uint key);
    [DllImport("user32")] internal static extern bool UnregisterHotKey(nint h, int id);

    [StructLayout(LayoutKind.Sequential)] private struct LastInput { public uint Size, Time; }
    [DllImport("user32")] private static extern bool GetLastInputInfo(ref LastInput info);

    internal static uint? InputTime()
    {
        var info = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref info) ? info.Time : null;
    }

    internal static bool Idle() => InputTime() is uint time && unchecked((uint)Environment.TickCount - time) >= 900;

    internal static Rectangle Bounds(nint handle)
    {
        Point origin = default;
        if (!GetClientRect(handle, out var r) || !ClientToScreen(handle, ref origin) ||
            r.Right < 300 || r.Bottom < 200 || (long)r.Right * r.Bottom > 36000000)
            throw new InvalidOperationException("无法获取浏览器画面，请将画布窗口移到屏幕内。");
        return new(origin.X, origin.Y, r.Right, r.Bottom);
    }

    internal static bool Bind(nint h, int id, string key)
    {
        return Shortcuts.TryParse(key, out uint mods, out uint code) &&
            RegisterHotKey(h, id, mods | 0x4000, code); // MOD_NOREPEAT
    }
}

internal static class Browser
{
    private static readonly string[] Names = ["msedge", "chrome", "firefox", "brave", "vivaldi", "opera", "360chrome", "360se", "browser", "QQBrowser"];
    internal static bool Supported(nint h)
    {
        if (h == 0 || !Native.IsWindowVisible(h)) return false;
        Native.GetWindowThreadProcessId(h, out int pid);
        try
        {
            using var p = Process.GetProcessById(pid);
            return Names.Contains(p.ProcessName, StringComparer.OrdinalIgnoreCase);
        }
        catch (ArgumentException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    // Skip the web document when inspecting browser chrome. An input inside
    // the page must never be treated as the address bar.
    private static IEnumerable<AutomationElement> Chrome(nint h)
    {
        var queue = new Queue<AutomationElement>();
        queue.Enqueue(AutomationElement.FromHandle(h));
        var walker = TreeWalker.ControlViewWalker;
        int remaining = 500;
        while (queue.TryDequeue(out var parent))
        {
            for (var e = walker.GetFirstChild(parent); e != null; e = walker.GetNextSibling(e))
            {
                if (--remaining < 0) yield break;
                var type = e.Current.ControlType;
                if (type == ControlType.Document) { yield return e; continue; }
                yield return e;
                if (type != ControlType.Button && type != ControlType.TabItem && type != ControlType.Edit)
                    queue.Enqueue(e);
            }
        }
    }

    private static bool JimengTitle(nint handle)
    {
        var title = new StringBuilder(500);
        Native.GetWindowText(handle, title, title.Capacity);
        return title.ToString().Contains("即梦");
    }

    internal sealed record Page(AutomationElement Source, string Url, bool Document)
    {
        internal bool Valid(nint handle) =>
            !Source.Current.IsOffscreen && (Document ? JimengTitle(handle) : !Source.Current.HasKeyboardFocus)
            && ReadUrl(Source) == Url && References.IsCanvas(Url);
    }

    internal static Page? Current(nint h)
    {
        // F11 can hide the toolbar. Use only a top-level, visible browser
        // document, never a text field or iframe belonging to page content.
        var documents = new List<AutomationElement>();
        foreach (var e in Chrome(h))
        {
            if (e.Current.ControlType == ControlType.Document)
            {
                if (!e.Current.IsOffscreen) documents.Add(e);
                continue;
            }
            if (e.Current.ControlType != ControlType.Edit || e.Current.IsOffscreen) continue;
            string label = e.Current.Name.ToLowerInvariant();
            string id = e.Current.AutomationId.ToLowerInvariant();
            if (!(label.Contains("地址") || label.Contains("address") || id.Contains("urlbar") || id.Contains("omnibox"))) continue;
            var url = ReadUrl(e);
            return References.IsCanvas(url) && !e.Current.HasKeyboardFocus ? new(e, url, false) : null;
        }
        if (!JimengTitle(h) || documents.Count != 1) return null;
        string address = ReadUrl(documents[0]);
        return References.IsCanvas(address) ? new(documents[0], address, true) : null;
    }

    private static string ReadUrl(AutomationElement e)
    {
        if (e.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) &&
            ((ValuePattern)pattern).Current.Value is { Length: > 0 } url) return url;
        return "";
    }

    internal static (string Message, nint Active) Detect(bool foregroundOnly)
    {
        var h = Native.GetForegroundWindow();
        if (Supported(h))
        {
            if (Current(h) != null) return ("已连接前台即梦画布", h);
            if (JimengTitle(h)) return ("发现即梦，未确认画布网址。请退出全屏并点回输入框", 0);
        }
        if (foregroundOnly) return ("全自动待机 · 请将即梦画布切到前台", 0);
        var windows = new List<nint>();
        Native.EnumWindows((w, _) => { if (Supported(w)) windows.Add(w); return true; }, 0);
        if (windows.Count == 0) return ("请先用 Edge 或 Chrome 打开即梦 AI 画布", 0);
        foreach (var w in windows)
        {
            var title = new StringBuilder(500);
            Native.GetWindowText(w, title, 500);
            if (title.ToString().Contains("即梦") || Chrome(w).Any(e =>
                e.Current.ControlType == ControlType.TabItem && e.Current.Name.Contains("即梦")))
                return ("发现即梦标签页，请将画布切到前台", 0);
        }
        return ("浏览器已打开，请进入即梦 AI 画布并显示地址栏", 0);
    }
}
