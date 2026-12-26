using System.IO;
using System.Text;
using System.Windows;
using Assistant.Core;
using Microsoft.Win32;

namespace Assistant;

public partial class MainWindow
{
    private readonly HubClient hub = new();
    private readonly CancellationTokenSource lifetime = new();
    private HubState? feed;
    private readonly HubRefresh refresh = new();
    private bool updating;
    private long seenNews;
    private int localBuild => WorkflowPack.Active.Build;
    private async Task WatchHub()
    {
        var token = lifetime.Token;
        await RefreshHub();
        while (!token.IsCancellationRequested)
        {
            try
            {
                // Continue reading the stream while the snapshot is in flight.
                await hub.Subscribe(() => { _ = RefreshHub(); return Task.CompletedTask; }, token);
            }
            catch (Exception) when (!token.IsCancellationRequested) { /* offline: keep the local pack */ }
            catch (Exception) when (token.IsCancellationRequested) { return; }
            try { await Task.Delay(TimeSpan.FromMinutes(2), token); }
            catch (OperationCanceledException) { return; }
            await RefreshHub();
        }
    }

    private Task RefreshHub() => refresh.Request(hub.Sync, ApplySnapshot, ex =>
        SyncStatus.Text = ex is InvalidDataException ? ex.Message : "暂时无法连接后台，已保留本机版本。", lifetime.Token);

    private void ApplySnapshot(HubState snapshot)
    {
        var latest = snapshot.News.MaxBy(n => n.Id);
        if (latest != null && latest.Id > (feed?.News.MaxBy(n => n.Id)?.Id ?? 0)) Log("公告 · " + latest.Title);
        if (snapshot.Patch?.Build > localBuild && snapshot.Patch.Build != feed?.Patch?.Build)
            Log($"收到工作流 v{snapshot.Patch.Version}，可直接在「公告与更新」应用。");
        if (snapshot.Release?.Build > WorkflowPack.AppBuild && snapshot.Release.Build != feed?.Release?.Build)
            Log($"软件 v{snapshot.Release.Version} 已发布，前往「公告与更新」下载。");
        feed = snapshot;
        SyncStatus.Text = $"已同步   {DateTime.Now:HH:mm:ss}";
        RenderHub();
    }

    private void RenderHub()
    {
        var pack = WorkflowPack.Active;
        AppBuild.Text = $"软件    v{typeof(MainWindow).Assembly.GetName().Version!.ToString(3)}   ·   构建 {WorkflowPack.AppBuild}";
        PackBuild.Text = $"官方工作流    v{pack.Version}   ·   构建 {localBuild}";
        Rollback.Visibility = localBuild > WorkflowPack.Bundled.Build ? Visibility.Visible : Visibility.Collapsed;
        var releases = feed?.Release;
        var patches = feed?.Patch;
        bool app = releases?.Build > WorkflowPack.AppBuild, patch = patches?.Build > localBuild;
        AppUpdate.IsEnabled = app && !updating;
        PackUpdate.IsEnabled = patch && !updating;
        static string Describe(HubFile? item, bool available) => item == null ? "暂无推送" :
            available ? $"{(item.Force ? "重要更新" : "可更新")}  {item.Version}  ·  {item.Size / 1024d:N1} KB\n{item.Notes}" : "已是最新版本";
        AppNotes.Text = Describe(releases, app);
        PackNotes.Text = Describe(patches, patch);
        News.Text = feed?.News.Length > 0 ? string.Join("\n\n", feed.News.Select(n => $"{n.Title}\n{n.Content}")) : "暂无公告";
        var news = feed?.News.MaxBy(n => n.Id);
        InboxTab.Content = app || patch || (news != null && news.Id > seenNews && InboxTab.IsChecked != true)
            ? "公告与更新  ●" : "公告与更新";
        if (InboxTab.IsChecked == true && news != null) seenNews = news.Id;
    }

    private async void CheckNow(object sender, RoutedEventArgs e) => await RefreshHub();

    private void ReloadPack()
    {
        var pack = Library.Packs.Read(Log);
        var merged = Library.Merge(entries, pack);
        Library.Save(merged);
        WorkflowPack.Activate(pack);
        entries = merged;
        Apply(preserveForeground: true, saved: true);
        RenderHub();
        UpdateStory();
        Log($"官方工作流 v{pack.Version} 已生效。");
    }

    private async void DownloadUpdate(object sender, RoutedEventArgs e)
    {
        if (updating || running != null || dialog) { Log("请在工作流空闲时更新。"); return; }
        bool patch = sender == PackUpdate;
        var file = patch ? feed?.Patch : feed?.Release;
        if (file == null || file.Build <= (patch ? localBuild : WorkflowPack.AppBuild)) return;
        updating = dialog = true;
        generation++;
        RenderHub();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            if (patch)
            {
                using var buffer = new MemoryStream();
                await hub.Download(file, true, buffer, timeout.Token);
                var json = new UTF8Encoding(false, true).GetString(buffer.ToArray()).TrimStart('\uFEFF');
                var next = WorkflowPack.Parse(json);
                if (MessageBox.Show(this, $"应用工作流 v{next.Version}？\n{file.Notes}\n将保留快捷键和启用状态，无需重装。", "更新官方工作流",
                    MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
                _ = Library.Merge(entries, next);
                Library.Packs.Install(json, file.Build, file.Version);
                try { ReloadPack(); }
                catch { Library.Packs.Rollback(); ReloadPack(); throw; }
            }
            else
            {
                if (!Version.TryParse(file.Version.TrimStart('v'), out var version)) throw new InvalidDataException("软件版本格式无效。");
                var save = new SaveFileDialog { FileName = $"AIWorkAssistant-v{version}-Setup-x64.exe", Filter = "安装程序|*.exe" };
                if (save.ShowDialog(this) != true) return;
                var temp = save.FileName + "." + Guid.NewGuid().ToString("N") + ".partial";
                try
                {
                    await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        await hub.Download(file, false, output, timeout.Token);
                    File.Move(temp, save.FileName, true);
                }
                finally { File.Delete(temp); }
                MessageBox.Show(this, $"大小和 SHA-256 校验通过。请核对发布来源，退出助手后运行安装程序。\n{save.FileName}", "下载完成");
            }
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "更新失败"); }
        finally { updating = dialog = false; RenderHub(); }
    }

    private void UndoUpdate(object sender, RoutedEventArgs e)
    {
        if (running != null || updating || dialog) return;
        if (MessageBox.Show(this, "恢复上一份工作流或安装包内置版本？", "回退官方工作流", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        try { Library.Packs.Rollback(); ReloadPack(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "回退失败"); }
    }
}
