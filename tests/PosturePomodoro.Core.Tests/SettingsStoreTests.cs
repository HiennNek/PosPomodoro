using PosturePomodoro.Core.Settings;
using Xunit;

namespace PosturePomodoro.Core.Tests;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "PosturePomodoro.Tests",
        Guid.NewGuid().ToString("N"));

    [Fact]
    public void SaveAndLoadRoundTrips()
    {
        var store = new SettingsStore(_directory);
        var settings = new PersistedSettings
        {
            App = new AppSettings
            {
                AutoStart = false,
                Pomodoro = new PomodoroSettings { FocusMinutes = 50, ShortBreakMinutes = 10 },
                Posture = new PostureSettings { HoldSeconds = 7.5, DetectionFps = 5 }
            },
            Password = new PasswordRecord("$argon2id$fake", DateTimeOffset.UtcNow),
            FailedAttempts = 2
        };

        store.Save(settings);
        var loaded = store.Load();

        Assert.True(store.Exists);
        Assert.False(loaded.App.AutoStart);
        Assert.Equal(50, loaded.App.Pomodoro.FocusMinutes);
        Assert.Equal(7.5, loaded.App.Posture.HoldSeconds);
        Assert.NotNull(loaded.Password);
        Assert.Equal(2, loaded.FailedAttempts);
    }

    [Fact]
    public void MissingFileReturnsDefaults()
    {
        var store = new SettingsStore(_directory);
        var loaded = store.Load();

        Assert.True(loaded.App.Pomodoro.FocusMinutes is >= 1 and <= 240);
        Assert.Null(loaded.Password);
    }

    [Fact]
    public void TamperedPayloadIsRejected()
    {
        var store = new SettingsStore(_directory);
        store.Save(new PersistedSettings());
        var bytes = File.ReadAllBytes(store.SettingsPath);
        bytes[^1] ^= 0x5A;
        File.WriteAllBytes(store.SettingsPath, bytes);

        Assert.Throws<SettingsTamperException>(() => store.Load());
    }

    [Fact]
    public void TamperedMagicIsRejected()
    {
        var store = new SettingsStore(_directory);
        store.Save(new PersistedSettings());
        var bytes = File.ReadAllBytes(store.SettingsPath);
        bytes[0] = (byte)'X';
        File.WriteAllBytes(store.SettingsPath, bytes);

        Assert.Throws<SettingsTamperException>(() => store.Load());
    }

    [Fact]
    public void NormalizationClampsUnsafeValues()
    {
        var settings = new AppSettings
        {
            Pomodoro = new PomodoroSettings
            {
                FocusMinutes = 0,
                ShortBreakMinutes = 999,
                LongBreakMinutes = -5,
                LongBreakInterval = 99
            },
            Posture = new PostureSettings
            {
                HoldSeconds = 0,
                DetectionFps = 999,
                NeckRatioTolerance = -1
            }
        }.Normalized();

        Assert.Equal(1, settings.Pomodoro.FocusMinutes);
        Assert.Equal(60, settings.Pomodoro.ShortBreakMinutes);
        Assert.Equal(1, settings.Pomodoro.LongBreakMinutes);
        Assert.Equal(12, settings.Pomodoro.LongBreakInterval);
        Assert.Equal(2, settings.Posture.HoldSeconds);
        Assert.Equal(10, settings.Posture.DetectionFps);
        Assert.Equal(0.05, settings.Posture.NeckRatioTolerance);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }
}
