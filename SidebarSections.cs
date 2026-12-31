using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace TExplorer;

// The groups of the list on the left. A click on the heading folds the group, and it stays folded after a restart.
public sealed partial class MainWindow
{
    private HashSet<string> _foldedSections = [];

    /// <summary>Adds the heading and returns what to list under it: nothing when the section is empty or folded.</summary>
    private IReadOnlyList<T> AddTreeSection<T>(string id, string title, IReadOnlyList<T> items)
    {
        if (items.Count == 0)
            return items;
        // A search looks everywhere, so nothing is folded meanwhile.
        var isSearching = !string.IsNullOrWhiteSpace(_sourceFilterBox?.Text);
        var isFolded = !isSearching && _foldedSections.Contains(id);
        _sourceTreeHost?.Children.Add(TreeSectionHeader(id, title, isFolded, isSearching));
        return isFolded ? [] : items;
    }

    private Button TreeSectionHeader(string id, string title, bool isFolded, bool isSearching)
    {
        var button = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(9),
            Margin = new Thickness(0, 6, 0, 0),
            Tag = id,
            IsHitTestVisible = !isSearching,
            IsTabStop = !isSearching
        };
        // The open chat is not visible in a folded section, so the heading is marked instead.
        var hidesCurrent = isFolded && TreeSection.Of(_history.Current, ChatById) == id;
        var row = NavRow(button, isActive: false, new Thickness(10, 5, 8, 5));
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 11,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = ThemeBrush(hidesCurrent ? "AccentBrush" : "MutedBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        });
        if (!isSearching)
        {
            var chevron = Icon(isFolded ? "\uE76C" : "\uE70D", 9, ThemeBrush("SubtleTextBrush"));
            Grid.SetColumn(chevron, 1);
            row.Children.Add(chevron);
        }
        button.Content = row;
        button.PointerEntered += (_, _) => row.Background = ThemeBrush("SubtleBrush");
        button.PointerExited += (_, _) => row.Background = new SolidColorBrush(Colors.Transparent);
        AutomationProperties.SetName(button, isSearching ? title : $"{(isFolded ? "Развернуть" : "Свернуть")} раздел «{title}»");
        button.Click += (_, _) => ToggleSection(id, button.FocusState);
        return button;
    }

    private void ToggleSection(string id, FocusState focus)
    {
        if (!_foldedSections.Remove(id))
            _foldedSections.Add(id);
        SavePreferences();
        RenderSourceTree();
        // The list was built anew: without this the keyboard would start from the top of the window.
        _sourceTreeHost?.Children.OfType<Button>().FirstOrDefault(b => id.Equals(b.Tag))?
            .Focus(focus == FocusState.Unfocused ? FocusState.Programmatic : focus);
    }

    private TelegramChat? ChatById(long id) => _sourceTree?.AllChatsById.GetValueOrDefault(id);
}

internal static class TreeSection
{
    public const string Folders = "folders", Channels = "channels", Groups = "groups", Private = "private", Archive = "archive";

    public static string? Of(NavLocation location, Func<long, TelegramChat?> chatById)
    {
        if (location.FolderId != 0)
            return Folders;
        if (location.FromArchive || location.ChatId == 0)
            return null; // The archive has its own button.
        return chatById(location.ChatId)?.Category switch
        {
            ChatCategory.Channel => Channels,
            ChatCategory.GroupOrForum => Groups,
            ChatCategory.PrivateOrBot => Private,
            _ => null
        };
    }
}
