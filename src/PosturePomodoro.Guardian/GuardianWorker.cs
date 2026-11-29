using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PosturePomodoro.Core.Ipc;
using PosturePomodoro.Guardian.Security;

namespace PosturePomodoro.Guardian;

public sealed class GuardianWorker : BackgroundService
{
    private readonly GuardianOptions _options;
    private readonly GuardianState _state;
    private readonly PipeServer _pipe;
    private readonly AgentSupervisor _supervisor;
    private readonly ILogger<GuardianWorker> _logger;

    public GuardianWorker(
        GuardianOptions options,
        GuardianState state,
        PipeServer pipe,
        AgentSupervisor supervisor,
        ILogger<GuardianWorker> logger)
    {
        _options = options;
        _state = state;
        _pipe = pipe;
        _supervisor = supervisor;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var now = DateTimeOffset.UtcNow;
        if (_options.HardenDataDirectory)
        {
            ProgramDataSecurity.Ensure(_options.DataDirectory, _logger);
        }
        else
        {
            try
            {
                Directory.CreateDirectory(_options.DataDirectory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(
                    ex,
                    "Data directory {Data} is not writable; settings will not persist.",
                    _options.DataDirectory);
            }
        }

        _state.Initialize(now);
        await _pipe.StartAsync(stoppingToken).ConfigureAwait(false);

        _logger.LogInformation(
            "Guardian started. Data={Data} Agent={Agent}",
            _options.DataDirectory,
            _options.AgentPath);

        var lastBroadcast = DateTimeOffset.MinValue;
        var lastSave = now;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                var current = DateTimeOffset.UtcNow;
                try
                {
                    var result = _state.Tick(current);

                    if (result.Changed || (current - lastBroadcast).TotalSeconds >= 1)
                    {
                        await _pipe.BroadcastStateAsync(current, stoppingToken).ConfigureAwait(false);
                        lastBroadcast = current;
                    }

                    if (_state.ShouldRequestLock(current))
                    {
                        _logger.LogWarning("Break overlay unavailable; requesting a workstation lock.");
                        await _pipe.BroadcastAsync(
                            IpcMessage.Notification(
                                IpcNotifications.LockNow,
                                new LockNowNotification("Không thể hiện màn hình nghỉ.")),
                            stoppingToken).ConfigureAwait(false);
                    }

                    _supervisor.Tick(current);

                    if ((current - lastSave).TotalSeconds >= 15)
                    {
                        _state.SaveIfDue(current);
                        lastSave = current;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Guardian tick failed.");
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            await _pipe.StopAsync(CancellationToken.None).ConfigureAwait(false);
            _logger.LogInformation("Guardian stopped.");
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await _pipe.StopAsync(cancellationToken).ConfigureAwait(false);
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }
}
