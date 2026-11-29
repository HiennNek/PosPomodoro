using PosturePomodoro.Core.Posture;
using PosturePomodoro.Core.Settings;
using Xunit;

namespace PosturePomodoro.Core.Tests;

public sealed class FaceFallbackTests
{
    private static readonly DateTimeOffset Start = new(2026, 5, 4, 9, 0, 0, TimeSpan.Zero);

    private static PostureSettings Settings() => new()
    {
        Enabled = true,
        CalibrationSeconds = 5,
        HoldSeconds = 2,
        CooldownSeconds = 30,
        DetectionFps = 4,
        IdleFps = 1
    };

    private static PostureMetrics Face(double width) =>
        PostureAnalyzer.FromFace(0.5, 0.5, width, width * 1.2, Start);

    [Fact]
    public void FaceFallbackMarksBodyMeasurementsUnavailable()
    {
        var metrics = Face(0.08);

        Assert.True(metrics.HasFace);
        Assert.False(metrics.HasShoulders);
        Assert.False(metrics.HasHead);
        Assert.Equal(0.08, metrics.FaceWidth);
    }

    [Fact]
    public void FaceOnlyCalibrationStillWarnsWhenTooClose()
    {
        var monitor = new PostureMonitor(Settings(), null);
        monitor.BeginCalibration(Start);
        for (var i = 0; i <= 19; i++)
        {
            monitor.Update(Face(0.08), Start.AddSeconds(i * 0.25));
        }

        var completed = monitor.Update(Face(0.08), Start.AddSeconds(5));
        Assert.True(completed.CalibrationCompleted);
        Assert.NotNull(monitor.Baseline);
        Assert.False(monitor.Baseline!.HasShoulders);
        Assert.True(monitor.Baseline.HasFace);

        PostureUpdate? warning = null;
        for (var i = 0; i < 12 && warning is null; i++)
        {
            var update = monitor.Update(Face(0.104), Start.AddSeconds(5.25 + i * 0.25));
            if (update.WarningRaised)
            {
                warning = update;
            }
        }

        Assert.NotNull(warning);
        Assert.Contains(warning!.Issues, issue => issue.Kind == PostureIssueKind.TooClose);
        Assert.DoesNotContain(warning.Issues, issue => issue.Kind == PostureIssueKind.ShoulderTilt);
        Assert.DoesNotContain(warning.Issues, issue => issue.Kind == PostureIssueKind.HeadTilt);
    }
}
