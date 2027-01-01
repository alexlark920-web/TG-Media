using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI.ViewManagement;

namespace TExplorer;

// Light and dark mode, colour themes, and the search field that all pages share.
public sealed partial class MainWindow
{
    private const string FocusBorderKey = "TextControlElevationBorderFocusedBrush";

    /// <summary>
    /// Brushes of the WinUI controls that carry the accent, and the shades of the Windows accent they have by default
    /// in light and dark mode.
    /// </summary>
    private static readonly (string Key, UIColorType Light, UIColorType Dark)[] ControlAccents =
    [
        ("AccentFillColorDefaultBrush", UIColorType.AccentDark1, UIColorType.AccentLight2),
        ("AccentFillColorSecondaryBrush", UIColorType.AccentDark1, UIColorType.AccentLight2),
        ("AccentFillColorTertiaryBrush", UIColorType.AccentDark1, UIColorType.AccentLight2),
        ("AccentFillColorSelectedTextBackgroundBrush", UIColorType.Accent, UIColorType.Accent),
        ("AccentTextFillColorPrimaryBrush", UIColorType.AccentDark2, UIColorType.AccentLight3),
        ("AccentTextFillColorSecondaryBrush", UIColorType.AccentDark3, UIColorType.AccentLight3),
        ("AccentTextFillColorTertiaryBrush", UIColorType.AccentDark1, UIColorType.AccentLight2),
        ("SystemFillColorAttentionBrush", UIColorType.AccentDark1, UIColorType.AccentLight2)
    ];

    // Backgrounds of buttons and menu items under the pointer. The transparent one has the colour of the visible one, or the fade flashes.
    private static readonly (string Key, Windows.UI.Color Light, Windows.UI.Color Dark)[] ControlVeils =
    [
        ("ControlFillColorSecondaryBrush", ToColor(0xEEF2F8, 0xE6), ToColor(0xFFFFFF, 0x1F)),
        ("SubtleFillColorTransparentBrush", ToColor(0x000000, 0), ToColor(0xFFFFFF, 0)),
        ("SubtleFillColorSecondaryBrush", ToColor(0x000000, 0x0D), ToColor(0xFFFFFF, 0x14)),
        // Pressed. In WinUI it is fainter than the hover, as if the button went out.
        ("ControlFillColorTertiaryBrush", ToColor(0xE2E8F2, 0xF0), ToColor(0xFFFFFF, 0x2B)),
        ("SubtleFillColorTertiaryBrush", ToColor(0x000000, 0x17), ToColor(0xFFFFFF, 0x20))
    ];

    private Storyboard? _recolor;
    private Action? _finishRecolor;

    private bool SetTheme(AppTheme theme)
    {
        if (_theme == theme)
            return true;

        try
        {
            _vm.SaveTheme(theme);
        }
        catch
        {
            return false;
        }

        ApplyTheme(theme, glide: true);
        return true;
    }

    private void SetColorTheme(ColorTheme theme)
    {
        if (_colorTheme == theme)
            return;
        _colorTheme = theme;
        SavePreferences();
        RefreshThemeColors(glide: true);
    }

    private void ApplyTheme(AppTheme theme, bool glide = false)
    {
        _theme = theme;
        Root.RequestedTheme = theme switch
        {
            AppTheme.Dark => ElementTheme.Dark,
            AppTheme.Light => ElementTheme.Light,
            _ => ElementTheme.Default
        };
        AppWindow.TitleBar.PreferredTheme = theme switch
        {
            AppTheme.Dark => TitleBarTheme.Dark,
            AppTheme.Light => TitleBarTheme.Light,
            _ => TitleBarTheme.UseDefaultAppMode
        };
        RefreshThemeColors(glide);
    }

