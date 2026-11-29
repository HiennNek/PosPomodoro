using PosturePomodoro.Core.Settings;

namespace PosturePomodoro.Core.Posture;

/// <summary>Collects a short baseline and computes median absolute deviation.</summary>
public sealed class CalibrationAccumulator
{
    private const int MaxSamples = 900;
    private readonly List<PostureMetrics> _samples = new();
    private DateTimeOffset? _firstSampleUtc;

    public int SampleCount => _samples.Count;
    public DateTimeOffset? LastSampleUtc { get; private set; }

    public void Add(PostureMetrics metrics, DateTimeOffset at)
    {
        _firstSampleUtc ??= at;
        LastSampleUtc = at;
        if (_samples.Count < MaxSamples)
        {
            _samples.Add(metrics);
        }
    }

    public PostureBaseline? TryBuild(DateTimeOffset now)
    {
        if (_samples.Count < 5 || _firstSampleUtc is null)
        {
            return null;
        }

        var shoulderSamples = _samples.Where(s => s.HasShoulders).ToArray();
        var headSamples = _samples.Where(s => s.HasHead).ToArray();
        var shoulderTilt = shoulderSamples.Select(s => s.ShoulderTiltDeg).ToArray();
        var headTilt = headSamples.Select(s => s.HeadTiltDeg).ToArray();
        var neck = shoulderSamples.Select(s => s.NeckToShoulderRatio).ToArray();
        var shoulderWidth = shoulderSamples.Select(s => s.ShoulderWidth).ToArray();
        var faceWidth = _samples.Select(s => s.FaceWidth).ToArray();
        var torso = _samples.Where(s => s.HasTorso).Select(s => s.TorsoLeanDeg).ToArray();

        var shoulderMedian = Median(shoulderTilt);
        var headMedian = Median(headTilt);
        var neckMedian = Median(neck);
        var shoulderWidthMedian = Median(shoulderWidth);
        var faceMedian = Median(faceWidth);
        var torsoMedian = torso.Length > 0 ? Median(torso) : 0;

        return new PostureBaseline(
            ShoulderTiltDeg: shoulderMedian,
            HeadTiltDeg: headMedian,
            NeckToShoulderRatio: neckMedian,
            ShoulderWidth: shoulderWidthMedian,
            FaceWidth: faceMedian,
            TorsoLeanDeg: torsoMedian,
            ShoulderTiltMad: Mad(shoulderTilt, shoulderMedian),
            HeadTiltMad: Mad(headTilt, headMedian),
            NeckRatioMad: Mad(neck, neckMedian),
            ShoulderWidthMad: Mad(shoulderWidth, shoulderWidthMedian),
            FaceWidthMad: Mad(faceWidth, faceMedian),
            TorsoLeanMad: torso.Length > 0 ? Mad(torso, torsoMedian) : 0,
            HasTorso: torso.Length >= Math.Max(3, _samples.Count / 2),
            SampleCount: _samples.Count,
            CreatedAtUtc: now,
            DurationSeconds: (LastSampleUtc - _firstSampleUtc)?.TotalSeconds ?? 0,
            HasShoulders: shoulderTilt.Length >= 5,
            HasHead: headTilt.Length >= 5,
            HasFace: faceWidth.Length >= 5);
    }

    public void Reset()
    {
        _samples.Clear();
        _firstSampleUtc = null;
        LastSampleUtc = null;
    }

    internal static double Median(IReadOnlyList<double> values)
    {
        if (values.Count == 0)
        {
            return 0;
        }

        var sorted = values.OrderBy(v => v).ToArray();
        var mid = sorted.Length / 2;
        return sorted.Length % 2 == 1
            ? sorted[mid]
            : (sorted[mid - 1] + sorted[mid]) / 2.0;
    }

    private static double Mad(IReadOnlyList<double> values, double median)
    {
        if (values.Count == 0)
        {
            return 0;
        }

        var deviations = new double[values.Count];
        for (var i = 0; i < values.Count; i++)
        {
            deviations[i] = Math.Abs(values[i] - median);
        }

        return Median(deviations);
    }
}

/// <summary>
/// Applies hysteresis, smoothing, hold time and cooldown to raw posture frames.
/// The monitor is UI-agnostic and fully unit-testable.
/// </summary>
public sealed class PostureMonitor
{
    private const double SmoothingAlpha = 0.35;
    private const double SmoothingResetSeconds = 2.0;

    private readonly object _gate = new();
    private PostureSettings _settings;
    private PostureBaseline? _baseline;
    private CalibrationAccumulator? _calibration;
    private DateTimeOffset? _calibrationStarted;
    private PostureMetrics? _smoothed;
    private DateTimeOffset _lastFrameUtc;
    private DateTimeOffset? _lastPresentUtc;
    private DateTimeOffset? _badSince;
    private DateTimeOffset _cooldownUntil = DateTimeOffset.MinValue;
    private PostureStatus _status = PostureStatus.NoPerson;
    private IReadOnlyList<PostureIssue> _issues = Array.Empty<PostureIssue>();
    private int _score = 100;

