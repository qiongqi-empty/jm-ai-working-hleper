using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Assistant.Core;
using Microsoft.Win32;

namespace Assistant;

public partial class NodeSettings : Window
{
    public NodeOffset Result { get; private set; }
    public NodeSettings(NodeOffset value)
    {
        InitializeComponent();
        Result = value;
        OffsetX.Text = value.X.ToString();
        OffsetY.Text = value.Y.ToString();
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(OffsetX.Text, out int x) || !int.TryParse(OffsetY.Text, out int y) || !new NodeOffset(x, y).Valid)
        { MessageBox.Show(this, "请填写范围内的整数。"); return; }
        Result = new(x, y);
        DialogResult = true;
    }
}

public partial class MainWindow
{
    private static readonly string StudioDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIWorkAssistant", "Studio");
    private StoryProject project = new();
    private Shot[] episode = [];
    private Shot? currentShot;
    private NodeOffset offset = new();
    private bool changing, groupRunning;
    private sealed record ScriptScope(string Path, bool Folder)
    {
        public override string ToString() => Folder ? $"目录 · {Path}" : Path;
        public bool Includes(string source) => Folder ? source.StartsWith(Path, StringComparison.Ordinal) : source == Path;
    }
    private ScriptScope? selectedSource;
    private string[] Ignore => Library.BuiltIn().Ignore;
    private IEnumerable<Shot> VisibleShots => project.Shots.Where(s => selectedSource == null || selectedSource.Includes(s.Source));

