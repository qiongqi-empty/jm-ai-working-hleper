using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Assistant.Core;

namespace Assistant;

public partial class Settings : Window
{
    public Entry Result { get; private set; }
    public Settings(Entry entry)
    {
        InitializeComponent();
        Result = entry;
        Heading.Text = entry.Definition.Name;
        RunKey.Text = entry.Key;
        ToggleKey.Text = entry.ToggleKey;
        SingleOption.IsChecked = entry.AllowSingleOption;
        PopupTimeout.Text = entry.PopupTimeoutSeconds.ToString();
        PopupPanel.Visibility = TogglePanel.Visibility = entry.IsReference ? Visibility.Visible : Visibility.Collapsed;
        if (entry.Continuous) Manual.Content = "全自动已开启，快捷键可停止或手动重试";
        Manual.IsChecked = !entry.Automatic;
        Auto.IsChecked = entry.Automatic;
    }

    private void RecordKey(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.Tab or Key.Escape) return;
        e.Handled = true;
        if (e.IsRepeat || key is Key.LeftAlt or Key.RightAlt or Key.LeftCtrl or Key.RightCtrl
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
        var field = (TextBox)sender;
        Feedback.Text = "";
        if (key is Key.Return or Key.Back or Key.Delete)
        {
            field.Text = "";
            return;
        }
        string? combo = Shortcuts.Format((uint)Keyboard.Modifiers, (uint)KeyInterop.VirtualKeyFromKey(key));
        if (combo == null) Feedback.Text = "请选择功能键，或用 Ctrl、Alt 等搭配字母、数字或方向键。";
        else field.Text = combo;
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        if (Result.IsReference && RunKey.Text != "" && RunKey.Text == ToggleKey.Text)
        {
            Feedback.Text = "运行和全自动开关不能使用同一快捷键。";
            return;
        }
        int timeout = Result.PopupTimeoutSeconds;
        if (Result.IsReference && !Entry.TryPopupTimeout(PopupTimeout.Text, out timeout))
        {
            Feedback.Text = $"请填写 1 至 {PopupSearch.MaxTimeoutSeconds} 之间的整数秒数。";
            PopupTimeout.Focus();
            PopupTimeout.SelectAll();
            return;
        }
        Result = Result with
        {
            PopupTimeoutSeconds = timeout,
            AllowSingleOption = SingleOption.IsChecked == true,
            Key = RunKey.Text,
            ToggleKey = ToggleKey.Text,
            Automatic = Auto.IsChecked == true,
            Continuous = Result.Continuous && Auto.IsChecked != true
        };
        DialogResult = true;
    }
}
