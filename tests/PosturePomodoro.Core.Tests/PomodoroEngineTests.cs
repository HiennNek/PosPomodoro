using PosturePomodoro.Core.Pomodoro;
using PosturePomodoro.Core.Settings;
using Xunit;

namespace PosturePomodoro.Core.Tests;

public sealed class PomodoroEngineTests
{
    private static readonly DateTimeOffset Start = new(2026, 5, 4, 9, 0, 0, TimeSpan.Zero);

    private static PomodoroSettings Settings(bool autoStartFocus = false) => new()
    {
        FocusMinutes = 25,
        ShortBreakMinutes = 5,
        LongBreakMinutes = 20,
        LongBreakInterval = 4,
        AutoStartFocus = autoStartFocus
    };

    [Fact]
    public void FocusCompletionStartsShortBreakAndCountsSession()
    {
        var engine = new PomodoroEngine(Settings(), Start);

        engine.Start(Start);
        var result = engine.Tick(Start.AddMinutes(25));
        var snapshot = engine.GetSnapshot(Start.AddMinutes(25));

        Assert.True(result.HasKind(PomodoroEventKind.PhaseCompleted));
        Assert.Equal(PomodoroPhase.ShortBreak, snapshot.Phase);
        Assert.Equal(1, snapshot.FocusSessionsToday);
        Assert.Equal(25, snapshot.FocusMinutesToday);
        Assert.Equal(5 * 60, snapshot.RemainingSeconds);
    }

    [Fact]
    public void FourthFocusStartsLongBreak()
    {
        var engine = new PomodoroEngine(Settings(), Start);
        var now = Start;

        for (var session = 1; session <= 4; session++)
        {
            engine.Start(now);
            now = now.AddMinutes(25);
            engine.Tick(now);
            var snapshot = engine.GetSnapshot(now);

            if (session < 4)
            {
                Assert.Equal(PomodoroPhase.ShortBreak, snapshot.Phase);
                now = now.AddMinutes(5);
                engine.Tick(now);
                Assert.Equal(PomodoroPhase.Idle, engine.Phase);
            }
            else
            {
                Assert.Equal(PomodoroPhase.LongBreak, snapshot.Phase);
                Assert.Equal(4, snapshot.FocusSessionsToday);
            }
        }
    }

    [Fact]
    public void LongBreakCompletionResetsCycle()
    {
        var engine = new PomodoroEngine(Settings(autoStartFocus: true), Start);
        var now = Start;

        for (var i = 0; i < 4; i++)
        {
            engine.Start(now);
            now = now.AddMinutes(25);
            engine.Tick(now);
            now = now.AddMinutes(i == 3 ? 20 : 5);
            engine.Tick(now);
        }

        var snapshot = engine.GetSnapshot(now);
        Assert.Equal(PomodoroPhase.Focus, snapshot.Phase);
        Assert.Equal(0, snapshot.CyclePosition);
        Assert.Equal(4, snapshot.LongBreakInterval);
    }

    [Fact]
    public void PauseFreezesRemainingTime()
    {
        var engine = new PomodoroEngine(Settings(), Start);
        engine.Start(Start);
        engine.Tick(Start.AddMinutes(10));

        engine.Pause(Start.AddMinutes(10));
        var paused = engine.GetSnapshot(Start.AddMinutes(10));
        var stillPaused = engine.GetSnapshot(Start.AddMinutes(30));

        Assert.True(paused.IsPaused);
        Assert.Equal(15 * 60, paused.RemainingSeconds);
        Assert.Equal(15 * 60, stillPaused.RemainingSeconds);

        engine.Resume(Start.AddMinutes(30));
        var resumed = engine.GetSnapshot(Start.AddMinutes(30));
        Assert.False(resumed.IsPaused);
        Assert.Equal(15 * 60, resumed.RemainingSeconds);

        engine.Tick(Start.AddMinutes(45));
        Assert.Equal(PomodoroPhase.ShortBreak, engine.Phase);
    }

