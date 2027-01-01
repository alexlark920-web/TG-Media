using System.Runtime.InteropServices;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Graphics;
using Windows.System;

namespace TExplorer;

// The small player that stays above the windows of other programs. The main window is minimized meanwhile.
public sealed partial class MainWindow
{
    private const int MiniWidth = 380, MiniHeight = 84;

    private Window? _mini;
    private Action? _updateMini;
    private PointInt32? _miniPlace; // Where the user has moved it to.

    private void OpenMiniPlayer()
    {
        if (_mini is not null || _queue.Current is null)
            return;
        if (!_isBarActive)
            MinimizeAudioToMiniPlayer();
        (AppWindow.Presenter as OverlappedPresenter)?.Minimize();

        var mini = new Window { Title = "TG-Media" };
        _mini = mini;
        mini.AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "assets", "app.ico"));
        mini.AppWindow.IsShownInSwitchers = false; // The main window is there already.
        var presenter = OverlappedPresenter.Create();
        presenter.IsAlwaysOnTop = true;
        presenter.IsResizable = presenter.IsMaximizable = presenter.IsMinimizable = false;
        presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
        mini.AppWindow.SetPresenter(presenter);
        mini.Content = BuildMiniPlayer(mini);

        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        var size = new SizeInt32((int)(MiniWidth * scale), (int)(MiniHeight * scale));
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        var margin = (int)(16 * scale);
        var place = _miniPlace ?? new PointInt32(area.X + area.Width - size.Width - margin, area.Y + area.Height - size.Height - margin);
        mini.AppWindow.MoveAndResize(new RectInt32(place.X, place.Y, size.Width, size.Height));
        mini.AppWindow.Closing += (_, args) =>
        {
            args.Cancel = true; // Alt+F4 leads back too, or the player would be gone without a trace.
            ShowFromAnywhere();
        };
        mini.Activate();
    }

    private void CloseMiniPlayer()
    {
        if (_mini is not { } mini)
            return;
        _miniPlace = mini.AppWindow.Position;
        _mini = null;
        _updateMini = null;
        mini.Close();
    }

    private void OnMainActivated(object sender, WindowActivatedEventArgs args)
    {
        // Brought back from the taskbar.
        if (args.WindowActivationState != WindowActivationState.Deactivated && AppWindow.Presenter is OverlappedPresenter { State: not OverlappedPresenterState.Minimized })
            CloseMiniPlayer();
    }

    private Grid BuildMiniPlayer(Window mini)
    {
        Button RoundButton(string glyph, string name, Action action, double size = 34, double iconSize = 14)
        {
            var button = Quiet(new Button
            {
                Content = Icon(glyph, iconSize),
                Width = size,
                Height = size,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(size / 2),
                BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center
            });
            void Label(string text)
            {
                AutomationProperties.SetName(button, text);
                ToolTipService.SetToolTip(button, text);
            }
            Label(name);
            button.Click += (_, _) => action();
            return button;
        }

        var root = new Grid { Background = ThemeBrush("CardBrush"), RequestedTheme = Root.ActualTheme };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(12, 0, 8, 0) };
        foreach (var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        root.Children.Add(row);
        void Add(FrameworkElement element, int column)
        {
            Grid.SetColumn(element, column);
            row.Children.Add(element);
        }

        var cover = new Border { Width = 52, Height = 52, CornerRadius = new CornerRadius(8), Background = ThemeBrush("AccentSubtleBrush"), VerticalAlignment = VerticalAlignment.Center };
        Add(cover, 0);
        var title = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        var performer = new TextBlock { FontSize = 12, Foreground = ThemeBrush("MutedBrush"), TextTrimming = TextTrimming.CharacterEllipsis };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(title);
        text.Children.Add(performer);
        Add(text, 1);

        var previous = RoundButton("\uE892", Tr("Предыдущий трек"), () => SkipTrack(-1));
        var play = RoundButton("\uE769", Tr("Пауза"), TogglePlay, 40, 16);
        play.Style = AccentButtonStyle;
        play.ClearValue(Control.BackgroundProperty);
        var playIcon = (FontIcon)play.Content;
        playIcon.ClearValue(IconElement.ForegroundProperty);
        var next = RoundButton("\uE893", Tr("Следующий трек"), () => SkipTrack(1));
        var back = RoundButton("\uE740", Tr("Вернуться в окно программы"), ShowFromAnywhere, iconSize: 13);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        foreach (var button in new[] { previous, play, next, back })
            buttons.Children.Add(button);
        Add(buttons, 2);

        var progress = new ProgressBar { Height = 3, MinHeight = 3, Foreground = ThemeBrush("AccentBrush"), Background = ThemeBrush("SubtleBrush") };
        AutomationProperties.SetName(progress, Tr("Место в треке"));
        Grid.SetRow(progress, 1);
        root.Children.Add(progress);

        // Everything to the left of the buttons moves the window.
        void SetDragArea()
        {
            if (root.XamlRoot is not { } xaml)
                return;
            var width = (root.ActualWidth - buttons.ActualWidth - 20) * xaml.RasterizationScale;
            InputNonClientPointerSource.GetForWindowId(mini.AppWindow.Id).SetRegionRects(NonClientRegionKind.Caption,
                [new RectInt32(0, 0, (int)Math.Max(0, width), (int)(root.ActualHeight * xaml.RasterizationScale))]);
        }
        root.Loaded += (_, _) =>
        {
            SetDragArea();
            play.Focus(FocusState.Programmatic);
        };
        root.SizeChanged += (_, _) => SetDragArea();
        root.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Escape)
                ShowFromAnywhere();
        };

        (long, long, int)? drawn = null;
        _updateMini = () =>
        {
            if (_queue.Current is not { } item)
                return;
            if (drawn != item.Key)
            {
                drawn = item.Key;
                var (name, who) = ChatModes.ShownTrack(item.Name, item.PerformerOrTitle);
                (title.Text, performer.Text) = (name, who.Length > 0 ? who : item.ChatTitle);
                ToolTipService.SetToolTip(text, $"{title.Text}\n{performer.Text}");
                cover.Child = BuildTrackCover(item, 22);
            }
            Motion.Swap(playIcon, IsPlaying ? "\uE769" : "\uE768");
            var label = IsPlaying ? Tr("Пауза") : Tr("Играть");
            if (AutomationProperties.GetName(play) != label)
            {
                AutomationProperties.SetName(play, label);
                ToolTipService.SetToolTip(play, label);
            }
            next.IsEnabled = _queue.NextTrack.Exists;
            if (_bar is { } bar)
                (progress.Maximum, progress.Value) = (bar.Seek.Maximum, bar.Seek.Value);
        };
        _updateMini();
        return root;
    }

    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
}
