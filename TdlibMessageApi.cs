using System.Text.Json;
using System.Text.Json.Nodes;

namespace TExplorer;

/// <summary>A message TDLib has accepted for sending. Its id is temporary until the file is on the server.</summary>
internal sealed record PendingMessage(long ChatId, long MessageId, int FileId);

/// <summary>
/// Requests that send files and delete messages, in the TDLib 1.8.71 schema. TDLib ignores unknown fields:
/// the file belongs inside a nested <c>inputDocument</c>, and a file put directly into <c>document</c> is lost silently.
/// </summary>
internal static class TdlibMessageApi
{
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

    public static JsonObject BuildGetMessageProperties(long chatId, long messageId) => new()
    {
        ["chat_id"] = chatId,
        ["message_id"] = messageId
    };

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
        var fileId = message.TryGetProperty("content", out var content) &&
                     content.TryGetProperty("document", out var document) &&
                     document.TryGetProperty("document", out var file) &&
                     file.TryGetProperty("id", out var fileIdElement)
            ? fileIdElement.GetInt32()
            : 0;
        return new PendingMessage(chatId.GetInt64(), id.GetInt64(), fileId);
    }

    /// <summary>Why a file was not sent, in words for the user. The original text is never shown.</summary>
    public static string DescribeSendError(string? message)
    {
        bool Has(string part) => message?.Contains(part, StringComparison.OrdinalIgnoreCase) == true;
        return Has("write access") || Has("not enough rights") || Has("WRITE_FORBIDDEN") || Has("SEND_DOCS_FORBIDDEN") || Has("ADMIN_REQUIRED")
                ? "нет права отправлять файлы в этот чат"
            : Has("too big") || Has("too large") || Has("FILE_PARTS_INVALID") ? "файл слишком большой для Telegram"
            : Has("empty") ? "файл пустой"
            : Has("SLOWMODE") ? "в чате включён медленный режим, повторите позже"
            : "Telegram не принял файл";
    }
}
