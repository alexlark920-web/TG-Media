using System.Text.Json;

namespace TExplorer;

internal sealed partial class TelegramService
{
    /// <summary>The playable files of these messages. Deleted messages and closed chats are left out.</summary>
    public async Task<List<TelegramMediaItem>> GetFilesAsync(long chatId, IReadOnlyList<long> messageIds, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var title = await ResolveChatTitleAsync(chatId, linked.Token).ConfigureAwait(false);
        using var answer = JsonDocument.Parse(await SendTdlibAsync("getMessages", TdlibMessageApi.BuildGetMessages(chatId, messageIds), linked.Token).ConfigureAwait(false));
        var files = new List<TelegramMediaItem>();
        if (!answer.RootElement.TryGetProperty("messages", out var messages) || messages.ValueKind != JsonValueKind.Array)
            return files;
        foreach (var message in messages.EnumerateArray())
        {
            if (message.ValueKind == JsonValueKind.Object && message.TryGetProperty("content", out var content) &&
                TryParseMediaItem(chatId, title, message, content, out var item) && item.IsPlayable)
                files.Add(item);
        }
        return files;
    }
}
