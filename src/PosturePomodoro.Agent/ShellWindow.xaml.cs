using System.Security.Principal;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace PosturePomodoro.Agent;

public sealed partial class ShellWindow : Window
{
    public ShellWindow()
    {
        InitializeComponent();
        Title = "Posture Pomodoro";
        try
        {
            AppWindow.IsShownInSwitchers = false;
            AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(-32000, -32000, 1, 1));
            Activate();
            AppWindow.Hide();
        }
        catch (Exception ex)
        {
            AgentLog.Error("Could not hide the shell window.", ex);
        }
    }
}
