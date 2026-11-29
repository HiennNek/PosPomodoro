namespace PosturePomodoro.Core.Settings;

/// <summary>Posture and distance detection configuration (all on-device).</summary>
public sealed class PostureSettings
{
    public bool Enabled { get; set; } = true;

    /// <summary>Seconds of continuous bad posture before a warning.</summary>
    public double HoldSeconds { get; set; } = 5;

    /// <summary>Seconds before another warning can fire while posture stays bad.</summary>
    public double CooldownSeconds { get; set; } = 5;

    public double CalibrationSeconds { get; set; } = 10;

    public double ShoulderTiltToleranceDeg { get; set; } = 8;
    public double HeadTiltToleranceDeg { get; set; } = 10;

    /// <summary>Relative neck-to-shoulder drift, e.g. 0.15 = 15%.</summary>
    public double NeckRatioTolerance { get; set; } = 0.15;

    public double TorsoLeanToleranceDeg { get; set; } = 10;

    /// <summary>Relative growth in shoulder/face size treated as "too close".</summary>
    public double TooCloseTolerance { get; set; } = 0.20;

    public bool WarnOnTooFar { get; set; }
    public double TooFarTolerance { get; set; } = 0.30;

    public bool ShowToast { get; set; } = true;
    public bool PlaySound { get; set; } = true;

    // Calibration always shows the live camera. The preview is not configurable:
    // it is the only reliable way to sit correctly inside the camera frame, and
    // frames are rendered from memory only, never written to disk.

    /// <summary>Frames per second while a person is visible.</summary>
    public int DetectionFps { get; set; } = 4;

    /// <summary>Frames per second when the chair is empty or the screen is locked.</summary>
    public int IdleFps { get; set; } = 1;

    public PostureSettings Clone() => (PostureSettings)MemberwiseClone();

    public PostureSettings Normalized()
    {
        var copy = Clone();
        copy.HoldSeconds = Math.Clamp(copy.HoldSeconds, 2, 60);
        copy.CooldownSeconds = Math.Clamp(copy.CooldownSeconds, 2, 1800);
        copy.CalibrationSeconds = Math.Clamp(copy.CalibrationSeconds, 5, 30);
        copy.ShoulderTiltToleranceDeg = Math.Clamp(copy.ShoulderTiltToleranceDeg, 2, 30);
        copy.HeadTiltToleranceDeg = Math.Clamp(copy.HeadTiltToleranceDeg, 2, 35);
        copy.NeckRatioTolerance = Math.Clamp(copy.NeckRatioTolerance, 0.05, 0.60);
        copy.TorsoLeanToleranceDeg = Math.Clamp(copy.TorsoLeanToleranceDeg, 3, 40);
        copy.TooCloseTolerance = Math.Clamp(copy.TooCloseTolerance, 0.05, 0.80);
        copy.TooFarTolerance = Math.Clamp(copy.TooFarTolerance, 0.05, 0.80);
        copy.DetectionFps = Math.Clamp(copy.DetectionFps, 1, 10);
        copy.IdleFps = Math.Clamp(copy.IdleFps, 1, 5);
        return copy;
    }
}
