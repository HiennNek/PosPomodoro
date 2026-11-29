using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using PosturePomodoro.Agent.Services;
using PosturePomodoro.Core.Ipc;
using PosturePomodoro.Core.Security;
using PosturePomodoro.Core.Settings;

namespace PosturePomodoro.Agent.UI;

/// <summary>First-run wizard opened by the installer after a fresh install.</summary>
public sealed partial class SetupWindow : Window
{
    private const int StepCount = 6;

    private static readonly string[] StepTitles =
    {
        "Chào mừng",
        "Nhịp làm việc",
        "Tư thế ngồi",
        "Khởi động",
        "Mật khẩu",
        "Hoàn tất"
    };

    private static readonly string[] StepSubtitles =
    {
        "Cùng thiết lập Posture Pomodoro trong vài bước ngắn.",
        "Chọn thời gian tập trung và nghỉ. Pomodoro tự chạy theo mặc định: 45 phút tập trung, 5 phút nghỉ.",
        "Camera xử lý ngay trên máy. Hình ảnh không được lưu hay gửi đi.",
        "Chọn cách ứng dụng chạy khi bạn đăng nhập Windows.",
        "Tùy chọn bảo vệ cài đặt và việc kết thúc giờ nghỉ sớm.",
        "Kiểm tra lại lựa chọn rồi bấm Hoàn tất thiết lập."
    };

    private readonly GuardianClient _client;
    private readonly PosturePipeline _posture;
    private SnapshotResponse? _snapshot;
    private int _step;
    private bool _loading;
    private bool _initialized;
    private bool _closed;
    private bool _dialogOpen;

    public SetupWindow(GuardianClient client, PosturePipeline posture, SnapshotResponse? snapshot)
    {
        InitializeComponent();
        _client = client;
        _posture = posture;
        Title = "Thiết lập Posture Pomodoro";
        AppWindow.Resize(new Windows.Graphics.SizeInt32(900, 760));

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        if (AppWindow.TitleBar is { } titleBar)
        {
            titleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
            titleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        }

        try
        {
            AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico"));
        }
        catch (Exception ex)
        {
            AgentLog.Warn("Could not set the setup window icon: " + ex.Message);
        }

        Closed += (_, _) => _closed = true;
        if (snapshot is not null)
        {
            ApplySnapshot(snapshot);
        }
        else
        {
            StatusText.Text = "Đang chờ dịch vụ Guardian...";
        }

        SetPostureStatus(posture.Status);
        ShowStep(0);
    }

    public void ApplySnapshot(SnapshotResponse snapshot)
    {
        if (_closed)
        {
            return;
        }

        _snapshot = snapshot;
        PasswordStatusText.Text = snapshot.PasswordEnabled
            ? "Đã có mật khẩu. Bạn có thể đổi mật khẩu trong Cài đặt sau khi thiết lập."
            : "Khuyến nghị đặt mật khẩu nếu máy có nhiều người dùng.";

        if (snapshot.PasswordEnabled)
        {
            PasswordToggle.IsOn = true;
            PasswordToggle.IsEnabled = false;
            PasswordFields.Visibility = Visibility.Collapsed;
        }

        if (!_initialized)
        {
            Populate(snapshot.Settings);
            _initialized = true;
        }

        if (_step == StepCount - 1)
        {
            UpdateSummary();
        }
    }

    public void SetPostureStatus(string status)
    {
        if (!_closed)
        {
            PostureStatusText.Text = status;
            if (_step == StepCount - 1)
            {
                UpdateSummary();
            }
        }
    }

