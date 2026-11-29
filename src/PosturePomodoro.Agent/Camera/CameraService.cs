using Windows.Devices.Enumeration;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;
using Windows.Storage.Streams;

namespace PosturePomodoro.Agent.Camera;

public sealed record FrameData(
    byte[] Bgra,
    int Width,
    int Height,
    int Stride,
    DateTimeOffset CapturedAtUtc);

/// <summary>MediaFrameReader at camera rate; the posture pipeline throttles processing.</summary>
public sealed class CameraService : IAsyncDisposable
{
    private MediaCapture? _capture;
    private MediaFrameReader? _reader;
    private bool _disposed;

    public event Action<FrameData>? FrameArrived;

    public bool IsRunning { get; private set; }

    public async Task StartAsync()
    {
        if (_capture is not null)
        {
            return;
        }

        var devices = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
        var camera = devices.FirstOrDefault(d => d.IsEnabled) ?? devices.FirstOrDefault();
        if (camera is null)
        {
            throw new InvalidOperationException("No camera was found. Connect a webcam and try again.");
        }

        var capture = new MediaCapture();
        try
        {
            await capture.InitializeAsync(CreateSettings(camera.Id, MediaCaptureSharingMode.SharedReadOnly));
        }
        catch (Exception)
        {
            capture.Dispose();
            capture = new MediaCapture();
            await capture.InitializeAsync(CreateSettings(camera.Id, MediaCaptureSharingMode.ExclusiveControl));
        }

        _capture = capture;
        var source = capture.FrameSources.Values
            .FirstOrDefault(s => s.Info.SourceKind == MediaFrameSourceKind.Color);

        if (source is null)
        {
            throw new InvalidOperationException("The camera did not expose a color frame source.");
        }

        _reader = await capture.CreateFrameReaderAsync(source, MediaEncodingSubtypes.Bgra8);
        _reader.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime;
        _reader.FrameArrived += OnFrameArrived;
        await _reader.StartAsync();
        IsRunning = true;
        AgentLog.Info($"Camera started: {camera.Name}.");
    }

    private static MediaCaptureInitializationSettings CreateSettings(
        string deviceId,
        MediaCaptureSharingMode sharingMode) => new()
    {
        VideoDeviceId = deviceId,
        StreamingCaptureMode = StreamingCaptureMode.Video,
        MemoryPreference = MediaCaptureMemoryPreference.Cpu,
        SharingMode = sharingMode
    };

    private void OnFrameArrived(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
    {
        if (!IsRunning || NativeMethods.IsSessionLocked())
        {
            return;
        }

        try
        {
            using var frame = sender.TryAcquireLatestFrame();
            var bitmap = frame?.VideoMediaFrame?.SoftwareBitmap;
            if (bitmap is null)
            {
                return;
            }

            SoftwareBitmap? converted = null;
            try
            {
                var source = bitmap;
                if (bitmap.BitmapPixelFormat != BitmapPixelFormat.Bgra8)
                {
                    converted = SoftwareBitmap.Convert(bitmap, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
                    source = converted;
                }

                var width = source.PixelWidth;
                var height = source.PixelHeight;
                using var buffer = source.LockBuffer(BitmapBufferAccessMode.Read);
                var description = buffer.GetPlaneDescription(0);
                var stride = description.Stride;

                // Copy pixel data into a WinRT buffer and read it with DataReader.
                // Casting the IMemoryBufferReference to IMemoryBufferByteAccess
                // fails with "Invalid cast from WinRT.IInspectable" under the
                // current cswinrt projection, which silently killed every frame.
                var length = (uint)(stride * height);
                var pixels = new Windows.Storage.Streams.Buffer(length);
                source.CopyToBuffer(pixels);
                using var reader = DataReader.FromBuffer(pixels);
                var data = new byte[length];
                reader.ReadBytes(data);

                FrameArrived?.Invoke(new FrameData(data, width, height, stride, DateTimeOffset.UtcNow));
            }
            finally
            {
                converted?.Dispose();
            }
        }
        catch (Exception ex) when (ex is not ObjectDisposedException)
        {
            AgentLog.Warn("Camera frame could not be read: " + ex.Message);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        IsRunning = false;
        if (_reader is not null)
        {
            _reader.FrameArrived -= OnFrameArrived;
            try
            {
                await _reader.StopAsync();
            }
            catch (Exception)
            {
            }

            _reader.Dispose();
            _reader = null;
        }

        _capture?.Dispose();
        _capture = null;
    }
}
