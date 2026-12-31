using Microsoft.UI.Xaml;

namespace TExplorer;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        // Before any text is made.
        Texts.Use(new MainViewModel().ReadViewPreferences().Language);
        // The menus and buttons that WinUI brings itself.
        Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = Texts.Culture.Name;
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
