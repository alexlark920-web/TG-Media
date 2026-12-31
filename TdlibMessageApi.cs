using System.Text.Json;
using System.Text.Json.Nodes;

namespace TExplorer;

/// <summary>A message TDLib has accepted for sending. Its id is temporary until the file is on the server.</summary>
internal sealed record PendingMessage(long ChatId, long MessageId, int FileId);

/// <summary>How a message may go to another chat: with its source shown, or as a copy without it.</summary>
[Flags]
internal enum ForwardRights
{
    None = 0,
    Forward = 1,
    Copy = 2
}

/// <summary>
/// Requests that send files and delete messages, in the TDLib 1.8.71 schema. TDLib ignores unknown fields:
/// the file belongs inside a nested <c>inputDocument</c>, and a file put directly into <c>document</c> is lost silently.
/// </summary>
internal static class TdlibMessageApi
{
    public static JsonObject BuildGetMessage(long chatId, long messageId) => new() { ["chat_id"] = chatId, ["message_id"] = messageId };

    public static JsonObject BuildGetMessages(long chatId, IEnumerable<long> messageIds) => new()
    {
        ["chat_id"] = chatId,
        ["message_ids"] = new JsonArray(messageIds.Select(id => (JsonNode)id).ToArray())
    };

    /// <summary>Sends a local file unchanged: photos and videos are not compressed.</summary>
    /// <param name="forumTopicId">Topic to post to, or 0 for a chat without topics.</param>
    public static JsonObject BuildSendFile(long chatId, int forumTopicId, string path) => new()
    {
        ["chat_id"] = chatId,
        ["topic_id"] = TdlibTopicApi.BuildTopic(forumTopicId),
        ["input_message_content"] = new JsonObject
        {
            ["@type"] = "inputMessageDocument",
            ["document"] = new JsonObject
            {
                ["@type"] = "inputDocument",
                ["document"] = new JsonObject { ["@type"] = "inputFileLocal", ["path"] = path },
                ["disable_content_type_detection"] = true
            }
        }
    };

    /// <summary>Sends a picture as a photo: Telegram compresses it and shows it in the chat.</summary>
    public static JsonObject BuildSendPhoto(long chatId, int forumTopicId, string path, int width, int height) => new()
    {
        ["chat_id"] = chatId,
        ["topic_id"] = TdlibTopicApi.BuildTopic(forumTopicId),
        ["input_message_content"] = new JsonObject
        {
            ["@type"] = "inputMessagePhoto",
            ["photo"] = new JsonObject
            {
                ["@type"] = "inputPhoto",
                ["photo"] = new JsonObject { ["@type"] = "inputFileLocal", ["path"] = path },
                ["width"] = width,
                ["height"] = height
            }
        }
    };

    public static JsonObject BuildGetMessageProperties(long chatId, long messageId) => new()
    {
        ["chat_id"] = chatId,
        ["message_id"] = messageId
    };

    /// <summary>Sends messages of one chat to another. Telegram does it on the server, files are not downloaded.</summary>
    /// <param name="messageIds">At most 100, in increasing order: see <see cref="PartsToForward"/>.</param>
    /// <param name="asCopy">True hides where the messages come from.</param>
    public static JsonObject BuildForward(long fromChatId, IEnumerable<long> messageIds, long toChatId, int toTopicId, bool asCopy) => new()
    {
        ["chat_id"] = toChatId,
        ["topic_id"] = TdlibTopicApi.BuildTopic(toTopicId),
        ["from_chat_id"] = fromChatId,
        ["message_ids"] = new JsonArray(messageIds.Select(id => (JsonNode)id).ToArray()),
        ["send_copy"] = asCopy
    };

    public static IEnumerable<long[]> PartsToForward(IEnumerable<long> messageIds) => messageIds.Distinct().Order().Chunk(100);

