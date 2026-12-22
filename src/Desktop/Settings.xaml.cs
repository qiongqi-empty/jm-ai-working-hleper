using System.Windows;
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
        Function.ItemsSource = Enumerable.Range(1, 12).Select(i => $"F{i}");
        Function.SelectedItem = entry.Key.Split('+')[^1];
        Ctrl.IsChecked = entry.Key.Contains("Ctrl");
        Alt.IsChecked = entry.Key.Contains("Alt");
        Shift.IsChecked = entry.Key.Contains("Shift");
        Manual.IsChecked = !entry.Automatic;
        Auto.IsChecked = entry.Automatic;
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        string key = (Ctrl.IsChecked == true ? "Ctrl+" : "") + (Alt.IsChecked == true ? "Alt+" : "") +
            (Shift.IsChecked == true ? "Shift+" : "") + Function.SelectedItem;
        if (!Shortcuts.Valid(key)) { MessageBox.Show(this, "请选择其他组合键。"); return; }
        Result = Result with { Key = key, Automatic = Auto.IsChecked == true };
        DialogResult = true;
    }
}
