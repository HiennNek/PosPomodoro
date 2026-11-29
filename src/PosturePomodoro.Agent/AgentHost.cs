using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using PosturePomodoro.Agent.Camera;
using PosturePomodoro.Agent.Services;
using PosturePomodoro.Agent.Tray;
using PosturePomodoro.Agent.UI;
using PosturePomodoro.Core;
using PosturePomodoro.Core.Ipc;
using PosturePomodoro.Core.Posture;
using PosturePomodoro.Core.Pomodoro;
using PosturePomodoro.Core.Settings;

namespace PosturePomodoro.Agent;

/// <summary>
/// Wires the Guardian connection, tray, camera pipeline and break overlays.
/// Everything the Guardian owns is treated as authoritative; the agent never
/// persists the timer or the password hash.
/// </summary>
public sealed class AgentHost : IDisposable
{
    private readonly DispatcherQueue _dispatcher;
    private readonly bool _showWindowOnStart;
    private GuardianClient? _client;
    private PosturePipeline? _posture;
    private TrayIcon? _tray;
    private OverlayManager? _overlay;
    private SettingsWindow? _settingsWindow;
    private SetupWindow? _setupWindow;
    private CalibrationPreviewWindow? _previewWindow;
    private DispatcherQueueTimer? _heartbeatTimer;
    private SnapshotResponse? _snapshot;
    private AppSettings _settings = new();
    private string _settingsSignature = string.Empty;
    private bool _disposed;

    public AgentHost(DispatcherQueue dispatcher, bool showWindowOnStart = false)
    {
        _dispatcher = dispatcher;
        _showWindowOnStart = showWindowOnStart;
    }

    public void Start()
    {
        _client = new GuardianClient();
        _posture = new PosturePipeline();
        _overlay = new OverlayManager(_dispatcher);

        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
        _tray = new TrayIcon(iconPath);

        _client.SnapshotReceived += OnSnapshot;
        _client.BreakStarted += OnBreakStarted;
        _client.BreakEnded += OnBreakEnded;
        _client.LockRequested += OnLockRequested;
        _client.ConnectionChanged += OnConnectionChanged;

        _posture.WarningRaised += OnPostureWarning;
        _posture.StatusChanged += OnPostureStatusChanged;
        _posture.CalibrationStarted += OnCalibrationStarted;
        _posture.PreviewFrame += OnPreviewFrame;
        _posture.Updated += OnPostureUpdated;

        _tray.SettingsRequested += OpenSettings;
        _tray.StartFocusRequested += () => SendCommand(IpcCommands.StartFocus);
        _tray.PauseRequested += () => SendCommand(IpcCommands.Pause);
        _tray.ResumeRequested += () => SendCommand(IpcCommands.Resume);
        _tray.StopRequested += () => SendCommand(IpcCommands.Stop);
        _tray.SkipBreakRequested += () => _overlay?.FocusPrimary();
        _tray.CalibrateRequested += Calibrate;
        _tray.TogglePostureRequested += TogglePosture;
        _tray.ExitRequested += () => Application.Current.Exit();

        _client.Start();

        _heartbeatTimer = _dispatcher.CreateTimer();
        _heartbeatTimer.Interval = TimeSpan.FromSeconds(1);
        _heartbeatTimer.IsRepeating = true;
        _heartbeatTimer.Tick += (_, _) => SendHeartbeat();
        _heartbeatTimer.Start();

        AgentLog.Info("Agent host started.");

        if (_showWindowOnStart)
        {
            OpenSettings();
        }
    }

    private void OnSnapshot(SnapshotResponse snapshot)
    {
        _dispatcher.TryEnqueue(() => ApplySnapshot(snapshot));
    }