    private void Populate(AppSettings settings)
    {
        _loading = true;
        try
        {
            var pomodoro = settings.Pomodoro;
            PresetBox.SelectedIndex = (int)pomodoro.Preset;
            FocusBox.Value = pomodoro.FocusMinutes;
            ShortBreakBox.Value = pomodoro.ShortBreakMinutes;
            LongBreakBox.Value = pomodoro.LongBreakMinutes;
            IntervalBox.Value = pomodoro.LongBreakInterval;
            DurationsPanel.Visibility = pomodoro.Preset == PomodoroPreset.Custom
                ? Visibility.Visible
                : Visibility.Collapsed;
            StartOnLaunchToggle.IsOn = pomodoro.StartOnLaunch;
            AutoStartFocusToggle.IsOn = pomodoro.AutoStartFocus;
            AutoStartToggle.IsOn = settings.AutoStart;
            PostureEnabledToggle.IsOn = settings.Posture.Enabled;
        }
        finally
        {
            _loading = false;
        }
    }

    private void ShowStep(int step)
    {
        _step = Math.Clamp(step, 0, StepCount - 1);

        WelcomePage.Visibility = _step == 0 ? Visibility.Visible : Visibility.Collapsed;
        TimePage.Visibility = _step == 1 ? Visibility.Visible : Visibility.Collapsed;
        PosturePage.Visibility = _step == 2 ? Visibility.Visible : Visibility.Collapsed;
        StartupPage.Visibility = _step == 3 ? Visibility.Visible : Visibility.Collapsed;
        PasswordPage.Visibility = _step == 4 ? Visibility.Visible : Visibility.Collapsed;
        SummaryPage.Visibility = _step == 5 ? Visibility.Visible : Visibility.Collapsed;

        StepLabel.Text = $"Bước {_step + 1} / {StepCount}";
        StepProgress.Value = _step + 1;
        StepTitle.Text = StepTitles[_step];
        StepSubtitle.Text = StepSubtitles[_step];
        BackButton.IsEnabled = _step > 0;
        NextButton.Content = _step == StepCount - 1 ? "Hoàn tất thiết lập" : "Tiếp tục";
        StatusText.Text = string.Empty;

        if (_step == StepCount - 1)
        {
            UpdateSummary();
        }

        AnimatePage();
    }

