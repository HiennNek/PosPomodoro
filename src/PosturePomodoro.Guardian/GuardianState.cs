using Microsoft.Extensions.Logging;
using PosturePomodoro.Core.Ipc;
using PosturePomodoro.Core.Pomodoro;
using PosturePomodoro.Core.Security;
using PosturePomodoro.Core.Settings;

namespace PosturePomodoro.Guardian;

public sealed record GuardianActionResult(
    bool Success,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    object? Payload = null)
{
    public static GuardianActionResult Ok(object? payload = null) => new(true, Payload: payload);

    public static GuardianActionResult Fail(string code, string message) =>
        new(false, code, message);
}

/// <summary>
/// Owns the authoritative timer, settings, password hash and break policy.
/// Everything is guarded by one lock; Argon2 work is intentionally short.
/// </summary>
public sealed class GuardianState
{
    /// <summary>The no-password break skip requires this much server-measured hold time.</summary>
    public const int HoldToSkipSeconds = 10;

    // The overlay's hold timer starts on the same machine, but a command can
    // arrive a few milliseconds before the corresponding press is registered.
    private static readonly TimeSpan HoldTolerance = TimeSpan.FromMilliseconds(500);

    private readonly SettingsStore _store;
    private readonly TimerStateStore _timerStore;
    private readonly ILogger<GuardianState> _logger;
    private readonly object _gate = new();

    private PersistedSettings _persisted = new();
    private AppSettings _settings = new();
    private PomodoroEngine? _engine;
    private DateTimeOffset? _breakStartedUtc;
    private DateTimeOffset? _holdStartedUtc;
    private DateTimeOffset _lastHeartbeatUtc = DateTimeOffset.MinValue;
    private bool _overlayActive;
    private bool _overlaySeenThisBreak;
    private bool _lockRequestedThisBreak;
    private bool _dirty;
    private bool _initialized;

    public GuardianState(
        SettingsStore store,
        TimerStateStore timerStore,
        ILogger<GuardianState> logger)
    {
        _store = store;
        _timerStore = timerStore;
        _logger = logger;
    }

    public AppSettings Settings
    {
        get
        {
            lock (_gate)
            {
                EnsureInitializedLocked();
                return _settings.Clone();
            }
        }
    }

    public bool PasswordEnabled
    {
        get
        {
            lock (_gate)
            {
                EnsureInitializedLocked();
                return _persisted.Password is not null;
            }
        }
    }

    public void Initialize(DateTimeOffset now)
    {
        lock (_gate)
        {
            EnsureInitializedLocked(now);
        }
    }

    private void EnsureInitializedLocked(DateTimeOffset? nowOverride = null)
    {
        if (_initialized)
        {
            return;
        }

        var now = nowOverride ?? DateTimeOffset.UtcNow;
        try
        {
            _persisted = _store.Load();
        }
        catch (SettingsTamperException ex)
        {
            _logger.LogError(ex, "Settings failed integrity checks. Starting with defaults.");
            TryPreserveCorruptSettings();
            _persisted = new PersistedSettings();
        }

        _settings = (_persisted.App ?? new AppSettings()).Normalized();
        _persisted.App = _settings;
        _engine = new PomodoroEngine(_settings.Pomodoro, now);

        var timerState = _timerStore.Load();
        if (timerState is not null)
        {
            _engine.Restore(timerState, now);
        }

        // "Pomodoro runs by default" is on by default: when the service starts
        // with no active block, begin the first focus session immediately.
        // Restored focus/break blocks are left alone.
        if (_settings.Pomodoro.StartOnLaunch && _engine.Phase == PomodoroPhase.Idle)
        {
            _engine.Start(now);
        }

        _initialized = true;
        _dirty = true;
        SaveLocked(now);
    }

