using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using PosturePomodoro.Agent.Camera;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace PosturePomodoro.Agent.UI;

/// <summary>
/// Shows the camera feed only while calibrating. Frame bytes are copied into
/// an in-memory WinRT buffer and handed straight to a SoftwareBitmapSource;
/// nothing is ever written to disk.
/// </summary>
public sealed partial class CalibrationPreviewWindow : Window
{
    private readonly SoftwareBitmapSource _source = new();
    private readonly Action? _onCancel;
    private bool _closed;
    private int _busy;

    public CalibrationPreviewWindow(Action? onCancel = null)
    {
        InitializeComponent();
        _onCancel = onCancel;
        Title = "Xem trước camera khi hiệu chỉnh";
        AppWindow.Resize(new Windows.Graphics.SizeInt32(640, 520));
        if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
        {
            // Keep the live feed visible above the wizard/settings window.
            presenter.IsAlwaysOnTop = true;
        }

        PreviewImage.Source = _source;
        // Do not dispose the bitmap source here: a frame may still be in flight
        // and disposing it mid-await fails with an empty HRESULT. Dispose once
        // the pending frame has finished instead.
        Closed += (_, _) =>
        {
            _closed = true;
            if (Volatile.Read(ref _busy) == 0)
            {
                _source.Dispose();
            }
        };
    }

    public async void ShowFrame(FrameData frame)
    {
        if (_closed || Interlocked.Exchange(ref _busy, 1) == 1)
        {
            return;
        }

        try
        {
            // CreateCopyFromBuffer expects tightly packed rows. Repack only
            // when the camera reports padded strides.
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

            using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(
                buffer,
                BitmapPixelFormat.Bgra8,
                frame.Width,
                frame.Height,
                BitmapAlphaMode.Ignore);

            if (!_closed)
            {
                await _source.SetBitmapAsync(bitmap);
            }
        }
        catch (Exception ex)
        {
            AgentLog.Warn(
                "Không thể hiển thị khung hình xem trước: " + ex.GetType().Name + " " + ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
            if (_closed)
            {
                _source.Dispose();
            }
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _onCancel?.Invoke();
        ClosePreview();
    }

    public void ClosePreview()
    {
        if (!_closed)
        {
            Close();
        }
    }
}
