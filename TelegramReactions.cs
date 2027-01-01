using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TExplorer;

// Reactions under posts that are on the screen or were.
internal sealed partial class TelegramService
{
    private readonly ConcurrentDictionary<(long ChatId, long Id), IReadOnlyList<PostReaction>> _reactionsOf = new();
    private readonly ConcurrentDictionary<long, ReactionsInChat> _reactionsInChat = new();
    private readonly ConcurrentDictionary<long, bool> _isChatInfoLoaded = new();
    private readonly ConcurrentDictionary<long, Task<ReactionsInChat>> _chatInfoLoads = new();
    private readonly SemaphoreSlim _chatInfoGate = new(2); // TDLib sends such requests at once, without a pause of its own.

    public event Action<long, long>? ReactionsChanged;

    /// <summary>What a chat allows has become known or changed.</summary>
    public event Action<long>? ChatReactionsChanged;

    public ReactionsInChat ReactionsIn(long chatId) => _reactionsInChat.GetValueOrDefault(chatId);

    private void HandleReactionUpdate(string? type, JsonElement root)
    {
        if (type == "updateChatAvailableReactions" && root.TryGetProperty("available_reactions", out var available))
            NoteChatReactions(root.GetProperty("chat_id").GetInt64(), available);
    }

    private void NoteChatReactions(long chatId, JsonElement available)
    {
        var state = Reactions.StateOf(available, _isChatInfoLoaded.ContainsKey(chatId));
        if (_reactionsInChat.TryGetValue(chatId, out var before) && before == state)
            return;
        _reactionsInChat[chatId] = state;
        ChatReactionsChanged?.Invoke(chatId);
    }

    /// <summary>
    /// For a channel from the newsfeed TDLib loads what it allows in the background, one chat in 2 seconds after all the others.
    /// Until then it hides the reactions of posts and offers none. This asks for the full info at once and reads the posts again.
    /// </summary>
    /// <exception cref="InvalidOperationException">Telegram did not tell.</exception>
    public Task<ReactionsInChat> LoadReactionsInChatAsync(long chatId)
    {
        if (ReactionsIn(chatId) is not ReactionsInChat.Unknown and var known)
            return Task.FromResult(known);
        return _chatInfoLoads.GetOrAdd(chatId, LoadReactionsInChatNowAsync);
    }

    private async Task<ReactionsInChat> LoadReactionsInChatNowAsync(long chatId)
    {
        await Task.Yield(); // Lets GetOrAdd keep the task before it can end.
        try
        {
            await _chatInfoGate.WaitAsync(_lifetime.Token).ConfigureAwait(false);
            try
            {
                using (var chat = await AskForReactionsAsync("getChat", new JsonObject { ["chat_id"] = chatId }).ConfigureAwait(false))
                {
                    if (Reactions.BuildGetFullInfo(chat.RootElement) is (var method, var request))
                    {
                        using (await AskForReactionsAsync(method, request).ConfigureAwait(false))
                        {
                        }
                    }
                }
                _isChatInfoLoaded[chatId] = true;
                using var loaded = await AskForReactionsAsync("getChat", new JsonObject { ["chat_id"] = chatId }).ConfigureAwait(false);
                NoteChatReactions(chatId, loaded.RootElement.TryGetProperty("available_reactions", out var available) ? available : default);
            }
            finally
            {
                _chatInfoGate.Release();
            }
            if (ReactionsIn(chatId) == ReactionsInChat.On)
                await ReadReactionsAgainAsync(chatId).ConfigureAwait(false);
            return ReactionsIn(chatId);
        }
        finally
        {
            _chatInfoLoads.TryRemove(chatId, out _);
        }
    }

    /// <summary>Posts read before the chat was known came without their reactions.</summary>
    private async Task ReadReactionsAgainAsync(long chatId)
    {
        var ids = _reactionsOf.Keys.Where(k => k.ChatId == chatId).Select(k => k.Id).OrderDescending().Take(100).ToList();
        if (ids.Count == 0)
            return;
        using var answer = await AskForReactionsAsync("getMessages", Reactions.BuildGetMessages(chatId, ids)).ConfigureAwait(false);
        foreach (var message in ListOf(answer.RootElement, "messages").Where(m => m.ValueKind == JsonValueKind.Object))
            NoteReactions(chatId, message.GetProperty("id").GetInt64(), message, isNews: false);
    }

    private async Task<JsonDocument> AskForReactionsAsync(string method, JsonObject request)
    {
        var answer = JsonDocument.Parse(await SendTdlibAsync(method, request, _lifetime.Token).ConfigureAwait(false));
        if (!IsError(answer.RootElement, out _))
            return answer;
        answer.Dispose();
        throw new InvalidOperationException(Tr("Не удалось узнать, какие реакции здесь можно поставить. Попробуйте ещё раз."));
    }

    public IReadOnlyList<PostReaction> ReactionsOf(long chatId, long messageId) => _reactionsOf.GetValueOrDefault((chatId, messageId)) ?? [];

    /// <param name="isNews">An update: matters only for a post that was loaded, channels get them all the time.</param>
    private void NoteReactions(long chatId, long messageId, JsonElement owner, bool isNews)
    {
        if (chatId == SavedMessagesChatId || isNews && !_reactionsOf.ContainsKey((chatId, messageId)))
            return;
        SetReactions(chatId, messageId, Reactions.ReadOf(owner));
    }

    private void SetReactions(long chatId, long messageId, IReadOnlyList<PostReaction> reactions)
    {
        var before = ReactionsOf(chatId, messageId);
        _reactionsOf[(chatId, messageId)] = reactions;
        if (!reactions.SequenceEqual(before))
            ReactionsChanged?.Invoke(chatId, messageId);
    }

    public async Task<(IReadOnlyList<SavedTag> Tags, string Reason)> GetAvailableReactionsAsync(long chatId, long messageId, CancellationToken cancellationToken)
    {
        using var answer = await AskForTagsAsync("getMessageAvailableReactions", Reactions.BuildGetAvailable(chatId, messageId), cancellationToken).ConfigureAwait(false);
        return Reactions.ReadAvailable(answer.RootElement, IsPremium);
    }

    /// <summary>Others see it. Only ever called for a click on a reaction.</summary>
    public async Task SetReactionAsync(long chatId, long messageId, SavedTag tag, bool isOn, CancellationToken cancellationToken)
    {
        var (method, request) = Reactions.BuildSet(chatId, messageId, tag, isOn);
        using (await AskForTagsAsync(method, request, cancellationToken).ConfigureAwait(false))
        {
        }
        // The update says the same, but it may not come for a channel the user has not joined.
        SetReactions(chatId, messageId, Reactions.With(ReactionsOf(chatId, messageId), tag, isOn));
    }
}
