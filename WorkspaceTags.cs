using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;

namespace TExplorer;

// Tags of Saved Messages: above the menu of a file, on the files, and as a filter.
public sealed partial class MainWindow
{
    private const int TagsInRow = 7;
    private const int TagsOnFile = 3;

    private IReadOnlyList<SavedTagUse> _usedTags = [];
    private Action? _onUsedTags; // The filter of the open page.
    private readonly List<WeakReference<Border>> _tagMarks = []; // As with "+": the rows of a list come and go.
    private static readonly FontFamily EmojiFont = new("Segoe UI Emoji");

    private bool IsSaved(TelegramMediaItem item) => item.ChatId != 0 && item.ChatId == _telegramService?.SavedMessagesChatId;

    private void ForgetTags()
    {
        _usedTags = [];
        _tagMarks.Clear();
    }

    private void OnUsedTags(IReadOnlyList<SavedTagUse> tags) => DispatcherQueue.TryEnqueue(async () =>
    {
        _usedTags = tags;
        await LoadNamesAsync(tags.Select(t => t.Tag));
        if (_usedTags != tags)
            return; // A later list has come.
        _onUsedTags?.Invoke();
    });

    private void OnTagsChanged(long messageId) => DispatcherQueue.TryEnqueue(() =>
    {
        _tagMarks.RemoveAll(m => !m.TryGetTarget(out _));
        foreach (var reference in _tagMarks)
        {
            if (reference.TryGetTarget(out var marks) && marks.Tag is long[] messages && messages.Contains(messageId))
                ShowTagMarks(marks);
        }
    });

    private async Task LoadUsedTagsAsync(CancellationToken ct)
    {
        try
        {
            if (_telegramService is { IsReady: true, IsOffline: false, IsPremium: true } service)
                await service.LoadUsedTagsAsync(ct);
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or TimeoutException)
        {
            // The filter stays as it is.
        }
    }

    // ---- One tag

    /// <summary>Custom emoji are named by the usual ones they stand for.</summary>
    private Task LoadNamesAsync(IEnumerable<SavedTag> tags) => _telegramService is { } service
        ? Task.WhenAll(tags.Where(t => t.CustomId.Length > 0).Select(t => service.GetTagPictureAsync(t.CustomId)))
        : Task.CompletedTask;

    private string NameOf(SavedTag tag)
    {
        var label = _usedTags.FirstOrDefault(u => u.Tag == tag)?.Label ?? "";
        var sign = tag.Emoji.Length > 0 ? tag.Emoji : _telegramService?.KnownEmoji(tag.CustomId) ?? "";
        if (sign.Length == 0)
            sign = Tr("свой значок");
        return label.Length > 0 ? $"{sign} {label}" : sign;
    }