    private void ApplySnapshot(SnapshotResponse snapshot)
    {
        if (_disposed)
        {
            return;
        }

        _snapshot = snapshot;
        _settings = snapshot.Settings;
        _tray?.Update(snapshot.Pomodoro, true, _posture?.IsPaused ?? false);
        _settingsWindow?.ApplySnapshot(snapshot);
        _setupWindow?.ApplySnapshot(snapshot);

        if (_overlay is not null)
        {
            if (snapshot.Pomodoro.Phase is PomodoroPhase.ShortBreak or PomodoroPhase.LongBreak)
            {
                if (!_overlay.IsActive)
                {
                    _overlay.Show(BuildBreakNotification(snapshot), SkipBreakAsync, BeginHoldAsync);
                }

                _overlay.UpdateFromSnapshot(snapshot.Pomodoro, snapshot.PasswordEnabled);
            }
            else if (_overlay.IsActive)
            {
                _overlay.Hide();
            }
        }

        var signature = Signature(snapshot.Settings);
        if (signature == _settingsSignature)
        {
            return;
        }

        _settingsSignature = signature;
        _posture?.UpdateSettings(snapshot.Settings);
        if (snapshot.Settings.Posture.Enabled)
        {
            _ = StartPostureAsync(snapshot.Settings);
        }
    }

    private async Task StartPostureAsync(AppSettings settings)
    {
        if (_posture is null)
        {
            return;
        }

        try
        {
            var started = await _posture.StartAsync(settings);
            if (!started)
            {
                _tray?.ShowBalloon("Kiểm tra tư thế", _posture.Status, warning: false);
            }
        }
        catch (Exception ex)
        {
            AgentLog.Error("Posture pipeline could not start.", ex);
        }
    }

    private void OnBreakStarted(BreakNotification info)
    {
        _dispatcher.TryEnqueue(() => _overlay?.Show(info, SkipBreakAsync, BeginHoldAsync));
    }

    private void OnBreakEnded()
    {
        _dispatcher.TryEnqueue(() => _overlay?.Hide());
    }

    private void OnLockRequested(string reason)
    {
        _dispatcher.TryEnqueue(() =>
        {
            AgentLog.Warn("Locking the workstation: " + reason);
            if (!NativeMethods.LockWorkStation())
            {
                AgentLog.Error("LockWorkStation failed.");
            }
        });
    }

    private void OnConnectionChanged(bool connected)
    {
        _dispatcher.TryEnqueue(() =>
        {
            _tray?.Update(_snapshot?.Pomodoro, connected, _posture?.IsPaused ?? false);
            if (connected)
            {
                SendCommand(IpcCommands.GetSnapshot);
            }
        });
    }

    private void OnPostureWarning(string message)
    {
        _dispatcher.TryEnqueue(() =>
        {
            if (_settings.Posture.ShowToast)
            {
                _tray?.ShowBalloon(
                    "Kiểm tra tư thế",
                    message,
                    warning: true,
                    playSound: _settings.Posture.PlaySound);
            }
            else if (_settings.Posture.PlaySound)
            {
                NativeMethods.MessageBeep(NativeMethods.MbIconExclamation);
            }
        });
    }

    private void OnPostureStatusChanged(string status)
    {
        _dispatcher.TryEnqueue(() =>
        {
            _settingsWindow?.SetPostureStatus(status);
            _setupWindow?.SetPostureStatus(status);
        });
    }

    /// <summary>Shows the settings window, e.g. when the user launches the app again.</summary>
    public void ShowSettings() => _dispatcher.TryEnqueue(OpenSettings);

    /// <summary>Shows the first-run setup wizard requested by the installer.</summary>
    public void ShowSetup() => _dispatcher.TryEnqueue(OpenSetup);

    private void OpenSetup()
    {
        if (_client is null || _posture is null)
        {
            return;
        }

        if (_setupWindow is not null)
        {
            _setupWindow.Activate();
            return;
        }

        var window = new SetupWindow(_client, _posture, _snapshot);
        window.Closed += (_, _) => _setupWindow = null;
        _setupWindow = window;
        window.Activate();
    }

    private void OpenSettings()
    {
        if (_client is null || _posture is null)
        {
            return;
        }

        if (_settingsWindow is not null)
        {
            _settingsWindow.Activate();
            return;
        }

        var window = new SettingsWindow(_client, _posture, _snapshot);
        window.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow = window;
        window.Activate();
    }

    private void Calibrate()
    {
        if (_posture is not null && !_settings.Posture.Enabled)
        {
            _posture.SetEnabled(true);
        }

        _posture?.BeginCalibration();
        _tray?.ShowBalloon(
            "Hiệu chỉnh tư thế",
            "Hãy ngồi đúng tư thế trong 10 giây.",
            warning: false);
    }

