using System.Collections.Generic;
using PosturePomodoro.Core.Posture;
using PosturePomodoro.Core.Settings;
using Xunit;

namespace PosturePomodoro.Core.Tests;

public sealed class PostureTests
{
    private static readonly DateTimeOffset Start = new(2026, 5, 4, 9, 0, 0, TimeSpan.Zero);

    private static PostureMetrics Metrics(
        double shoulderTilt = 0,
        double headTilt = 0,
        double neck = 0.60,
        double shoulderWidth = 0.20,
        double faceWidth = 0.08,
        double torsoLean = 0,
        bool hasTorso = false) =>
        new(shoulderTilt, headTilt, neck, shoulderWidth, faceWidth, torsoLean, hasTorso, 0.9, Start);

    private static PostureSettings Settings() => new()
    {
        Enabled = true,
        CalibrationSeconds = 5,
        HoldSeconds = 2,
        CooldownSeconds = 30,
        DetectionFps = 4,
        IdleFps = 1
    };

    private static PostureMonitor CalibratedMonitor(out DateTimeOffset calibratedAt)
    {
        var monitor = new PostureMonitor(Settings(), null);
        var start = Start;
        monitor.BeginCalibration(start);
        for (var i = 0; i <= 19; i++)
        {
            monitor.Update(Metrics(), start.AddSeconds(i * 0.25));
        }

        calibratedAt = start.AddSeconds(5);
        var completed = monitor.Update(Metrics(), calibratedAt);
        Assert.True(completed.CalibrationCompleted);
        Assert.NotNull(monitor.Baseline);
        return monitor;
    }

    [Fact]
    public void CalibrationBuildsBaseline()
    {
        var monitor = CalibratedMonitor(out var at);
        var baseline = monitor.Baseline!;

        Assert.Equal(0, baseline.ShoulderTiltDeg, 3);
        Assert.Equal(0.60, baseline.NeckToShoulderRatio, 3);
        Assert.Equal(0.20, baseline.ShoulderWidth, 3);
        Assert.True(baseline.SampleCount >= 20);
        Assert.True(baseline.DurationSeconds >= 5);
        Assert.Equal(PostureStatus.Good, monitor.Status);
        Assert.Equal(4, monitor.GetRecommendedFps(at.AddSeconds(1)));
    }

    [Fact]
    public void ContinuousBadPostureRaisesWarningAfterHold()
    {
        var monitor = CalibratedMonitor(out var at);
        var warned = false;
        DateTimeOffset? warnedAt = null;

        for (var i = 1; i <= 12; i++)
        {
            var update = monitor.Update(
                Metrics(shoulderTilt: 25),
                at.AddSeconds(i * 0.25));
            if (update.WarningRaised)
            {
                warned = true;
                warnedAt = at.AddSeconds(i * 0.25);
                break;
            }
        }

        Assert.True(warned);
        Assert.NotNull(warnedAt);
        Assert.InRange((warnedAt!.Value - at).TotalSeconds, 2.0, 2.6);
    }

    [Fact]
    public void WarningIsSuppressedDuringCooldown()
    {
        var monitor = CalibratedMonitor(out var at);
        var now = at;

        while (true)
        {
            now = now.AddSeconds(0.25);
            if (monitor.Update(Metrics(shoulderTilt: 25), now).WarningRaised)
            {
                break;
            }

            Assert.True((now - at).TotalSeconds < 4);
        }

        for (var i = 1; i <= 8; i++)
        {
            var update = monitor.Update(Metrics(shoulderTilt: 25), now.AddSeconds(i * 0.25));
            Assert.False(update.WarningRaised);
        }
    }

    [Fact]
    public void GoodPostureResetsBadTimer()
    {
        var monitor = CalibratedMonitor(out var at);
        var now = at;

        now = now.AddSeconds(1.5);
        monitor.Update(Metrics(shoulderTilt: 25), now);

        PostureUpdate good = null!;
        for (var i = 0; i < 10; i++)
        {
            now = now.AddSeconds(0.25);
            good = monitor.Update(Metrics(), now);
            if (good.Status == PostureStatus.Good)
            {
                break;
            }
        }

        Assert.Equal(PostureStatus.Good, good.Status);
        Assert.Equal(0, good.BadForSeconds);

        now = now.AddSeconds(0.25);
        var badAgain = monitor.Update(Metrics(shoulderTilt: 25), now);
        Assert.False(badAgain.WarningRaised);
    }

    [Fact]
    public void TooCloseRaisesIssue()
    {
        var monitor = CalibratedMonitor(out var at);
        var update = monitor.Update(
            Metrics(shoulderWidth: 0.26, faceWidth: 0.104),
            at.AddSeconds(0.5));

        Assert.Equal(PostureStatus.Bad, update.Status);
        Assert.Contains(update.Issues, issue => issue.Kind == PostureIssueKind.TooClose);
    }

    [Fact]
    public void SlouchRaisesIssue()
    {
        var monitor = CalibratedMonitor(out var at);
        var update = monitor.Update(
            Metrics(neck: 0.42),
            at.AddSeconds(0.5));

        Assert.Contains(update.Issues, issue => issue.Kind == PostureIssueKind.Slouch);
    }

    [Fact]
    public void HeadTiltRaisesIssue()
    {
        var monitor = CalibratedMonitor(out var at);
        var update = monitor.Update(
            Metrics(headTilt: 25),
            at.AddSeconds(0.5));

        Assert.Contains(update.Issues, issue => issue.Kind == PostureIssueKind.HeadTilt);
    }

