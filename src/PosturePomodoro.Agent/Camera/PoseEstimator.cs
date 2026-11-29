using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using PosturePomodoro.Core.Posture;

namespace PosturePomodoro.Agent.Camera;

/// <summary>MoveNet single-pose ONNX inference with DirectML, falling back to CPU.</summary>
public sealed class PoseEstimator : IDisposable
{
    private readonly object _gate = new();
    private InferenceSession? _session;
    private string _inputName = "input";
    private int _inputSize = 192;
    private bool _intInput;
    private bool _nchw;
    private float[] _tensor = Array.Empty<float>();
    private bool _disposed;

    public bool IsReady => _session is not null;
    public string? LoadError { get; private set; }

    public Task<bool> LoadAsync(string modelPath) => Task.Run(() => Load(modelPath));

    private bool Load(string modelPath)
    {
        if (!File.Exists(modelPath))
        {
            LoadError = "Không tìm thấy mô hình nhận diện tư thế. Hãy chạy scripts\\fetch-model.ps1 hoặc đặt movenet.onnx vào Assets\\model.";
            return false;
        }

        try
        {
            SessionOptions? options = null;
            try
            {
                options = new SessionOptions();
                options.IntraOpNumThreads = 1;
                options.InterOpNumThreads = 1;
                options.AppendExecutionProvider_DML(0);
                _session = new InferenceSession(modelPath, options);
                AgentLog.Info("Pose model loaded with DirectML.");
            }
            catch (Exception ex)
            {
                AgentLog.Warn("DirectML unavailable, using CPU for pose inference: " + ex.Message);
                options?.Dispose();
                options = new SessionOptions();
                options.IntraOpNumThreads = 1;
                options.InterOpNumThreads = 1;
                _session = new InferenceSession(modelPath, options);
                AgentLog.Info("Pose model loaded with CPU.");
            }
            finally
            {
                options?.Dispose();
            }

            var input = _session.InputMetadata.First();
            _inputName = input.Key;
            var dimensions = input.Value.Dimensions;
            _intInput = input.Value.ElementType == typeof(int);

            if (dimensions.Length == 4)
            {
                if (dimensions[3] == 3)
                {
                    _inputSize = dimensions[1] > 0 ? dimensions[1] : 192;
                }
                else if (dimensions[1] == 3)
                {
                    _nchw = true;
                    _inputSize = dimensions[2] > 0 ? dimensions[2] : 192;
                }
                else
                {
                    _inputSize = dimensions[1] > 0 ? dimensions[1] : 192;
                }
            }

            _tensor = new float[_inputSize * _inputSize * 3];
            LoadError = null;
            return true;
        }
        catch (Exception ex)
        {
            LoadError = "Không thể tải mô hình nhận diện tư thế: " + ex.Message;
            AgentLog.Error("Pose model load failed.", ex);
            _session?.Dispose();
            _session = null;
            return false;
        }
    }

    public PoseFrame? Infer(FrameData frame, FaceBox? focus = null)
    {
        lock (_gate)
        {
            if (_session is null || _disposed)
            {
                return null;
            }

            try
            {
                FrameConverter.FillTensor(
                    frame.Bgra,
                    frame.Width,
                    frame.Height,
                    frame.Stride,
                    _inputSize,
                    _tensor,
                    _nchw,
                    out var cropX,
                    out var cropY,
                    out var cropSize,
                    focus?.CenterX,
                    focus is null ? null : focus.CenterY + focus.Height * 0.22);

                var dimensions = _nchw
                    ? new[] { 1, 3, _inputSize, _inputSize }
                    : new[] { 1, _inputSize, _inputSize, 3 };

                using var results = Run(dimensions);
                var output = results.First().AsTensor<float>().ToArray();
                if (output.Length < PoseFrame.LandmarkCount * 3)
                {
                    return null;
                }

                var landmarks = new PoseLandmark[PoseFrame.LandmarkCount];
                for (var i = 0; i < landmarks.Length; i++)
                {
                    var y = output[i * 3];
                    var x = output[i * 3 + 1];
                    var score = output[i * 3 + 2];

                    var pixelX = cropX + x * cropSize;
                    var pixelY = cropY + y * cropSize;
                    landmarks[i] = new PoseLandmark(
                        Math.Clamp(pixelX / frame.Width, 0f, 1f),
                        Math.Clamp(pixelY / frame.Height, 0f, 1f),
                        Math.Clamp(score, 0f, 1f));
                }

                return new PoseFrame(landmarks, frame.Width, frame.Height, frame.CapturedAtUtc);
            }
            catch (Exception ex)
            {
                AgentLog.Warn("Pose inference failed: " + ex.Message);
                return null;
            }
        }
    }

    private IDisposableReadOnlyCollection<DisposableNamedOnnxValue> Run(int[] dimensions)
    {
        if (_intInput)
        {
            var values = new int[_tensor.Length];
            for (var i = 0; i < values.Length; i++)
            {
                values[i] = (int)_tensor[i];
            }

            var tensor = new DenseTensor<int>(values, dimensions);
            return _session!.Run(new[] { NamedOnnxValue.CreateFromTensor(_inputName, tensor) });
        }

        var floatTensor = new DenseTensor<float>(_tensor, dimensions);
        return _session!.Run(new[] { NamedOnnxValue.CreateFromTensor(_inputName, floatTensor) });
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _session?.Dispose();
        _session = null;
    }
}
