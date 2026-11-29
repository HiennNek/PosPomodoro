namespace PosturePomodoro.Core.Settings;

public enum PomodoroPreset
{
    Focus45,
    Focus25,
    Focus50,
    Focus90,
    Custom
}

/// <summary>Pomodoro configuration. Durations are whole minutes.</summary>
public sealed class PomodoroSettings
{
    public PomodoroPreset Preset { get; set; } = PomodoroPreset.Focus45;
    public int FocusMinutes { get; set; } = 45;
    public int ShortBreakMinutes { get; set; } = 5;
    public int LongBreakMinutes { get; set; } = 20;
    public int LongBreakInterval { get; set; } = 4;

    /// <summary>When false, the app waits for the student to start the next focus block.</summary>
    public bool AutoStartFocus { get; set; }

    /// <summary>
    /// Start the first focus block automatically when the Guardian starts.
    /// On by default so the timer is already running after the first-run setup.
    /// </summary>
    public bool StartOnLaunch { get; set; } = true;

    public PomodoroSettings Clone() => (PomodoroSettings)MemberwiseClone();

    public PomodoroSettings Normalized()
    {
        var copy = Clone();
        copy.FocusMinutes = Math.Clamp(copy.FocusMinutes, 1, 240);
        copy.ShortBreakMinutes = Math.Clamp(copy.ShortBreakMinutes, 1, 60);
        copy.LongBreakMinutes = Math.Clamp(copy.LongBreakMinutes, 1, 120);
        copy.LongBreakInterval = Math.Clamp(copy.LongBreakInterval, 1, 12);
        return copy;
    }

    public static (int Focus, int ShortBreak) PresetDurations(PomodoroPreset preset) => preset switch
    {
        PomodoroPreset.Focus45 => (45, 5),
        PomodoroPreset.Focus25 => (25, 5),
        PomodoroPreset.Focus50 => (50, 10),
        PomodoroPreset.Focus90 => (90, 20),
        _ => (45, 5)
    };

    public void ApplyPreset(PomodoroPreset preset)
    {
        Preset = preset;
        if (preset == PomodoroPreset.Custom)
        {
            return;
        }

        var (focus, shortBreak) = PresetDurations(preset);
        FocusMinutes = focus;
        ShortBreakMinutes = shortBreak;
        LongBreakMinutes = preset == PomodoroPreset.Focus90 ? 30 : 20;
    }
}
