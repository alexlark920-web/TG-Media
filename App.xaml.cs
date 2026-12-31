using Microsoft.UI.Xaml;

namespace TExplorer;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        InitializeComponent();
#if DEBUG
        // Windows reports only "0xc000027b" for an exception in an event handler.
        UnhandledException += (_, e) => File.AppendAllText(
            Path.Combine(Environment.GetEnvironmentVariable("TEXPLORER_DATA_DIR") ?? Path.GetTempPath(), "crash.log"), $"{DateTime.Now:O} {e.Exception}\n");
#endif
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();
        _window.Activate();
    }
}
