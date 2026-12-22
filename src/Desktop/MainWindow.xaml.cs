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
    private readonly Dictionary<int, Entry> keys = [];
    private List<Entry> entries = [];
    private nint handle, active;
    private bool managing, detecting, dialog;
    private CancellationTokenSource? running;
    private int generation;
    private Notice? notice;

    public MainWindow()
    {
        InitializeComponent();
        string version = typeof(MainWindow).Assembly.GetName().Version!.ToString(3);
        Title = $"AI工作助手 v{version}";
        SourceInitialized += (_, _) =>
        {
            handle = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(handle).AddHook(KeyMessage);
            try { entries = Library.Load(); }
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
        };
        Closed += (_, _) => { notice?.Close(); timer.Stop(); running?.Cancel(); Unbind(); };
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

    private void Apply()
    {
        generation++;
        active = 0;
        Unbind();
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (!entry.Enabled || entry.Automatic) continue;
            if (Native.Bind(handle, i + 1, entry.Key)) keys[i + 1] = entry;
            else
            {
                entries[i] = entry with { Enabled = false };
                Log($"{entry.Key} 已被占用，「{entry.Definition.Name}」未启用，请在设置中换键。");
            }
        }
        Render();
        try { Library.Save(entries); }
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
            var result = await Task.Run(Browser.Detect);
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
        }
        catch (Exception) { Status.Text = "暂时无法读取浏览器，请检查画布和地址栏"; }
        finally { detecting = false; }
    }

    private nint KeyMessage(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == 0x312 && keys.TryGetValue((int)wParam, out var entry))
        {
            handled = true;
            if (running != null) running.Cancel();
            else if (!dialog) _ = Start(entry);
        }
        return 0;
    }

    private async Task<bool> Start(Entry entry)
    {
        if (running != null) return false;
        notice?.Close();
        using var source = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        running = source;
        Status.Text = $"正在运行 · {entry.Definition.Name}";
        Hint.Text = "请勿移动鼠标。切换窗口或再次按快捷键可中止操作。";
        Stop.Visibility = Visibility.Visible;
        ImportButton.IsEnabled = Manage.IsEnabled = false;
        Log(Status.Text);
        try
        {
            var original = Native.GetForegroundWindow();
            string message = await Task.Run(async () =>
            {
                for (int i = 0; i < 20 && new[] { 16, 17, 18 }.Any(k => Native.GetAsyncKeyState(k) < 0); i++)
                    await Task.Delay(50, source.Token);
                if (Native.GetForegroundWindow() != original) throw new OperationCanceledException();
                void Report(string msg) => Dispatcher.BeginInvoke(() => Log(msg));
                return await new Runner(entry.Definition, new JimengCanvas(source.Token, Report),
                    Report, source.Token).Run();
            });
            Log(message);
            Status.Text = message;
            Notify(message);
            return true;
        }
        catch (OperationCanceledException) { Log(Status.Text = "已停止运行。"); }
        catch (Exception ex) { Log(ex.Message); Notify(ex.Message); Status.Text = "本次运行已停止，请查看运行记录"; }
        finally
        {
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
        if (!entry.Enabled && entry.Automatic && MessageBox.Show(this,
            "进入即梦画布会自动执行此工作流，可能移动鼠标和点击。确认启用？", "开启自动模式", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
        { Render(); return; }
        running?.Cancel();
        entries[entries.IndexOf(entry)] = entry with { Enabled = !entry.Enabled };
        Apply();
    }

    private void Configure(object sender, RoutedEventArgs e)
    {
        if (running != null) return;
        var entry = (Entry)((Button)sender).DataContext;
        dialog = true;
        var settings = new Settings(entry) { Owner = this };
        bool save = settings.ShowDialog() == true;
        dialog = false;
        if (!save) return;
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
            entries.Add(new(w, w.Hotkey, false, w.Trigger == "enter"));
            Log($"已导入「{w.Name}」，默认关闭。");
            Apply();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "导入失败"); }
        finally { dialog = false; }
    }

    private void ShowRemove(object sender, RoutedEventArgs e)
    {
        var b = (Button)sender;
        b.Visibility = managing && ((Entry)b.DataContext).Definition.Id != "jimeng.reference" ?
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
