using PosturePomodoro.Core.Settings;
using Xunit;

namespace PosturePomodoro.Core.Tests;

public sealed class PresetDefaultsTests
{
    [Fact]
    public void DefaultPresetIsFortyFiveMinutes()
    {
        var settings = new PomodoroSettings();

        Assert.Equal(PomodoroPreset.Focus45, settings.Preset);
        Assert.Equal(45, settings.FocusMinutes);
        Assert.Equal(5, settings.ShortBreakMinutes);
    }

    [Fact]
    public void PomodoroRunsByDefault()
    {
        var settings = new PomodoroSettings();

        Assert.True(settings.StartOnLaunch);
        settings.ApplyPreset(PomodoroPreset.Focus25);
        Assert.True(settings.StartOnLaunch);
        Assert.Equal(25, settings.FocusMinutes);
    }

    [Fact]
    public void Focus45PresetAppliesExpectedDurations()
    {
        var settings = new PomodoroSettings();
        settings.ApplyPreset(PomodoroPreset.Focus45);

        Assert.Equal(45, settings.FocusMinutes);
        Assert.Equal(5, settings.ShortBreakMinutes);
        Assert.Equal(20, settings.LongBreakMinutes);
    }
}
