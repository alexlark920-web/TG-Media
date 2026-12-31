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
                throw new InvalidOperationException(Tr($"Бот @{bot} не найден в Telegram."));
            using var user = JsonDocument.Parse(await SendTdlibAsync("getUser", TdlibChatApi.BuildGetUser(botId), linked.Token));
            if (!MusicBots.IsInline(user.RootElement))
                throw new InvalidOperationException(Tr($"Бот @{bot} не умеет искать из других программ."));
            _botIds[bot] = botId;
        }

        using var answer = JsonDocument.Parse(await SendTdlibAsync("getInlineQueryResults", MusicBots.BuildSearch(botId, chatId, query, offset), linked.Token));
        if (IsError(answer.RootElement, out var error))
            throw new InvalidOperationException(MusicBots.DescribeSearchError(error));
        return MusicBots.Parse(answer.RootElement);
    }

    /// <summary>Sends a found track to the chat and waits until the bot has put it there.</summary>
    /// <param name="failed">The message of an attempt that failed before, or 0. It is replaced, so that failures do not pile up in the chat.</param>
    public async Task<BotDelivery> AddTrackAsync(long chatId, int forumTopicId, BotTrack track, long failed, Action waitingForBot, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        linked.Token.ThrowIfCancellationRequested();
        if (failed != 0)
        {
            using var before = await GetMessageAsync(chatId, failed, linked.Token);
            if (MusicBots.IsTrack(before.RootElement))
                return new BotDelivery("", failed); // It has come after all.
            if (IsError(before.RootElement, out _))
                failed = 0; // The user has deleted it.
        }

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
        if (failed != 0)
            await _client.SendAsync("deleteMessages", TdlibMessageApi.BuildDeleteMessages(chatId, [failed], true), _lifetime.Token);

        for (var second = 0; second < 90; second++)
        {
            using var sent = await GetMessageAsync(chatId, outcome.MessageId, linked.Token);
            if (IsError(sent.RootElement, out _))
                return new BotDelivery(Tr("сообщение удалили из чата"), 0);
            if (MusicBots.IsTrack(sent.RootElement))
                return new BotDelivery("", outcome.MessageId);
            if (sent.RootElement.TryGetProperty("content", out var content) && MusicBots.StubProblem(content) is { Length: > 0 } problem)
                return new BotDelivery(problem, outcome.MessageId);
            waitingForBot();
            await Task.Delay(1000, linked.Token);
        }
        return new BotDelivery(Tr("бот так и не прислал трек"), outcome.MessageId);
    }

    private async Task<JsonDocument> GetMessageAsync(long chatId, long messageId, CancellationToken ct) =>
        JsonDocument.Parse(await SendTdlibAsync("getMessage", TdlibMessageApi.BuildGetMessage(chatId, messageId), ct));
}
