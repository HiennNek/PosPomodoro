using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Security.Principal;
using PosturePomodoro.Core.Ipc;

namespace PosturePomodoro.Agent.Services;

public sealed class GuardianException : Exception
{
    public GuardianException(string code, string message) : base(message)
    {
        Code = code;
    }

    public string Code { get; }
}

/// <summary>Duplex named-pipe client with automatic reconnect and request correlation.</summary>
public sealed class GuardianClient : IAsyncDisposable
{
    private readonly string _pipeName;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<IpcMessage>> _pending = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly object _streamGate = new();
    private NamedPipeClientStream? _stream;
    private CancellationTokenSource? _runCts;
    private Task? _runTask;
    private bool _disposed;

    public GuardianClient()
    {
        var sid = WindowsIdentity.GetCurrent().User?.Value;
        if (string.IsNullOrWhiteSpace(sid))
        {
            throw new InvalidOperationException("The current user SID could not be determined.");
        }

        _pipeName = GuardianPipe.ForSid(sid);
    }

    public event Action<SnapshotResponse>? SnapshotReceived;
    public event Action<BreakNotification>? BreakStarted;
    public event Action? BreakEnded;
    public event Action<string>? LockRequested;
    public event Action<bool>? ConnectionChanged;

    public bool IsConnected
    {
        get
        {
            lock (_streamGate)
            {
                return _stream?.IsConnected == true;
            }
        }
    }

    public void Start()
    {
        _runCts = new CancellationTokenSource();
        _runTask = Task.Run(() => RunAsync(_runCts.Token));
    }

    public async Task<SimpleResponse> SendCommandAsync(
        string command,
        object? payload = null,
        CancellationToken cancellationToken = default)
    {
        return await RequestAsync<SimpleResponse>(command, payload, cancellationToken).ConfigureAwait(false);
    }

    public async Task<T> RequestAsync<T>(
        string command,
        object? payload = null,
        CancellationToken cancellationToken = default)
        where T : class
    {
        var requestId = Guid.NewGuid().ToString("N");
        var completion = new TaskCompletionSource<IpcMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[requestId] = completion;
        try
        {
            await SendAsync(IpcMessage.Request(command, requestId, payload), cancellationToken).ConfigureAwait(false);
            var response = await completion.Task
                .WaitAsync(TimeSpan.FromSeconds(12), cancellationToken)
                .ConfigureAwait(false);

            if (!response.Ok)
            {
                throw new GuardianException(
                    response.ErrorCode ?? IpcErrorCodes.Internal,
                    response.ErrorMessage ?? "Guardian đã từ chối yêu cầu.");
            }

            return response.PayloadAs<T>()
                   ?? throw new GuardianException(IpcErrorCodes.Internal, "Guardian trả về phản hồi rỗng.");
        }
        finally
        {
            _pending.TryRemove(requestId, out _);
        }
    }

    public async Task SendFireAndForgetAsync(IpcMessage message)
    {
        try
        {
            await SendAsync(message, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or TimeoutException)
        {
            AgentLog.Warn("Guardian heartbeat could not be sent: " + ex.Message);
        }
    }

    private async Task SendAsync(IpcMessage message, CancellationToken cancellationToken)
    {
        NamedPipeClientStream stream;
        lock (_streamGate)
        {
            stream = _stream ?? throw new IOException("Chưa kết nối tới Guardian.");
        }

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await IpcProtocol.WriteAsync(stream, message, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await ConnectOnceAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                AgentLog.Warn("Guardian connection failed: " + ex.Message);
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task ConnectOnceAsync(CancellationToken cancellationToken)
    {
        var stream = new NamedPipeClientStream(
            ".",
            _pipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous);

        try
        {
            await stream.ConnectAsync(3000, cancellationToken).ConfigureAwait(false);
            lock (_streamGate)
            {
                _stream = stream;
            }

            AgentLog.Info("Connected to the Guardian.");
            ConnectionChanged?.Invoke(true);

            await ReadLoopAsync(stream, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (_streamGate)
            {
                if (ReferenceEquals(_stream, stream))
                {
                    _stream = null;
                }
            }

            try
            {
                stream.Dispose();
            }
            catch (IOException)
            {
            }

            FailPending(new IOException("Kết nối tới Guardian đã bị đóng."));
            ConnectionChanged?.Invoke(false);
        }
    }

    private async Task ReadLoopAsync(NamedPipeClientStream stream, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var message = await IpcProtocol.ReadAsync(stream, cancellationToken).ConfigureAwait(false);
            if (message is null)
            {
                return;
            }

            if (message.RequestId is { } requestId && _pending.TryRemove(requestId, out var completion))
            {
                completion.TrySetResult(message);
                continue;
            }

            Dispatch(message);
        }
    }

    private void Dispatch(IpcMessage message)
    {
        try
        {
            switch (message.Type)
            {
                case IpcNotifications.Snapshot:
                    if (message.PayloadAs<SnapshotResponse>() is { } snapshot)
                    {
                        SnapshotReceived?.Invoke(snapshot);
                    }

                    break;

                case IpcNotifications.BreakStarted:
                    if (message.PayloadAs<BreakNotification>() is { } breakInfo)
                    {
                        BreakStarted?.Invoke(breakInfo);
                    }

                    break;

                case IpcNotifications.BreakEnded:
                    BreakEnded?.Invoke();
                    break;

                case IpcNotifications.LockNow:
                    var lockInfo = message.PayloadAs<LockNowNotification>();
                    LockRequested?.Invoke(lockInfo?.Reason ?? "Giờ nghỉ bắt buộc");
                    break;
            }
        }
        catch (Exception ex)
        {
            AgentLog.Error("Could not process Guardian notification.", ex);
        }
    }

    private void FailPending(Exception exception)
    {
        foreach (var key in _pending.Keys)
        {
            if (_pending.TryRemove(key, out var completion))
            {
                completion.TrySetException(exception);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _runCts?.Cancel();
        lock (_streamGate)
        {
            _stream?.Dispose();
            _stream = null;
        }

        if (_runTask is not null)
        {
            try
            {
                await _runTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        FailPending(new ObjectDisposedException(nameof(GuardianClient)));
        _runCts?.Dispose();
        _writeLock.Dispose();
    }
}
