using System.Windows;
namespace Assistant;

public partial class App : Application
{
    private readonly Mutex instance = new(false, @"Local\AIWorkAssistant.Jimeng.v1", out _);
    protected override void OnStartup(StartupEventArgs e)
    {
        // A second instance must not compete for global shortcuts or settings.
        bool acquired;
        try { acquired = instance.WaitOne(0); }
        catch (AbandonedMutexException) { acquired = true; }
        if (!acquired)
        {
            MessageBox.Show("AI工作助手已在运行，请从任务栏切换到已打开的窗口。");
            Shutdown();
            return;
        }
        base.OnStartup(e);
    }
}
