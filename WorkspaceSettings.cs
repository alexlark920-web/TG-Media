using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace TExplorer;

// The groups of the settings page and what keeps the page whole in a narrow window.
public sealed partial class MainWindow
{
    private enum SettingsGroup { Account, View, Music, Storage, About }

    private SettingsGroup _settingsGroup = SettingsGroup.View; // The last one opened since the start.
    private Action<SettingsGroup>? _openSettingsGroup;

    /// <summary>Adds the tabs to the page and returns the panel of each group. All are built at once: signing in and updates write to them while they are hidden.</summary>
    private Dictionary<SettingsGroup, StackPanel> AddSettingsGroups()
    {
        (SettingsGroup Group, string Glyph, string Name)[] groups =
        [
            (SettingsGroup.Account, "\uE77B", Tr("Аккаунт")),
            (SettingsGroup.View, "\uE790", Tr("Вид")),
            (SettingsGroup.Music, "\uE8D6", Tr("Музыка")),
            (SettingsGroup.Storage, "\uEDA2", Tr("Хранилище")),
            (SettingsGroup.About, "\uE946", Tr("О программе"))
        ];
        // Before signing in there is one thing to do here.
        var opened = _telegramService is { IsReady: true } ? _settingsGroup : SettingsGroup.Account;
        var panels = groups.ToDictionary(g => g.Group, g => new StackPanel { Spacing = 14, Visibility = g.Group == opened ? Visibility.Visible : Visibility.Collapsed });
        var tabs = new PillTabs(groups.Select(g => ((object)IconLabel(g.Glyph, g.Name), Tr($"Раздел настроек: {g.Name}"))), (int)opened, ThemeBrush);
        tabs.SelectionChanged += index =>
        {
            _settingsGroup = groups[index].Group;
            foreach (var (group, panel) in panels)
                panel.Visibility = group == _settingsGroup ? Visibility.Visible : Visibility.Collapsed;
            _mainScroll?.ChangeView(null, 0, null, disableAnimation: true);
        };
        _openSettingsGroup = group => tabs.Select((int)group);

        var row = new Grid { Children = { tabs } };
        row.SizeChanged += (_, _) =>
        {
            tabs.ShowsOnlySelectedName = false;
            tabs.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            tabs.ShowsOnlySelectedName = tabs.DesiredSize.Width > row.ActualWidth;
        };
        _content.Children.Add(row);
        foreach (var panel in panels.Values)
            _content.Children.Add(panel);
        return panels;
    }

    /// <summary>Calls back with the width inside a card, now and after every change of the window.</summary>
    private void FitInCard(FrameworkElement element, Action<double> fit)
    {
        void OnSize(object sender, SizeChangedEventArgs e) => fit(_content.ActualWidth - 46); // The padding and the border of a card.
        element.Loaded += (_, _) =>
        {
            _content.SizeChanged -= OnSize;
            _content.SizeChanged += OnSize;
            fit(_content.ActualWidth - 46);
        };
        element.Unloaded += (_, _) => _content.SizeChanged -= OnSize;
    }

    /// <summary>A field of a fixed width that gets narrower when the card does.</summary>
    /// <param name="inset">What else stands between the card and the field.</param>
    private T AtMost<T>(T element, double width, double inset = 0) where T : FrameworkElement
    {
        element.Width = width;
        element.HorizontalAlignment = HorizontalAlignment.Left;
        FitInCard(element, room => element.Width = Math.Clamp(room - inset, 120, width));
        return element;
    }

    /// <summary>The tabs, or a list with the same choices where the row does not fit.</summary>
    private FrameworkElement TabsOrList(PillTabs tabs, string name, IReadOnlyList<string> choices)
    {
        var list = new ComboBox { ItemsSource = choices, SelectedIndex = tabs.Selected, MinWidth = 200 };
        AutomationProperties.SetName(list, name);
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedIndex >= 0)
                tabs.Select(list.SelectedIndex);
        };
        tabs.SelectionChanged += index => list.SelectedIndex = index;
        var host = new Border { Child = tabs, HorizontalAlignment = HorizontalAlignment.Left };
        var needed = 0.0;
        FitInCard(host, room =>
        {
            if (ReferenceEquals(host.Child, tabs))
            {
                tabs.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                needed = tabs.DesiredSize.Width;
            }
            FrameworkElement shown = needed > room ? list : tabs;
            if (!ReferenceEquals(host.Child, shown))
                host.Child = shown;
        });
        return host;
    }
}