    private FrameworkElement BuildTagSign(SavedTag tag, double size)
    {
        var text = new TextBlock { Text = tag.Emoji, FontFamily = EmojiFont, FontSize = size, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAccessibilityView(text, AccessibilityView.Raw); // The name stands on what holds it.
        if (tag.CustomId.Length == 0)
            return text;
        var host = new Grid { MinWidth = size * 1.3, Height = size * 1.3, Children = { text } };
        _ = LoadAsync();
        return host;

        async Task LoadAsync()
        {
            if (_telegramService is not { } service)
                return;
            var (emoji, fileId) = await service.GetTagPictureAsync(tag.CustomId);
            text.Text = emoji.Length > 0 ? emoji : "⭐";
            if (fileId == 0)
                return;
            try
            {
                if (!_thumbFilePathCache.TryGetValue(fileId, out var path) || !File.Exists(path))
                    _thumbFilePathCache[fileId] = path = await service.DownloadFileAsync(fileId, null, _workspaceLifetime.Token, priority: 10);
                var picture = new Image { Source = new BitmapImage(new Uri(path)), Width = size * 1.3, Height = size * 1.3 };
                picture.ImageOpened += (_, _) => text.Visibility = Visibility.Collapsed;
                host.Children.Add(picture);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or OperationCanceledException or TimeoutException or UriFormatException)
            {
                // The usual emoji stays.
            }
        }
    }

    // ---- On files

    /// <summary>The tags of these files. Changes by itself; takes no room without tags.</summary>
    /// <param name="onPicture">Gets a background, to be seen on any picture.</param>
    private Border BuildTagMarks(IEnumerable<TelegramMediaItem> items, bool onPicture = false)
    {
        var marks = new Border { Tag = items.Where(IsSaved).Select(i => i.MessageId).Distinct().ToArray(), VerticalAlignment = VerticalAlignment.Center };
        if (onPicture)
        {
            marks.Background = ThemeBrush("CardBrush");
            marks.CornerRadius = new CornerRadius(11);
            marks.Height = 22;
            marks.Padding = new Thickness(6, 0, 6, 0);
            marks.Margin = new Thickness(6);
        }
        ShowTagMarks(marks);
        if (((long[])marks.Tag).Length > 0)
            _tagMarks.Add(new(marks));
        return marks;
    }

    private void ShowTagMarks(Border marks)
    {
        var tags = ((long[])marks.Tag).SelectMany(m => _telegramService?.TagsOf(m) ?? []).Distinct().ToList();
        marks.Visibility = tags.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (tags.Count == 0)
        {
            marks.Child = null;
            return;
        }
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        foreach (var tag in tags.Take(TagsOnFile))
            row.Children.Add(BuildTagSign(tag, 12));
        if (tags.Count > TagsOnFile)
            row.Children.Add(new TextBlock { Text = $"+{tags.Count - TagsOnFile}", FontSize = 11, Foreground = ThemeBrush("MutedBrush"), VerticalAlignment = VerticalAlignment.Center });
        marks.Child = row;
        _ = NameAsync();

        async Task NameAsync()
        {
            await LoadNamesAsync(tags);
            if (marks.Child != row)
                return; // The tags have changed meanwhile.
            var names = Tr($"Метки: {string.Join(", ", tags.Select(NameOf))}");
            AutomationProperties.SetName(marks, names);
            ToolTipService.SetToolTip(marks, names);
        }
    }

    // ---- Above the menu of a file

    private static readonly Lazy<ControlTemplate> TagRowTemplate = new(() => (ControlTemplate)XamlReader.Load(
        "<ControlTemplate TargetType='MenuFlyoutItem' xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><Grid Background='Transparent'><ContentPresenter Content='{TemplateBinding Tag}'/></Grid></ControlTemplate>"));

    private void AddTagRow(MenuFlyout menu, FilePage page, TelegramMediaItem item)
    {
        if (!IsSaved(item) || _telegramService is not { IsReady: true, IsOffline: false, IsPremium: true } service)
            return;
        // The height is there from the start: the items below must not move under the pointer.
        var row = new StackPanel { Orientation = Orientation.Horizontal, Height = 36, Spacing = 2 };
        menu.Items.Add(new MenuFlyoutItem { Template = TagRowTemplate.Value, Tag = row, IsTabStop = false, Margin = new Thickness(6, 2, 6, 2) });
        var all = new MenuFlyoutItem { Text = Tr("Все метки…"), IsEnabled = false };
        menu.Items.Add(all);
        menu.Items.Add(new MenuFlyoutSeparator());
        IReadOnlyList<SavedTag> available = [];
        var at = new Point();
        row.Loaded += (_, _) =>
        {
            if (menu.Target?.XamlRoot is not null)
                at = row.TransformToVisual(menu.Target).TransformPoint(new Point());
        };
        all.Click += (_, _) => ShowAllTags(menu.Target, at, page, item, available);
        _ = FillAsync();

        async Task FillAsync()
        {
            try
            {
                available = await service.GetAvailableTagsAsync(item.MessageId, _workspaceLifetime.Token);
            }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or TimeoutException)
            {
            }
            if (available.Count == 0)
            {
                row.Children.Add(new TextBlock { Text = Tr("Telegram сейчас не даёт поставить метку"), FontSize = 12, Foreground = ThemeBrush("MutedBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) });
                return;
            }
            all.IsEnabled = true;
            var few = SavedTags.Row(service.TagsOf(item.MessageId), _usedTags, available, TagsInRow);
            await LoadNamesAsync(few);
            foreach (var tag in few)
                row.Children.Add(BuildTagButton(page, item, tag, menu.Hide));
        }
    }

    private void ShowAllTags(FrameworkElement? target, Point at, FilePage page, TelegramMediaItem item, IReadOnlyList<SavedTag> available)
    {
        if (target?.XamlRoot is null || _telegramService is not { } service)
            return;
        var tags = new FlowPanel { Spacing = 2 };
        var flyout = new Flyout
        {
            Content = new ScrollViewer { Content = tags, Width = 8 * 38 + 12, MaxHeight = 300, HorizontalScrollMode = ScrollMode.Disabled, Padding = new Thickness(0, 0, 12, 0) }
        };
        foreach (var tag in SavedTags.Row(service.TagsOf(item.MessageId), _usedTags, available, int.MaxValue))
            tags.Children.Add(BuildTagButton(page, item, tag, flyout.Hide));
        flyout.ShowAt(target, new FlyoutShowOptions { Position = at, Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft }); // Where the menu was.
    }

    private Button BuildTagButton(FilePage page, TelegramMediaItem item, SavedTag tag, Action close)
    {
        var isOn = _telegramService?.TagsOf(item.MessageId).Contains(tag) == true;
        var button = Quiet(new Button
        {
            Content = BuildTagSign(tag, 18),
            Width = 36,
            Height = 36,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(18),
            BorderThickness = new Thickness(isOn ? 1 : 0),
            BorderBrush = ThemeBrush("AccentBrush")
        });
        if (isOn)
            button.Background = ThemeBrush("AccentSubtleBrush");
        var name = isOn ? Tr($"Снять метку {NameOf(tag)}") : Tr($"Поставить метку {NameOf(tag)}");
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
        button.Click += (_, _) =>
        {
            close();
            _ = SetTagAsync(page, item, tag, !isOn);
        };
        return button;
    }

    private async Task SetTagAsync(FilePage page, TelegramMediaItem item, SavedTag tag, bool isOn)
    {
        if (!IsSaved(item) || _telegramService is not { IsReady: true } service)
            return;
        try
        {
            await service.SetTagAsync(item.MessageId, tag, isOn, _workspaceLifetime.Token);
            page.Info.Text = isOn ? Tr($"Метка {NameOf(tag)} поставлена.") : Tr($"Метка {NameOf(tag)} снята.");
            await LoadUsedTagsAsync(_workspaceLifetime.Token);
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or TimeoutException)
        {
            page.Info.Text = service.IsOffline ? Tr("Нет связи с Telegram.") : isOn ? Tr("Не удалось поставить метку.") : Tr("Не удалось снять метку.");
        }
    }

    // ---- The filter

    /// <summary>A line of the tags the user has. A second click on the chosen one shows everything again.</summary>
    private FrameworkElement BuildTagFilter(Func<SavedTag?> chosen, Action<SavedTag?> choose)
    {
        var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var host = new ScrollViewer
        {
            Content = chips,
            HorizontalScrollMode = ScrollMode.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, 8, 0, 0)
        };
        AutomationProperties.SetName(host, Tr("Фильтр по меткам"));
        void Show()
        {
            chips.Children.Clear();
            var current = chosen();
            var tags = _usedTags.ToList();
            if (current is not null && tags.All(t => t.Tag != current))
                tags.Insert(0, new SavedTagUse(current, "", 0)); // Its last file has lost it: there must be a way back.
            host.Visibility = tags.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var (tag, label, count) in tags)
            {
                var chip = BuildToggleChip("", "");
                chip.Height = 30;
                chip.CornerRadius = new CornerRadius(15);
                chip.Padding = new Thickness(10, 0, 12, 0);
                chip.IsChecked = tag == current;
                var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { BuildTagSign(tag, 13) } };
                if (label.Length > 0)
                    content.Children.Add(new TextBlock { Text = label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
                content.Children.Add(new TextBlock { Text = $"{count}", FontSize = 12, Opacity = 0.65, VerticalAlignment = VerticalAlignment.Center });
                chip.Content = content;
                var name = Tr($"Метка {NameOf(tag)}, сообщений: {count}");
                AutomationProperties.SetName(chip, name);
                ToolTipService.SetToolTip(chip, name);
                chip.Click += (_, _) =>
                {
                    choose(tag == chosen() ? null : tag);
                    foreach (var other in chips.Children.OfType<ToggleButton>())
                        other.IsChecked = other == chip && chosen() is not null;
                };
                chips.Children.Add(chip);
            }
        }
        _onUsedTags = Show;
        Show();
        return host;
    }
}
