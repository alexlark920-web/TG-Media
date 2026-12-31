using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation;
using Windows.Storage.Streams;

namespace TExplorer;

/// <summary>
/// Progressive, seekable WinRT IRandomAccessStream backed by TDLib downloadFile chunks.
/// Supports CloneStream() for Windows Media Foundation multi-threaded playback.
/// </summary>
internal sealed class TdlibStreamingRandomAccessStream : IRandomAccessStream
{
    private readonly TdlibStreamCoordinator _coordinator;
    private readonly bool _ownsCoordinator;
    private ulong _position;
    private bool _disposed;

    public TdlibStreamingRandomAccessStream(
        TelegramService service,
        int fileId,
        long knownSize,
        Action<TelegramFileState>? onProgress = null)
        : this(new TdlibStreamCoordinator(service, fileId, knownSize, onProgress), ownsCoordinator: true)
    {
    }

    private TdlibStreamingRandomAccessStream(TdlibStreamCoordinator coordinator, bool ownsCoordinator)
    {
        _coordinator = coordinator;
        _ownsCoordinator = ownsCoordinator;
    }

    public bool CanRead => true;
    public bool CanWrite => false;
    public ulong Position => _position;

    public ulong Size
    {
        get => (ulong)Math.Max(0, _coordinator.TotalSize);
        set => throw new NotSupportedException("TDLib stream is read-only.");
    }

    public IRandomAccessStream CloneStream()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return new TdlibStreamingRandomAccessStream(_coordinator, ownsCoordinator: false)
        {
            _position = _position
        };
    }

    public IInputStream GetInputStreamAt(ulong position)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return new TdlibStreamingRandomAccessStream(_coordinator, ownsCoordinator: false)
        {
            _position = position
        };
    }

    public IOutputStream GetOutputStreamAt(ulong position) =>
        throw new NotSupportedException("TDLib stream is read-only.");

    public void Seek(ulong position) => _position = position;

    public Task InitializeAsync(CancellationToken ct) => _coordinator.InitializeAsync(ct);

    public IAsyncOperationWithProgress<IBuffer, uint> ReadAsync(IBuffer buffer, uint count, InputStreamOptions options) =>
        AsyncInfo.Run<IBuffer, uint>(async (ct, progress) =>
        {
            if (_disposed || count == 0)
            {
                buffer.Length = 0;
                return buffer;
            }

            var bytes = await _coordinator.ReadRangeAsync((long)_position, (int)count, ct).ConfigureAwait(false);
            if (bytes.Length == 0)
            {
                buffer.Length = 0;
                return buffer;
            }

            var copyLen = Math.Min((int)count, bytes.Length);
            if (buffer.Capacity >= (uint)copyLen)
            {
                bytes.CopyTo(0, buffer, 0, copyLen);
                buffer.Length = (uint)copyLen;
                _position += (ulong)copyLen;
                progress.Report((uint)copyLen);
                return buffer;
            }

            var outBuf = bytes.AsBuffer(0, copyLen);
            _position += (ulong)copyLen;
            progress.Report((uint)copyLen);
            return outBuf;
        });

    public IAsyncOperationWithProgress<uint, uint> WriteAsync(IBuffer buffer) =>
        throw new NotSupportedException("TDLib stream is read-only.");

    public IAsyncOperation<bool> FlushAsync() =>
        AsyncInfo.Run(_ => Task.FromResult(true));

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_ownsCoordinator)
            _coordinator.Dispose();
    }
}

internal sealed class TdlibStreamCoordinator : IDisposable
{
    private readonly TelegramService _service;
    private readonly int _fileId;
    private readonly Action<TelegramFileState>? _onProgress;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _stateLock = new();
    private readonly SemaphoreSlim _signal = new(0, int.MaxValue);
    private TelegramFileState? _state;
    private long _totalSize;
    private long _lastRequestedOffset = -1;
    private int _disposed;

    public long TotalSize => Volatile.Read(ref _totalSize);

    public TdlibStreamCoordinator(
        TelegramService service,
        int fileId,
        long knownSize,
        Action<TelegramFileState>? onProgress)
    {
        _service = service;
        _fileId = fileId;
        _totalSize = Math.Max(0, knownSize);
        _onProgress = onProgress;
        _service.FileStateUpdated += OnFileStateUpdated;
    }

