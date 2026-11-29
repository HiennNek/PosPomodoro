namespace PosturePomodoro.Core.Posture;

/// <summary>
/// Converts a normalized pose into simple geometry. No image data is retained.
/// </summary>
public static class PostureAnalyzer
{
    private const double RadToDeg = 180.0 / Math.PI;

    public static PostureMetrics? Compute(PoseFrame frame)
    {
        var leftShoulder = frame[LandmarkIndex.LeftShoulder];
        var rightShoulder = frame[LandmarkIndex.RightShoulder];
        if (!leftShoulder.IsReliable || !rightShoulder.IsReliable || frame.Width <= 0 || frame.Height <= 0)
        {
            return null;
        }

        var shoulderWidthPx = Distance(leftShoulder, rightShoulder, frame.Width, frame.Height);
        if (shoulderWidthPx < 4)
        {
            return null;
        }

        var leftEar = frame[LandmarkIndex.LeftEar];
        var rightEar = frame[LandmarkIndex.RightEar];
        var leftEye = frame[LandmarkIndex.LeftEye];
        var rightEye = frame[LandmarkIndex.RightEye];

        var hasEars = leftEar.IsReliable && rightEar.IsReliable;
        var hasEyes = leftEye.IsReliable && rightEye.IsReliable;
        if (!hasEars && !hasEyes)
        {
            return null;
        }

        var (leftHead, rightHead, faceWidthPx) = hasEars
            ? (leftEar, rightEar, Distance(leftEar, rightEar, frame.Width, frame.Height))
            : (leftEye, rightEye, Distance(leftEye, rightEye, frame.Width, frame.Height) * 2.0);

        if (faceWidthPx < 2)
        {
            return null;
        }

        var headTilt = NormalizeTilt(AngleDeg(leftHead, rightHead, frame.Width, frame.Height));
        var shoulderTilt = NormalizeTilt(AngleDeg(leftShoulder, rightShoulder, frame.Width, frame.Height));

        var midHead = Mid(leftHead, rightHead);
        var midShoulder = Mid(leftShoulder, rightShoulder);
        var neckPx = Distance(midHead, midShoulder, frame.Width, frame.Height);
        var neckRatio = neckPx / shoulderWidthPx;

        var leftHip = frame[LandmarkIndex.LeftHip];
        var rightHip = frame[LandmarkIndex.RightHip];
        var hasTorso = leftHip.IsReliable && rightHip.IsReliable;
        var torsoLean = 0d;
        if (hasTorso)
        {
            var midHip = Mid(leftHip, rightHip);
            var dx = Math.Abs(midHip.X - midShoulder.X) * frame.Width;
            var dy = Math.Abs(midHip.Y - midShoulder.Y) * frame.Height;
            if (dy > 1)
            {
                torsoLean = Math.Atan2(dx, dy) * RadToDeg;
            }
        }

        var confidence = (leftShoulder.Score + rightShoulder.Score + leftHead.Score + rightHead.Score) / 4.0;

        return new PostureMetrics(
            ShoulderTiltDeg: shoulderTilt,
            HeadTiltDeg: headTilt,
            NeckToShoulderRatio: neckRatio,
            ShoulderWidth: shoulderWidthPx / frame.Width,
            FaceWidth: faceWidthPx / frame.Width,
            TorsoLeanDeg: torsoLean,
            HasTorso: hasTorso,
            Confidence: confidence,
            CapturedAtUtc: frame.CapturedAtUtc);
    }

    /// <summary>
    /// Face-only fallback used when the body landmarks are cropped out (for
    /// example when sitting very close to the screen). Distance and presence
    /// still work; shoulder/head-tilt checks are skipped because they cannot
    /// be measured from a face rectangle alone.
    /// </summary>
    public static PostureMetrics FromFace(
        double centerX,
        double centerY,
        double width,
        double height,
        DateTimeOffset now)
    {
        return new PostureMetrics(
            ShoulderTiltDeg: 0,
            HeadTiltDeg: 0,
            NeckToShoulderRatio: 0,
            ShoulderWidth: 0,
            FaceWidth: width,
            TorsoLeanDeg: 0,
            HasTorso: false,
            Confidence: 0.5,
            CapturedAtUtc: now,
            HasShoulders: false,
            HasHead: false,
            HasFace: true,
            FaceCenterX: centerX,
            FaceCenterY: centerY);
    }

    private static (double X, double Y) Mid(PoseLandmark a, PoseLandmark b) =>
        ((a.X + b.X) / 2.0, (a.Y + b.Y) / 2.0);

    private static double Distance(PoseLandmark a, PoseLandmark b, int width, int height)
    {
        var dx = (a.X - b.X) * width;
        var dy = (a.Y - b.Y) * height;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static double Distance((double X, double Y) a, (double X, double Y) b, int width, int height)
    {
        var dx = (a.X - b.X) * width;
        var dy = (a.Y - b.Y) * height;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static double AngleDeg(PoseLandmark a, PoseLandmark b, int width, int height)
    {
        var dx = (b.X - a.X) * width;
        var dy = (b.Y - a.Y) * height;
        return Math.Atan2(dy, dx) * RadToDeg;
    }

    /// <summary>Maps line angle to 0..90 degrees, independent of left/right ordering.</summary>
    private static double NormalizeTilt(double angle)
    {
        angle = Math.Abs(angle) % 180.0;
        if (angle > 90.0)
        {
            angle = 180.0 - angle;
        }

        return angle;
    }
}
