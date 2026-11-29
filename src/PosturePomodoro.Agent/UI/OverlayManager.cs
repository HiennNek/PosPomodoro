using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using PosturePomodoro.Core.Ipc;
using PosturePomodoro.Core.Pomodoro;

namespace PosturePomodoro.Agent.UI;

/// <summary>
/// One always-on-top overlay per monitor. Re-asserts bounds and z-order every
/// second and pulls the foreground back if another window takes it.
/// </summary>
public sealed class OverlayManager : IDisposable
{
    private readonly DispatcherQueue _dispatcher;
    private readonly List<BreakOverlayWindow> _windows = new();
    private DispatcherQueueTimer? _timer;
    private Func<string?, Task<SkipOutcome>>? _skip;
    private Func<Task>? _beginHold;
    private DateTimeOffset _endsAtUtc;
    private bool _passwordRequired;
    private bool _disposed;

    public OverlayManager(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
    }

    public bool IsActive => _windows.Count > 0;

    public void Show(BreakNotification info, Func<string?, Task<SkipOutcome>> skip, Func<Task>? beginHold = null)
    {
        if (_disposed)
        {
            return;
        }

        _skip = skip;
        _beginHold = beginHold;
        _passwordRequired = info.PasswordRequired;
        _endsAtUtc = info.EndsAtUtc;

        if (_windows.Count == 0)
        {
            CreateWindows(info, beginHold);
        }
        else
        {
            foreach (var window in _windows)
            {
                window.Configure(info, info.PasswordRequired, skip, beginHold);
            }
        }

        SetRemaining(_endsAtUtc - DateTimeOffset.UtcNow);
        _timer ??= CreateTimer();
        _timer.Start();
    }

    /// <summary>Keeps the overlay countdown aligned with the authoritative snapshot.</summary>
    public void UpdateFromSnapshot(PomodoroSnapshot pomodoro, bool passwordEnabled)
    {
        if (_windows.Count == 0)
        {
            return;
        }

        _passwordRequired = passwordEnabled;
        _endsAtUtc = pomodoro.PhaseEndsAtUtc ?? DateTimeOffset.UtcNow.AddSeconds(pomodoro.RemainingSeconds);
        SetRemaining(_endsAtUtc - DateTimeOffset.UtcNow);
    }

    public void FocusPrimary()
    {
        var primary = _windows.FirstOrDefault(w => w.IsPrimary) ?? _windows.FirstOrDefault();
        primary?.FocusForInput();
    }

    public void Hide()
    {
        _timer?.Stop();
        foreach (var window in _windows.ToArray())
        {
            window.CloseForced();
        }

        _windows.Clear();
    }

    private void CreateWindows(BreakNotification info, Func<Task>? beginHold)
    {
        var areas = DisplayArea.FindAll();
        if (areas.Count == 0)
        {
            var window = new BreakOverlayWindow(
                new Windows.Graphics.RectInt32(0, 0, 1280, 720),
                isPrimary: true);
            Wire(window);
            window.Configure(info, _passwordRequired, _skip!, beginHold);
            _windows.Add(window);
            return;
        }

        // WinRT's IEnumerable projection for DisplayArea.FindAll() fails with
        // E_NOINTERFACE in an unpackaged WinUI 3 app and failfasts the process.
        // Use IVectorView.GetAt via the indexer instead.
        for (var i = 0; i < areas.Count; i++)
        {
            var area = areas[i];
            var window = new BreakOverlayWindow(area.OuterBounds, area.IsPrimary);
            Wire(window);
            window.Configure(info, _passwordRequired, _skip!, beginHold);
            _windows.Add(window);
        }
    }

    private void Wire(BreakOverlayWindow window)
    {
        window.SkipSucceeded += () => _dispatcher.TryEnqueue(Hide);
    }

    private DispatcherQueueTimer CreateTimer()
    {
        var timer = _dispatcher.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(1);
        timer.IsRepeating = true;
        timer.Tick += OnTick;
        return timer;
    }

    private void OnTick(DispatcherQueueTimer sender, object args)
    {
        if (_windows.Count == 0)
        {
            sender.Stop();
            return;
        }

        var remaining = _endsAtUtc - DateTimeOffset.UtcNow;
        if (remaining < TimeSpan.FromSeconds(-10))
        {
            // Fail-safe if the Guardian dies. Normally the authoritative
            // breakEnded notification or snapshot hides the overlay first.
            Hide();
            return;
        }

        SetRemaining(remaining);

        foreach (var window in _windows)
        {
            window.Reassert();
        }

        var foreground = NativeMethods.GetForegroundWindow();
        if (!_windows.Any(window => window.Handle == foreground))
        {
            FocusPrimary();
        }
    }

    private void SetRemaining(TimeSpan remaining)
    {
        foreach (var window in _windows)
        {
            window.SetRemaining(remaining);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Hide();
        _timer?.Stop();
        _timer = null;
    }
}
