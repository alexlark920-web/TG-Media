using System.Collections.Concurrent;
using System.Text.Json;

namespace TExplorer;

// Reactions under posts that are on the screen or were.
internal sealed partial class TelegramService
{
    private readonly ConcurrentDictionary<(long ChatId, long Id), IReadOnlyList<PostReaction>> _reactionsOf = new();

    public event Action<long, long>? ReactionsChanged;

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
