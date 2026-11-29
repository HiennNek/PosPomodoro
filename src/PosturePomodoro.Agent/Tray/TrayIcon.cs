using System.Runtime.InteropServices;
using PosturePomodoro.Core.Pomodoro;

namespace PosturePomodoro.Agent.Tray;

/// <summary>Shell_NotifyIcon tray icon with a native popup menu (no extra NuGet dependency).</summary>
public sealed class TrayIcon : IDisposable
{
    private const int WmApp = 0x8000;
    private const int WmTrayIcon = WmApp + 1;
    private const int WmNull = 0x0000;
    private const int WmLButtonDoubleClick = 0x0203;
    private const int WmRButtonUp = 0x0205;
    private const int NifMessage = 0x00000001;
    private const int NifIcon = 0x00000002;
    private const int NifTip = 0x00000004;
    private const int NifInfo = 0x00000010;
    private const int NimAdd = 0x00000000;
    private const int NimModify = 0x00000001;
    private const int NimDelete = 0x00000002;
    private const int NifInfoWarning = 0x00000002;
    private const int MfString = 0x00000000;
    private const int MfGrayed = 0x00000001;
    private const int MfSeparator = 0x00000800;
    private const int TpmReturnCmd = 0x0100;
    private const int TpmRightButton = 0x0002;
    private const int TpmNoNotify = 0x0080;
    private const uint ImageIcon = 1;
    private const uint LrLoadFromFile = 0x00000010;
    private const uint LrDefaultSize = 0x00000040;
    private const int GwlWndProc = -4;
    private const int IdStatus = 100;
    private const int IdStart = 101;
    private const int IdPause = 102;
    private const int IdResume = 103;
    private const int IdStop = 104;
    private const int IdSkipBreak = 105;
    private const int IdSettings = 106;
    private const int IdCalibrate = 107;
    private const int IdTogglePosture = 108;
    private const int IdExit = 109;
    private const int IdOpenBreak = 110;

    private readonly IntPtr _hwnd;
    private readonly IntPtr _icon;
    private readonly bool _ownsIcon;
    private readonly WndProc _wndProc;
    private readonly uint _taskbarCreatedMessage;
    private readonly uint _iconId = 1;
    private bool _added;
    private bool _disposed;
    private PomodoroSnapshot? _snapshot;
    private bool _connected;
    private bool _posturePaused;

    public TrayIcon(string iconPath)
    {
        _wndProc = WindowProc;
        var module = GetModuleHandle(null);
        const uint wsExToolWindow = 0x00000080;
        const uint wsPopup = 0x80000000;
        _hwnd = CreateWindowEx(
            wsExToolWindow,
            "STATIC",
            "PosturePomodoroTray",
            wsPopup,
            0, 0, 0, 0,
            IntPtr.Zero,
            IntPtr.Zero,
            module,
            IntPtr.Zero);

        if (_hwnd == IntPtr.Zero)
        {
            throw new InvalidOperationException("Could not create the tray message window.");
        }

        SetWindowLongPtr(_hwnd, GwlWndProc, Marshal.GetFunctionPointerForDelegate(_wndProc));
        _taskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");

        _icon = LoadImage(IntPtr.Zero, iconPath, ImageIcon, 0, 0, LrLoadFromFile | LrDefaultSize);
        if (_icon == IntPtr.Zero)
        {
            _icon = LoadIcon(IntPtr.Zero, new IntPtr(32512));
        }
        else
        {
            _ownsIcon = true;
        }

        AddIcon();
    }

    public event Action? SettingsRequested;
    public event Action? StartFocusRequested;
    public event Action? PauseRequested;
    public event Action? ResumeRequested;
    public event Action? StopRequested;
    public event Action? SkipBreakRequested;
    public event Action? CalibrateRequested;
    public event Action? TogglePostureRequested;
    public event Action? ExitRequested;

    public void Update(PomodoroSnapshot? snapshot, bool connected, bool posturePaused)
    {
        _snapshot = snapshot;
        _connected = connected;
        _posturePaused = posturePaused;
        UpdateTooltip();
    }