    public static ForwardRights ParseForwardRights(JsonElement properties)
    {
        bool Flag(string name) => properties.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
        return (Flag("can_be_forwarded") ? ForwardRights.Forward : 0) | (Flag("can_be_copied") ? ForwardRights.Copy : 0);
    }

    /// <summary>The answer has null in place of every message that could not be sent.</summary>
    public static (IReadOnlyList<PendingMessage> Messages, int Refused) ParseForwarded(JsonElement answer)
    {
        if (!answer.TryGetProperty("messages", out var list) || list.ValueKind != JsonValueKind.Array)
            return ([], 0);
        var messages = list.EnumerateArray().Where(m => m.ValueKind == JsonValueKind.Object).Select(ParseSentFile).OfType<PendingMessage>().ToList();
        return (messages, list.GetArrayLength() - messages.Count);
    }

    /// <param name="forEveryone">False removes the messages only from this account.</param>
    public static JsonObject BuildDeleteMessages(long chatId, IEnumerable<long> messageIds, bool forEveryone) => new()
    {
        ["chat_id"] = chatId,
        ["message_ids"] = new JsonArray(messageIds.Select(id => (JsonNode)id).ToArray()),
        ["revoke"] = forEveryone
    };

    public static DeleteRights ParseDeleteRights(JsonElement properties)
    {
        bool Flag(string name) => properties.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
        return (Flag("can_be_deleted_only_for_self") ? DeleteRights.OnlyForSelf : 0) |
               (Flag("can_be_deleted_for_all_users") ? DeleteRights.ForEveryone : 0);
    }

    public static PendingMessage? ParseSentFile(JsonElement message)
    {
        if (!message.TryGetProperty("id", out var id) || !message.TryGetProperty("chat_id", out var chatId))
            return null;
        var fileId = 0;
        if (message.TryGetProperty("content", out var content))
        {
            JsonElement file = default;
            if (content.TryGetProperty("document", out var document))
                document.TryGetProperty("document", out file);
            else if (content.TryGetProperty("photo", out var photo) && photo.TryGetProperty("sizes", out var sizes) && sizes.GetArrayLength() > 0)
                sizes[sizes.GetArrayLength() - 1].TryGetProperty("photo", out file); // The largest one is uploaded.
            if (file.ValueKind == JsonValueKind.Object && file.TryGetProperty("id", out var fileIdElement))
                fileId = fileIdElement.GetInt32();
        }
        return new PendingMessage(chatId.GetInt64(), id.GetInt64(), fileId);
    }

    /// <summary>Why a file was not sent, in words for the user. The original text is never shown.</summary>
    public static string DescribeSendError(string? message)
    {
        bool Has(string part) => message?.Contains(part, StringComparison.OrdinalIgnoreCase) == true;
        return Has("write access") || Has("not enough rights") || Has("WRITE_FORBIDDEN") || Has("SEND_DOCS_FORBIDDEN") || Has("SEND_PHOTOS_FORBIDDEN") || Has("ADMIN_REQUIRED")
                ? Tr("нет права отправлять файлы в этот чат")
            : Has("SEND_INLINE_FORBIDDEN") || Has("SEND_AUDIOS_FORBIDDEN") ? Tr("в этом чате нельзя отправлять музыку через ботов")
            : Has("QUERY_ID_INVALID") || Has("RESULT_ID_INVALID") || Has("Inline query result not found") ? Tr("результат поиска устарел, найдите трек заново")
            : Has("too big") || Has("too large") || Has("FILE_PARTS_INVALID") ? Tr("файл слишком большой для Telegram")
            : Has("PHOTO_INVALID") || Has("PHOTO_SAVE_FILE_INVALID") ? Tr("Telegram не принял картинку как фото, отправьте её файлом")
            : Has("empty") ? Tr("файл пустой")
            : Has("SLOWMODE") ? Tr("в чате включён медленный режим, повторите позже")
            : Tr("Telegram не принял файл");
    }
}