    private void OnCalibrationStarted()
    {
        _dispatcher.TryEnqueue(() =>
        {
            if (_previewWindow is not null)
            {
                _previewWindow.Activate();
                return;
            }

            var window = new CalibrationPreviewWindow(() => _posture?.CancelCalibration());
            window.Closed += (_, _) => _previewWindow = null;
            _previewWindow = window;
            window.Activate();
        });
    }

    private void OnPreviewFrame(FrameData frame)
    {
        _dispatcher.TryEnqueue(() => _previewWindow?.ShowFrame(frame));
    }

    private void OnPostureUpdated(PostureUpdate update)
    {
        if (update.CalibrationCompleted || update.CalibrationFailed)
        {
            _dispatcher.TryEnqueue(() =>
            {
                _previewWindow?.ClosePreview();
                _previewWindow = null;
            });
        }
    }

    private void TogglePosture()
    {
        if (_posture is null)
        {
            return;
        }

        var paused = !_posture.IsPaused;
        _posture.SetPaused(paused);
        _tray?.Update(_snapshot?.Pomodoro, _client?.IsConnected ?? false, paused);
    }

    private async void SendCommand(string command, object? payload = null)
    {
        if (_client is null)
        {
            return;
        }

        try
        {
            await _client.SendCommandAsync(command, payload);
        }
        catch (GuardianException ex)
        {
            _tray?.ShowBalloon("Posture Pomodoro", ex.Message, warning: false);
        }
        catch (Exception ex)
        {
            AgentLog.Warn($"Command {command} failed: {ex.Message}");
        }
    }

    /// <summary>Tells the Guardian that the no-password skip hold has started.</summary>
    private async Task BeginHoldAsync()
    {
        if (_client is null)
        {
            return;
        }

        try
        {
            await _client.SendCommandAsync(IpcCommands.BeginBreakSkip);
        }
        catch (Exception ex)
        {
            AgentLog.Warn($"Could not start the break hold: {ex.Message}");
        }
    }

    private async Task<SkipOutcome> SkipBreakAsync(string? password)
    {
        if (_client is null)
        {
            return new SkipOutcome(false, "Chưa kết nối tới Guardian.");
        }

        try
        {
            await _client.SendCommandAsync(
                IpcCommands.SkipBreak,
                new SkipBreakRequest(password));
            return new SkipOutcome(true);
        }
        catch (GuardianException ex)
        {
            return new SkipOutcome(false, ex.Message);
        }
        catch (Exception ex)
        {
            AgentLog.Error("Break skip failed.", ex);
            return new SkipOutcome(false, "Không thể kết nối Guardian. Hãy thử lại.");
        }
    }

    private void SendHeartbeat()
    {
        if (_client is null)
        {
            return;
        }

        var heartbeat = new HeartbeatRequest(
            _overlay?.IsActive ?? false,
            _posture?.IsRunning ?? false,
            _settings.Posture.DetectionFps);

        var message = IpcMessage.Request(
            IpcCommands.Heartbeat,
            Guid.NewGuid().ToString("N"),
            heartbeat);
        _ = _client.SendFireAndForgetAsync(message);
    }

    private static BreakNotification BuildBreakNotification(SnapshotResponse snapshot) => new(
        snapshot.Pomodoro.Phase,
        snapshot.Pomodoro.PhaseEndsAtUtc
            ?? DateTimeOffset.UtcNow.AddSeconds(snapshot.Pomodoro.RemainingSeconds),
        snapshot.Pomodoro.RemainingSeconds,
        snapshot.PasswordEnabled,
        !snapshot.PasswordEnabled);

    private static string Signature(AppSettings settings) =>
        Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(settings, JsonDefaults.Options));

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _heartbeatTimer?.Stop();
        _settingsWindow?.Close();
        _settingsWindow = null;
        _setupWindow?.Close();
        _setupWindow = null;
        _previewWindow?.ClosePreview();
        _previewWindow = null;
        _overlay?.Dispose();
        _tray?.Dispose();
        _posture?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _client?.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}
