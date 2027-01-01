using System.Text.Json;
using System.Text.Json.Nodes;

namespace TExplorer;

/// <param name="Tag">Null for the paid star, which the app only shows.</param>
internal sealed record PostReaction(SavedTag? Tag, int Count, bool IsChosen);

/// <summary>What a chat allows. TDLib knows it for a group or channel only after its full info, so an empty list may mean "not known yet".</summary>
internal enum ReactionsInChat
{
    Unknown,
    On,
    Off
}

/// <summary>Reactions under posts. In Saved Messages the same things are tags, see <see cref="SavedTags"/>.</summary>
internal static class Reactions
{
    /// <param name="owner">A message, or an update about one: both have <c>interaction_info</c>.</param>
    public static IReadOnlyList<PostReaction> ReadOf(JsonElement owner)
    {
        if (!owner.TryGetProperty("interaction_info", out var info) || info.ValueKind != JsonValueKind.Object ||
            !info.TryGetProperty("reactions", out var reactions) || reactions.ValueKind != JsonValueKind.Object ||
            reactions.TryGetProperty("are_tags", out var areTags) && areTags.ValueKind == JsonValueKind.True ||
            !reactions.TryGetProperty("reactions", out var list) || list.ValueKind != JsonValueKind.Array)
            return [];
        var read = new List<PostReaction>();
        foreach (var reaction in list.EnumerateArray())
        {
            var tag = SavedTags.ReadType(reaction);
            var isPaid = reaction.TryGetProperty("type", out var type) && type.TryGetProperty("@type", out var name) && name.GetString() == "reactionTypePaid";
            if (tag is not null || isPaid)
                read.Add(new(tag, reaction.GetProperty("total_count").GetInt32(), reaction.TryGetProperty("is_chosen", out var isChosen) && isChosen.ValueKind == JsonValueKind.True));
        }
        return read;
    }

    public static JsonObject BuildGetAvailable(long chatId, long messageId) => new() { ["chat_id"] = chatId, ["message_id"] = messageId, ["row_size"] = 8 };

    public static JsonObject BuildGetMessages(long chatId, IEnumerable<long> messageIds) => new()
    {
        ["chat_id"] = chatId,
        ["message_ids"] = new JsonArray(messageIds.Select(id => (JsonNode)id).ToArray())
    };

    /// <summary>The request that makes TDLib load what reactions the chat allows: the full info of its group or channel.</summary>
    /// <param name="chat">A <c>chat</c>.</param>
    /// <returns>Null for a chat whose reactions are always known, as with a user.</returns>
    public static (string Method, JsonObject Request)? BuildGetFullInfo(JsonElement chat)
    {
        if (!chat.TryGetProperty("type", out var type) || !type.TryGetProperty("@type", out var name))
            return null;
        return name.GetString() switch
        {
            "chatTypeSupergroup" when type.TryGetProperty("supergroup_id", out var id) => ("getSupergroupFullInfo", new JsonObject { ["supergroup_id"] = id.GetInt64() }),
            "chatTypeBasicGroup" when type.TryGetProperty("basic_group_id", out var id) => ("getBasicGroupFullInfo", new JsonObject { ["basic_group_id"] = id.GetInt64() }),
            _ => null
        };
    }

    /// <param name="available">A <c>ChatAvailableReactions</c>.</param>
    /// <param name="isLoaded">Whether the full info of the chat was loaded: before it TDLib gives an empty list for every channel.</param>
    public static ReactionsInChat StateOf(JsonElement available, bool isLoaded)
    {
        var hasAny = available.ValueKind == JsonValueKind.Object && available.TryGetProperty("@type", out var type) && type.GetString() switch
        {
            "chatAvailableReactionsAll" => true,
            "chatAvailableReactionsSome" => available.TryGetProperty("reactions", out var list) && list.ValueKind == JsonValueKind.Array && list.GetArrayLength() > 0,
            _ => false
        };
        return hasAny ? ReactionsInChat.On : isLoaded ? ReactionsInChat.Off : ReactionsInChat.Unknown;
    }

    public static (string Method, JsonObject Request) BuildSet(long chatId, long messageId, SavedTag tag, bool isOn)
    {
        var (method, request) = SavedTags.BuildSet(chatId, messageId, tag, isOn);
        if (isOn)
            request["update_recent_reactions"] = true;
        return (method, request);
    }

    /// <summary>What can be put on the post, and why nothing can when Telegram tells.</summary>
    public static (IReadOnlyList<SavedTag> Tags, string Reason) ReadAvailable(JsonElement answer, bool isPremium)
    {
        var tags = new[] { "top_reactions", "recent_reactions", "popular_reactions" }
            .SelectMany(name => answer.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray() : default)
            .Where(r => isPremium || !r.TryGetProperty("needs_premium", out var premium) || premium.ValueKind != JsonValueKind.True)
            .Select(r => SavedTags.ReadType(r)).OfType<SavedTag>().Distinct().ToList();
        var reason = answer.TryGetProperty("unavailability_reason", out var why) && why.ValueKind == JsonValueKind.Object ? why.GetProperty("@type").GetString() : null;
        return (reason is null ? tags : [], reason switch
        {
            "reactionUnavailabilityReasonGuest" => Tr("Реакции здесь ставят только участники."),
            "reactionUnavailabilityReasonAnonymousAdministrator" => Tr("Анонимный администратор не может ставить реакции."),
            null when tags.Count > 0 => "",
            // TDLib gives nothing without a reason also while the chat's reactions are not loaded, see ReactionsInChat.
            null => Tr("Сейчас сюда нельзя поставить новую реакцию."),
            _ => Tr("В этом чате вам нельзя ставить реакции.")
        });
    }

    /// <summary>The list as it is after the click, until Telegram tells the real one.</summary>
    public static IReadOnlyList<PostReaction> With(IReadOnlyList<PostReaction> reactions, SavedTag tag, bool isOn)
    {
        var at = reactions.ToList().FindIndex(r => r.Tag == tag);
        if (at < 0)
            return isOn ? [.. reactions, new(tag, 1, true)] : reactions;
        if (reactions[at].IsChosen == isOn)
            return reactions;
        var changed = reactions[at] with { Count = reactions[at].Count + (isOn ? 1 : -1), IsChosen = isOn };
        return reactions.Select((r, i) => i == at ? changed : r).Where(r => r.Count > 0).ToList();
    }

    /// <summary>1234 is "1,2K", as in Telegram.</summary>
    public static string Short(int count) => count switch
    {
        < 1_000 => count.ToString(),
        < 1_000_000 => $"{Math.Floor(count / 100.0) / 10:0.#}K",
        _ => $"{Math.Floor(count / 100_000.0) / 10:0.#}M"
    };
}
