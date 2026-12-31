using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TExplorer;

// Changes in the cloud: sending files and deleting messages. Called only after the user has confirmed.
internal sealed partial class TelegramService
{
    /// <param name="MessageId">The id that stays: before the message is on the server it has a temporary one.</param>
    private readonly record struct SendOutcome(string? Failure, long MessageId);

    private readonly ConcurrentDictionary<(long ChatId, long MessageId), TaskCompletionSource<SendOutcome>> _sends = new();
    private readonly ConcurrentDictionary<int, IProgress<long>> _uploads = new();

    public async Task<DeleteRights> GetDeleteRightsAsync(long chatId, long messageId, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        using var response = JsonDocument.Parse(await SendTdlibAsync(
            "getMessageProperties", TdlibMessageApi.BuildGetMessageProperties(chatId, messageId), linked.Token).ConfigureAwait(false));
        return TdlibMessageApi.ParseDeleteRights(response.RootElement);
    }

    public async Task DeleteMessagesAsync(long chatId, IReadOnlyList<long> messageIds, bool forEveryone, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        using var response = JsonDocument.Parse(await SendTdlibAsync(
            "deleteMessages", TdlibMessageApi.BuildDeleteMessages(chatId, messageIds, forEveryone), linked.Token).ConfigureAwait(false));
        if (IsError(response.RootElement, out _))
            throw new InvalidOperationException(Tr("Telegram не разрешил удаление."));
    }