    [Fact]
    public void SkipBreakReturnsToIdleWhenAutoStartFocusIsOff()
    {
        var engine = new PomodoroEngine(Settings(), Start);
        engine.Start(Start);
        engine.Tick(Start.AddMinutes(25));

        var result = engine.SkipBreak(Start.AddMinutes(26));

        Assert.True(result.HasKind(PomodoroEventKind.BreakSkipped));
        Assert.Equal(PomodoroPhase.Idle, engine.Phase);
        Assert.Equal(1, engine.GetSnapshot(Start.AddMinutes(26)).FocusSessionsToday);
    }

    [Fact]
    public void SkipBreakCanStartFocusWhenConfigured()
    {
        var engine = new PomodoroEngine(Settings(autoStartFocus: true), Start);
        engine.Start(Start);
        engine.Tick(Start.AddMinutes(25));

        engine.SkipBreak(Start.AddMinutes(26));

        Assert.Equal(PomodoroPhase.Focus, engine.Phase);
        Assert.Equal(25 * 60, engine.GetSnapshot(Start.AddMinutes(26)).RemainingSeconds);
    }

    [Fact]
    public void BreakCannotBeStoppedWithoutSkipping()
    {
        var engine = new PomodoroEngine(Settings(), Start);
        engine.Start(Start);
        engine.Tick(Start.AddMinutes(25));

        var result = engine.Stop(Start.AddMinutes(26));

        Assert.False(result.Changed);
        Assert.Equal(PomodoroPhase.ShortBreak, engine.Phase);
    }

    [Fact]
    public void OfflineCatchUpStartsBreakWithRemainingTime()
    {
        var engine = new PomodoroEngine(Settings(), Start);
        engine.Start(Start);

        engine.Tick(Start.AddMinutes(27));
        var snapshot = engine.GetSnapshot(Start.AddMinutes(27));

        Assert.Equal(PomodoroPhase.ShortBreak, snapshot.Phase);
        Assert.Equal(3 * 60, snapshot.RemainingSeconds);
    }

    [Fact]
    public void AutoStartFocusChainsFocusAfterBreak()
    {
        var engine = new PomodoroEngine(Settings(autoStartFocus: true), Start);
        engine.Start(Start);
        engine.Tick(Start.AddMinutes(25));

        var result = engine.Tick(Start.AddMinutes(30));
        var snapshot = engine.GetSnapshot(Start.AddMinutes(30));

        Assert.True(result.HasKind(PomodoroEventKind.PhaseStarted));
        Assert.Equal(PomodoroPhase.Focus, snapshot.Phase);
        Assert.Equal(25 * 60, snapshot.RemainingSeconds);
    }

    [Fact]
    public void RestoreReconstructsRunningTimer()
    {
        var engine = new PomodoroEngine(Settings(), Start);
        engine.Start(Start);
        var state = engine.ExportState(Start.AddMinutes(5));

        var restored = new PomodoroEngine(Settings(), Start.AddMinutes(5));
        restored.Restore(state, Start.AddMinutes(5));
        var snapshot = restored.GetSnapshot(Start.AddMinutes(5));

        Assert.Equal(PomodoroPhase.Focus, snapshot.Phase);
        Assert.Equal(20 * 60, snapshot.RemainingSeconds);
    }

    [Fact]
    public void SnapshotReportsProgressAndCyclePosition()
    {
        var engine = new PomodoroEngine(Settings(), Start);
        engine.Start(Start);
        engine.Tick(Start.AddMinutes(5));

        var snapshot = engine.GetSnapshot(Start.AddMinutes(5));

        Assert.Equal(0.2, snapshot.Progress, 2);
        Assert.Equal(4, snapshot.SessionsUntilLongBreak);
        Assert.Equal(PomodoroPhase.ShortBreak, snapshot.NextPhase);
    }

    [Fact]
    public void ResetCycleKeepsTodayStats()
    {
        var engine = new PomodoroEngine(Settings(), Start);
        engine.Start(Start);
        engine.Tick(Start.AddMinutes(25));

        engine.ResetCycle(Start.AddMinutes(26));
        var snapshot = engine.GetSnapshot(Start.AddMinutes(26));

        Assert.Equal(1, snapshot.FocusSessionsToday);
        Assert.Equal(0, snapshot.CyclePosition);
    }
}
