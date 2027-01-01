using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;

namespace TExplorer;

// Reactions under posts. Others see them, so they are set only by a click on a reaction, one post at a time.
public sealed partial class MainWindow
{
    private static readonly TimeSpan UndoTime = TimeSpan.FromSeconds(10);
    private readonly List<WeakReference<FlowPanel>> _reactionRows = []; // As with tags: posts come and go while scrolling.

    private sealed record ReactionRow(long ChatId, long MessageId, TextBlock Info);

    private void OnReactionsChanged(long chatId, long messageId) => DispatcherQueue.TryEnqueue(() =>
    {
        _reactionRows.RemoveAll(r => !r.TryGetTarget(out _));
        foreach (var reference in _reactionRows)
        {
            if (reference.TryGetTarget(out var row) && row.Tag is ReactionRow post && post.ChatId == chatId && post.MessageId == messageId)
                FillReactions(row, post);
        }
    });

    private void OnChatReactionsChanged(long chatId) => DispatcherQueue.TryEnqueue(() =>
    {
        _reactionRows.RemoveAll(r => !r.TryGetTarget(out _));
        foreach (var reference in _reactionRows)
        {
            if (reference.TryGetTarget(out var row) && row.Tag is ReactionRow post && post.ChatId == chatId)
                FillReactions(row, post);
        }
    });

    private FlowPanel BuildReactions(long chatId, long messageId, TextBlock info)
    {
        var row = new FlowPanel { Spacing = 6, Tag = new ReactionRow(chatId, messageId, info) };
        FillReactions(row, (ReactionRow)row.Tag);
        _reactionRows.Add(new(row));
        if (_telegramService is { } service && service.ReactionsIn(chatId) == ReactionsInChat.Unknown)
            _ = LoadReactionsInChatQuietlyAsync(service, chatId);
        return row;
    }

    /// <summary>The post is on the screen: its reactions come when the chat is known. A failure is told only on a click.</summary>
    private static async Task LoadReactionsInChatQuietlyAsync(TelegramService service, long chatId)
    {
        try
        {
            await service.LoadReactionsInChatAsync(chatId);
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or TimeoutException)
        {
        }
    }

    private void FillReactions(FlowPanel row, ReactionRow post)
    {
        row.Children.Clear();
        if (_telegramService is not { } service)
            return;
        // Nothing to show or to put where the chat allows no reactions.
        row.Visibility = service.ReactionsIn(post.ChatId) == ReactionsInChat.Off ? Visibility.Collapsed : Visibility.Visible;
        if (row.Visibility == Visibility.Collapsed)
            return;
        foreach (var reaction in service.ReactionsOf(post.ChatId, post.MessageId))
            row.Children.Add(BuildReaction(post, reaction));
        var add = ReactionPill(Icon("\uE76E", 15, ThemeBrush("MutedBrush")));
        AutomationProperties.SetName(add, Tr("Поставить реакцию"));
        ToolTipService.SetToolTip(add, Tr("Поставить реакцию"));
        add.Click += (_, _) => _ = ChooseReactionAsync(add, post);
        row.Children.Add(add);
    }

    private Button ReactionPill(UIElement content) => new()
    {
        Content = content,
        Height = 30,
        MinWidth = 38,
        Padding = new Thickness(10, 0, 10, 0),
        CornerRadius = new CornerRadius(15),
        BorderThickness = new Thickness(0),
        Background = ThemeBrush("SubtleBrush")
    };

    private FrameworkElement BuildReaction(ReactionRow post, PostReaction reaction)
    {
        var count = new TextBlock { Text = Reactions.Short(reaction.Count), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { BuildTagSign(reaction.Tag ?? new("⭐"), 14), count } };
        var pill = ReactionPill(content);
        if (reaction.Tag is not { } tag)
        {
            pill.IsEnabled = false; // A paid one costs Telegram Stars; that is left to Telegram.
            AutomationProperties.SetName(pill, Tr($"Платная реакция: {reaction.Count}"));
            return pill;
        }
        SetHover(pill, reaction.IsChosen ? "AccentStrongBgBrush" : "SubtleHoverBrush");
        if (reaction.IsChosen)
        {
            pill.Background = ThemeBrush("AccentSubtleBrush");
            pill.BorderBrush = ThemeBrush("AccentBrush");
            pill.BorderThickness = new Thickness(1);
            count.Foreground = ThemeBrush("AccentBrush");
        }
        void Name()
        {
            var name = reaction.IsChosen ? Tr($"Снять реакцию {NameOf(tag)}, всего {reaction.Count}") : Tr($"Поставить реакцию {NameOf(tag)}, всего {reaction.Count}");
            AutomationProperties.SetName(pill, name);
            ToolTipService.SetToolTip(pill, name);
        }
        Name();
        if (tag.CustomId.Length > 0)
            _ = NameLaterAsync();
        async Task NameLaterAsync()
        {
            await LoadNamesAsync([tag]);
            Name();
        }
        pill.Click += (_, _) => _ = SetReactionAsync(post, tag, !reaction.IsChosen);
        return pill;
    }