    private void TryPreserveCorruptSettings()
    {
        try
        {
            if (File.Exists(_store.SettingsPath))
            {
                var backup = _store.SettingsPath + ".corrupt-" + DateTime.Now.ToString("yyyyMMddHHmmss");
                File.Copy(_store.SettingsPath, backup, overwrite: true);
                _logger.LogWarning("Corrupt settings preserved at {Path}.", backup);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not preserve the corrupt settings file.");
        }
    }

    public SnapshotResponse GetSnapshot(DateTimeOffset now)
    {
        lock (_gate)
        {
            EnsureInitializedLocked(now);
            var pomodoro = _engine!.GetSnapshot(now);
            UpdateBreakTracking(pomodoro.Phase, now);
            return new SnapshotResponse(
                pomodoro,
                _settings.Clone(),
                _persisted.Password is not null,
                _persisted.LockedUntilUtc is { } until && until > now ? until : null,
                GuardianConstants.Version,
                now);
        }
    }

    public PomodoroTickResult Tick(DateTimeOffset now)
    {
        lock (_gate)
        {
            EnsureInitializedLocked(now);
            var result = _engine!.Tick(now);
            var snapshot = _engine.GetSnapshot(now);
            UpdateBreakTracking(snapshot.Phase, now);
            if (result.Changed)
            {
                _dirty = true;
                SaveLocked(now);
            }

            return result;
        }
    }

    public GuardianActionResult StartFocus(DateTimeOffset now)
    {
        lock (_gate)
        {
            EnsureInitializedLocked(now);
            var result = _engine!.Start(now);
            return AfterTimerChange(result, now);
        }
    }

    public GuardianActionResult Pause(DateTimeOffset now)
    {
        lock (_gate)
        {
            EnsureInitializedLocked(now);
            return AfterTimerChange(_engine!.Pause(now), now);
        }
    }

    public GuardianActionResult Resume(DateTimeOffset now)
    {
        lock (_gate)
        {
            EnsureInitializedLocked(now);
            return AfterTimerChange(_engine!.Resume(now), now);
        }
    }

    public GuardianActionResult Stop(DateTimeOffset now)
    {
        lock (_gate)
        {
            EnsureInitializedLocked(now);
            if (_engine!.Phase is PomodoroPhase.ShortBreak or PomodoroPhase.LongBreak)
            {
                return GuardianActionResult.Fail(
                    IpcErrorCodes.InvalidState,
                    "Chỉ có thể kết thúc giờ nghỉ bằng mật khẩu hoặc kéo thanh trượt 10 giây.");
            }

            return AfterTimerChange(_engine.Stop(now), now);
        }
    }

    /// <summary>
    /// Records the start of a no-password hold. The Guardian, not the agent,
    /// decides when ten seconds have elapsed.
    /// </summary>
    public GuardianActionResult BeginBreakSkip(DateTimeOffset now)
    {
        lock (_gate)
        {
            EnsureInitializedLocked(now);
            if (_engine!.Phase is not (PomodoroPhase.ShortBreak or PomodoroPhase.LongBreak))
            {
                return GuardianActionResult.Fail(IpcErrorCodes.InvalidState, "Không có giờ nghỉ nào đang diễn ra.");
            }

            if (_persisted.Password is null)
            {
                _holdStartedUtc = now;
            }

            return GuardianActionResult.Ok(new SimpleResponse(true));
        }
    }

    public GuardianActionResult SkipBreak(string? password, DateTimeOffset now)
    {
        lock (_gate)
        {
            EnsureInitializedLocked(now);
            if (_engine!.Phase is not (PomodoroPhase.ShortBreak or PomodoroPhase.LongBreak))
            {
                return GuardianActionResult.Fail(IpcErrorCodes.InvalidState, "Không có giờ nghỉ nào đang diễn ra.");
            }

            if (_persisted.Password is not null)
            {
                var auth = CheckPasswordLocked(password, now);
                if (!auth.Success)
                {
                    return auth;
                }
            }
            else if (_holdStartedUtc is not { } started ||
                     now - started < TimeSpan.FromSeconds(HoldToSkipSeconds) - HoldTolerance)
            {
                return GuardianActionResult.Fail(
                    IpcErrorCodes.Validation,
                    $"Hãy kéo thanh trượt đến đầu và đợi {HoldToSkipSeconds} giây để kết thúc giờ nghỉ.");
            }

            _holdStartedUtc = null;
            var result = _engine.SkipBreak(now);
            return AfterTimerChange(result, now);
        }
    }

    public GuardianActionResult UpdateSettings(AppSettings settings, string? password, DateTimeOffset now)
    {
        lock (_gate)
        {
            EnsureInitializedLocked(now);
            if (_persisted.Password is not null)
            {
                var auth = CheckPasswordLocked(password, now);
                if (!auth.Success)
                {
                    return auth;
                }
            }

            var normalized = settings.Normalized();
            normalized.LastModifiedUtc = now;
            var wasStartOnLaunch = _settings.Pomodoro.StartOnLaunch;
            _settings = normalized;
            _persisted.App = normalized;
            _engine!.ApplySettings(normalized.Pomodoro);

            // Turning the option on while the timer is idle starts a session
            // right away, including when the wizard saves for the first time.
            if (normalized.Pomodoro.StartOnLaunch && !wasStartOnLaunch &&
                _engine.Phase == PomodoroPhase.Idle)
            {
                _engine.Start(now);
            }

            _dirty = true;
            SaveLocked(now);
            return GuardianActionResult.Ok(new SimpleResponse(true));
        }
    }

    public GuardianActionResult SetPassword(string newPassword, DateTimeOffset now)
    {
        lock (_gate)
        {
            EnsureInitializedLocked(now);
            if (_persisted.Password is not null)
            {
                return GuardianActionResult.Fail(
                    IpcErrorCodes.InvalidState,
                    "Đã đặt mật khẩu. Hãy dùng chức năng đổi mật khẩu.");
            }

            var validation = PasswordPolicy.Validate(newPassword);
            if (validation is not null)
            {
                return GuardianActionResult.Fail(IpcErrorCodes.Validation, validation);
            }

            var recovery = RecoveryCode.Generate();
            _persisted.Password = new PasswordRecord(PasswordHasher.Hash(newPassword), now);
            _persisted.RecoveryHash = PasswordHasher.Hash(RecoveryCode.Normalize(recovery));
            ResetFailuresLocked();
            _dirty = true;
            SaveLocked(now);
            return GuardianActionResult.Ok(new SetPasswordResponse(recovery));
        }
    }

    public GuardianActionResult ChangePassword(string currentPassword, string newPassword, DateTimeOffset now)
    {
        lock (_gate)
        {
            EnsureInitializedLocked(now);
            if (_persisted.Password is null)
            {
                return GuardianActionResult.Fail(IpcErrorCodes.InvalidState, "Chưa đặt mật khẩu.");
            }

            var auth = CheckPasswordLocked(currentPassword, now);
            if (!auth.Success)
            {
                return auth;
            }

            var validation = PasswordPolicy.Validate(newPassword);
            if (validation is not null)
            {
                return GuardianActionResult.Fail(IpcErrorCodes.Validation, validation);
            }

            var recovery = RecoveryCode.Generate();
            _persisted.Password = new PasswordRecord(PasswordHasher.Hash(newPassword), now);
            _persisted.RecoveryHash = PasswordHasher.Hash(RecoveryCode.Normalize(recovery));
            ResetFailuresLocked();
            _dirty = true;
            SaveLocked(now);
            return GuardianActionResult.Ok(new SetPasswordResponse(recovery));
        }
    }

    public GuardianActionResult RemovePassword(string currentPassword, DateTimeOffset now)
    {
        lock (_gate)
        {
            EnsureInitializedLocked(now);
            if (_persisted.Password is null)
            {
                return GuardianActionResult.Fail(IpcErrorCodes.InvalidState, "Chưa đặt mật khẩu.");
            }

            var auth = CheckPasswordLocked(currentPassword, now);
            if (!auth.Success)
            {
                return auth;
            }

            _persisted.Password = null;
            _persisted.RecoveryHash = null;
            ResetFailuresLocked();
            _dirty = true;
            SaveLocked(now);
            return GuardianActionResult.Ok(new SimpleResponse(true));
        }
    }

    public PasswordVerificationResponse VerifyPassword(string password, DateTimeOffset now)
    {
        lock (_gate)
        {
            EnsureInitializedLocked(now);
            if (_persisted.Password is null)
            {
                return new PasswordVerificationResponse(true, 0, null);
            }

            if (_persisted.LockedUntilUtc is { } lockedUntil && lockedUntil > now)
            {
                return new PasswordVerificationResponse(
                    false,
                    (int)Math.Ceiling((lockedUntil - now).TotalSeconds),
                    "Quá nhiều lần thử. Hãy đợi rồi thử lại.");
            }

            if (PasswordHasher.Verify(password, _persisted.Password.Hash))
            {
                ResetFailuresLocked();
                _dirty = true;
                SaveLocked(now);
                return new PasswordVerificationResponse(true, 0, null);
            }

            var retry = RecordFailureLocked(now);
            return new PasswordVerificationResponse(false, retry, "Mật khẩu không đúng.");
        }
    }

    public GuardianActionResult Recover(string recoveryCode, string newPassword, DateTimeOffset now)
    {
        lock (_gate)
        {
            EnsureInitializedLocked(now);
            if (_persisted.RecoveryHash is null)
            {
                return GuardianActionResult.Fail(IpcErrorCodes.InvalidState, "Không có mã khôi phục.");
            }

            if (_persisted.LockedUntilUtc is { } lockedUntil && lockedUntil > now)
            {
                var retry = (int)Math.Ceiling((lockedUntil - now).TotalSeconds);
                return GuardianActionResult.Fail(
                    IpcErrorCodes.PasswordLocked,
                    $"Quá nhiều lần thử. Hãy thử lại sau {retry} giây.");
            }

            var normalized = RecoveryCode.Normalize(recoveryCode);
            if (!RecoveryCode.IsWellFormed(normalized) ||
                !PasswordHasher.Verify(normalized, _persisted.RecoveryHash))
            {
                var retry = RecordFailureLocked(now);
                return GuardianActionResult.Fail(
                    IpcErrorCodes.PasswordInvalid,
                    $"Mã khôi phục không đúng. Hãy thử lại sau {retry} giây.");
            }

            var validation = PasswordPolicy.Validate(newPassword);
            if (validation is not null)
            {
                return GuardianActionResult.Fail(IpcErrorCodes.Validation, validation);
            }

            var newRecovery = RecoveryCode.Generate();
            _persisted.Password = new PasswordRecord(PasswordHasher.Hash(newPassword), now);
            _persisted.RecoveryHash = PasswordHasher.Hash(RecoveryCode.Normalize(newRecovery));
            ResetFailuresLocked();
            _dirty = true;
            SaveLocked(now);
            return GuardianActionResult.Ok(new SetPasswordResponse(newRecovery));
        }
    }

    public void Heartbeat(HeartbeatRequest request, DateTimeOffset now)
    {
        lock (_gate)
        {
            EnsureInitializedLocked(now);
            _lastHeartbeatUtc = now;
            _overlayActive = request.BreakOverlayActive;
            if (request.BreakOverlayActive)
            {
                _overlaySeenThisBreak = true;
            }
        }
    }

    /// <summary>True at most once per break, two minutes after the break began.</summary>
    public bool ShouldRequestLock(DateTimeOffset now)
    {
        lock (_gate)
        {
            EnsureInitializedLocked(now);
            if (!_settings.LockOnOverlayFailure ||
                _lockRequestedThisBreak ||
                _overlaySeenThisBreak ||
                _breakStartedUtc is null ||
                !IsBreak(_engine!.Phase))
            {
                return false;
            }

            if ((now - _breakStartedUtc.Value).TotalSeconds < 120)
            {
                return false;
            }

            _lockRequestedThisBreak = true;
            return true;
        }
    }

    public void SaveIfDue(DateTimeOffset now)
    {
        lock (_gate)
        {
            EnsureInitializedLocked(now);
            if (!_dirty)
            {
                return;
            }

            SaveLocked(now);
        }
    }

    private GuardianActionResult AfterTimerChange(PomodoroTickResult result, DateTimeOffset now)
    {
        if (result.Changed)
        {
            _dirty = true;
            SaveLocked(now);
        }

        return GuardianActionResult.Ok(new SimpleResponse(true));
    }

    private GuardianActionResult CheckPasswordLocked(string? password, DateTimeOffset now)
    {
        if (_persisted.Password is null)
        {
            return GuardianActionResult.Ok();
        }

        if (_persisted.LockedUntilUtc is { } lockedUntil && lockedUntil > now)
        {
            var retry = (int)Math.Ceiling((lockedUntil - now).TotalSeconds);
            return GuardianActionResult.Fail(
                IpcErrorCodes.PasswordLocked,
                $"Quá nhiều lần thử. Hãy thử lại sau {retry} giây.");
        }

        if (PasswordHasher.Verify(password ?? string.Empty, _persisted.Password.Hash))
        {
            ResetFailuresLocked();
            _dirty = true;
            SaveLocked(now);
            return GuardianActionResult.Ok();
        }

        var retryAfter = RecordFailureLocked(now);
        return GuardianActionResult.Fail(
            IpcErrorCodes.PasswordInvalid,
            $"Mật khẩu không đúng. Hãy thử lại sau {retryAfter} giây.");
    }

    private int RecordFailureLocked(DateTimeOffset now)
    {
        _persisted.FailedAttempts = Math.Max(0, _persisted.FailedAttempts) + 1;
        var delay = PasswordThrottle.ComputeDelaySeconds(_persisted.FailedAttempts);
        _persisted.LockedUntilUtc = now + TimeSpan.FromSeconds(delay);
        _dirty = true;
        SaveLocked(now);
        _logger.LogWarning("Password attempt failed ({Attempts}); locked for {Delay}s.", _persisted.FailedAttempts, delay);
        return delay;
    }

    private void ResetFailuresLocked()
    {
        _persisted.FailedAttempts = 0;
        _persisted.LockedUntilUtc = null;
    }

    private void UpdateBreakTracking(PomodoroPhase phase, DateTimeOffset now)
    {
        if (IsBreak(phase))
        {
            if (_breakStartedUtc is null)
            {
                _breakStartedUtc = now;
                _holdStartedUtc = null;
                _overlaySeenThisBreak = false;
                _lockRequestedThisBreak = false;
            }
        }
        else
        {
            _breakStartedUtc = null;
            _holdStartedUtc = null;
            _overlaySeenThisBreak = false;
            _lockRequestedThisBreak = false;
        }
    }

    private static bool IsBreak(PomodoroPhase phase) =>
        phase is PomodoroPhase.ShortBreak or PomodoroPhase.LongBreak;

    private void SaveLocked(DateTimeOffset now)
    {
        try
        {
            _persisted.App = _settings.Clone();
            _store.Save(_persisted);
            _timerStore.Save(_engine!.ExportState(now));
            _dirty = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SettingsTamperException)
        {
            _logger.LogError(ex, "Could not persist settings/timer state.");
        }
    }
}
