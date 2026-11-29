namespace PosturePomodoro.Core.Settings;

/// <summary>Everything the agent is allowed to see. The password hash never leaves the service.</summary>
public sealed class AppSettings
{
    public int SchemaVersion { get; set; } = 1;
    public PomodoroSettings Pomodoro { get; set; } = new();
    public PostureSettings Posture { get; set; } = new();

    /// <summary>When false the Guardian does not relaunch or auto-start the agent.</summary>
    public bool AutoStart { get; set; } = true;

    /// <summary>Lock the workstation if the break overlay cannot be shown for two minutes.</summary>
    public bool LockOnOverlayFailure { get; set; } = true;

    public DateTimeOffset? LastModifiedUtc { get; set; }

    public AppSettings Clone() => new()
    {
        SchemaVersion = SchemaVersion,
        Pomodoro = Pomodoro.Clone(),
        Posture = Posture.Clone(),
        AutoStart = AutoStart,
        LockOnOverlayFailure = LockOnOverlayFailure,
        LastModifiedUtc = LastModifiedUtc
    };

    public AppSettings Normalized()
    {
        var copy = Clone();
        copy.Pomodoro = copy.Pomodoro.Normalized();
        copy.Posture = copy.Posture.Normalized();
        copy.SchemaVersion = Math.Max(1, copy.SchemaVersion);
        return copy;
    }
}
