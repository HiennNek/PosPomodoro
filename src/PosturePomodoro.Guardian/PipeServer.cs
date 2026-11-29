using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Extensions.Logging;
using PosturePomodoro.Core.Ipc;
using PosturePomodoro.Core.Pomodoro;
using PosturePomodoro.Guardian.Interop;

namespace PosturePomodoro.Guardian;

/// <summary>
/// Named-pipe endpoint restricted to the active console user. The pipe name
/// contains the user SID so two logged-in users can never share a channel.
/// </summary>
public sealed class PipeServer : IAsyncDisposable
{
    private readonly GuardianState _state;
    private readonly CommandRouter _router;
    private readonly ILogger<PipeServer> _logger;
    private readonly object _clientsGate = new();
    private readonly List<ClientConnection> _clients = new();
    private readonly SemaphoreSlim _broadcastGate = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private Task? _acceptTask;
    private string? _currentSid;
    private PomodoroPhase _lastPhase = PomodoroPhase.Idle;
    private bool _disposed;

    public PipeServer(GuardianState state, CommandRouter router, ILogger<PipeServer> logger)
    {
        _state = state;
        _router = router;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        // Seed the phase so the first broadcast does not repeat a break that was
        // already restored from disk.
        _lastPhase = _state.GetSnapshot(DateTimeOffset.UtcNow).Pomodoro.Phase;
        _acceptTask = Task.Run(() => AcceptLoopAsync(_cts.Token), CancellationToken.None);
        _logger.LogInformation("Named-pipe server started.");
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cts.Cancel();
        await CloseAllAsync(cancellationToken);
        if (_acceptTask is not null)
        {
            try
            {
                await _acceptTask.WaitAsync(TimeSpan.FromSeconds(3), cancellationToken);
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
            {
            }
        }
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var sid = WtsSession.GetActiveUserSid();
            if (string.IsNullOrWhiteSpace(sid))
            {
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (!string.Equals(sid, _currentSid, StringComparison.OrdinalIgnoreCase))
            {
                await CloseAllAsync(cancellationToken).ConfigureAwait(false);
                _currentSid = sid;
                _logger.LogInformation("Serving the active user {Sid}.", sid);
            }

            NamedPipeServerStream? server = null;
            try
            {
                server = CreateServer(sid);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                await server.WaitForConnectionAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                server?.Dispose();
                continue;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Could not create or accept a Guardian pipe instance.");
                server?.Dispose();
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (server is null)
            {
                continue;
            }

            var client = new ClientConnection(server);
            AddClient(client);
            _ = HandleClientAsync(client, cancellationToken);
        }
    }

    private static NamedPipeServerStream CreateServer(string sid)
    {
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);

        var user = new SecurityIdentifier(sid);
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var network = new SecurityIdentifier(WellKnownSidType.NetworkSid, null);

        security.AddAccessRule(new PipeAccessRule(
            user,
            PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance,
            AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(system, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(admins, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(network, PipeAccessRights.FullControl, AccessControlType.Deny));

        return NamedPipeServerStreamAcl.Create(
            GuardianPipe.ForSid(sid),
            PipeDirection.InOut,
            maxNumberOfServerInstances: 8,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            inBufferSize: 0,
            outBufferSize: 0,
            pipeSecurity: security);
    }

    private async Task HandleClientAsync(ClientConnection client, CancellationToken cancellationToken)
    {
        try
        {
            await SendInitialAsync(client, cancellationToken).ConfigureAwait(false);
            while (!cancellationToken.IsCancellationRequested)
            {
                var request = await IpcProtocol.ReadAsync(client.Stream, cancellationToken).ConfigureAwait(false);
                if (request is null)
                {
                    break;
                }

                var response = _router.Handle(request);
                await client.SendAsync(response, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Pipe client failed.");
        }
        finally
        {
            RemoveClient(client);
        }
    }

    private async Task SendInitialAsync(ClientConnection client, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var snapshot = _state.GetSnapshot(now);
        await client.SendAsync(
            IpcMessage.Notification(IpcNotifications.Snapshot, snapshot),
            cancellationToken).ConfigureAwait(false);

        if (IsBreak(snapshot.Pomodoro.Phase))
        {
            await client.SendAsync(
                IpcMessage.Notification(IpcNotifications.BreakStarted, BuildBreak(snapshot, now)),
                cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task BroadcastStateAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        await _broadcastGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var snapshot = _state.GetSnapshot(now);
            await BroadcastAsync(
                IpcMessage.Notification(IpcNotifications.Snapshot, snapshot),
                cancellationToken).ConfigureAwait(false);

            var phase = snapshot.Pomodoro.Phase;
            var previous = _lastPhase;
            _lastPhase = phase;

            if (IsBreak(phase) && !IsBreak(previous))
            {
                await BroadcastAsync(
                    IpcMessage.Notification(IpcNotifications.BreakStarted, BuildBreak(snapshot, now)),
                    cancellationToken).ConfigureAwait(false);
            }
            else if (!IsBreak(phase) && IsBreak(previous))
            {
                await BroadcastAsync(
                    IpcMessage.Notification(IpcNotifications.BreakEnded, new SimpleResponse(true)),
                    cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _broadcastGate.Release();
        }
    }

    public async Task BroadcastAsync(IpcMessage message, CancellationToken cancellationToken)
    {
        ClientConnection[] clients;
        lock (_clientsGate)
        {
            clients = _clients.ToArray();
        }

        foreach (var client in clients)
        {
            try
            {
                await client.SendAsync(message, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
            {
                RemoveClient(client);
            }
        }
    }

    private static BreakNotification BuildBreak(SnapshotResponse snapshot, DateTimeOffset now)
    {
        var pomodoro = snapshot.Pomodoro;
        return new BreakNotification(
            pomodoro.Phase,
            pomodoro.PhaseEndsAtUtc ?? now,
            pomodoro.RemainingSeconds,
            snapshot.PasswordEnabled,
            !snapshot.PasswordEnabled);
    }

    private void AddClient(ClientConnection client)
    {
        lock (_clientsGate)
        {
            _clients.Add(client);
        }
    }

    private void RemoveClient(ClientConnection client)
    {
        lock (_clientsGate)
        {
            _clients.Remove(client);
        }

        client.Dispose();
    }

    private async Task CloseAllAsync(CancellationToken cancellationToken)
    {
        ClientConnection[] clients;
        lock (_clientsGate)
        {
            clients = _clients.ToArray();
            _clients.Clear();
        }

        foreach (var client in clients)
        {
            client.Dispose();
        }

        await Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        _broadcastGate.Dispose();
        _cts.Dispose();
    }

    private static bool IsBreak(PomodoroPhase phase) =>
        phase is PomodoroPhase.ShortBreak or PomodoroPhase.LongBreak;

    private sealed class ClientConnection : IDisposable
    {
        private readonly SemaphoreSlim _writeLock = new(1, 1);

        public ClientConnection(NamedPipeServerStream stream)
        {
            Stream = stream;
        }

        public NamedPipeServerStream Stream { get; }

        public async Task SendAsync(IpcMessage message, CancellationToken cancellationToken)
        {
            await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await IpcProtocol.WriteAsync(Stream, message, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _writeLock.Release();
            }
        }

        public void Dispose()
        {
            try
            {
                Stream.Dispose();
            }
            catch (IOException)
            {
            }
        }
    }
}