    public async Task InitializeAsync(CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
        var state = await _service.GetFileAsync(_fileId, linked.Token).ConfigureAwait(false);
        if (state is not null)
            ApplyState(state);

        if (state is not { IsDownloadingCompleted: true })
        {
            var started = await _service.RequestFileStreamAsync(_fileId, 0, 0, priority: 32, linked.Token).ConfigureAwait(false);
            if (started is not null)
                ApplyState(started);
            lock (_stateLock)
                _lastRequestedOffset = 0;
        }
    }

    private void OnFileStateUpdated(TelegramFileState state)
    {
        if (state.FileId != _fileId)
            return;
        ApplyState(state);
    }

    private void ApplyState(TelegramFileState state)
    {
        lock (_stateLock)
        {
            _state = state;
            if (state.TotalSize > 0)
                Interlocked.Exchange(ref _totalSize, state.TotalSize);
        }

        _onProgress?.Invoke(state);
        try
        {
            _signal.Release();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public async Task<byte[]> ReadRangeAsync(long position, int count, CancellationToken callerCt)
    {
        if (count <= 0 || position < 0 || Volatile.Read(ref _disposed) != 0)
            return [];

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(callerCt, _cts.Token);
        var ct = linked.Token;
        var failedReads = 0;

        while (!ct.IsCancellationRequested)
        {
            TelegramFileState? snap;
            long lastReq;
            lock (_stateLock)
            {
                snap = _state;
                lastReq = _lastRequestedOffset;
            }

            if (snap is null)
            {
                var fetched = await _service.GetFileAsync(_fileId, ct).ConfigureAwait(false);
                if (fetched is not null)
                {
                    ApplyState(fetched);
                    continue;
                }
                await Task.Delay(50, ct).ConfigureAwait(false);
                continue;
            }

            var total = TotalSize;
            if (total > 0 && position >= total)
                return [];

            var targetLen = total > 0 ? (int)Math.Min(count, total - position) : count;

            if (snap.IsDownloadingCompleted && !string.IsNullOrEmpty(snap.LocalPath) && File.Exists(snap.LocalPath))
            {
                var whole = await ReadFromDiskAsync(snap.LocalPath, position, targetLen, ct).ConfigureAwait(false);
                if (whole.Length > 0 || ++failedReads >= 20)
                    return whole;
                await Task.Delay(50, ct).ConfigureAwait(false); // TDLib is moving the finished file; nothing read would mean its end.
                continue;
            }

            var availStart = snap.DownloadOffset;
            var availEnd = snap.DownloadOffset + snap.DownloadedPrefixSize;
            if (!string.IsNullOrEmpty(snap.LocalPath) &&
                File.Exists(snap.LocalPath) &&
                StreamWindow.Readable(position, targetLen, availStart, snap.DownloadedPrefixSize) is > 0 and var readable)
            {
                var data = await ReadFromDiskAsync(snap.LocalPath, position, readable, ct).ConfigureAwait(false);
                if (data.Length == readable)
                    return data;
            }

            if (!snap.CanBeDownloaded && !snap.IsDownloadingCompleted)
                return [];

            // Seek/request a new download window from TDLib when position is outside the active prefix.
            var needsSeek = position < availStart || position >= availEnd + 512 * 1024;
            if (needsSeek && (lastReq < 0 || Math.Abs(lastReq - position) > 64 * 1024 || !snap.IsDownloadingActive))
            {
                lock (_stateLock)
                    _lastRequestedOffset = position;
                var reqState = await _service.RequestFileStreamAsync(_fileId, position, 0, priority: 32, ct).ConfigureAwait(false);
                if (reqState is not null)
                    ApplyState(reqState);
            }

            await _signal.WaitAsync(TimeSpan.FromMilliseconds(200), ct).ConfigureAwait(false);
        }

        return [];
    }

    private static async Task<byte[]> ReadFromDiskAsync(string path, long position, int count, CancellationToken ct)
    {
        try
        {
            await using var fs = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 65536,
                useAsync: true);

            if (position >= fs.Length)
                return [];

            fs.Seek(position, SeekOrigin.Begin);
            var buf = new byte[Math.Min(count, (int)(fs.Length - position))];
            var totalRead = 0;
            while (totalRead < buf.Length)
            {
                var read = await fs.ReadAsync(buf.AsMemory(totalRead), ct).ConfigureAwait(false);
                if (read == 0)
                    break;
                totalRead += read;
            }

            return totalRead == buf.Length ? buf : buf[..totalRead];
        }
        catch (IOException)
        {
            return [];
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _service.FileStateUpdated -= OnFileStateUpdated;
        _cts.Cancel();
        _cts.Dispose();
        _signal.Dispose();
    }
}
