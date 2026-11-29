namespace PosturePomodoro.Core.Pomodoro;

public enum PomodoroPhase
{
    Idle,
    Focus,
    ShortBreak,
    LongBreak
}

public enum PomodoroEventKind
{
    PhaseStarted,
    PhaseCompleted,
    Paused,
    Resumed,
    Stopped,
    BreakSkipped
}

public sealed record PomodoroEvent(
    PomodoroEventKind Kind,
    PomodoroPhase Phase,
    DateTimeOffset AtUtc,
    PomodoroPhase? NextPhase = null);

public sealed class PomodoroTickResult
{
    public static readonly PomodoroTickResult None = new(Array.Empty<PomodoroEvent>());

    public PomodoroTickResult(IReadOnlyList<PomodoroEvent> events) => Events = events;

    public IReadOnlyList<PomodoroEvent> Events { get; }
    public bool Changed => Events.Count > 0;

    public bool HasKind(PomodoroEventKind kind)
    {
        foreach (var item in Events)
        {
            if (item.Kind == kind)
            {
                return true;
            }
        }

        return false;
    }
}

public sealed record PomodoroSnapshot
{
    public PomodoroPhase Phase { get; init; }
    public bool IsPaused { get; init; }
    public int RemainingSeconds { get; init; }
    public int TotalSeconds { get; init; }
    public double Progress { get; init; }
    public int CyclePosition { get; init; }
    public int LongBreakInterval { get; init; }
    public int SessionsUntilLongBreak { get; init; }
    public int FocusSessionsToday { get; init; }
    public int FocusMinutesToday { get; init; }
    public PomodoroPhase? NextPhase { get; init; }
    public DateTimeOffset? PhaseEndsAtUtc { get; init; }
    public DateTimeOffset ServerTimeUtc { get; init; }
}

/// <summary>Serializable timer state used for crash/restart recovery.</summary>
public sealed class PomodoroStateDto
{
    public PomodoroPhase Phase { get; set; }
    public bool IsPaused { get; set; }
    public int RemainingSeconds { get; set; }
    public DateTimeOffset? DeadlineUtc { get; set; }
    public int CyclePosition { get; set; }
    public int FocusSessionsToday { get; set; }
    public int FocusMinutesToday { get; set; }
    public string? DayKey { get; set; }
    public DateTimeOffset? PhaseStartedUtc { get; set; }
}