    public PostureMonitor(PostureSettings settings, PostureBaseline? baseline)
    {
        _settings = settings.Normalized();
        _baseline = baseline;
    }

    public PostureBaseline? Baseline
    {
        get
        {
            lock (_gate)
            {
                return _baseline;
            }
        }
    }

    public bool IsCalibrating
    {
        get
        {
            lock (_gate)
            {
                return _calibration is not null;
            }
        }
    }

    public PostureStatus Status
    {
        get
        {
            lock (_gate)
            {
                return _status;
            }
        }
    }

    public void ApplySettings(PostureSettings settings)
    {
        lock (_gate)
        {
            _settings = settings.Normalized();
        }
    }

    public void SetBaseline(PostureBaseline? baseline)
    {
        lock (_gate)
        {
            _baseline = baseline;
            _badSince = null;
        }
    }

    public void BeginCalibration(DateTimeOffset now)
    {
        lock (_gate)
        {
            _calibration = new CalibrationAccumulator();
            _calibrationStarted = now;
            _smoothed = null;
            _badSince = null;
            _issues = Array.Empty<PostureIssue>();
            _score = 100;
            _status = PostureStatus.Calibrating;
        }
    }

    public void CancelCalibration()
    {
        lock (_gate)
        {
            _calibration = null;
            _calibrationStarted = null;
            _status = PostureStatus.NoPerson;
        }
    }