    /// <param name="glide">Let the colours flow into the new ones: for a choice the user has just made.</param>
    private void RefreshThemeColors(bool glide = false)
    {
        _darkTheme = _theme switch
        {
            AppTheme.Dark => true,
            AppTheme.Light => false,
            _ => Root.ActualTheme == ElementTheme.Dark
        };
        RecolorControls();

        var changed = _brushes.Select(b => (Brush: b.Value, Color: ResolveColor(b.Key))).ToList();
        if (!glide && _recolor is not null && changed.All(c => _recolorGoals.GetValueOrDefault(c.Brush) == c.Color))
            return; // The mode change reports back while the colours are still on their way.
        _finishRecolor?.Invoke();
        changed.RemoveAll(c => c.Brush.Color == c.Color);
        if (!glide || !Motion.IsOn || changed.Count == 0)
        {
            foreach (var (brush, color) in changed)
                brush.Color = color;
            return;
        }

        var story = new Storyboard();
        foreach (var (brush, color) in changed)
        {
            _recolorGoals[brush] = color;
            var animation = new ColorAnimation
            {
                From = brush.Color,
                To = color,
                Duration = TimeSpan.FromMilliseconds(280),
                EnableDependentAnimation = true,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(animation, brush);
            Storyboard.SetTargetProperty(animation, "Color");
            story.Children.Add(animation);
        }
        _recolor = story;
        // An animated value would win over every later change, so the animation is taken off at the end.
        _finishRecolor = () =>
        {
            _finishRecolor = null;
            _recolor = null;
            story.Stop();
            foreach (var (brush, color) in changed)
                brush.Color = color;
            _recolorGoals.Clear();
        };
        story.Completed += (_, _) =>
        {
            if (_recolor == story)
                _finishRecolor?.Invoke();
        };
        story.Begin();
    }

    private readonly Dictionary<SolidColorBrush, Windows.UI.Color> _recolorGoals = [];

    // The controls of WinUI share their brushes too. Both modes are changed: the photo viewer is dark in light mode.
    // The brushes for high contrast are in a third dictionary and stay as they are.
    private void RecolorControls()
    {
        var controls = Application.Current.Resources.MergedDictionaries.OfType<XamlControlsResources>().First();
        foreach (var dark in new[] { false, true })
        {
            if (controls.ThemeDictionaries[dark ? "Default" : "Light"] is not ResourceDictionary brushes)
                continue;
            foreach (var (key, light, darkShade) in ControlAccents)
            {
                if (brushes.TryGetValue(key, out var value) && value is SolidColorBrush brush)
                    brush.Color = _colorTheme.FollowsWindows ? _uiSettings.GetColorValue(dark ? darkShade : light) : ToColor(_colorTheme.Accent(dark));
            }
            foreach (var (key, light, darkShade) in ControlVeils)
            {
                if (brushes.TryGetValue(key, out var value) && value is SolidColorBrush brush)
                    brush.Color = dark ? darkShade : light;
            }
            if (brushes.TryGetValue(FocusBorderKey, out var border) && border is LinearGradientBrush { GradientStops: [var accent, ..] })
                accent.Color = _colorTheme.FollowsWindows
                    ? _uiSettings.GetColorValue(dark ? UIColorType.AccentLight2 : UIColorType.AccentDark1)
                    : ToColor(_colorTheme.Accent(dark));
            if (brushes.TryGetValue("SolidBackgroundFillColorBaseBrush", out var back) && back is SolidColorBrush dialog)
            {
                // Not the colour the brush came with: WinUI fills both modes with the colour of the mode Windows is in.
                dialog.Color = _colorTheme.Surface("CanvasBrush", dark) is { } canvas
                    ? ToColor(canvas)
                    : dark ? Windows.UI.Color.FromArgb(255, 0x20, 0x20, 0x20) : Windows.UI.Color.FromArgb(255, 0xF3, 0xF3, 0xF3);
            }
        }
    }

    private string? _language; // The choice in the settings; null: as in Windows.

    private Border BuildLanguageCard()
    {
        var panel = new StackPanel { Spacing = 14 };
        panel.Children.Add(new TextBlock { Text = Tr("Язык"), FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        var choices = Texts.Languages.Select(l => ((string?)l.Id, l.Name)).Prepend((null, Tr("Как в Windows"))).ToList();
        var tabs = new PillTabs(choices.Select(c => ((object)c.Item2, Tr($"Язык: {c.Item2}"))), Math.Max(0, choices.FindIndex(c => c.Item1 == _language)), ThemeBrush);
        panel.Children.Add(TabsOrList(tabs, Tr("Язык"), [.. choices.Select(c => c.Item2)]));
        var restart = new Button { Content = Tr("Перезапустить"), Padding = new Thickness(14, 8, 14, 8) };
        restart.Click += (_, _) => RequestClose(restart: true);
        var later = new StackPanel
        {
            Spacing = 14,
            Children =
            {
                new TextBlock { Text = Tr("Язык сменится после перезапуска программы."), FontSize = 13, Foreground = ThemeBrush("MutedBrush"), TextWrapping = TextWrapping.Wrap },
                restart
            }
        };
        panel.Children.Add(later);
        void ShowRestart() => later.Visibility = (_language ?? Texts.OfWindows(System.Globalization.CultureInfo.InstalledUICulture.TwoLetterISOLanguageName)) == Texts.Language ? Visibility.Collapsed : Visibility.Visible;
        tabs.SelectionChanged += index =>
        {
            _language = choices[index].Item1;
            SavePreferences();
            ShowRestart();
        };
        ShowRestart();
        var card = Card();
        card.Child = panel;
        return card;
    }

    private Border BuildAppearanceCard()
    {
        var panel = new StackPanel { Spacing = 14 };
        panel.Children.Add(new TextBlock { Text = Tr("Оформление"), FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });

        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = ThemeBrush("WarningTextBrush"), FontSize = 12, Visibility = Visibility.Collapsed };
        var mode = new PillTabs([(Tr("Как в системе"), Tr("Режим: как в системе")), (Tr("Светлый"), Tr("Режим: светлый")), (Tr("Тёмный"), Tr("Режим: тёмный"))], (int)_theme, ThemeBrush);
        mode.SelectionChanged += index =>
        {
            var saved = SetTheme((AppTheme)index);
            if (!saved)
                ApplyTheme((AppTheme)index, glide: true);
            error.Text = saved ? string.Empty : Tr("Режим включён, но не сохранён: после перезапуска вернётся прежний.");
            error.Visibility = saved ? Visibility.Collapsed : Visibility.Visible;
        };
        panel.Children.Add(TabsOrList(mode, Tr("Оформление"), [Tr("Как в системе"), Tr("Светлый"), Tr("Тёмный")]));
        panel.Children.Add(error);

        var swatches = new Dictionary<ColorTheme, (Border Ring, TextBlock Name)>();
        void Mark()
        {
            foreach (var (theme, swatch) in swatches)
            {
                var isChosen = theme == _colorTheme;
                swatch.Ring.BorderBrush = isChosen ? ThemeBrush("AccentBrush") : new SolidColorBrush(Colors.Transparent);
                swatch.Name.FontWeight = isChosen ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            }
        }
        var row = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 104, ItemHeight = 84, Margin = new Thickness(-8, 0, 0, 0) };
        foreach (var theme in ColorThemes.All)
        {
            // Half light, half dark accent: the theme has both.
            var circle = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(1, 1) };
            var (light, dark) = theme.FollowsWindows
                ? (_uiSettings.GetColorValue(UIColorType.AccentDark1), _uiSettings.GetColorValue(UIColorType.AccentLight2))
                : (ToColor(theme.Light), ToColor(theme.Dark));
            circle.GradientStops.Add(new GradientStop { Color = dark, Offset = 0.1 });
            circle.GradientStops.Add(new GradientStop { Color = light, Offset = 0.9 });
            var ring = new Border
            {
                Width = 44,
                Height = 44,
                CornerRadius = new CornerRadius(22),
                BorderThickness = new Thickness(2),
                Padding = new Thickness(3),
                Child = new Border { CornerRadius = new CornerRadius(17), Background = circle }
            };
            var name = new TextBlock { Text = Tr(theme.Name), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center };
            var button = Quiet(new Button
            {
                Content = new StackPanel { Spacing = 5, Children = { ring, name } },
                Width = 100,
                Padding = new Thickness(4, 6, 4, 6),
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(0)
            });
            AutomationProperties.SetName(button, Tr($"Цветовая тема: {Tr(theme.Name)}"));
            button.Click += (_, _) =>
            {
                SetColorTheme(theme);
                Mark();
            };
            swatches[theme] = (ring, name);
            row.Children.Add(button);
        }
        Mark();
        panel.Children.Add(row);

        var card = Card();
        card.Child = panel;
        return card;
    }

