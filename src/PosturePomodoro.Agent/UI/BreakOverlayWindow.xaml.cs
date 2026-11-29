using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using PosturePomodoro.Core.Ipc;
using Windows.Graphics;

namespace PosturePomodoro.Agent.UI;

public sealed record SkipOutcome(bool Success, string? Error = null);

public sealed partial class BreakOverlayWindow : Window
{
    private readonly RectInt32 _bounds;
    private readonly bool _isPrimary;
    private readonly IntPtr _hwnd;
    private readonly DispatcherQueueTimer _holdTimer;
    private Func<string?, Task<SkipOutcome>>? _skip;
    private Func<Task>? _beginHold;
    private DateTimeOffset? _holdStarted;
    private int _totalSeconds = 1;
    private bool _allowClose;
    private bool _busy;
    private bool _holdEnabled;
    private bool _passwordRequired;
    private bool _sliderCompleted;
    private bool _suppressValueChanged;
    private bool _closed;

    private const string HoldHint = "Kéo hết thanh trượt để bỏ qua breaktime (10 giây).";

    public BreakOverlayWindow(RectInt32 bounds, bool isPrimary)
    {
        InitializeComponent();
        _bounds = bounds;
        _isPrimary = isPrimary;
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        Title = "Nghỉ giải lao";

        AppWindow.MoveAndResize(bounds);
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsAlwaysOnTop = true;
            presenter.IsResizable = false;
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
        }

        NativeMethods.RemoveOverlayChrome(_hwnd);
        AppWindow.Closing += OnClosing;

        var dispatcher = DispatcherQueue.GetForCurrentThread();
        _holdTimer = dispatcher.CreateTimer();
        _holdTimer.Interval = TimeSpan.FromMilliseconds(100);
        _holdTimer.Tick += HoldTimer_Tick;
        Closed += (_, _) =>
        {
            _closed = true;
            _holdTimer.Stop();
        };

