using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TExplorer;

internal interface ITdClient : IAsyncDisposable
{
    event Action<string>? UpdateReceived;
    void Start();
    Task<string> SendAsync(string method, object? parameters = null, CancellationToken cancellationToken = default);
}

internal sealed partial class TdJsonClient : ITdClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly IntPtr _client;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<string>> _pending = new();
    private readonly Queue<string> _preStartUpdates = new();
    private readonly object _startLock = new();
    private readonly object _clientLock = new();
    private readonly Task _receiveLoop;
    private long _requestId;
    private int _started;
    private bool _isFlushing;
    private int _disposed;
    private int _activeSends;
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public event Action<string>? UpdateReceived;

    public TdJsonClient()
    {
        try
        {
            _client = Native.Create();
        }
        catch (DllNotFoundException ex)
        {
            throw new InvalidOperationException(
                Tr("Не удалось загрузить нативную библиотеку TDLib (tdjson.dll) или её зависимости Visual C++ Runtime в папке приложения."),
                ex);
        }

        if (_client == IntPtr.Zero)
            throw new InvalidOperationException(Tr("TDLib не смогла создать экземпляр клиента."));

        _receiveLoop = Task.Run(ReceiveLoop);
    }

    public void Start()
    {
        lock (_startLock)
        {
            if (_started != 0)
                return;
            _started = 1;
            _isFlushing = true;
        }

        FlushQueuedUpdates();
    }

    private void FlushQueuedUpdates()
    {
        while (true)
        {
            string? queued;
            lock (_startLock)
            {
                if (!_preStartUpdates.TryDequeue(out queued))
                {
                    _isFlushing = false;
                    return;
                }
            }

            SafeInvokeUpdate(queued);
        }
    }

    private void DispatchUpdate(string message)
    {
        lock (_startLock)
        {
            if (_started == 0 || _isFlushing)
            {
                _preStartUpdates.Enqueue(message);
                return;
            }
        }

        SafeInvokeUpdate(message);
    }

    private void SafeInvokeUpdate(string message)
    {
        try
        {
            UpdateReceived?.Invoke(message);
        }
        catch
        {
            // Keep the TDLib receive loop alive if a UI/subscriber handler throws.
        }
    }

    public async Task<string> SendAsync(string method, object? parameters = null, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        var extra = Interlocked.Increment(ref _requestId).ToString(CultureInfo.InvariantCulture);
        var request = parameters is null
            ? new JsonObject()
            : parameters is JsonObject jsonObj
                ? (JsonObject)jsonObj.DeepClone()
                : JsonSerializer.SerializeToNode(parameters, JsonOptions) as JsonObject ?? new JsonObject();
        request["@type"] = method;
        request["@extra"] = extra;
        var payload = request.ToJsonString(JsonOptions);

        var completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pending.TryAdd(extra, completion))
            throw new InvalidOperationException("TDLib request identifier collision.");

        using var registration = cancellationToken.Register(() => completion.TrySetCanceled(cancellationToken));
        try
        {
            SendNative(payload);
            return await completion.Task.ConfigureAwait(false);
        }
        finally
        {
            _pending.TryRemove(extra, out _);
        }
    }

    private void SendNative(string json)
    {
        lock (_clientLock)
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            _activeSends++;
        }

        try
        {
            Native.Send(_client, json);
        }
        finally
        {
            Interlocked.Decrement(ref _activeSends);
        }
    }

    private void ReceiveLoop()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var value = Native.Receive(_client, 0.5);
                if (value == IntPtr.Zero)
                    continue;

                // TDLib owns this UTF-8 buffer until the next receive call on this client.
                var message = Marshal.PtrToStringUTF8(value);
                if (string.IsNullOrEmpty(message))
                    continue;

                JsonDocument document;
                try
                {
                    document = JsonDocument.Parse(message);
                }
                catch (JsonException)
                {
                    continue;
                }

                using (document)
                {
                    var root = document.RootElement;
                    if (root.TryGetProperty("@extra", out var extraElement) && extraElement.ValueKind == JsonValueKind.String)
                    {
                        var extra = extraElement.GetString();
                        if (extra is not null && _pending.TryGetValue(extra, out var completion))
                            completion.TrySetResult(message);
                    }
                    else
                    {
                        if (root.TryGetProperty("@type", out var type) && type.GetString() == "updateAuthorizationState" &&
                            root.TryGetProperty("authorization_state", out var state) &&
                            state.TryGetProperty("@type", out var stateType) && stateType.GetString() == "authorizationStateClosed")
                        {
                            _closed.TrySetResult();
                        }

                        DispatchUpdate(message);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            foreach (var pending in _pending.Values)
                pending.TrySetException(ex);
            _closed.TrySetResult();
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_clientLock)
        {
            if (_disposed != 0)
                return;
            _disposed = 1;
            _activeSends++;
        }

        try
        {
            try
            {
                Native.Send(_client, "{\"@type\":\"close\"}");
            }
            finally
            {
                Interlocked.Decrement(ref _activeSends);
            }

            await _closed.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
        }
        finally
        {
            _stop.Cancel();
            try
            {
                await _receiveLoop.ConfigureAwait(false);
            }
            catch
            {
                // Always proceed to native client destruction.
            }

            var spin = new SpinWait();
            while (Volatile.Read(ref _activeSends) > 0)
                spin.SpinOnce();

            foreach (var pending in _pending.Values)
                pending.TrySetCanceled();

            Native.Destroy(_client);
            _stop.Dispose();
        }
    }

    private static partial class Native
    {
        [LibraryImport("tdjson", EntryPoint = "td_json_client_create")]
        internal static partial IntPtr Create();

        [LibraryImport("tdjson", EntryPoint = "td_json_client_send", StringMarshalling = StringMarshalling.Utf8)]
        internal static partial void Send(IntPtr client, string request);

        [LibraryImport("tdjson", EntryPoint = "td_json_client_receive")]
        internal static partial IntPtr Receive(IntPtr client, double timeout);

        [LibraryImport("tdjson", EntryPoint = "td_json_client_destroy")]
        internal static partial void Destroy(IntPtr client);
    }
}
