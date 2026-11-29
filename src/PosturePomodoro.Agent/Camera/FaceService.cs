using Windows.Graphics.Imaging;
using Windows.Media.FaceAnalysis;
using Windows.Storage.Streams;

namespace PosturePomodoro.Agent.Camera;

/// <summary>
/// On-device face box detection using the Windows built-in detector. No face
/// template or identity is stored; the box is only used to re-frame pose
/// inference and to keep distance checks working when the body is cropped.
/// </summary>
public sealed class FaceService : IDisposable
{
    private readonly object _gate = new();
    private FaceDetector? _detector;
    private FaceBox? _latest;
    private DateTimeOffset _lastAttemptUtc = DateTimeOffset.MinValue;
    private int _busy;
    private bool _disposed;

    public FaceBox? Latest
    {
        get
        {
            lock (_gate)
            {
                return _latest;
            }
        }
    }

    public void Enqueue(FrameData frame)
    {
        if (_disposed || Volatile.Read(ref _busy) != 0)
        {
            return;
        }

        var now = frame.CapturedAtUtc;
        lock (_gate)
        {
            if ((now - _lastAttemptUtc).TotalMilliseconds < 250)
            {
                return;
            }

            _lastAttemptUtc = now;
        }

        Interlocked.Exchange(ref _busy, 1);
        _ = DetectAsync(frame);
    }

    private async Task DetectAsync(FrameData frame)
    {
        try
        {
            _detector ??= await FaceDetector.CreateAsync();

            using var bitmap = ToSoftwareBitmap(frame);
            var faces = await _detector.DetectFacesAsync(bitmap);
            if (faces.Count == 0)
            {
                SetLatest(null);
                return;
            }

            Windows.Media.FaceAnalysis.DetectedFace? best = null;
            var bestArea = 0u;
            // WinRT vector enumeration fails with E_NOINTERFACE in this
            // unpackaged app; IVectorView.GetAt via the indexer is reliable.
            for (var i = 0; i < faces.Count; i++)
            {
                var face = faces[i];
                var area = face.FaceBox.Width * face.FaceBox.Height;
                if (area > bestArea)
                {
                    bestArea = area;
                    best = face;
                }
            }

            if (best is null || frame.Width <= 0 || frame.Height <= 0)
            {
                SetLatest(null);
                return;
            }

            var box = best.FaceBox;
            SetLatest(new FaceBox(
                X: (double)box.X / frame.Width,
                Y: (double)box.Y / frame.Height,
                Width: (double)box.Width / frame.Width,
                Height: (double)box.Height / frame.Height));
        }
        catch (Exception ex)
        {
            AgentLog.Warn("Face detection failed: " + ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    private static SoftwareBitmap ToSoftwareBitmap(FrameData frame)
    {
        var rowBytes = frame.Width * 4;
        var pixels = frame.Bgra;
        if (frame.Stride != rowBytes)
        {
            pixels = new byte[rowBytes * frame.Height];
            for (var y = 0; y < frame.Height; y++)
            {
                System.Buffer.BlockCopy(frame.Bgra, y * frame.Stride, pixels, y * rowBytes, rowBytes);
            }
        }

        using var writer = new DataWriter();
        writer.WriteBytes(pixels);
        var buffer = writer.DetachBuffer();
        return SoftwareBitmap.CreateCopyFromBuffer(
            buffer,
            BitmapPixelFormat.Bgra8,
            frame.Width,
            frame.Height,
            BitmapAlphaMode.Ignore);
    }

    private void SetLatest(FaceBox? box)
    {
        lock (_gate)
        {
            _latest = box;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _detector = null;
    }
}

/// <summary>Normalized face rectangle; 0..1 relative to the camera frame.</summary>
public sealed record FaceBox(double X, double Y, double Width, double Height)
{
    public double CenterX => X + Width / 2.0;
    public double CenterY => Y + Height / 2.0;
}
