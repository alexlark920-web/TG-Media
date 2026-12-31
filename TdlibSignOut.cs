using System.Text.Json;

namespace TExplorer;

internal enum SignOutResult
{
    /// <summary>Telegram ended the session, so it is no longer in the list of devices.</summary>
    Done,
    /// <summary>TDLib did not start signing out. The account is still open.</summary>
    Refused,
    /// <summary>No answer in time. The session may still be in the list of devices.</summary>
    Unconfirmed
}

internal static class TdlibSignOut
{
    /// <summary>
    /// The answer to logOut only says that it was accepted. The session is gone when TDLib closes itself,
    /// and after that this client is of no use.
    /// </summary>
    public static async Task<SignOutResult> RunAsync(ITdClient client, TimeSpan patience, CancellationToken cancellationToken = default)
    {
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnUpdate(string message)
        {
            if (IsClosed(message))
                closed.TrySetResult();
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(patience);
        client.UpdateReceived += OnUpdate;
        try
        {
            var answer = client.SendAsync("logOut", null, timeout.Token);
            if (await Task.WhenAny(answer, closed.Task).ConfigureAwait(false) == answer &&
                IsError(await answer.ConfigureAwait(false)) && !closed.Task.IsCompleted)
                return SignOutResult.Refused;
            await closed.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
            return SignOutResult.Done;
        }
        catch (OperationCanceledException)
        {
            return closed.Task.IsCompleted ? SignOutResult.Done : SignOutResult.Unconfirmed;
        }
        finally
        {
            client.UpdateReceived -= OnUpdate;
        }
    }

    private static bool IsClosed(string update)
    {
        using var doc = JsonDocument.Parse(update);
        return TypeOf(doc.RootElement) == "updateAuthorizationState" &&
               doc.RootElement.TryGetProperty("authorization_state", out var state) && TypeOf(state) == "authorizationStateClosed";
    }

    private static bool IsError(string answer)
    {
        using var doc = JsonDocument.Parse(answer);
        return TypeOf(doc.RootElement) == "error";
    }

    private static string? TypeOf(JsonElement element) => element.TryGetProperty("@type", out var type) ? type.GetString() : null;
}
