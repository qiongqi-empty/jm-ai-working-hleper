using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Assistant;

// Never take focus away from the browser. Show only after all clicks have stopped.
internal sealed class Notice : Window
{
    private readonly DispatcherTimer timeout = new();

    public Notice(string message, double seconds = 7)
    {
        timeout.Interval = TimeSpan.FromSeconds(seconds);
        Width = 400;
        SizeToContent = SizeToContent.Height;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Background = new SolidColorBrush(Color.FromRgb(32, 42, 80));
        Content = new TextBlock
        {
            Text = "AI工作助手\n" + message,
            Foreground = Brushes.White,
            FontSize = 14,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 23,
            Margin = new Thickness(17, 13, 17, 13)
        };
        Loaded += (_, _) =>
        {
            Left = SystemParameters.WorkArea.Right - ActualWidth - 18;
            Top = SystemParameters.WorkArea.Bottom - ActualHeight - 18;
            timeout.Start();
        };
        timeout.Tick += (_, _) => Close();
        Closed += (_, _) => timeout.Stop();
    }
}
