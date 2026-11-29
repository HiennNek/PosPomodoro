using System.Text.Json;
using PosturePomodoro.Agent.Camera;
using PosturePomodoro.Core;
using PosturePomodoro.Core.Posture;
using PosturePomodoro.Core.Settings;

namespace PosturePomodoro.Agent.Services;

/// <summary>Camera + ONNX + monitor. Frames stay in memory and are never written to disk.</summary>
public sealed class PosturePipeline : IAsyncDisposable
{
    private readonly CameraService _camera = new();
    private readonly PoseEstimator _estimator = new();
    private readonly FaceService _face = new();
    private readonly SemaphoreSlim _processing = new(1, 1);
    private readonly object _gate = new();
    private readonly string _modelPath;
    private readonly string _baselinePath;
    private readonly string _bundledBaselinePath;
    private PostureMonitor? _monitor;
    private AppSettings _settings = new();
    private PostureUpdate? _latest;
    private DateTimeOffset _lastProcessed = DateTimeOffset.MinValue;
    private DateTimeOffset _lastPreviewUtc = DateTimeOffset.MinValue;
    private bool _running;
    private bool _userPaused;
    private bool _disposed;
    private string _status = "Đã tắt kiểm tra tư thế.";

    public PosturePipeline()
    {
        var configuredModel = Environment.GetEnvironmentVariable("POSTUREPOMODORO_MODEL");
        _modelPath = string.IsNullOrWhiteSpace(configuredModel)
            ? Path.Combine(AppContext.BaseDirectory, "Assets", "model", "movenet.onnx")
            : configuredModel;
        _baselinePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PosturePomodoro",
            "posture-baseline.json");
        _bundledBaselinePath = Path.Combine(
            AppContext.BaseDirectory, "Assets", "model", "posture-baseline.json");
        _camera.FrameArrived += OnFrameArrived;
    }

    public event Action<PostureUpdate>? Updated;
    public event Action<string>? WarningRaised;
    public event Action<string>? StatusChanged;
    public event Action? CalibrationStarted;
    public event Action<FrameData>? PreviewFrame;

    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _running && !_userPaused && _settings.Posture.Enabled;
            }
        }
    }

    public bool IsModelReady => _estimator.IsReady;
    public string Status
    {
        get
        {
            lock (_gate)
            {
                return _status;
            }
        }
    }

    public PostureUpdate? Latest
    {
        get
        {
            lock (_gate)
            {
                return _latest;
            }
        }
    }

    public PostureBaseline? Baseline => _monitor?.Baseline;

    public async Task<bool> StartAsync(AppSettings settings)
    {
        lock (_gate)
        {
            _settings = settings.Clone();
            if (_monitor is null)
            {
                _monitor = new PostureMonitor(_settings.Posture, LoadBaseline());
            }
            else
            {
                _monitor.ApplySettings(_settings.Posture);
            }
        }

        if (!_settings.Posture.Enabled)
        {
            SetStatus("Đã tắt kiểm tra tư thế.");
            return false;
        }

        if (!_estimator.IsReady)
        {
            if (!await _estimator.LoadAsync(_modelPath).ConfigureAwait(false))
            {
                SetStatus(_estimator.LoadError ?? "Không thể tải mô hình nhận diện tư thế.");
                return false;
            }
        }

        try
        {
            await _camera.StartAsync().ConfigureAwait(false);
            lock (_gate)
            {
                _running = true;
            }

            SetStatus("Đang theo dõi tư thế.");
            return true;
        }
        catch (Exception ex)
        {
            AgentLog.Error("Camera could not be started.", ex);
            SetStatus("Lỗi camera: " + ex.Message);
            return false;
        }
    }

    public void UpdateSettings(AppSettings settings)
    {
        lock (_gate)
        {
            _settings = settings.Clone();
            if (_monitor is null)
            {
                _monitor = new PostureMonitor(_settings.Posture, LoadBaseline());
            }
            else
            {
                _monitor.ApplySettings(_settings.Posture);
            }
        }

        if (!settings.Posture.Enabled)
        {
            SetStatus("Đã tắt kiểm tra tư thế.");
        }
        else if (_running)
        {
            SetStatus("Đang theo dõi tư thế.");
        }
    }

    /// <summary>
    /// Starts a 10-second calibration. Callers can use this from the UI without
    /// await: the camera is started first when necessary, so calibration works
    /// even before the monitoring loop has been brought up.
    /// </summary>
    public void BeginCalibration() => _ = BeginCalibrationAsync();

    private async Task BeginCalibrationAsync()
    {
        AppSettings settings;
        bool running;
        lock (_gate)
        {
            settings = _settings;
            running = _running;
        }

        if (!settings.Posture.Enabled)
        {
            SetStatus("Hãy bật kiểm tra tư thế trước khi hiệu chỉnh.");
            return;
        }

        if (!running && !await StartAsync(settings).ConfigureAwait(false))
        {
            return;
        }

        lock (_gate)
        {
            _monitor ??= new PostureMonitor(_settings.Posture, LoadBaseline());
            _monitor.BeginCalibration(DateTimeOffset.UtcNow);
            _userPaused = false;
        }

        SetStatus("Đang hiệu chỉnh. Hãy ngồi đúng tư thế trong 10 giây.");
        CalibrationStarted?.Invoke();
    }

    /// <summary>Enables or disables monitoring locally, keeping the other settings.</summary>
    public void SetEnabled(bool enabled)
    {
        AppSettings updated;
        lock (_gate)
        {
            updated = _settings.Clone();
        }

        updated.Posture.Enabled = enabled;
        UpdateSettings(updated);
    }

    /// <summary>Cancels an in-progress calibration, e.g. when the user closes the preview.</summary>
    public void CancelCalibration()
    {
        lock (_gate)
        {
            _monitor?.CancelCalibration();
        }

        SetStatus("Đã hủy hiệu chỉnh. Đang theo dõi tư thế.");
    }

    public void SetPaused(bool paused)
    {
        lock (_gate)
        {
            _userPaused = paused;
        }

        SetStatus(paused ? "Đã tạm dừng kiểm tra tư thế." : "Đang theo dõi tư thế.");
    }

    public bool IsPaused
    {
        get
        {
            lock (_gate)
            {
                return _userPaused;
            }
        }
    }

    private void OnFrameArrived(FrameData frame)
    {
        PostureMonitor? monitor;
        AppSettings settings;
        bool paused;
        lock (_gate)
        {
            monitor = _monitor;
            settings = _settings;
            paused = _userPaused || !_settings.Posture.Enabled || !_running;
        }

        if (monitor is null || paused)
        {
            return;
        }

        var now = frame.CapturedAtUtc;

        // Windows' on-device face detector re-centers the pose crop on the
        // face, which keeps landmarks usable when sitting close or twisted.
        _face.Enqueue(frame);
        var face = _face.Latest;

        // Always show the live camera while calibrating (no option to disable):
        // throttled to 10 fps. The frame never leaves memory and is never
        // written to disk.
        if (monitor.IsCalibrating &&
            (now - _lastPreviewUtc).TotalMilliseconds >= 100)
        {
            _lastPreviewUtc = now;
            PreviewFrame?.Invoke(frame);
        }

        var fps = Math.Max(1, monitor.GetRecommendedFps(now));
        if ((now - _lastProcessed).TotalMilliseconds < 1000.0 / fps)
        {
            return;
        }

        if (!_processing.Wait(0))
        {
            return;
        }

        _lastProcessed = now;
        try
        {
            var pose = _estimator.Infer(frame, face);
            var metrics = pose is null ? null : PostureAnalyzer.Compute(pose);
            if (metrics is null && face is not null)
            {
                // Body landmarks are cropped out: still track presence and
                // distance from the face box, without inventing tilt values.
                metrics = PostureAnalyzer.FromFace(
                    face.CenterX, face.CenterY, face.Width, face.Height, now);
            }

            var update = monitor.Update(metrics, now);

            lock (_gate)
            {
                _latest = update;
            }

            if (update.CalibrationCompleted && update.Baseline is not null)
            {
                SaveBaseline(update.Baseline);
                SetStatus("Hiệu chỉnh xong. Đang theo dõi tư thế.");
            }
            else if (update.CalibrationFailed)
            {
                SetStatus("Hiệu chỉnh thất bại. Hãy hướng mặt về camera và thử lại.");
            }
            else
            {
                UpdateStatus(update);
            }

            Updated?.Invoke(update);

            if (update.WarningRaised)
            {
                var message = BuildWarning(update);
                WarningRaised?.Invoke(message);
            }
        }
        catch (Exception ex)
        {
            AgentLog.Error("Posture frame processing failed.", ex);
        }
        finally
        {
            _processing.Release();
        }
    }

    private static string BuildWarning(PostureUpdate update)
    {
        var messages = update.Issues.Select(i => i.Message).Distinct().Take(2).ToArray();
        var text = messages.Length > 0
            ? string.Join(" ", messages)
            : "Hãy kiểm tra lại tư thế ngồi.";
        return text.Length > 240 ? text[..237] + "..." : text;
    }

    private void UpdateStatus(PostureUpdate update)
    {
        var status = update.Status switch
        {
            PostureStatus.Disabled => "Đã tắt kiểm tra tư thế.",
            PostureStatus.NoPerson => "Không thấy người. Hãy ngồi trước camera.",
            PostureStatus.Calibrating => $"Đang hiệu chỉnh {update.CalibrationProgress:P0}...",
            PostureStatus.Good when update.NeedsCalibration => "Chưa có dữ liệu chuẩn. Hãy hiệu chỉnh trong Cài đặt.",
            PostureStatus.Good => $"Tư thế tốt ({update.Score}/100).",
            PostureStatus.Bad when update.Issues.Count > 0 => update.Issues[0].Message,
            _ => "Đang theo dõi tư thế."
        };

        SetStatus(status);
    }

    private void SetStatus(string status)
    {
        lock (_gate)
        {
            if (_status == status)
            {
                return;
            }

            _status = status;
        }

        StatusChanged?.Invoke(status);
    }

    private PostureBaseline? LoadBaseline()
    {
        // A user's own calibration always wins. The bundled baseline is only a
        // sensible starting point for fresh installs, so posture checks work
        // before the first 10-second calibration.
        var path = File.Exists(_baselinePath) ? _baselinePath : _bundledBaselinePath;
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var baseline = JsonSerializer.Deserialize<PostureBaseline>(
                File.ReadAllText(path),
                JsonDefaults.Options);
            if (baseline is not null && path == _bundledBaselinePath)
            {
                AgentLog.Info("Using the bundled posture baseline.");
            }

            return baseline;
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            AgentLog.Warn("Posture baseline could not be loaded: " + ex.Message);
            return null;
        }
    }

    private void SaveBaseline(PostureBaseline baseline)
    {
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(baseline, JsonDefaults.Options);
            AtomicFile.WriteAllBytes(_baselinePath, bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AgentLog.Warn("Posture baseline could not be saved: " + ex.Message);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _camera.FrameArrived -= OnFrameArrived;
        await _camera.DisposeAsync().ConfigureAwait(false);
        _face.Dispose();
        _estimator.Dispose();
        _processing.Dispose();
    }
}
