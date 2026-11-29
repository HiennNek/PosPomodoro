using Microsoft.Extensions.Logging.Abstractions;
using PosturePomodoro.Core.Ipc;
using PosturePomodoro.Core.Pomodoro;
using PosturePomodoro.Core.Settings;
using PosturePomodoro.Guardian;
using Xunit;

namespace PosturePomodoro.Guardian.Tests;

/// <summary>Tests the policy the Guardian enforces independently of the agent.</summary>
public sealed class GuardianPolicyTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "pp-guardian-tests-" + Guid.NewGuid().ToString("N"));

    private readonly DateTimeOffset _t0 = new(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);

    public GuardianPolicyTests()
    {
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private GuardianState CreateState()
    {
        var state = new GuardianState(
            new SettingsStore(_directory),
            new TimerStateStore(_directory),
            NullLogger<GuardianState>.Instance);
        state.Initialize(_t0);
        return state;
    }

    private static DateTimeOffset EnterBreak(GuardianState state, DateTimeOffset start)
    {
        var focus = state.Settings.Pomodoro.FocusMinutes;
        Assert.True(state.StartFocus(start).Success);
        var tick = state.Tick(start.AddMinutes(focus));
        Assert.Contains(tick.Events, e => e.Kind == PomodoroEventKind.PhaseCompleted);
        var breakAt = start.AddMinutes(focus);
        Assert.Equal(PomodoroPhase.ShortBreak, state.GetSnapshot(breakAt).Pomodoro.Phase);
        return breakAt;
    }

    [Fact]
    public void StartOnLaunchBeginsTheFirstFocusAutomatically()
    {
        var state = CreateState();

        Assert.Equal(PomodoroPhase.Focus, state.GetSnapshot(_t0).Pomodoro.Phase);
    }

    [Fact]
    public void StartOnLaunchCanBeTurnedOffBeforeStartup()
    {
        var store = new SettingsStore(_directory);
        var settings = new AppSettings { Pomodoro = { StartOnLaunch = false } };
        store.Save(new PersistedSettings { App = settings });

        var state = new GuardianState(store, new TimerStateStore(_directory), NullLogger<GuardianState>.Instance);
        state.Initialize(_t0);

        Assert.Equal(PomodoroPhase.Idle, state.GetSnapshot(_t0).Pomodoro.Phase);
    }

    [Fact]
    public void SkipBreakRequiresServerMeasuredHold()
    {
        var state = CreateState();
        var breakAt = EnterBreak(state, _t0);

        var withoutHold = state.SkipBreak(null, breakAt);
        Assert.False(withoutHold.Success);
        Assert.Equal(IpcErrorCodes.Validation, withoutHold.ErrorCode);

        Assert.True(state.BeginBreakSkip(breakAt).Success);
        var tooSoon = state.SkipBreak(null, breakAt.AddSeconds(5));
        Assert.False(tooSoon.Success);
        Assert.Equal(IpcErrorCodes.Validation, tooSoon.ErrorCode);

        var skip = state.SkipBreak(null, breakAt.AddSeconds(GuardianState.HoldToSkipSeconds));
        Assert.True(skip.Success);
        Assert.Equal(
            PomodoroPhase.Idle,
            state.GetSnapshot(breakAt.AddSeconds(GuardianState.HoldToSkipSeconds)).Pomodoro.Phase);
    }

    [Fact]
    public void HoldDoesNotCarryOverToTheNextBreak()
    {
        var state = CreateState();
        var firstBreak = EnterBreak(state, _t0);
        Assert.True(state.BeginBreakSkip(firstBreak).Success);
        Assert.True(state.SkipBreak(null, firstBreak.AddSeconds(10)).Success);

        var secondStart = firstBreak.AddSeconds(10);
        var secondBreak = EnterBreak(state, secondStart);
        Assert.False(state.SkipBreak(null, secondBreak.AddSeconds(11)).Success);
    }

    [Fact]
    public void StopCannotEndABreak()
    {
        var state = CreateState();
        var breakAt = EnterBreak(state, _t0);

        var stop = state.Stop(breakAt);
        Assert.False(stop.Success);
        Assert.Equal(IpcErrorCodes.InvalidState, stop.ErrorCode);
    }

    [Fact]
    public void BeginHoldIsRejectedOutsideABreak()
    {
        var state = CreateState();
        var result = state.BeginBreakSkip(_t0);
        Assert.False(result.Success);
        Assert.Equal(IpcErrorCodes.InvalidState, result.ErrorCode);
    }

    [Fact]
    public void PasswordIsRequiredToSkipWhenSet()
    {
        var state = CreateState();
        var set = state.SetPassword("longenough", _t0);
        Assert.True(set.Success);

        var breakAt = EnterBreak(state, _t0);
        Assert.True(state.BeginBreakSkip(breakAt).Success);

        var wrong = state.SkipBreak("not-the-password", breakAt);
        Assert.False(wrong.Success);
        Assert.Equal(IpcErrorCodes.PasswordInvalid, wrong.ErrorCode);

        // The wrong attempt locks further attempts for five seconds.
        var correct = state.SkipBreak("longenough", breakAt.AddSeconds(6));
        Assert.True(correct.Success);
    }

    [Fact]
    public void SettingsChangesRequirePasswordWhenSet()
    {
        var state = CreateState();
        Assert.True(state.SetPassword("longenough", _t0).Success);

        var settings = state.Settings;
        settings.Posture.Enabled = false;
        Assert.Equal(IpcErrorCodes.PasswordInvalid, state.UpdateSettings(settings, "wrong", _t0).ErrorCode);

        var valid = state.UpdateSettings(settings, "longenough", _t0.AddSeconds(6));
        Assert.True(valid.Success);
        Assert.False(state.Settings.Posture.Enabled);
    }
}