    /// <summary>A pill with a magnifier. <c>Go</c> is the magnifier: a button, where searching takes more than typing.</summary>
    private (Grid Host, TextBox Box, Button Go) BuildSearchField(string placeholder, double height)
    {
        var box = new TextBox
        {
            PlaceholderText = placeholder,
            FontSize = 13,
            Height = height,
            MinHeight = height,
            CornerRadius = new CornerRadius(height / 2),
            Padding = new Thickness(height, (height - 20) / 2, 12, 0)
        };
        // A line under a pill would be cut off at the ends, so the focus is a ring.
        box.Resources["TextControlBorderBrush"] = ThemeBrush("BorderBrush");
        box.Resources["TextControlBorderBrushPointerOver"] = ThemeBrush("BorderBrush");
        box.Resources["TextControlBorderBrushFocused"] = ThemeBrush("AccentBrush");
        box.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(1.5);

        var go = Quiet(new Button
        {
            Content = Icon("\uE721", 13, ThemeBrush("MutedBrush")),
            Width = height - 6,
            Height = height - 6,
            Margin = new Thickness(3, 0, 0, 0),
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius((height - 6) / 2),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            BorderThickness = new Thickness(0),
            IsTabStop = false
        });
        AutomationProperties.SetName(go, Tr("Найти"));
        go.Click += (_, _) => box.Focus(FocusState.Programmatic);
        var host = new Grid();
        host.Children.Add(box);
        host.Children.Add(go);
        return (host, box, go);
    }
}
