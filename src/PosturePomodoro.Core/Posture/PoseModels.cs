namespace PosturePomodoro.Core.Posture;

/// <summary>MoveNet single-pose landmark order.</summary>
public enum LandmarkIndex
{
    Nose = 0,
    LeftEye = 1,
    RightEye = 2,
    LeftEar = 3,
    RightEar = 4,
    LeftShoulder = 5,
    RightShoulder = 6,
    LeftElbow = 7,
    RightElbow = 8,
    LeftWrist = 9,
    RightWrist = 10,
    LeftHip = 11,
    RightHip = 12,
    LeftKnee = 13,
    RightKnee = 14,
    LeftAnkle = 15,
    RightAnkle = 16
}

public readonly record struct PoseLandmark(float X, float Y, float Score)
{
    public const float ReliableScore = 0.30f;
    public bool IsReliable => Score >= ReliableScore;
}

public sealed class PoseFrame
{
    public const int LandmarkCount = 17;

    public PoseFrame(PoseLandmark[] landmarks, int width, int height, DateTimeOffset capturedAtUtc)
    {
        if (landmarks.Length != LandmarkCount)
        {
            throw new ArgumentException($"Expected {LandmarkCount} landmarks.", nameof(landmarks));
        }

        Landmarks = landmarks;
        Width = width;
        Height = height;
        CapturedAtUtc = capturedAtUtc;
    }

    public PoseLandmark[] Landmarks { get; }
    public int Width { get; }
    public int Height { get; }
    public DateTimeOffset CapturedAtUtc { get; }

    public PoseLandmark this[LandmarkIndex index] => Landmarks[(int)index];
}

/// <summary>Scale-invariant posture measurements for one frame.</summary>
public sealed record PostureMetrics(
    double ShoulderTiltDeg,
    double HeadTiltDeg,
    double NeckToShoulderRatio,
    double ShoulderWidth,
    double FaceWidth,
    double TorsoLeanDeg,
    bool HasTorso,
    double Confidence,
    DateTimeOffset CapturedAtUtc,
    bool HasShoulders = true,
    bool HasHead = true,
    bool HasFace = false,
    double FaceCenterX = 0.5,
    double FaceCenterY = 0.5);

public sealed record PostureBaseline(
    double ShoulderTiltDeg,
    double HeadTiltDeg,
    double NeckToShoulderRatio,
    double ShoulderWidth,
    double FaceWidth,
    double TorsoLeanDeg,
    double ShoulderTiltMad,
    double HeadTiltMad,
    double NeckRatioMad,
    double ShoulderWidthMad,
    double FaceWidthMad,
    double TorsoLeanMad,
    bool HasTorso,
    int SampleCount,
    DateTimeOffset CreatedAtUtc,
    double DurationSeconds,
    bool HasShoulders = true,
    bool HasHead = true,
    bool HasFace = false);

public enum PostureIssueKind
{
    ShoulderTilt,
    HeadTilt,
    Slouch,
    TooClose,
    TooFar,
    Lean
}

public sealed record PostureIssue(PostureIssueKind Kind, string Message, double Deviation, double Tolerance);

public enum PostureStatus
{
    Disabled,
    NoPerson,
    Calibrating,
    Good,
    Bad
}

public sealed record PostureUpdate(
    PostureStatus Status,
    PostureMetrics? Metrics,
    IReadOnlyList<PostureIssue> Issues,
    int Score,
    double BadForSeconds,
    double CalibrationProgress,
    bool WarningRaised,
    bool CalibrationCompleted,
    bool CalibrationFailed,
    PostureBaseline? Baseline,
    bool NeedsCalibration);
