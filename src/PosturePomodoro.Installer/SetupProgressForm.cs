using System.Windows.Forms;

namespace PosturePomodoro.Installer;

/// <summary>
/// Small modal-looking progress window shown while files are installed or
/// removed. The work runs on a background thread; only this form touches UI.
/// </summary>
internal sealed class SetupProgressForm : Form
{
    private readonly Label _status;
    private readonly ProgressBar _bar;

    public SetupProgressForm(bool uninstall)
    {
        Text = uninstall ? "Gỡ cài đặt Posture Pomodoro" : "Cài đặt Posture Pomodoro";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = true;
        ClientSize = new System.Drawing.Size(470, 150);
        Font = new System.Drawing.Font("Segoe UI", 9F);
        BackColor = System.Drawing.SystemColors.Window;

        var title = new Label
        {
            Text = uninstall
                ? "Đang gỡ cài đặt Posture Pomodoro..."
                : "Đang cài đặt Posture Pomodoro...",
            AutoSize = true,
            Left = 24,
            Top = 22
        };
        title.Font = new System.Drawing.Font("Segoe UI", 11F, System.Drawing.FontStyle.Bold);

        _status = new Label
        {
            Text = "Đang chuẩn bị...",
            AutoSize = true,
            Left = 24,
            Top = 56,
            MaximumSize = new System.Drawing.Size(420, 40)
        };

        _bar = new ProgressBar
        {
            Left = 24,
            Top = 100,
            Width = 422,
            Height = 22,
            Minimum = 0,
            Maximum = 100,
            Value = 0,
            Style = ProgressBarStyle.Continuous
        };

        Controls.Add(title);
        Controls.Add(_status);
        Controls.Add(_bar);
    }

    public void Report(string message, int percent)
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(new Action(() => Report(message, percent)));
            return;
        }

        _status.Text = message;
        _bar.Value = Math.Clamp(percent, 0, 100);
    }

    public void Complete()
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(Complete);
            return;
        }

        Report("Hoàn tất.", 100);
        Close();
    }
}
