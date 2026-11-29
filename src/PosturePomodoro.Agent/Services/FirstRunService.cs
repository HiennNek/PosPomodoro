namespace PosturePomodoro.Agent.Services;

/// <summary>
/// Marker used by the installer to ask the agent to show the first-run setup
/// wizard in the user's session. The wizard clears it when it finishes.
/// </summary>
public static class FirstRunService
{
    private static readonly string MarkerPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PosturePomodoro",
        "setup-required.json");

    public static bool IsPending()
    {
        try
        {
            return File.Exists(MarkerPath);
        }
        catch (Exception ex)
        {
            AgentLog.Warn("Could not check the first-run marker: " + ex.Message);
            return false;
        }
    }

    public static void Clear()
    {
        try
        {
            if (File.Exists(MarkerPath))
            {
                File.Delete(MarkerPath);
            }
        }
        catch (Exception ex)
        {
            AgentLog.Warn("Could not clear the first-run marker: " + ex.Message);
        }
    }
}