    /// <summary>Completes when the file is on the server. Cancelling stops the upload and removes the unsent message.</summary>
    /// <param name="photo">Size of a picture to send as a photo; null sends any file unchanged.</param>
    public async Task SendFileAsync(long chatId, int forumTopicId, string path, (int Width, int Height)? photo, IProgress<long> progress, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        linked.Token.ThrowIfCancellationRequested();

        // Not cancellable: once TDLib has the request, only its answer tells which message to take back.
        using var response = JsonDocument.Parse(await SendTdlibAsync(
            "sendMessage",
            photo is { } size
                ? TdlibMessageApi.BuildSendPhoto(chatId, forumTopicId, path, size.Width, size.Height)
                : TdlibMessageApi.BuildSendFile(chatId, forumTopicId, path),
            _lifetime.Token).ConfigureAwait(false));
        if (IsError(response.RootElement, out var error))
            throw new InvalidOperationException(TdlibMessageApi.DescribeSendError(error));
        if (TdlibMessageApi.ParseSentFile(response.RootElement) is not { } message)
            throw new InvalidOperationException(TdlibMessageApi.DescribeSendError(null));

        var key = (message.ChatId, message.MessageId);
        // The final update may already have come.
        var completion = _sends.GetOrAdd(key, _ => NewSend());
        _uploads[message.FileId] = progress;
        try
        {
            if ((await completion.Task.WaitAsync(linked.Token).ConfigureAwait(false)).Failure is { } failure)
                throw new InvalidOperationException(failure);
        }
        catch (OperationCanceledException) when (!completion.Task.IsCompleted && !_lifetime.IsCancellationRequested)
        {
            await DeleteMessagesAsync(message.ChatId, [message.MessageId], forEveryone: true, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        catch (InvalidOperationException)
        {
            // TDLib keeps a failed message in the chat; the user has been told, so do not leave it there.
            await _client.SendAsync("deleteMessages",
                TdlibMessageApi.BuildDeleteMessages(message.ChatId, [message.MessageId], true), _lifetime.Token).ConfigureAwait(false);
            throw;
        }
        finally
        {
            _uploads.TryRemove(message.FileId, out _);
            _sends.TryRemove(key, out _);
        }
    }

    public async Task<ForwardRights> GetForwardRightsAsync(long chatId, long messageId, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        using var response = JsonDocument.Parse(await SendTdlibAsync(
            "getMessageProperties", TdlibMessageApi.BuildGetMessageProperties(chatId, messageId), linked.Token).ConfigureAwait(false));
        return TdlibMessageApi.ParseForwardRights(response.RootElement);
    }

    /// <summary>Sends up to 100 messages of one chat to another and waits until they are there. Cancelling takes back those that are not.</summary>
    public async Task<(int Sent, int Failed, string? Reason, bool Stopped)> ForwardMessagesAsync(
        long fromChatId, IReadOnlyList<long> messageIds, long toChatId, int toTopicId, bool asCopy, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        linked.Token.ThrowIfCancellationRequested();

        // Not cancellable: once TDLib has the request, only its answer tells which messages to take back.
        using var response = JsonDocument.Parse(await SendTdlibAsync(
            "forwardMessages", TdlibMessageApi.BuildForward(fromChatId, messageIds, toChatId, toTopicId, asCopy), _lifetime.Token).ConfigureAwait(false));
        if (IsError(response.RootElement, out var error))
            throw new InvalidOperationException(TdlibMessageApi.DescribeSendError(error));

        var (messages, refused) = TdlibMessageApi.ParseForwarded(response.RootElement);
        // The final updates may already have come.
        var sends = messages.Select(m => (Message: m, Completion: _sends.GetOrAdd((m.ChatId, m.MessageId), _ => NewSend()))).ToList();
        var stopped = false;
        try
        {
            await Task.WhenAll(sends.Select(s => s.Completion.Task)).WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!_lifetime.IsCancellationRequested)
        {
            stopped = true;
        }
        finally
        {
            foreach (var (message, _) in sends)
                _sends.TryRemove((message.ChatId, message.MessageId), out _);
        }

        // Unsent messages must not stay in the chat: the user has been told that they did not go.
        var sent = sends.Count(s => s.Completion.Task is { IsCompletedSuccessfully: true, Result.Failure: null });
        var left = sends.Where(s => s.Completion.Task is not { IsCompletedSuccessfully: true, Result.Failure: null }).Select(s => s.Message.MessageId).ToList();
        if (left.Count > 0)
            await _client.SendAsync("deleteMessages", TdlibMessageApi.BuildDeleteMessages(toChatId, left, true), _lifetime.Token).ConfigureAwait(false);
        var reason = sends.Where(s => s.Completion.Task.IsCompletedSuccessfully).Select(s => s.Completion.Task.Result.Failure).FirstOrDefault(r => r is not null);
        return (sent, left.Count + refused, reason, stopped);
    }

    private static TaskCompletionSource<SendOutcome> NewSend() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private void HandleSendResult(JsonElement update)
    {
        if (!update.TryGetProperty("old_message_id", out var oldId) ||
            !update.TryGetProperty("message", out var message) ||
            !message.TryGetProperty("chat_id", out var chatId))
            return;

        string? failure = null;
        if (update.TryGetProperty("error", out var error))
            failure = TdlibMessageApi.DescribeSendError(error.TryGetProperty("message", out var text) ? text.GetString() : null);
        _sends.GetOrAdd((chatId.GetInt64(), oldId.GetInt64()), _ => NewSend()).TrySetResult(new SendOutcome(failure, message.TryGetProperty("id", out var newId) ? newId.GetInt64() : 0));
    }

    private void HandleUploadProgress(JsonElement file)
    {
        if (!_uploads.IsEmpty &&
            file.TryGetProperty("id", out var id) && _uploads.TryGetValue(id.GetInt32(), out var progress) &&
            file.TryGetProperty("remote", out var remote) && remote.TryGetProperty("uploaded_size", out var uploaded))
            progress.Report(uploaded.GetInt64());
    }

    private static bool IsError(JsonElement response, out string? message)
    {
        var isError = response.TryGetProperty("@type", out var type) && type.GetString() == "error";
        message = isError && response.TryGetProperty("message", out var text) ? text.GetString() : null;
        return isError;
    }
}
