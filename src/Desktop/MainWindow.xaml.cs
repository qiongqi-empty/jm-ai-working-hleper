using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Assistant.Core;
using Microsoft.Win32;

namespace Assistant;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly Dictionary<int, (Entry Entry, bool Toggle)> keys = [];
    private List<Entry> entries = [];
    private nint handle, active;
    private bool managing, detecting, dialog;
    private CancellationTokenSource? running;
    private int generation;
    private Notice? notice;
    private ContinuousGate gate = new();
    private string? watchIssue;

    public MainWindow()
    {
        InitializeComponent();
        string version = typeof(MainWindow).Assembly.GetName().Version!.ToString(3);
        Title = $"AI工作助手 v{version}";
        SourceInitialized += (_, _) =>
        {
            handle = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(handle).AddHook(KeyMessage);
            try { WorkflowPack.Activate(Library.Packs.Read(Log)); entries = Library.Load(); }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"无法加载配置，原文件已保留。\n{ex.Message}");
                Close();
                return;
            }
            Log($"v{version} 就绪。运行时请松开鼠标和键盘，再按一次快捷键可停止。");
            timer.Tick += (_, _) => Detect();
            timer.Start();
            Apply();
            InitStudio();
        };
        Closed += (_, _) => { lifetime.Cancel(); hub.Dispose(); generation++; notice?.Close(); timer.Stop(); running?.Cancel(); Unbind(); };
    }

    private void Log(string message)
    {
        History.Items.Insert(0, $"{DateTime.Now:HH:mm:ss}    {message}");
        if (History.Items.Count > 100) History.Items.RemoveAt(100);
        History.ScrollIntoView(History.Items[0]);
    }

    private void Unbind()
    {
        foreach (int id in keys.Keys) Native.UnregisterHotKey(handle, id);
        keys.Clear();
    }

    private void Render()
    {
        Cards.ItemsSource = null;
        Cards.ItemsSource = entries;
        Count.Text = $"我的工作流   {entries.Count(e => e.Enabled)} / {entries.Count} 已启用";
        Manage.Content = managing ? "完成管理" : "管理工作流";
    }

    private void BindKeys()
    {
        Unbind();
        // Register run shortcuts first so a new default toggle cannot take
        // over a pre-existing workflow binding on upgrade.
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (!entry.Enabled || entry.Automatic || entry.Key == "") continue;
            if (Native.Bind(handle, i + 1, entry.Key)) keys[i + 1] = (entry, false);
            else Log($"{entry.Key} 已被占用，「{entry.Definition.Name}」运行键未绑定，请在设置中换键。");
        }
        var reference = entries.SingleOrDefault(e => e.IsReference && e.Enabled);
        if (reference == null || reference.ToggleKey == "") return;
        int toggleId = entries.Count + 1;
        if (Native.Bind(handle, toggleId, reference.ToggleKey)) keys[toggleId] = (reference, true);
        else Log($"{reference.ToggleKey} 已被占用，全自动开关键未绑定。仍可使用主页开关。");
    }

    private void Apply(bool preserveForeground = false, bool saved = false)
    {
        generation++;
        gate = new();
        watchIssue = null;
        timer.Interval = TimeSpan.FromSeconds(entries.Any(e => e.Continuous && e.Enabled) ? 1.5 : 3);
        if (!preserveForeground) active = 0;
        BindKeys();
        Render();
        try { if (!saved) Library.Save(entries); }
        catch (Exception ex) { Log($"设置未能保存到磁盘。{ex.Message}"); }
        Status.Text = entries.Any(e => e.Enabled) ? "正在查找即梦 AI 画布…" : "工作流未启用";
        Hint.Text = entries.Any(e => e.Enabled) ? "保持画布在前台，确保输入框和地址栏可见。" : "打开下方开关，助手将自动查找即梦 AI 画布。";
        Lamp.Fill = Brushes.LightSteelBlue;
        Detect();
    }

    private async void Detect()
    {
        if (detecting || running != null || dialog || !entries.Any(e => e.Enabled)) return;
        detecting = true;
        int revision = generation;
        try
        {
            var watch = entries.SingleOrDefault(e => e.Enabled && e.Continuous);
            var result = await Task.Run(() => Browser.Detect(watch != null));
            if (revision != generation || running != null || dialog) return;
            Status.Text = result.Message;
            Lamp.Fill = result.Active == 0 ? Brushes.Goldenrod : Brushes.MediumSpringGreen;
            Hint.Text = result.Active == 0 ? "仅在前台画布上运行，不会自动切换标签页。" :
                "已就绪  ·  " + string.Join("    ", entries.Where(e => e.Enabled).Select(e => e.Definition.Name + "  " + e.TriggerText));
            bool entered = result.Active != 0 && result.Active != active;
            active = result.Active;
            if (entered)
                foreach (var entry in entries.Where(e => e.Enabled && e.Automatic).ToArray())
                {
                    if (revision != generation || Native.GetForegroundWindow() != active || !await Start(entry)) break;
                }
            if (watch == null || revision != generation || running != null || dialog) return;
            if (active == 0 || !Native.Idle() || notice?.IsVisible == true)
            {
                gate.Pause();
                if (active == 0 && result.Message.Contains("未确认")) WatchIssue(result.Message);
                return;
            }
            var foreground = active;
            var observation = await Task.Run(async () =>
            {
                if (Native.GetForegroundWindow() != foreground) throw new OperationCanceledException();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                var canvas = new JimengCanvas(timeout.Token, _ => { }, true);
                var targets = await canvas.Scan(watch.Definition.Ignore);
                return new Observation(foreground, canvas.Url, targets.Select(t => t.Name).ToArray(), canvas.Unreadable.Count);
            });
            if (revision != generation || running != null || dialog || Native.GetForegroundWindow() != foreground) return;
            watchIssue = null;
            if (gate.Observe(observation)) await Start(watch, observation);
        }
        catch (OperationCanceledException) { gate.Pause(); }
        catch (Exception ex)
        {
            gate.Pause();
            if (revision == generation && running == null)
                WatchIssue(ex is InvalidOperationException ? ex.Message : $"读取浏览器失败（{ex.GetType().Name}），正在重试。");
        }
        finally { detecting = false; }
    }

    private void WatchIssue(string message)
    {
        Status.Text = message;
        Lamp.Fill = Brushes.Goldenrod;
        if (message != watchIssue)
        {
            Log(message);
            if (message.Contains("未确认画布网址")) Notify(message);
        }
        watchIssue = message;
    }

    private nint KeyMessage(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == 0x312 && keys.TryGetValue((int)wParam, out var binding))
        {
            handled = true;
            if (dialog) return 0;
            if (groupRunning) running?.Cancel();
            else if (binding.Toggle) SetContinuous(binding.Entry, true);
            else if (running != null) running.Cancel();
            else _ = Start(binding.Entry);
        }
        return 0;
    }

    private async Task<bool> Start(Entry entry, Observation? expected = null)
    {
        if (running != null) return false;
        if (expected == null && !entry.Automatic) generation++;
        gate.Pause();
        notice?.Close();
        using var source = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        running = source;
        Status.Text = $"正在运行 · {entry.Definition.Name}";
        Hint.Text = "请勿移动鼠标。切换窗口或按「停止运行」可中止操作。";
        Stop.Visibility = Visibility.Visible;
        ImportButton.IsEnabled = Manage.IsEnabled = false;
        Log(Status.Text);
        JimengCanvas? started = null;
        Runner? runner = null;
        var original = Native.GetForegroundWindow();
        var initialGate = gate;
        try
        {
            var bindings = entry.IsReference ? new AssetBindings(project) : null;
            var message = await Task.Run(async () =>
            {
                for (int i = 0; i < 20 && new[] { 16, 17, 18, 91, 92 }.Any(k => Native.GetAsyncKeyState(k) < 0); i++)
                    await Task.Delay(50, source.Token);
                if (Native.GetForegroundWindow() != original) throw new OperationCanceledException();
                void Report(string msg) => Dispatcher.BeginInvoke(() => Log(msg));
                var canvas = started = new JimengCanvas(source.Token, Report, expected != null)
                    { AllowSingleOption = entry.IsReference && entry.AllowSingleOption };
                if (expected != null && (expected.Window != original || expected.Url != canvas.Url))
                    throw new OperationCanceledException();
                runner = new Runner(entry.Definition, canvas, Report, source.Token, expected, entry.PopupTimeoutSeconds, bindings: bindings);
                return await runner.Run();
            });
            Log(message);
            Status.Text = message;
            Notify(message);
            return true;
        }
        catch (OperationCanceledException)
        {
            // Typing resumed between the final preview and the first click.
            // Re-arm after idle, but respect explicit cancellation and partial work.
            if (expected != null && started?.Clicked != true && !source.IsCancellationRequested)
                gate = new();
            Log(Status.Text = source.IsCancellationRequested ? "已停止运行。" : "检测到键鼠输入或页面内容变化，已中止本次操作。");
        }
        catch (Exception ex) { Log(ex.Message); Notify(ex.Message); Status.Text = "本次运行已停止，请查看运行记录"; }
        finally
        {
            if (entry.Continuous && initialGate == gate)
            {
                if (started != null && runner?.Remaining(original, started.Url) is { } remaining)
                    gate.Record(remaining);
                else if (source.IsCancellationRequested && expected == null)
                    gate.StopBeforeScan(original);
            }
            running = null;
            Hint.Text = "识别在本机完成，运行记录仅保留在当前会话中。";
            Stop.Visibility = Visibility.Collapsed;
            ImportButton.IsEnabled = Manage.IsEnabled = true;
        }
        return false;
    }

    private void Notify(string message)
    {
        if (IsActive || !IsLoaded || running?.IsCancellationRequested == true) return;
        notice = new Notice(message);
        notice.Show();
    }

    private void Toggle(object sender, RoutedEventArgs e)
    {
        var entry = (Entry)((CheckBox)sender).DataContext;
        if (!entry.Enabled && (entry.Automatic || entry.Continuous) && MessageBox.Show(this,
            "此工作流会在前台即梦画布自动移动鼠标并点击。确认启用？", "开启自动模式", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
        { Render(); return; }
        running?.Cancel();
        entries[entries.IndexOf(entry)] = entry with { Enabled = !entry.Enabled };
        Apply();
    }

    private void ShowContinuous(object sender, RoutedEventArgs e)
    {
        var panel = (FrameworkElement)sender;
        panel.Visibility = ((Entry)panel.DataContext).Definition.Id == "jimeng.reference"
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ToggleContinuous(object sender, RoutedEventArgs e)
    {
        SetContinuous((Entry)((CheckBox)sender).DataContext, false);
    }

    private void SetContinuous(Entry entry, bool fromKey)
    {
        running?.Cancel();
        entries[entries.IndexOf(entry)] = entry with
        {
            Continuous = !entry.Continuous,
            Automatic = false,
            Enabled = !entry.Continuous || entry.Enabled
        };
        string message = entry.Continuous ? "全自动已关闭。" : "全自动已开启，画布内容稳定后会自动点击。";
        Log(message);
        if (fromKey && !IsActive)
        {
            notice?.Close();
            notice = new Notice(message, 1.3);
            notice.Show();
        }
        Apply(preserveForeground: true);
    }

    private void Configure(object sender, RoutedEventArgs e)
    {
        if (running != null) return;
        var entry = (Entry)((Button)sender).DataContext;
        dialog = true;
        // Let the focused recorder receive even currently registered hotkeys.
        Unbind();
        var settings = new Settings(entry) { Owner = this };
        bool save;
        try { save = settings.ShowDialog() == true; }
        finally { dialog = false; }
        if (!save) { BindKeys(); return; }
        entries[entries.IndexOf(entry)] = settings.Result;
        Apply();
    }

    private void Import(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = "工作流 (*.json)|*.json", Title = "导入工作流" };
        dialog = true;
        try
        {
            if (picker.ShowDialog(this) != true) return;
            if (new FileInfo(picker.FileName).Length > 65536) throw new InvalidDataException("文件不能超过 64 KB。");
            var w = Workflow.Parse(File.ReadAllText(picker.FileName));
            if (entries.Any(t => t.Definition.Id == w.Id || t.Definition.Name == w.Name))
                throw new InvalidDataException("已存在同名或相同 ID 的工作流。");
            var imported = new Entry(w, w.Hotkey, false, w.Trigger == "enter");
            Library.Save([.. entries, imported]);
            entries.Add(imported);
            Log($"已导入「{w.Name}」，默认关闭。");
            Apply(saved: true);
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "导入失败"); }
        finally { dialog = false; }
    }

    private void ShowRemove(object sender, RoutedEventArgs e)
    {
        var b = (Button)sender;
        b.Visibility = managing && !((Entry)b.DataContext).PackManaged ?
            Visibility.Visible : Visibility.Collapsed;
    }

    private void Remove(object sender, RoutedEventArgs e)
    {
        if (running != null) return;
        var entry = (Entry)((Button)sender).DataContext;
        if (MessageBox.Show(this, $"移除「{entry.Definition.Name}」及其设置？", "移除工作流", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        entries.Remove(entry);
        Apply();
    }

    private void ManageClick(object sender, RoutedEventArgs e) { managing = !managing; Render(); }
    private void Clear(object sender, RoutedEventArgs e) => History.Items.Clear();
    private void Cancel(object sender, RoutedEventArgs e) => running?.Cancel();
}
