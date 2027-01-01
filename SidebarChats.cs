using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace TExplorer;

// The list of chats on the left holds each chat once; a button above it says which of them: all, one kind or a Telegram folder.
public sealed partial class MainWindow
{
    private string? _chatList;
    private Button? _chatListButton;

    private Button BuildChatListPicker()
    {
        var button = _chatListButton = new Button
        {
            Height = 34,
            Padding = new Thickness(12, 0, 12, 0),
            CornerRadius = new CornerRadius(17),
            Margin = new Thickness(2, 4, 2, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft };
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            if (_sourceTree is null)
                return;
            var savedId = _telegramService?.SavedMessagesChatId ?? 0;
            var chosen = ChatLists.Choose(_sourceTree, _chatList, savedId);
            var isFolder = false;
            foreach (var id in ChatLists.Available(_sourceTree, savedId))
            {
                // Folders of Telegram come after the kinds of chats.
                if (!isFolder && FolderOf(id) is not null)
                {
                    menu.Items.Add(new MenuFlyoutSeparator());
                    isFolder = true;
                }
                var (glyph, name) = ChatListLabel(id);
                var entry = new RadioMenuFlyoutItem
                {
                    Text = name,
                    Icon = Icon(glyph, 14),
                    KeyboardAcceleratorTextOverride = ChatLists.Pick(_sourceTree, id, savedId).Count.ToString(),
                    GroupName = "chat-list",
                    IsChecked = id == chosen
                };
                entry.Click += (_, _) =>
                {
                    _chatList = id;
                    SavePreferences();
                    RenderSourceTree();
                    if (_sourceTreeHost is not null)
                        Motion.Enter(_sourceTreeHost, fromY: 8);
                };
                menu.Items.Add(entry);
            }
        };
        button.Flyout = menu;
        return button;
    }

    private void UpdateChatListPicker()
    {
        if (_chatListButton is not { } button)
            return;
        // A search looks through all chats, so the choice has no meaning meanwhile.
        var isShown = _sourceTree is not null && string.IsNullOrWhiteSpace(_sourceFilterBox?.Text);
        button.Visibility = isShown ? Visibility.Visible : Visibility.Collapsed;
        if (!isShown)
            return;
        var savedId = _telegramService?.SavedMessagesChatId ?? 0;
        var id = ChatLists.Choose(_sourceTree!, _chatList, savedId);
        var (glyph, name) = ChatListLabel(id);
        var count = ChatLists.Pick(_sourceTree!, id, savedId).Count.ToString();
        var row = new Grid { ColumnSpacing = 8 };
        foreach (var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        var parts = new FrameworkElement[]
        {
            Icon(glyph, 14, ThemeBrush("AccentBrush")),
            new TextBlock { Text = name, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center },
            new TextBlock { Text = count, FontSize = 12, Foreground = ThemeBrush("MutedBrush"), VerticalAlignment = VerticalAlignment.Center },
            Icon("\uE70D", 10, ThemeBrush("MutedBrush"))
        };
        for (var i = 0; i < parts.Length; i++)
        {
            Grid.SetColumn(parts[i], i);
            row.Children.Add(parts[i]);
        }
        button.Content = row;
        AutomationProperties.SetName(button, Tr($"Список чатов: {name}"));
    }

    private TelegramChatFolder? FolderOf(string listId) => _sourceTree?.Folders.FirstOrDefault(f => ChatLists.OfFolder(f.Id) == listId);

    private (string Glyph, string Name) ChatListLabel(string id) => id switch
    {
        ChatLists.Channels => ("\uE789", Tr("Каналы")),
        ChatLists.Groups => ("\uE716", Tr("Группы и форумы")),
        ChatLists.Private => ("\uE77B", Tr("Личные чаты и боты")),
        ChatLists.Archive => ("\uE7B8", Tr("Архив")),
        _ when FolderOf(id) is { } folder => (FolderIcons.Choose(folder.IconName, folder.Title, folder.IncludedChatIds.Select(ChatById).OfType<TelegramChat>()
            .Select(c => c.IsBot ? "Bots" : c.Category == ChatCategory.Channel ? "Channels" : c.Category == ChatCategory.PrivateOrBot ? "Private" : "Groups")), folder.Title),
        ChatLists.All => ("\uE8BD", Tr("Все чаты")),
        _ => ("\uE8B7", Tr("Папка")) // Deleted in Telegram meanwhile.
    };

    // ---- The archive can be taken off the list

    private MenuFlyout BuildArchiveMenu()
    {
        var hide = new MenuFlyoutItem { Text = Tr("Скрыть «Архив»"), Icon = Icon("\uED1A", 14) };
        ToolTipService.SetToolTip(hide, Tr("Вернуть можно в настройках"));
        hide.Click += (_, _) =>
        {
            ShowArchive(false);
            _status.Text = Tr("«Архив» скрыт. Вернуть его можно в настройках.");
        };
        return new MenuFlyout { Items = { hide } };
    }

    private void ShowArchive(bool isShown)
    {
        _showsArchive = isShown;
        SavePreferences();
        RenderSourceTree();
    }

    private Border BuildSidebarCard()
    {
        var panel = new StackPanel { Spacing = 14 };
        panel.Children.Add(new TextBlock { Text = Tr("Боковая панель"), FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        var archive = new ToggleSwitch { Header = Tr("Показывать «Архив»"), IsOn = _showsArchive, OnContent = Tr("Да"), OffContent = Tr("Нет") };
        AutomationProperties.SetName(archive, Tr("Показывать «Архив»"));
        archive.Toggled += (_, _) => ShowArchive(archive.IsOn);
        panel.Children.Add(archive);
        panel.Children.Add(new TextBlock
        {
            Text = Tr("Поиск находит чаты из архива, даже когда он скрыт. Если архив пуст, пункта в списке нет."),
            FontSize = 13,
            Foreground = ThemeBrush("MutedBrush"),
            TextWrapping = TextWrapping.Wrap
        });
        var card = Card();
        card.Child = panel;
        return card;
    }

    private TelegramChat? ChatById(long id) => _sourceTree?.AllChatsById.GetValueOrDefault(id);
}