    public int GetRecommendedFps(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (!_settings.Enabled)
            {
                return _settings.IdleFps;
            }

            if (_status == PostureStatus.Calibrating)
            {
                return _settings.DetectionFps;
            }

            if (_lastPresentUtc is { } present && (now - present).TotalSeconds <= 5)
            {
                return _settings.DetectionFps;
            }

            return _settings.IdleFps;
        }
    }

    public PostureUpdate Update(PostureMetrics? metrics, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (!_settings.Enabled)
            {
                _status = PostureStatus.Disabled;
                _smoothed = null;
                _issues = Array.Empty<PostureIssue>();
                _badSince = null;
                return Snapshot(now, null, 0, warning: false, completed: false, failed: false);
            }

            if (_calibration is not null && _calibrationStarted is { } started)
            {
                if (metrics is not null)
                {
                    _calibration.Add(metrics, now);
                    _lastPresentUtc = now;
                }

                var elapsed = (now - started).TotalSeconds;
                var progress = Math.Clamp(elapsed / _settings.CalibrationSeconds, 0, 1);

                if (elapsed >= _settings.CalibrationSeconds)
                {
                    var built = _calibration.TryBuild(now);
                    if (built is not null)
                    {
                        _baseline = built;
                        _calibration = null;
                        _calibrationStarted = null;
                        _status = PostureStatus.Good;
                        return Snapshot(now, metrics, 0, warning: false, completed: true, failed: false);
                    }

                    _calibration = null;
                    _calibrationStarted = null;
                    _status = PostureStatus.NoPerson;
                    return Snapshot(now, metrics, 0, warning: false, completed: false, failed: true);
                }

                return new PostureUpdate(
                    PostureStatus.Calibrating,
                    metrics,
                    Array.Empty<PostureIssue>(),
                    100,
                    0,
                    progress,
                    false,
                    false,
                    false,
                    _baseline,
                    _baseline is null);
            }

            if (metrics is null)
            {
                _status = PostureStatus.NoPerson;
                _smoothed = null;
                _issues = Array.Empty<PostureIssue>();
                _badSince = null;
                _score = 100;
                return Snapshot(now, null, 0, warning: false, completed: false, failed: false);
            }

            _lastPresentUtc = now;
            _smoothed = Smooth(_smoothed, metrics, now);
            _lastFrameUtc = now;

            var issues = Evaluate(_smoothed);
            _issues = issues;
            _score = Math.Max(0, 100 - issues.Count * 15);
            _status = issues.Count == 0 ? PostureStatus.Good : PostureStatus.Bad;

            if (issues.Count == 0)
            {
                _badSince = null;
                return Snapshot(now, metrics, 0, warning: false, completed: false, failed: false);
            }

            _badSince ??= now;
            var badFor = (now - _badSince.Value).TotalSeconds;
            var warning = false;
            if (badFor >= _settings.HoldSeconds && now >= _cooldownUntil)
            {
                warning = true;
                _cooldownUntil = now + TimeSpan.FromSeconds(_settings.CooldownSeconds);
            }

            return Snapshot(now, metrics, badFor, warning, completed: false, failed: false);
        }
    }

    private PostureUpdate Snapshot(
        DateTimeOffset now,
        PostureMetrics? raw,
        double badFor,
        bool warning,
        bool completed,
        bool failed)
    {
        return new PostureUpdate(
            _status,
            raw,
            _issues,
            _score,
            badFor,
            _calibration is null ? 0 : 0,
            warning,
            completed,
            failed,
            _baseline,
            _baseline is null);
    }

    private PostureMetrics Smooth(PostureMetrics? previous, PostureMetrics current, DateTimeOffset now)
    {
        if (previous is null || (now - _lastFrameUtc).TotalSeconds > SmoothingResetSeconds)
        {
            return current;
        }

        double Blend(double oldValue, double newValue) => oldValue + (newValue - oldValue) * SmoothingAlpha;

        return new PostureMetrics(
            Blend(previous.ShoulderTiltDeg, current.ShoulderTiltDeg),
            Blend(previous.HeadTiltDeg, current.HeadTiltDeg),
            Blend(previous.NeckToShoulderRatio, current.NeckToShoulderRatio),
            Blend(previous.ShoulderWidth, current.ShoulderWidth),
            Blend(previous.FaceWidth, current.FaceWidth),
            current.HasTorso && previous.HasTorso ? Blend(previous.TorsoLeanDeg, current.TorsoLeanDeg) : current.TorsoLeanDeg,
            current.HasTorso,
            current.Confidence,
            current.CapturedAtUtc);
    }

    private List<PostureIssue> Evaluate(PostureMetrics m)
    {
        var issues = new List<PostureIssue>();
        var b = _baseline;
        if (b is null)
        {
            return issues;
        }

        var shoulderTolerance = Math.Max(_settings.ShoulderTiltToleranceDeg, b.ShoulderTiltMad * 3.0);
        var shoulderDeviation = Math.Abs(m.ShoulderTiltDeg - b.ShoulderTiltDeg);
        if (m.HasShoulders && b.HasShoulders && shoulderDeviation > shoulderTolerance)
        {
            issues.Add(new PostureIssue(
                PostureIssueKind.ShoulderTilt,
                $"Vai lệch {shoulderDeviation:0.#}\u00b0.",
                shoulderDeviation,
                shoulderTolerance));
        }

        var headTolerance = Math.Max(_settings.HeadTiltToleranceDeg, b.HeadTiltMad * 3.0);
        var headDeviation = Math.Abs(m.HeadTiltDeg - b.HeadTiltDeg);
        if (m.HasHead && b.HasHead && headDeviation > headTolerance)
        {
            issues.Add(new PostureIssue(
                PostureIssueKind.HeadTilt,
                $"Đầu nghiêng {headDeviation:0.#}\u00b0.",
                headDeviation,
                headTolerance));
        }

        if (m.HasShoulders && b.NeckToShoulderRatio > 0.01)
        {
            var neckTolerance = Math.Max(
                _settings.NeckRatioTolerance,
                b.NeckRatioMad * 3.0 / b.NeckToShoulderRatio);
            var neckDrift = Math.Abs(m.NeckToShoulderRatio - b.NeckToShoulderRatio) / b.NeckToShoulderRatio;
            if (neckDrift > neckTolerance)
            {
                issues.Add(new PostureIssue(
                    PostureIssueKind.Slouch,
                    "Bạn đang gù lưng. Hãy ngồi thẳng và đưa đầu về trên vai.",
                    neckDrift,
                    neckTolerance));
            }
        }

        if (b.HasTorso && m.HasTorso)
        {
            var leanTolerance = Math.Max(_settings.TorsoLeanToleranceDeg, b.TorsoLeanMad * 3.0);
            var leanDeviation = Math.Abs(m.TorsoLeanDeg - b.TorsoLeanDeg);
            if (leanDeviation > leanTolerance)
            {
                issues.Add(new PostureIssue(
                    PostureIssueKind.Lean,
                    "Bạn đang ngả người ra khỏi màn hình.",
                    leanDeviation,
                    leanTolerance));
            }
        }

        if ((m.HasShoulders && b.ShoulderWidth > 0.001) || b.FaceWidth > 0.001)
        {
            var hasShoulder = m.HasShoulders && b.ShoulderWidth > 0.001 && m.ShoulderWidth > 0.001;
            var hasFace = b.FaceWidth > 0.001 && m.FaceWidth > 0.001;
            var shoulderGrowth = hasShoulder ? m.ShoulderWidth / b.ShoulderWidth - 1.0 : 0;
            var faceGrowth = hasFace ? m.FaceWidth / b.FaceWidth - 1.0 : 0;
            var growth = Math.Max(shoulderGrowth, faceGrowth);
            var tolerance = _settings.TooCloseTolerance;
            if (hasShoulder)
            {
                tolerance = Math.Max(tolerance, b.ShoulderWidthMad * 3.0 / b.ShoulderWidth);
            }

            if (hasFace)
            {
                tolerance = Math.Max(tolerance, b.FaceWidthMad * 3.0 / b.FaceWidth);
            }

            if (growth > tolerance)
            {
                issues.Add(new PostureIssue(
                    PostureIssueKind.TooClose,
                    "Bạn ngồi quá gần màn hình. Hãy ngả ra sau một chút.",
                    growth,
                    tolerance));
            }
            else if (_settings.WarnOnTooFar && hasShoulder && shoulderGrowth < -_settings.TooFarTolerance)
            {
                issues.Add(new PostureIssue(
                    PostureIssueKind.TooFar,
                    "Bạn ngồi quá xa màn hình.",
                    -shoulderGrowth,
                    _settings.TooFarTolerance));
            }
        }

        return issues;
    }
}