        Activate();
        AppWindow.Show();
        if (_isPrimary)
        {
            NativeMethods.SetForegroundWindow(_hwnd);
        }
    }

    public bool IsPrimary => _isPrimary;

    public IntPtr Handle => _hwnd;

    /// <summary>Raised after a successful skip so every monitor's overlay closes together.</summary>
    public event Action? SkipSucceeded;

    public void Configure(
        BreakNotification info,
        bool passwordRequired,
        Func<string?, Task<SkipOutcome>> skip,
        Func<Task>? beginHold = null)
    {
        _skip = skip;
        _beginHold = beginHold;
        _totalSeconds = Math.Max(1, info.RemainingSeconds);
        PhaseText.Text = info.Phase == Core.Pomodoro.PomodoroPhase.LongBreak ? "Break dài" : "Break ngắn";
        SubtitleText.Text = info.Phase == Core.Pomodoro.PomodoroPhase.LongBreak
            ? "Breaktime dài hơn. Hãy đứng dậy, uống nước và chuyển động cơ thể."
            : "Hãy nhìn ra xa, chớp mắt và thả lỏng cơ thể.";
        CountdownBar.Maximum = _totalSeconds;

        _passwordRequired = passwordRequired;
        _holdEnabled = !passwordRequired && info.CanSkipWithHold;
        PasswordPanel.Visibility = passwordRequired ? Visibility.Visible : Visibility.Collapsed;
        HoldPanel.Visibility = _holdEnabled ? Visibility.Visible : Visibility.Collapsed;
        ErrorText.Text = string.Empty;
        ResetHold();
    }

    public void SetRemaining(TimeSpan remaining)
    {
        if (_closed)
        {
            return;
        }

        var seconds = Math.Max(0, (int)Math.Ceiling(remaining.TotalSeconds));
        CountdownText.Text = $"{seconds / 60:00}:{seconds % 60:00}";
        CountdownBar.Value = Math.Min(seconds, CountdownBar.Maximum);
    }

    public void SetError(string? message)
    {
        ErrorText.Text = message ?? string.Empty;
    }

    public void SetBusy(bool busy)
    {
        _busy = busy;
        PasswordSkipButton.IsEnabled = !busy;
        HoldSlider.IsEnabled = !busy && _holdEnabled && !_sliderCompleted;
    }

    private void ResetHold()
    {
        _holdTimer.Stop();
        _holdStarted = null;
        _sliderCompleted = false;
        _suppressValueChanged = true;
        HoldSlider.Value = 0;
        _suppressValueChanged = false;
        HoldSlider.IsEnabled = !_busy && _holdEnabled;
        HoldHintText.Text = HoldHint;
    }

    public void Reassert()
    {
        if (_allowClose || _closed)
        {
            return;
        }

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = true;
        }

        var position = AppWindow.Position;
        var size = AppWindow.Size;
        if (position.X != _bounds.X || position.Y != _bounds.Y ||
            size.Width != _bounds.Width || size.Height != _bounds.Height)
        {
            AppWindow.MoveAndResize(_bounds);
        }

        if (!AppWindow.IsVisible)
        {
            AppWindow.Show();
        }
    }

    public void FocusForInput()
    {
        if (_allowClose || _closed)
        {
            return;
        }

        ShowWindow(_hwnd, NativeMethods.SwShow);
        NativeMethods.SetForegroundWindow(_hwnd);
        if (_holdEnabled)
        {
            HoldSlider.Focus(FocusState.Programmatic);
        }
        else
        {
            PasswordInput.Focus(FocusState.Programmatic);
        }
    }

    public void CloseForced()
    {
        if (_closed)
        {
            return;
        }

        _allowClose = true;
        Close();
    }

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (!_allowClose)
        {
            args.Cancel = true;
        }
    }

    private async void PasswordSkip_Click(object sender, RoutedEventArgs e)
    {
        await SubmitSkipAsync(PasswordInput.Password);
    }

    private async void PasswordInput_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            e.Handled = true;
            await SubmitSkipAsync(PasswordInput.Password);
        }
    }

    private async Task SubmitSkipAsync(string? password)
    {
        if (_busy || _skip is null)
        {
            return;
        }

        SetBusy(true);
        SetError(null);
        try
        {
            var outcome = await _skip(password);
            if (!outcome.Success)
            {
                SetError(outcome.Error);
                if (_passwordRequired)
                {
                    PasswordInput.SelectAll();
                }
                else
                {
                    ResetHold();
                }
            }
            else
            {
                _allowClose = true;
                // Closing only this window leaves the other monitors covered
                // until the next snapshot. Ask the manager to close them all.
                SkipSucceeded?.Invoke();
            }
        }
        catch (Exception ex)
        {
            AgentLog.Error("Break skip failed.", ex);
            SetError("Không thể kết nối Guardian. Hãy thử lại.");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void HoldSlider_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_busy || !_holdEnabled || _sliderCompleted || _holdStarted is not null)
        {
            return;
        }

        // Start the Guardian's server-side hold clock as soon as the user
        // begins interacting with the slider.
        _holdStarted = DateTimeOffset.UtcNow;
        SetError(null);
        if (_beginHold is not null)
        {
            _ = _beginHold();
        }
    }

    private void HoldSlider_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_sliderCompleted)
        {
            return;
        }

        // Released before reaching the end: cancel and let the user retry.
        _holdTimer.Stop();
        _holdStarted = null;
        _suppressValueChanged = true;
        HoldSlider.Value = 0;
        _suppressValueChanged = false;
        SetError(null);
    }

    private void HoldSlider_PointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        HoldSlider_PointerReleased(sender, e);
    }

    private void HoldSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_suppressValueChanged || _busy || !_holdEnabled || _sliderCompleted)
        {
            return;
        }

        if (e.NewValue < HoldSlider.Maximum - 0.01)
        {
            return;
        }

        // Keyboard interaction can change the value without a pointer press.
        if (_holdStarted is null)
        {
            _holdStarted = DateTimeOffset.UtcNow;
            if (_beginHold is not null)
            {
                _ = _beginHold();
            }
        }

        _sliderCompleted = true;
        HoldSlider.IsEnabled = false;
        WaitForHoldThenSkip();
    }

    private void WaitForHoldThenSkip()
    {
        var elapsed = (DateTimeOffset.UtcNow - _holdStarted!.Value).TotalSeconds;
        var remaining = Math.Ceiling(10 - elapsed);
        if (remaining <= 0)
        {
            _holdTimer.Stop();
            HoldHintText.Text = "Đang bỏ qua breaktime...";
            _ = SubmitSkipAsync(null);
            return;
        }

        HoldHintText.Text = $"Đang đợi {remaining:0} giây...";
        _holdTimer.Start();
    }

    private async void HoldTimer_Tick(DispatcherQueueTimer sender, object args)
    {
        if (_holdStarted is null || !_sliderCompleted)
        {
            sender.Stop();
            return;
        }

        var remaining = Math.Ceiling(10 - (DateTimeOffset.UtcNow - _holdStarted.Value).TotalSeconds);
        if (remaining > 0)
        {
            HoldHintText.Text = $"Đang đợi {remaining:0} giây...";
            return;
        }

        sender.Stop();
        HoldHintText.Text = "Đang bỏ qua breaktime...";
        await SubmitSkipAsync(null);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr window, int command);
}