    public void ShowBalloon(string title, string message, bool warning, bool playSound = true)
    {
        if (!_added || _disposed)
        {
            return;
        }

        var data = CreateData(NifInfo);
        data.szInfo = Truncate(message, 255);
        data.szInfoTitle = Truncate(title, 63);
        data.dwInfoFlags = (uint)(warning ? NifInfoWarning : 0x00000001);
        data.uTimeoutOrVersion = 10000;
        Shell_NotifyIcon(NimModify, ref data);
        if (warning && playSound)
        {
            NativeMethods.MessageBeep(NativeMethods.MbIconExclamation);
        }
    }

    private void AddIcon()
    {
        if (_disposed)
        {
            return;
        }

        var data = CreateData(NifMessage | NifIcon | NifTip);
        data.hIcon = _icon;
        data.szTip = Truncate(BuildTooltip(), 127);
        _added = Shell_NotifyIcon(NimAdd, ref data);
        if (!_added)
        {
            AgentLog.Warn($"Shell_NotifyIcon(NIM_ADD) failed with error {Marshal.GetLastWin32Error()}.");
        }
    }

    private NOTIFYICONDATAW CreateData(int flags) => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = _hwnd,
        uID = _iconId,
        uFlags = (uint)flags,
        uCallbackMessage = WmTrayIcon
    };

    private void UpdateTooltip()
    {
        if (!_added || _disposed)
        {
            return;
        }

        var data = CreateData(NifTip);
        data.szTip = Truncate(BuildTooltip(), 127);
        Shell_NotifyIcon(NimModify, ref data);
    }

    private string BuildTooltip()
    {
        if (!_connected)
        {
            return "Posture Pomodoro - Guardian ngoại tuyến";
        }

        if (_snapshot is null)
        {
            return "Posture Pomodoro";
        }

        var phase = _snapshot.Phase switch
        {
            PomodoroPhase.Focus => _snapshot.IsPaused ? "Tạm dừng tập trung" : "Tập trung",
            PomodoroPhase.ShortBreak => "Nghỉ ngắn",
            PomodoroPhase.LongBreak => "Nghỉ dài",
            _ => "Chờ"
        };

        var time = _snapshot.Phase == PomodoroPhase.Idle
            ? string.Empty
            : $" {FormatTime(_snapshot.RemainingSeconds)}";
        var posture = _posturePaused ? " | tư thế đang tạm dừng" : string.Empty;
        return $"Posture Pomodoro - {phase}{time}{posture}";
    }

    private void ShowMenu()
    {
        var menu = CreatePopupMenu();
        if (menu == IntPtr.Zero)
        {
            return;
        }

        try
        {
            var status = _snapshot is null
                ? "Đang kết nối Guardian..."
                : $"{PhaseText(_snapshot)}  {FormatTime(_snapshot.RemainingSeconds)}";
            AppendMenu(menu, MfString | MfGrayed, IdStatus, status);
            AppendMenu(menu, MfSeparator, 0, string.Empty);

            if (_snapshot?.Phase is PomodoroPhase.Focus)
            {
                if (_snapshot.IsPaused)
                {
                    AppendMenu(menu, MfString, IdResume, "Tiếp tục tập trung");
                }
                else
                {
                    AppendMenu(menu, MfString, IdPause, "Tạm dừng tập trung");
                }

                AppendMenu(menu, MfString, IdStop, "Dừng tập trung");
            }
            else if (_snapshot?.Phase is PomodoroPhase.ShortBreak or PomodoroPhase.LongBreak)
            {
                AppendMenu(menu, MfString, IdSkipBreak, "Kết thúc nghỉ...");
            }
            else
            {
                AppendMenu(menu, MfString, IdStart, "Bắt đầu tập trung");
            }

            AppendMenu(menu, MfSeparator, 0, string.Empty);
            AppendMenu(menu, MfString, IdSettings, "Cài đặt...");
            AppendMenu(menu, MfString, IdCalibrate, "Hiệu chỉnh tư thế...");
            AppendMenu(
                menu,
                MfString,
                IdTogglePosture,
                _posturePaused ? "Tiếp tục kiểm tra tư thế" : "Tạm dừng kiểm tra tư thế");
            AppendMenu(menu, MfSeparator, 0, string.Empty);
            AppendMenu(menu, MfString, IdExit, "Thoát (Guardian sẽ mở lại)");

            GetCursorPos(out var point);
            SetForegroundWindow(_hwnd);
            var command = TrackPopupMenuEx(
                menu,
                TpmReturnCmd | TpmRightButton | TpmNoNotify,
                point.X,
                point.Y,
                _hwnd,
                IntPtr.Zero);
            PostMessage(_hwnd, WmNull, IntPtr.Zero, IntPtr.Zero);
            Invoke(command);
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    private void Invoke(int command)
    {
        switch (command)
        {
            case IdStart:
                StartFocusRequested?.Invoke();
                break;
            case IdPause:
                PauseRequested?.Invoke();
                break;
            case IdResume:
                ResumeRequested?.Invoke();
                break;
            case IdStop:
                StopRequested?.Invoke();
                break;
            case IdSkipBreak:
            case IdOpenBreak:
                SkipBreakRequested?.Invoke();
                break;
            case IdSettings:
                SettingsRequested?.Invoke();
                break;
            case IdCalibrate:
                CalibrateRequested?.Invoke();
                break;
            case IdTogglePosture:
                TogglePostureRequested?.Invoke();
                break;
            case IdExit:
                ExitRequested?.Invoke();
                break;
        }
    }

    private static void AppendMenu(IntPtr menu, int flags, int id, string text) =>
        AppendMenuW(menu, (uint)flags, new UIntPtr((uint)id), text);

    private IntPtr WindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        if (message == WmTrayIcon)
        {
            var mouseMessage = (int)(lParam.ToInt64() & 0xFFFF);
            if (mouseMessage == WmRButtonUp)
            {
                ShowMenu();
            }
            else if (mouseMessage == WmLButtonDoubleClick)
            {
                SettingsRequested?.Invoke();
            }

            return IntPtr.Zero;
        }

        if (_taskbarCreatedMessage != 0 && message == _taskbarCreatedMessage)
        {
            _added = false;
            AddIcon();
            return IntPtr.Zero;
        }

        return DefWindowProc(hwnd, message, wParam, lParam);
    }

    private static string PhaseText(PomodoroSnapshot snapshot) => snapshot.Phase switch
    {
        PomodoroPhase.Focus => snapshot.IsPaused ? "Tạm dừng tập trung" : "Tập trung",
        PomodoroPhase.ShortBreak => "Nghỉ ngắn",
        PomodoroPhase.LongBreak => "Nghỉ dài",
        _ => "Chờ"
    };

    private static string FormatTime(int seconds)
    {
        var value = Math.Max(0, seconds);
        return $"{value / 60:00}:{value % 60:00}";
    }

    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..(max - 1)] + "\u2026";

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_added)
        {
            var data = CreateData(0);
            Shell_NotifyIcon(NimDelete, ref data);
            _added = false;
        }

        if (_ownsIcon && _icon != IntPtr.Zero)
        {
            DestroyIcon(_icon);
        }

        if (_hwnd != IntPtr.Zero)
        {
            DestroyWindow(_hwnd);
        }
    }

    private delegate IntPtr WndProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATAW data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(
        uint exStyle,
        string className,
        string windowName,
        uint style,
        int x,
        int y,
        int width,
        int height,
        IntPtr parent,
        IntPtr menu,
        IntPtr instance,
        IntPtr param);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static extern IntPtr DefWindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadImage(
        IntPtr instance,
        string name,
        uint type,
        int cx,
        int cy,
        uint load);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadIcon(IntPtr instance, IntPtr name);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string message);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr menu);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenuW(IntPtr menu, uint flags, UIntPtr id, string text);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenuEx(
        IntPtr menu,
        int flags,
        int x,
        int y,
        IntPtr hwnd,
        IntPtr parameters);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? moduleName);
}