    private static void Store<T>(string name, T value)
    {
        Directory.CreateDirectory(StudioDir);
        string path = Path.Combine(StudioDir, name);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(value));
        File.Move(path + ".tmp", path, true);
    }

    private void InitStudio()
    {
        MaxHeight = Math.Max(MinHeight, SystemParameters.WorkArea.Height);
        RenderHub();
        try
        {
            string file = Path.Combine(StudioDir, "offset.json");
            if (File.Exists(file) && JsonSerializer.Deserialize<NodeOffset>(File.ReadAllText(file)) is { Valid: true } o) offset = o;
            file = Path.Combine(StudioDir, "project.json");
            if (File.Exists(file)) project = JsonSerializer.Deserialize<StoryProject>(File.ReadAllText(file)) ?? new();
        }
        catch (Exception ex) { Log($"本机项目读取失败。{ex.Message}"); }
        UpdateStory();
        _ = WatchHub();
    }

    private void EditOffset(object sender, RoutedEventArgs e)
    {
        if (running != null || dialog) return;
        dialog = true;
        try
        {
            var form = new NodeSettings(offset) { Owner = this };
            if (form.ShowDialog() == true) { Store("offset.json", form.Result); offset = form.Result; }
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message); }
        finally { dialog = false; }
    }

    private void Navigate(object sender, RoutedEventArgs e)
    {
        HomePage.Visibility = WorkflowHeader.Visibility = HomeTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        BoardPage.Visibility = BoardTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ImportPage.Visibility = ScriptTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        Inbox.Visibility = InboxTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (InboxTab.IsChecked == true) { RenderHub(); _ = RefreshHub(); }
        if (BoardTab.IsChecked == true && project.Shots.Count == 0)
        {
            ScriptTab.IsChecked = true;
            Navigate(sender, e);
        }
    }

    private void ReviewStory(object sender, RoutedEventArgs e)
    {
        BoardTab.IsChecked = true;
        Navigate(sender, e);
    }

    private void DragPackage(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void DropPackage(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0) await ImportPath(paths[0]);
    }

    private async void OpenScript(object sender, RoutedEventArgs e)
    {
        var file = new OpenFileDialog { Filter = "剧本包或分镜词|*.zip;*.7z;*.rar;*.md;*.markdown;*.txt" };
        if (file.ShowDialog(this) == true) await ImportPath(file.FileName);
    }

    private async void OpenScriptFolder(object sender, RoutedEventArgs e)
    {
        var folder = new OpenFolderDialog();
        if (folder.ShowDialog(this) == true) await ImportPath(folder.FolderName);
    }

    private async Task ImportPath(string path)
    {
        if (running != null || dialog) return;
        dialog = true;
        ImportPage.IsEnabled = false;
        try
        {
            if (project.Shots.Count > 0 && MessageBox.Show(this, "将替换当前项目、编辑和完成记录。原文件不受影响。继续？", "导入剧本",
                MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
            Log("正在读取剧本并核对图片…");
            var next = await Task.Run(() => StoryProject.Load(path));
            Store("project.json", next);
            selectedSource = null;
            project = next;
            UpdateStory();
            Log($"已导入 {project.Shots.Count} 个段落。");
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "导入未完成"); }
        finally { dialog = false; ImportPage.IsEnabled = true; }
    }

    private async void SelectAssets(object sender, RoutedEventArgs e)
    {
        if (running != null || dialog) return;
        var folder = new OpenFolderDialog { Title = "选择人物、场景、道具图片的共同目录" };
        if (folder.ShowDialog(this) != true) return;
        if (project.Choices.Count > 0 && !string.Equals(folder.FolderName, project.AssetFolder, StringComparison.OrdinalIgnoreCase) &&
            MessageBox.Show(this, "更换目录会清除本项目的手动绑定，继续？", "更换素材目录", MessageBoxButton.OKCancel,
                MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        dialog = true;
        ImportPage.IsEnabled = BoardPage.IsEnabled = false;
        try
        {
            var next = new StoryProject();
            await Task.Run(() => next.UseFolder(folder.FolderName));
            project.ReplaceFolder(folder.FolderName, next.Images);
            SaveProject(); UpdateStory();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "读取素材失败"); }
        finally { dialog = false; ImportPage.IsEnabled = BoardPage.IsEnabled = true; }
    }

    private void ClearStory(object sender, RoutedEventArgs e)
    {
        if (running != null || dialog || project.Shots.Count == 0) return;
        if (MessageBox.Show(this, "清除本机剧本副本、对图选择和完成记录？原文件不受影响。", "清除项目",
            MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        try
        {
            File.Delete(Path.Combine(StudioDir, "project.json"));
            File.Delete(Path.Combine(StudioDir, "project.json.tmp"));
            project = new();
            selectedSource = null;
            UpdateStory();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message); }
    }

    private AssetMatch[] Matches(IEnumerable<Shot> shots) => project.Audit(shots, Ignore);

    private void UpdateStory()
    {
        changing = true;
        GroupName.Text = $"工作流组   /   {WorkflowPack.Active.Group.Name}     v{WorkflowPack.Active.Version}";
        string[] files = project.Shots.Select(s => s.Source).Distinct().ToArray();
        var scopes = files.Select(f => f[..(f.LastIndexOf('/') + 1)]).Where(d => d != "").Distinct()
            .Select(d => new ScriptScope(d, true)).Concat(files.Select(f => new ScriptScope(f, false))).ToArray();
        Sources.ItemsSource = new object[] { "全部文件" }.Concat(scopes).ToArray();
        Sources.SelectedIndex = Array.IndexOf(scopes, selectedSource) + 1;
        var shots = VisibleShots.ToArray();
        var groups = shots.Select(s => s.Episode).Distinct().Order().ToArray();
        int previous = Episodes.SelectedIndex;
        Episodes.ItemsSource = groups.Select(g => $"第 {g} 集").ToArray();
        Episodes.SelectedIndex = groups.Length > 0 ? Math.Clamp(previous, 0, groups.Length - 1) : -1;
        Review.IsEnabled = shots.Length > 0;
        var matches = Matches(shots);
        Summary.Text = $"{groups.Length} 集    {shots.Length} 段    {matches.Length} 个引用名    {project.Images.Count} 张图片";
        AssetSource.Text = project.AssetFolder ?? "剧本包内的图片";
        AssetSource.ToolTip = AssetSource.Text;
        var notes = project.Warnings.Concat(matches.Where(x => x.Paths.Length != 1).Select(x => $"{x.Status}    {x.Name}")).ToList();
        if (!project.TextBlocksOnly && shots.Length > 0)
            notes.Insert(0, "这是旧版保存的正文。请先备份编辑，再重新导入原包以排除清单和说明。");
        Warnings.Text = notes.Count > 0 ? string.Join("\n", notes) : shots.Length == 0 ? "导入后可查看缺图和同名冲突。" : "素材预检通过。请确认图片已放入即梦画布。";
        changing = false;
        ShowEpisode(currentShot?.ProgressKey);
    }

    private void SourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (changing) return;
        selectedSource = Sources.SelectedIndex <= 0 ? null : Sources.SelectedItem as ScriptScope;
        UpdateStory();
    }

    private void EpisodeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!changing) ShowEpisode(null);
    }

    private void ShowEpisode(string? focus)
    {
        var group = VisibleShots.GroupBy(s => s.Episode).OrderBy(g => g.Key).ElementAtOrDefault(Episodes.SelectedIndex);
        episode = group?.ToArray() ?? [];

        int index = Array.FindIndex(episode, s => s.ProgressKey == focus);
        if (index < 0) index = Array.FindIndex(episode, s => !project.Done.Contains(s.ProgressKey));
        DisplayShot(episode.Length == 0 ? -1 : Math.Max(index, 0));
    }

    private void ShotChanged(object sender, SelectionChangedEventArgs e) { if (!changing) DisplayShot(Shots.SelectedIndex); }

    private void DisplayShot(int index)
    {
        changing = true;
        currentShot = episode.ElementAtOrDefault(index);
        ScriptText.Text = currentShot?.Prompt ?? "";
        ScriptText.ScrollToHome();
        ShotTitle.Text = currentShot == null ? "提示词" : $"第 {currentShot.Number:00} 段   /   提示词";
        changing = false;
        ShowAssets(index);
    }

    private sealed record ShotRow(string Title, bool Problem, string Hint);

    private void ShowAssets(int index)
    {
        var byName = Matches(episode).ToDictionary(m => m.Name);
        AssetMatch[] ForShot(Shot shot) => shot.ReferenceNames(Ignore).Distinct().Select(n => byName[n]).ToArray();
        var rows = episode.Select(shot =>
        {
            var issues = ForShot(shot).Where(m => !m.Resolved).Select(m => m.Name).ToArray();
            string title = (project.Done.Contains(shot.ProgressKey) ? "✓ " : "") + shot.Label;
            return new ShotRow(title, issues.Length > 0, issues.Length == 0 ? title : "待核对 · " + string.Join("、", issues));
        }).ToArray();
        changing = true;
        if (Shots.ItemsSource is not ShotRow[] prior || !prior.SequenceEqual(rows)) Shots.ItemsSource = rows;
        Shots.SelectedIndex = index;
        if (index >= 0) Shots.ScrollIntoView(Shots.SelectedItem);
        changing = false;

        var items = currentShot == null ? [] : ForShot(currentShot);
        Assets.ItemsSource = items;
        int problems = items.Count(m => !m.Resolved);
        AssetBadge.Visibility = items.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        AssetBadge.Background = problems == 0 ? Brushes.SeaGreen : Brushes.Chocolate;
        AssetStatus.Text = problems == 0 ? "✓" : "!";
        AssetBadge.ToolTip = problems == 0 ? "本段素材全部匹配" : $"本段有 {problems} 项待核对";
        AssetHint.Text = items.Length == 0 ? "本段没有待引用素材。" :
            $"{items.Length} 个引用名 · 点击素材可绑定图片，本项目同名引用共用。";
        int missing = byName.Values.Count(m => !m.Resolved);
        bool duplicate = episode.GroupBy(s => s.Number).Any(g => g.Count() > 1);
        EpisodeSummary.Text = episode.Any(s => s.Occurrence > 0) ? "同一文件内段号重复，请修正后重新导入。" : duplicate ? "段号重复，请在导入页选择一个文件版本。" :
            $"共 {episode.Length} 段    已完成 {episode.Count(s => project.Done.Contains(s.ProgressKey))} 段    待核对 {missing} 项";
        RunEpisode.IsEnabled = currentShot != null && !duplicate;
    }

    private void TextEdited(object sender, TextChangedEventArgs e)
    {
        if (changing || currentShot == null) return;
        int index = project.Shots.IndexOf(currentShot);
        if (index < 0) return;
        project.Done.Remove(currentShot.ProgressKey);
        currentShot = project.Shots[index] = episode[Shots.SelectedIndex] = currentShot with { Prompt = ScriptText.Text };
        ShowAssets(Shots.SelectedIndex);
    }

    private bool SaveProject()
    {
        try { Store("project.json", project); return true; }
        catch (Exception ex) { Log("保存项目失败。" + ex.Message); return false; }
    }
    private void SaveStory(object sender, RoutedEventArgs e) { if (SaveProject()) Log("已保存本机项目，原剧本文件不变。"); UpdateStory(); }
    private void CopyShot(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(ScriptText.Text); Log("已复制本段提示词。"); }
        catch (Exception ex) { Log(ex.Message); }
    }
    private void MarkDone(object sender, RoutedEventArgs e)
    {
        if (currentShot == null) return;
        if (!project.Done.Remove(currentShot.ProgressKey)) project.Done.Add(currentShot.ProgressKey);
        SaveProject(); ShowEpisode(null);
    }

    private async void BeginEpisode(object sender, RoutedEventArgs e)
    {
        if (running != null || dialog || currentShot == null) return;
        var batch = episode.Skip(Shots.SelectedIndex).Where(s => !project.Done.Contains(s.ProgressKey)).ToArray();
        if (batch.Length == 0) { Log("所选段起已全部完成。要重新运行，请先切换完成状态。"); return; }
        var entry = entries.Single(w => w.IsReference);
        if (batch.FirstOrDefault(s => string.IsNullOrWhiteSpace(s.Prompt)) is { } empty)
        {
            MessageBox.Show(this, $"第 {empty.Number} 段提示词为空，请补充正文。");
            return;
        }
        var missing = Matches(batch).Where(m => !m.Resolved).ToArray();
        if (missing.FirstOrDefault(m => m.Bound) is { } stale)
        {
            ShowAssets(Shots.SelectedIndex);
            MessageBox.Show(this, $"「{stale.Name}」的绑定已失效，请重新选择图片或解除绑定。");
            return;
        }
        string warning = missing.Length == 0 ? "本机素材检查通过。" : $"待核对 {missing.Length} 项，可能导致引用失败。\n" +
            string.Join("、", missing.Take(10).Select(m => m.Name)) + "\n确认这些图片已在画布上再继续。";
        if (MessageBox.Show(this, $"第 {batch[0].Episode} 集，从第 {batch[0].Number} 段开始，共 {batch.Length} 段。\n{warning}\n\n将覆盖剪贴板、移动鼠标、创建视频节点并调用自动引用素材。不会点击生成。\n切到即梦画布，双击第一段的空白位置。", "确认本集素材与执行范围", MessageBoxButton.OKCancel, MessageBoxImage.Information, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        if (!SaveProject()) return;
        var bindings = new AssetBindings(project);
        using var source = new CancellationTokenSource();
        generation++; gate.Pause(); running = source; groupRunning = true;
        notice?.Close();
        Stop.Visibility = Visibility.Visible;
        BoardPage.IsEnabled = HomePage.IsEnabled = ImportButton.IsEnabled = Manage.IsEnabled = Inbox.IsEnabled = false;
        string message;
        JimengCanvas? activeCanvas = null;
        bool finished = false;
        try
        {
            void Report(string msg) => Dispatcher.BeginInvoke(() => Log(msg));
            void Complete(Shot shot) => Dispatcher.Invoke(() =>
            {
                project.Done.Add(shot.ProgressKey);
                if (!SaveProject())
                {
                    project.Done.Remove(shot.ProgressKey);
                    throw new IOException("无法记录完成进度，已停止。");
                }
                ShowEpisode(null);
                Log($"第 {shot.Number} 段已完成。");
            });
            Status.Text = "等待首个节点   ·   请在即梦画布空白处双击";
            Hint.Text = "切换窗口或操作键鼠将中止正在执行的步骤。不会点击生成。";
            await Task.Run(async () =>
            {
                var canvas = activeCanvas = await JimengCanvas.AwaitCanvas(source.Token, Report);
                canvas.AllowSingleOption = entry.AllowSingleOption;
                await new EpisodeRun(entry.Definition, entry.PopupTimeoutSeconds, offset, bindings).Run(batch, canvas, Report, Complete, source.Token);
            });
            finished = true;
            message = "本集所选段落已完成。请在画布核对引用后自行生成。";
        }
        catch (OperationCanceledException) { message = "已停止工作流组。再次运行会新建节点，已粘贴的段落请先手动核对并标记完成。"; }
        catch (Exception ex) { message = "工作流组暂停。" + ex.Message; }
        finally
        {
            if (!finished && entry.Continuous && activeCanvas?.Clicked == true)
                gate.StopBeforeScan(activeCanvas.WindowHandle);
            Hint.Text = "进度保存在本机。请先检查已粘贴的节点，再从未完成段继续。";
            groupRunning = false; running = null; Stop.Visibility = Visibility.Collapsed;
            BoardPage.IsEnabled = HomePage.IsEnabled = ImportButton.IsEnabled = Manage.IsEnabled = Inbox.IsEnabled = true;
        }
        Status.Text = message; Log(message); Notify(message);
    }
}