    private void AnimatePage()
    {
        PageHost.Opacity = 0;
        PageTranslate.X = 24;

        var storyboard = new Storyboard();
        var fade = new DoubleAnimation
        {
            From = 0,
            To = 1,
            Duration = TimeSpan.FromMilliseconds(180),
            EnableDependentAnimation = true
        };
        Storyboard.SetTarget(fade, PageHost);
        Storyboard.SetTargetProperty(fade, "Opacity");

        var slide = new DoubleAnimation
        {
            From = 24,
            To = 0,
            Duration = TimeSpan.FromMilliseconds(220),
            EnableDependentAnimation = true
        };
        Storyboard.SetTarget(slide, PageTranslate);
        Storyboard.SetTargetProperty(slide, "X");

        storyboard.Children.Add(fade);
        storyboard.Children.Add(slide);
        storyboard.Begin();
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_step > 0)
        {
            ShowStep(_step - 1);
        }
    }

    private async void Next_Click(object sender, RoutedEventArgs e)
    {
        if (_step == StepCount - 1)
        {
            await FinishAsync();
            return;
        }

        if (_step == 1 && !ValidateTimeStep())
        {
            return;
        }

        if (_step == 4 && !ValidatePasswordStep())
        {
            return;
        }

        ShowStep(_step + 1);
    }

    private bool ValidateTimeStep()
    {
        var preset = (PomodoroPreset)Math.Clamp(PresetBox.SelectedIndex, 0, 4);
        if (preset != PomodoroPreset.Custom)
        {
            return true;
        }

        if (double.IsNaN(FocusBox.Value) ||
            double.IsNaN(ShortBreakBox.Value) ||
            double.IsNaN(LongBreakBox.Value) ||
            double.IsNaN(IntervalBox.Value))
        {
            StatusText.Text = "Hãy nhập đủ số phút cho cả bốn ô.";
            return false;
        }

        return true;
    }

    private bool ValidatePasswordStep()
    {
        if (!PasswordToggle.IsOn || _snapshot?.PasswordEnabled == true)
        {
            return true;
        }

        if (NewPasswordBox.Password != ConfirmPasswordBox.Password)
        {
            StatusText.Text = "Mật khẩu không khớp.";
            return false;
        }

        var error = PasswordPolicy.Validate(NewPasswordBox.Password);
        if (error is not null)
        {
            StatusText.Text = error;
            return false;
        }

        return true;
    }

    private void UpdateSummary()
    {
        SummaryPresetText.Text = PresetLabel();
        SummaryStartOnLaunchText.Text = StartOnLaunchToggle.IsOn
            ? "Bật — tập trung ngay khi mở ứng dụng"
            : "Tắt — tự bắt đầu bằng tay";
        SummaryAutoNextText.Text = AutoStartFocusToggle.IsOn ? "Bật" : "Tắt";
        SummaryPostureText.Text = !PostureEnabledToggle.IsOn
            ? "Tắt"
            : _posture.Baseline is not null
                ? "Bật — đã hiệu chỉnh"
                : "Bật — chưa hiệu chỉnh";
        SummaryAutoStartText.Text = AutoStartToggle.IsOn ? "Bật" : "Tắt";
        SummaryPasswordText.Text = _snapshot?.PasswordEnabled == true
            ? "Đã có mật khẩu"
            : PasswordToggle.IsOn
                ? "Sẽ đặt mật khẩu mới"
                : "Không đặt";
    }

    private string PresetLabel()
    {
        var preset = (PomodoroPreset)Math.Clamp(PresetBox.SelectedIndex, 0, 4);
        return preset switch
        {
            PomodoroPreset.Focus45 => "45 phút tập trung / 5 phút nghỉ",
            PomodoroPreset.Focus25 => "25 phút tập trung / 5 phút nghỉ",
            PomodoroPreset.Focus50 => "50 phút tập trung / 10 phút nghỉ",
            PomodoroPreset.Focus90 => "90 phút tập trung / 20 phút nghỉ",
            _ => $"{Integer(FocusBox, 45)} phút tập trung / {Integer(ShortBreakBox, 5)} phút nghỉ (tùy chỉnh)"
        };
    }

    private void Preset_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PresetBox.SelectedIndex < 0)
        {
            return;
        }

        var preset = (PomodoroPreset)PresetBox.SelectedIndex;
        DurationsPanel.Visibility = preset == PomodoroPreset.Custom
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (_loading || preset == PomodoroPreset.Custom)
        {
            return;
        }

        var durations = new PomodoroSettings();
        durations.ApplyPreset(preset);
        FocusBox.Value = durations.FocusMinutes;
        ShortBreakBox.Value = durations.ShortBreakMinutes;
        LongBreakBox.Value = durations.LongBreakMinutes;
    }

    private void PasswordToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_closed)
        {
            PasswordFields.Visibility = PasswordToggle.IsOn ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void Calibrate_Click(object sender, RoutedEventArgs e)
    {
        // Calibration always needs the camera; turn monitoring on if it was off.
        if (!PostureEnabledToggle.IsOn)
        {
            PostureEnabledToggle.IsOn = true;
            _posture.SetEnabled(true);
        }

        _posture.BeginCalibration();
        PostureStatusText.Text = "Đang hiệu chỉnh. Hãy ngồi đúng tư thế trong 10 giây.";
    }

    private async Task FinishAsync()
    {
        if (!ValidateTimeStep() || !ValidatePasswordStep())
        {
            return;
        }

        if (_snapshot is null)
        {
            StatusText.Text = "Chưa kết nối tới Guardian. Hãy thử lại trong vài giây.";
            return;
        }

        NextButton.IsEnabled = false;
        BackButton.IsEnabled = false;
        try
        {
            string? password = null;
            if (PasswordToggle.IsOn && !_snapshot.PasswordEnabled)
            {
                var newPassword = NewPasswordBox.Password;
                var response = await _client.RequestAsync<SetPasswordResponse>(
                    IpcCommands.SetPassword,
                    new SetPasswordRequest(newPassword));
                password = newPassword;
                await ShowRecoveryAsync(response.RecoveryCode);
            }
            else if (_snapshot.PasswordEnabled)
            {
                password = await PromptPasswordAsync();
                if (password is null)
                {
                    return;
                }
            }

            var settings = _snapshot.Settings.Clone();
            var preset = (PomodoroPreset)Math.Clamp(PresetBox.SelectedIndex, 0, 4);
            settings.Pomodoro.Preset = preset;
            if (preset == PomodoroPreset.Custom)
            {
                settings.Pomodoro.FocusMinutes = Integer(FocusBox, settings.Pomodoro.FocusMinutes);
                settings.Pomodoro.ShortBreakMinutes = Integer(ShortBreakBox, settings.Pomodoro.ShortBreakMinutes);
                settings.Pomodoro.LongBreakMinutes = Integer(LongBreakBox, settings.Pomodoro.LongBreakMinutes);
                settings.Pomodoro.LongBreakInterval = Integer(IntervalBox, settings.Pomodoro.LongBreakInterval);
            }
            else
            {
                settings.Pomodoro.ApplyPreset(preset);
            }

            settings.Pomodoro.StartOnLaunch = StartOnLaunchToggle.IsOn;
            settings.Pomodoro.AutoStartFocus = AutoStartFocusToggle.IsOn;
            settings.AutoStart = AutoStartToggle.IsOn;
            settings.Posture.Enabled = PostureEnabledToggle.IsOn;

            await _client.SendCommandAsync(
                IpcCommands.UpdateSettings,
                new UpdateSettingsRequest(settings.Normalized(), password));
            _posture.UpdateSettings(settings);

            FirstRunService.Clear();
            Close();
        }
        catch (GuardianException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            StatusText.Text = "Không thể hoàn tất thiết lập: " + ex.Message;
        }
        finally
        {
            NextButton.IsEnabled = true;
            BackButton.IsEnabled = _step > 0;
        }
    }

    private static int Integer(NumberBox box, int fallback) =>
        double.IsNaN(box.Value) ? fallback : (int)Math.Round(box.Value);

    private async Task<string?> PromptPasswordAsync()
    {
        if (_dialogOpen)
        {
            return null;
        }

        _dialogOpen = true;
        try
        {
            var input = new PasswordBox { PlaceholderText = "Mật khẩu cài đặt", Width = 340 };
            var panel = new StackPanel { Spacing = 10 };
            panel.Children.Add(new TextBlock
            {
                Text = "Nhập mật khẩu hiện tại để lưu các thay đổi.",
                TextWrapping = TextWrapping.Wrap
            });
            panel.Children.Add(input);

            var dialog = new ContentDialog
            {
                XamlRoot = RootGrid.XamlRoot,
                Title = "Xác nhận mật khẩu",
                Content = panel,
                PrimaryButtonText = "Tiếp tục",
                CloseButtonText = "Hủy",
                DefaultButton = ContentDialogButton.Primary
            };
            return await dialog.ShowAsync() == ContentDialogResult.Primary ? input.Password : null;
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private async Task ShowRecoveryAsync(string code)
    {
        if (_dialogOpen)
        {
            return;
        }

        _dialogOpen = true;
        try
        {
            var value = new TextBox
            {
                Text = code,
                IsReadOnly = true,
                Width = 380,
                FontFamily = new FontFamily("Consolas"),
                TextWrapping = TextWrapping.Wrap
            };
            var panel = new StackPanel { Spacing = 10 };
            panel.Children.Add(new TextBlock
            {
                Text = "Hãy ghi lại mã khôi phục này. Mã chỉ hiển thị một lần và sẽ thay thế mã cũ.",
                TextWrapping = TextWrapping.Wrap
            });
            panel.Children.Add(value);

            var dialog = new ContentDialog
            {
                XamlRoot = RootGrid.XamlRoot,
                Title = "Mã khôi phục",
                Content = panel,
                CloseButtonText = "Tôi đã lưu",
                DefaultButton = ContentDialogButton.Close
            };
            await dialog.ShowAsync();
        }
        finally
        {
            _dialogOpen = false;
        }
    }
}