    private string WhoSeesReactions(long chatId) => FindChat(chatId) switch
    {
        { Category: ChatCategory.GroupOrForum } => Tr("Участники увидят, кто поставил реакцию."),
        { Category: ChatCategory.PrivateOrBot } chat => Tr($"Реакцию увидит {chat.Title}."),
        _ => Tr("Подписчики увидят только число реакций.")
    };

    private async Task ChooseReactionAsync(Button owner, ReactionRow post)
    {
        if (_telegramService is not { IsReady: true } service)
            return;
        var note = new TextBlock { Text = Tr("Загружаем…"), FontSize = 12, Foreground = ThemeBrush("MutedBrush"), TextWrapping = TextWrapping.Wrap };
        var signs = new FlowPanel { Spacing = 2 };
        var panel = new StackPanel
        {
            Spacing = 8,
            Width = 8 * 38,
            Children = { new ScrollViewer { Content = signs, MaxHeight = 232, HorizontalScrollMode = ScrollMode.Disabled }, note }
        };
        var flyout = new Flyout { Content = panel };
        flyout.ShowAt(owner, new FlyoutShowOptions { Placement = FlyoutPlacementMode.TopEdgeAlignedLeft });
        try
        {
            ReactionsInChat inChat;
            try
            {
                inChat = await service.LoadReactionsInChatAsync(post.ChatId);
            }
            catch (InvalidOperationException) when (!service.IsOffline)
            {
                note.Text = Tr("Не удалось узнать, какие реакции здесь можно поставить. Попробуйте ещё раз.");
                return;
            }
            if (inChat == ReactionsInChat.Off)
            {
                note.Text = Tr("В этом чате реакции выключены.");
                return;
            }
            var (tags, reason) = await service.GetAvailableReactionsAsync(post.ChatId, post.MessageId, _workspaceLifetime.Token);
            var mine = service.ReactionsOf(post.ChatId, post.MessageId).Where(r => r.IsChosen).Select(r => r.Tag).ToHashSet();
            await LoadNamesAsync(tags);
            foreach (var tag in tags)
            {
                var isOn = mine.Contains(tag);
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
                var name = isOn ? Tr($"Снять реакцию {NameOf(tag)}") : Tr($"Поставить реакцию {NameOf(tag)}");
                AutomationProperties.SetName(button, name);
                ToolTipService.SetToolTip(button, name);
                button.Click += (_, _) =>
                {
                    flyout.Hide();
                    _ = SetReactionAsync(post, tag, !isOn);
                };
                signs.Children.Add(button);
            }
            note.Text = reason.Length > 0 ? reason : WhoSeesReactions(post.ChatId);
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or TimeoutException)
        {
            note.Text = service.IsOffline ? Tr("Нет связи с Telegram.") : Tr("Telegram сейчас не даёт поставить реакцию.");
        }
    }

    private async Task SetReactionAsync(ReactionRow post, SavedTag tag, bool isOn)
    {
        if (_telegramService is not { IsReady: true } service)
            return;
        var before = service.ReactionsOf(post.ChatId, post.MessageId).Where(r => r.IsChosen).Select(r => r.Tag!).ToList();
        try
        {
            await service.SetReactionAsync(post.ChatId, post.MessageId, tag, isOn, _workspaceLifetime.Token);
            SayWithUndo(post.Info, isOn ? Tr($"Реакция {NameOf(tag)} поставлена.") : Tr($"Реакция {NameOf(tag)} снята."), UndoAsync);
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or TimeoutException)
        {
            post.Info.Text = service.IsOffline ? Tr("Нет связи с Telegram.") : isOn ? Tr("Не удалось поставить реакцию.") : Tr("Не удалось снять реакцию.");
        }

        async Task UndoAsync()
        {
            try
            {
                await service.SetReactionAsync(post.ChatId, post.MessageId, tag, !isOn, _workspaceLifetime.Token);
                // Telegram takes off an old one of the user's when there are too many.
                var left = service.ReactionsOf(post.ChatId, post.MessageId).Where(r => r.IsChosen).Select(r => r.Tag!).ToHashSet();
                foreach (var lost in before.Where(t => !left.Contains(t)))
                    await service.SetReactionAsync(post.ChatId, post.MessageId, lost, true, _workspaceLifetime.Token);
                post.Info.Text = Tr("Реакция возвращена, как была.");
            }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or TimeoutException)
            {
                post.Info.Text = service.IsOffline ? Tr("Нет связи с Telegram.") : Tr("Не удалось отменить.");
            }
        }
    }

    /// <summary>A line of the page with a link that takes the action back. The link goes after a while or with the next text.</summary>
    private void SayWithUndo(TextBlock info, string text, Func<Task> undo)
    {
        var link = new Hyperlink { UnderlineStyle = UnderlineStyle.None, Foreground = ThemeBrush("AccentBrush"), Inlines = { new Run { Text = Tr("Отменить") } } };
        info.Text = string.Empty;
        info.Inlines.Clear();
        info.Inlines.Add(new Run { Text = text + "  " });
        info.Inlines.Add(link);
        link.Click += (_, _) =>
        {
            info.Inlines.Remove(link);
            _ = undo();
        };
        var timer = DispatcherQueue.CreateTimer();
        (timer.Interval, timer.IsRepeating) = (UndoTime, false);
        timer.Tick += (_, _) => info.Inlines.Remove(link);
        timer.Start();
    }
}
