using System.Text.Json;

namespace TExplorer;

internal sealed partial class TelegramService
{
    /// <summary>Creates a private channel. The request is sent once: a repeat could create a second one.</summary>
    /// <returns>The id of the channel, or 0 and the reason.</returns>
    public async Task<(long ChatId, string Problem)> CreateChannelAsync(string title)
    {
        if (IsOffline)
            return (0, Tr("Нет связи с Telegram."));
        var request = _client.SendAsync("createNewSupergroupChat", NewChannels.BuildCreate(title), _lifetime.Token);
        if (!await AnswersAsync(request, _lifetime.Token).ConfigureAwait(false))
            return (0, Tr("Связь с Telegram пропала. Канал может появиться, когда она восстановится: проверьте список, прежде чем создавать его снова."));
        using var answer = JsonDocument.Parse(await request.ConfigureAwait(false));
        var root = answer.RootElement;
        if (root.TryGetProperty("@type", out var type) && type.GetString() == "chat" && root.TryGetProperty("id", out var id))
            return (id.GetInt64(), string.Empty);
        var message = root.TryGetProperty("message", out var text) ? text.GetString() ?? string.Empty : string.Empty;
        return (0, NewChannels.DescribeError(message, ParseFloodWaitSeconds(ReadInt(root, "code"), message, root)));
    }
}
