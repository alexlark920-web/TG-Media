using System.Text.Json;

namespace TExplorer;

// Music bots. A query goes to the bot; a found track goes to the chat only after a click on it.
internal sealed partial class TelegramService
{
    private readonly Dictionary<string, long> _botIds = [];

    public async Task<BotAnswer> SearchMusicAsync(string bot, long chatId, string query, string offset, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        if (!_botIds.TryGetValue(bot, out var botId))
        {
            using var chat = JsonDocument.Parse(await SendTdlibAsync("searchPublicChat", MusicBots.BuildFind(bot), linked.Token));
            botId = MusicBots.ReadBotId(chat.RootElement);
            if (botId == 0)
                throw new InvalidOperationException($"Бот @{bot} не найден в Telegram.");
            using var user = JsonDocument.Parse(await SendTdlibAsync("getUser", TdlibChatApi.BuildGetUser(botId), linked.Token));
            if (!MusicBots.IsInline(user.RootElement))
                throw new InvalidOperationException($"Бот @{bot} не умеет искать из других программ.");
            _botIds[bot] = botId;
        }

        using var answer = JsonDocument.Parse(await SendTdlibAsync("getInlineQueryResults", MusicBots.BuildSearch(botId, chatId, query, offset), linked.Token));
        if (IsError(answer.RootElement, out var error))
            throw new InvalidOperationException(MusicBots.DescribeSearchError(error));
        return MusicBots.Parse(answer.RootElement);
    }

    /// <summary>Sends a found track to the chat and waits until it is there.</summary>
    /// <returns>False when the message has been sent, but the bot has not put a track into it.</returns>
    public async Task<bool> AddTrackAsync(long chatId, int forumTopicId, BotTrack track, Action waitingForBot, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        linked.Token.ThrowIfCancellationRequested();

        // Not cancellable: once TDLib has the request, the message is on its way.
        using var response = JsonDocument.Parse(await SendTdlibAsync("sendInlineQueryResultMessage", MusicBots.BuildSend(chatId, forumTopicId, track), _lifetime.Token));
        if (IsError(response.RootElement, out var error))
            throw new InvalidOperationException(TdlibMessageApi.DescribeSendError(error));
        if (TdlibMessageApi.ParseSentFile(response.RootElement) is not { } message)
            throw new InvalidOperationException(TdlibMessageApi.DescribeSendError(null));

        var key = (message.ChatId, message.MessageId);
        var completion = _sends.GetOrAdd(key, _ => NewSend());
        SendOutcome outcome;
        try
        {
            outcome = await completion.Task.WaitAsync(TimeSpan.FromMinutes(1), linked.Token);
        }
        finally
        {
            _sends.TryRemove(key, out _);
        }
        if (outcome.Failure is { } failure)
        {
            // TDLib keeps a failed message in the chat; the user has been told, so do not leave it there.
            await _client.SendAsync("deleteMessages", TdlibMessageApi.BuildDeleteMessages(message.ChatId, [message.MessageId], true), _lifetime.Token);
            throw new InvalidOperationException(failure);
        }

        for (var attempt = 0; attempt < 40; attempt++)
        {
            using var sent = JsonDocument.Parse(await SendTdlibAsync("getMessage", TdlibMessageApi.BuildGetMessage(chatId, outcome.MessageId), linked.Token));
            if (IsError(sent.RootElement, out _))
                return false; // Deleted meanwhile.
            if (MusicBots.IsTrack(sent.RootElement))
                return true;
            waitingForBot();
            await Task.Delay(1500, linked.Token);
        }
        return false;
    }
}