    [Fact]
    public void NoPersonDropsToIdleFps()
    {
        var monitor = CalibratedMonitor(out var at);
        var update = monitor.Update(null, at.AddSeconds(10));

        Assert.Equal(PostureStatus.NoPerson, update.Status);
        Assert.Equal(1, monitor.GetRecommendedFps(at.AddSeconds(10)));
    }

    [Fact]
    public void WithoutBaselineNoWarnings()
    {
        var monitor = new PostureMonitor(Settings(), null);
        var update = monitor.Update(Metrics(shoulderTilt: 30), Start.AddSeconds(30));

        Assert.True(update.NeedsCalibration);
        Assert.Empty(update.Issues);
        Assert.False(update.WarningRaised);
    }

    [Fact]
    public void AnalyzerComputesNeutralMetrics()
    {
        var frame = MakeFrame(0);
        var metrics = PostureAnalyzer.Compute(frame);

        Assert.NotNull(metrics);
        Assert.Equal(0, metrics!.ShoulderTiltDeg, 2);
        Assert.Equal(0, metrics.HeadTiltDeg, 2);
        Assert.Equal(0.5, metrics.NeckToShoulderRatio, 2);
        Assert.Equal(0.30, metrics.ShoulderWidth, 2);
        Assert.True(metrics.HasTorso);
    }

    [Fact]
    public void AnalyzerComputesShoulderTilt()
    {
        var frame = MakeFrame(24f);
        var metrics = PostureAnalyzer.Compute(frame);

        Assert.NotNull(metrics);
        Assert.InRange(metrics!.ShoulderTiltDeg, 6, 9);
    }

    [Fact]
    public void AnalyzerReturnsNullWhenHeadIsMissing()
    {
        var frame = MakeFrame(0, hideHead: true);
        Assert.Null(PostureAnalyzer.Compute(frame));
    }

    [Fact]
    public void CalibrationFailsWithoutEnoughSamples()
    {
        var monitor = new PostureMonitor(Settings(), null);
        monitor.BeginCalibration(Start);
        var update = monitor.Update(null, Start.AddSeconds(6));

        Assert.True(update.CalibrationFailed);
        Assert.Null(monitor.Baseline);
    }

    [Fact]
    public void WarningsRepeatEveryCooldownWhilePostureStaysBad()
    {
        var settings = Settings();
        settings.HoldSeconds = 2;
        settings.CooldownSeconds = 2;
        var monitor = new PostureMonitor(settings, null);
        monitor.BeginCalibration(Start);
        for (var i = 0; i <= 19; i++)
        {
            monitor.Update(Metrics(), Start.AddSeconds(i * 0.25));
        }

        var at = Start.AddSeconds(5);
        Assert.True(monitor.Update(Metrics(), at).CalibrationCompleted);

        var warningTimes = new List<DateTimeOffset>();
        var now = at;
        for (var i = 0; i < 48; i++)
        {
            now = now.AddSeconds(0.25);
            if (monitor.Update(Metrics(shoulderTilt: 25), now).WarningRaised)
            {
                warningTimes.Add(now);
            }
        }

        Assert.True(warningTimes.Count >= 3, $"only {warningTimes.Count} warnings fired");
        for (var i = 1; i < warningTimes.Count; i++)
        {
            var gap = (warningTimes[i] - warningTimes[i - 1]).TotalSeconds;
            Assert.InRange(gap, 1.75, 2.5);
        }
    }

    private static PoseFrame MakeFrame(float rightShoulderDropPx, bool hideHead = false)
    {
        const int width = 640;
        const int height = 480;
        var landmarks = new PoseLandmark[PoseFrame.LandmarkCount];
        for (var i = 0; i < landmarks.Length; i++)
        {
            landmarks[i] = new PoseLandmark(0.5f, 0.5f, 0f);
        }

        landmarks[(int)LandmarkIndex.LeftShoulder] = new PoseLandmark(0.35f, 0.50f, 0.95f);
        landmarks[(int)LandmarkIndex.RightShoulder] = new PoseLandmark(
            0.65f,
            0.50f + rightShoulderDropPx / height,
            0.95f);
        landmarks[(int)LandmarkIndex.LeftEar] = new PoseLandmark(0.45f, 0.30f, hideHead ? 0f : 0.9f);
        landmarks[(int)LandmarkIndex.RightEar] = new PoseLandmark(0.55f, 0.30f, hideHead ? 0f : 0.9f);
        landmarks[(int)LandmarkIndex.LeftEye] = new PoseLandmark(0.47f, 0.32f, hideHead ? 0f : 0.9f);
        landmarks[(int)LandmarkIndex.RightEye] = new PoseLandmark(0.53f, 0.32f, hideHead ? 0f : 0.9f);
        landmarks[(int)LandmarkIndex.Nose] = new PoseLandmark(0.50f, 0.27f, hideHead ? 0f : 0.9f);
        landmarks[(int)LandmarkIndex.LeftHip] = new PoseLandmark(0.42f, 0.80f, 0.9f);
        landmarks[(int)LandmarkIndex.RightHip] = new PoseLandmark(0.58f, 0.80f, 0.9f);

        return new PoseFrame(landmarks, width, height, Start);
    }
}
