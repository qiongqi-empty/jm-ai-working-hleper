using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Assistant.Core;
using Microsoft.Win32;

namespace Assistant;

public partial class MainWindow
{
    private sealed record Suggestion(string Path, string Name, string Location, BitmapSource? Preview);
    private AssetMatch? picking;
    private CancellationTokenSource? search;

    private void PickAsset(object sender, RoutedEventArgs e)
    {
        if (running != null || dialog || sender is not Button { DataContext: AssetMatch item } anchor) return;
        Assets.SelectedItem = picking = item;
        PickerTitle.Text = $"绑定「{item.Name}」";
        PickerTitle.ToolTip = item.Name;
        UnbindAsset.Visibility = item.Bound ? Visibility.Visible : Visibility.Collapsed;
        AssetQuery.Clear();
        AssetPopup.PlacementTarget = anchor;
        AssetPopup.IsOpen = true;
        AssetQuery.Focus();
        SearchAssets();
    }

    private void ClosePicker(object sender, RoutedEventArgs e) => AssetPopup.IsOpen = false;
    private void PickerKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { AssetPopup.IsOpen = false; e.Handled = true; }
    }

    private void PickerClosed(object? sender, EventArgs e)
    {
        search?.Cancel();
        picking = null;
        Suggestions.ItemsSource = null;
        AssetPopup.PlacementTarget = null;
    }

    private void QueryChanged(object sender, TextChangedEventArgs e)
    {
        if (AssetPopup.IsOpen) SearchAssets();
    }

    private static BitmapSource? Thumbnail(string path)
    {
        // Archive entries are labels only. Never resolve their paths against the machine.
        if (!Path.IsPathFullyQualified(path)) return null;
        try
        {
            using var input = File.OpenRead(path);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = input;
            image.DecodePixelWidth = 72;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception) { return null; } // Unsupported formats still have usable filenames.
    }

    private async void SearchAssets()
    {
        if (picking is not { } item) return;
        search?.Cancel();
        using var request = new CancellationTokenSource();
        search = request;
        var token = request.Token;
        string query = AssetQuery.Text;
        string? root = project.AssetFolder;
        var images = project.Images.ToArray();
        SearchHint.Text = "正在查找相近图片…";
        Suggestions.ItemsSource = null;
        try
        {
            await Task.Delay(100, token);
            var results = await Task.Run(() => AssetFinder.Search(images, item.Name, query, token)
                .Select(row =>
                {
                    token.ThrowIfCancellationRequested();
                    var location = root == null ? row.Path : Path.GetRelativePath(root, row.Path);
                    return new Suggestion(row.Path, row.Name, location, Thumbnail(row.Path));
                }).ToArray(), token);
            token.ThrowIfCancellationRequested();
            Suggestions.ItemsSource = results;
            SuggestionScroll.ScrollToTop();
            SearchHint.Text = results.Length == 0 ? (images.Length == 0 ? "请先选择素材目录，或浏览其他图片。" : "未找到图片，请换个关键词。") :
                "输入关键词筛选，点击图片绑定本项目同名引用。";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) SearchHint.Text = ex.Message; }
        finally { if (search == request) search = null; }
    }

    private void BindSuggestion(object sender, RoutedEventArgs e)
    {
        if (picking is { } item && sender is Button { DataContext: Suggestion result })
            ChangeBinding(item, result.Path);
    }

    private void ClearBinding(object sender, RoutedEventArgs e)
    {
        if (picking is { } item) ChangeBinding(item, null);
    }

    private void LinkAsset(object sender, RoutedEventArgs e)
    {
        if (running != null || dialog) return;
        var item = picking ?? Assets.SelectedItem as AssetMatch;
        if (item == null) { Log("请先选中本段要对应的素材名。"); return; }
        AssetPopup.IsOpen = false;
        var file = new OpenFileDialog { Filter = "素材图片|*.jpg;*.jpeg;*.png;*.webp;*.gif;*.bmp;*.avif;*.heic;*.tif;*.tiff" };
        if (project.AssetFolder != null) file.InitialDirectory = project.AssetFolder;
        if (file.ShowDialog(this) == true) ChangeBinding(item, file.FileName);
    }

    private void ChangeBinding(AssetMatch item, string? path)
    {
        if (running != null || dialog) return;
        AssetPopup.IsOpen = false;
        string? previous = project.Choices.GetValueOrDefault(item.Name);
        try
        {
            if (path == null) project.Choices.Remove(item.Name);
            else
            {
                if (Ignore.Contains(MarkerResolver.Clean(Path.GetFileNameWithoutExtension(path))))
                    throw new InvalidDataException("此名称在自动引用忽略名单中，请选择其他图片。");
                project.Bind(item.Name, path);
            }
            Store("project.json", project);
        }
        catch (Exception ex)
        {
            if (previous == null) project.Choices.Remove(item.Name);
            else project.Choices[item.Name] = previous;
            MessageBox.Show(this, ex.Message, "绑定未保存");
            return;
        }
        gate = new();
        generation++;
        UpdateStory();
        var selected = Assets.Items.OfType<AssetMatch>().FirstOrDefault(m => m.Name == item.Name);
        if (selected != null) { Assets.SelectedItem = selected; Assets.ScrollIntoView(selected); }
        Log(path == null ? $"已解除「{item.Name}」的绑定。" :
            $"本项目「{item.Name}」已绑定到「{Path.GetFileNameWithoutExtension(path)}」，提示词保持原文。");
    }
}
