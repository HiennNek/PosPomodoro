using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PosturePomodoro.Agent.Services;
using PosturePomodoro.Core.Ipc;
using PosturePomodoro.Core.Security;
using PosturePomodoro.Core.Settings;

namespace PosturePomodoro.Agent.UI;

public sealed partial class SettingsWindow : Window
{
    private readonly GuardianClient _client;
    private readonly PosturePipeline _posture;
    private bool _loading;
    private bool _initialized;
    private bool _dialogOpen;
    private bool _closed;
    private SnapshotResponse? _snapshot;

    public SettingsWindow(GuardianClient client, PosturePipeline posture, SnapshotResponse? snapshot)
    {
        InitializeComponent();
        _client = client;
        _posture = posture;
        Title = "Cài đặt Posture Pomodoro";
        AppWindow.Resize(new Windows.Graphics.SizeInt32(980, 900));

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
            AgentLog.Warn("Could not set the window icon: " + ex.Message);
        }

        Closed += (_, _) => _closed = true;
        if (snapshot is not null)
        {
            ApplySnapshot(snapshot);
        }
        else
        {
            ConnectionText.Text = "Đang chờ dịch vụ Guardian...";
        }

        SetPostureStatus(posture.Status);
    }

    public void ApplySnapshot(SnapshotResponse snapshot)
    {
        if (_closed)
        {
            return;
        }

        _snapshot = snapshot;
        ConnectionText.Text = $"Đã kết nối Guardian {snapshot.GuardianVersion}.";
        PasswordStatusText.Text = snapshot.PasswordEnabled
            ? "Đã đặt mật khẩu. Cần mật khẩu để đổi cài đặt hoặc kết thúc breaktime sớm."
            : "Chưa đặt mật khẩu. Để kết thúc breaktime sớm, hãy kéo thanh trượt đến đầu và đợi 10 giây.";
        SetPasswordButton.IsEnabled = !snapshot.PasswordEnabled;
        ChangePasswordButton.IsEnabled = snapshot.PasswordEnabled;
        RemovePasswordButton.IsEnabled = snapshot.PasswordEnabled;

        if (!_initialized)
        {
            Populate(snapshot.Settings);
            _initialized = true;
        }
    }

    public void SetPostureStatus(string status)
    {
        if (_closed)
        {
            return;
        }

        PostureStatusText.Text = status;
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
            StartOnLaunchToggle.IsOn = pomodoro.StartOnLaunch;
            AutoStartFocusToggle.IsOn = pomodoro.AutoStartFocus;
            DurationsPanel.Visibility = pomodoro.Preset == PomodoroPreset.Custom
                ? Visibility.Visible
                : Visibility.Collapsed;

            var posture = settings.Posture;
            PostureEnabledToggle.IsOn = posture.Enabled;
            ToastToggle.IsOn = posture.ShowToast;
            SoundToggle.IsOn = posture.PlaySound;

            AutoStartToggle.IsOn = settings.AutoStart;
        }
        finally
        {
            _loading = false;
        }
    }

    private AppSettings ReadSettings()
    {
        static int Integer(NumberBox box, int fallback) =>
            double.IsNaN(box.Value) ? fallback : (int)Math.Round(box.Value);

        // Keep the advanced values the UI no longer exposes (hold, cooldown,
        // FPS, calibration, too-far, lock-on-failure) exactly as the Guardian
        // last sent them.
        var settings = (_snapshot?.Settings ?? new AppSettings()).Clone();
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
        settings.Posture.Enabled = PostureEnabledToggle.IsOn;
        settings.Posture.ShowToast = ToastToggle.IsOn;
        settings.Posture.PlaySound = SoundToggle.IsOn;
        settings.AutoStart = AutoStartToggle.IsOn;
        return settings.Normalized();
    }

    private void Preset_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PresetBox.SelectedIndex < 0)
        {
            return;
        }

        var preset = (PomodoroPreset)PresetBox.SelectedIndex;
        var custom = preset == PomodoroPreset.Custom;
        DurationsPanel.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        if (_loading || custom)
        {
            return;
        }

        var durations = new PomodoroSettings();
        durations.ApplyPreset(preset);
        FocusBox.Value = durations.FocusMinutes;
        ShortBreakBox.Value = durations.ShortBreakMinutes;
        LongBreakBox.Value = durations.LongBreakMinutes;
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        var settings = ReadSettings();
        string? password = null;

        if (_snapshot?.PasswordEnabled == true)
        {
            password = await PromptOneAsync(
                "Xác nhận thay đổi",
                "Nhập mật khẩu cài đặt để lưu các thay đổi này.",
                "Mật khẩu");
            if (password is null)
            {
                return;
            }
        }

        try
        {
            await _client.SendCommandAsync(
                IpcCommands.UpdateSettings,
                new UpdateSettingsRequest(settings, password));
            _posture.UpdateSettings(settings);
            StatusText.Text = "Đã lưu cài đặt.";
            await RefreshAsync();
        }
        catch (GuardianException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            StatusText.Text = "Không thể kết nối Guardian: " + ex.Message;
        }
    }

    private void Calibrate_Click(object sender, RoutedEventArgs e)
    {
        // Calibration always shows the live camera, so enable monitoring first.
        if (!PostureEnabledToggle.IsOn)
        {
            PostureEnabledToggle.IsOn = true;
            _posture.SetEnabled(true);
            StatusText.Text = "Đã bật kiểm tra tư thế để hiệu chỉnh.";
        }

        _posture.BeginCalibration();
        StatusText.Text = "Đang hiệu chỉnh. Hãy ngồi đúng tư thế trong 10 giây.";
    }

    private async void SetPassword_Click(object sender, RoutedEventArgs e)
    {
        var values = await PromptTwoAsync(
            "Đặt mật khẩu",
            "Chọn mật khẩu có ít nhất 8 ký tự. Bạn sẽ nhận được mã khôi phục dùng một lần.",
            "Mật khẩu mới",
            "Xác nhận mật khẩu");
        if (values is null)
        {
            return;
        }

        var (password, confirm) = values.Value;
        if (password != confirm)
        {
            StatusText.Text = "Mật khẩu không khớp.";
            return;
        }

        var error = PasswordPolicy.Validate(password);
        if (error is not null)
        {
            StatusText.Text = error;
            return;
        }

        try
        {
            var response = await _client.RequestAsync<SetPasswordResponse>(
                IpcCommands.SetPassword,
                new SetPasswordRequest(password));
            await ShowRecoveryAsync(response.RecoveryCode);
            StatusText.Text = "Đã đặt mật khẩu.";
            await RefreshAsync();
        }
        catch (GuardianException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            StatusText.Text = "Không thể kết nối Guardian: " + ex.Message;
        }
    }

    private async void ChangePassword_Click(object sender, RoutedEventArgs e)
    {
        var values = await PromptThreeAsync(
            "Đổi mật khẩu",
            "Nhập mật khẩu hiện tại và mật khẩu mới hai lần. Bạn sẽ nhận được mã khôi phục mới.",
            "Mật khẩu hiện tại",
            "Mật khẩu mới",
            "Xác nhận mật khẩu mới");
        if (values is null)
        {
            return;
        }

        var (current, password, confirm) = values.Value;
        if (password != confirm)
        {
            StatusText.Text = "Mật khẩu mới không khớp.";
            return;
        }

        var error = PasswordPolicy.Validate(password);
        if (error is not null)
        {
            StatusText.Text = error;
            return;
        }

        try
        {
            var response = await _client.RequestAsync<SetPasswordResponse>(
                IpcCommands.ChangePassword,
                new ChangePasswordRequest(current, password));
            await ShowRecoveryAsync(response.RecoveryCode);
            StatusText.Text = "Đã đổi mật khẩu.";
            await RefreshAsync();
        }
        catch (GuardianException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            StatusText.Text = "Không thể kết nối Guardian: " + ex.Message;
        }
    }

    private async void RemovePassword_Click(object sender, RoutedEventArgs e)
    {
        var current = await PromptOneAsync(
            "Xóa mật khẩu",
            "Nhập mật khẩu hiện tại. Nếu xóa, bất kỳ ai dùng máy này cũng có thể đổi cài đặt.",
            "Mật khẩu hiện tại");
        if (current is null)
        {
            return;
        }

        try
        {
            await _client.SendCommandAsync(
                IpcCommands.RemovePassword,
                new RemovePasswordRequest(current));
            StatusText.Text = "Đã xóa mật khẩu.";
            await RefreshAsync();
        }
        catch (GuardianException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            StatusText.Text = "Không thể kết nối Guardian: " + ex.Message;
        }
    }

    private async void Recover_Click(object sender, RoutedEventArgs e)
    {
        var values = await PromptThreeAsync(
            "Dùng mã khôi phục",
            "Nhập mã khôi phục dùng một lần và mật khẩu mới. Bạn sẽ nhận được mã khôi phục mới.",
            "Mã khôi phục",
            "Mật khẩu mới",
            "Xác nhận mật khẩu mới");
        if (values is null)
        {
            return;
        }

        var (code, password, confirm) = values.Value;
        if (password != confirm)
        {
            StatusText.Text = "Mật khẩu mới không khớp.";
            return;
        }

        var error = PasswordPolicy.Validate(password);
        if (error is not null)
        {
            StatusText.Text = error;
            return;
        }

        try
        {
            var response = await _client.RequestAsync<SetPasswordResponse>(
                IpcCommands.Recover,
                new RecoverRequest(code, password));
            await ShowRecoveryAsync(response.RecoveryCode);
            StatusText.Text = "Đã đặt lại mật khẩu bằng mã khôi phục.";
            await RefreshAsync();
        }
        catch (GuardianException ex)
        {
            StatusText.Text = ex.Message;
        }
        catch (Exception ex)
        {
            StatusText.Text = "Không thể kết nối Guardian: " + ex.Message;
        }
    }

    private async Task RefreshAsync()
    {
        try
        {
            ApplySnapshot(await _client.RequestAsync<SnapshotResponse>(IpcCommands.GetSnapshot));
        }
        catch (Exception ex)
        {
            ConnectionText.Text = "Không kết nối được Guardian: " + ex.Message;
        }
    }

    private async Task<string?> PromptOneAsync(string title, string message, string placeholder)
    {
        if (!TryBeginDialog())
        {
            return null;
        }

        try
        {
            var input = new PasswordBox { PlaceholderText = placeholder, Width = 340 };
            var panel = new StackPanel { Spacing = 10 };
            panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(input);

            var dialog = CreateDialog(title, panel, "Tiếp tục");
            return await dialog.ShowAsync() == ContentDialogResult.Primary ? input.Password : null;
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private async Task<(string First, string Second)?> PromptTwoAsync(
        string title,
        string message,
        string firstPlaceholder,
        string secondPlaceholder)
    {
        if (!TryBeginDialog())
        {
            return null;
        }

        try
        {
            var first = new PasswordBox { PlaceholderText = firstPlaceholder, Width = 340 };
            var second = new PasswordBox { PlaceholderText = secondPlaceholder, Width = 340 };
            var panel = new StackPanel { Spacing = 10 };
            panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(first);
            panel.Children.Add(second);

            var dialog = CreateDialog(title, panel, "Tiếp tục");
            return await dialog.ShowAsync() == ContentDialogResult.Primary
                ? (first.Password, second.Password)
                : null;
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private async Task<(string First, string Second, string Third)?> PromptThreeAsync(
        string title,
        string message,
        string firstPlaceholder,
        string secondPlaceholder,
        string thirdPlaceholder)
    {
        if (!TryBeginDialog())
        {
            return null;
        }

        try
        {
            var first = new PasswordBox { PlaceholderText = firstPlaceholder, Width = 340 };
            var second = new PasswordBox { PlaceholderText = secondPlaceholder, Width = 340 };
            var third = new PasswordBox { PlaceholderText = thirdPlaceholder, Width = 340 };
            var panel = new StackPanel { Spacing = 10 };
            panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(first);
            panel.Children.Add(second);
            panel.Children.Add(third);

            var dialog = CreateDialog(title, panel, "Tiếp tục");
            return await dialog.ShowAsync() == ContentDialogResult.Primary
                ? (first.Password, second.Password, third.Password)
                : null;
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private async Task ShowRecoveryAsync(string code)
    {
        if (!TryBeginDialog())
        {
            return;
        }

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

    private ContentDialog CreateDialog(string title, object content, string primaryText) => new()
    {
        XamlRoot = RootGrid.XamlRoot,
        Title = title,
        Content = content,
        PrimaryButtonText = primaryText,
        CloseButtonText = "Hủy",
        DefaultButton = ContentDialogButton.Primary
    };

    private bool TryBeginDialog()
    {
        if (_dialogOpen)
        {
            StatusText.Text = "Hãy hoàn tất hộp thoại đang mở trước.";
            return false;
        }

        _dialogOpen = true;
        return true;
    }
}
