using System.Security.Principal;
using PosturePomodoro.Core.Ipc;

namespace PosturePomodoro.Guardian;

public sealed class GuardianOptions
{
    public GuardianOptions()
    {
        var explicitData = Environment.GetEnvironmentVariable("POSTUREPOMODORO_DATA");
        DataDirectory = string.IsNullOrWhiteSpace(explicitData)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                GuardianConstants.ProgramDataFolder)
            : Path.GetFullPath(explicitData);
        // Only the installed LocalSystem service may lock ProgramData down to
        // SYSTEM/Administrators; a user-run copy must keep write access to its
        // own data directory.
        HardenDataDirectory = string.IsNullOrWhiteSpace(explicitData) && IsSystem();
        AgentPath = ResolveAgentPath();
    }

    public string DataDirectory { get; }

    /// <summary>False for developer overrides, which must stay writable by the current user.</summary>
    public bool HardenDataDirectory { get; }

    public string AgentPath { get; }
    public string BaseDirectory => AppContext.BaseDirectory;

    private static bool IsSystem()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.IsSystem;
    }

    private static string ResolveAgentPath()
    {
        var explicitPath = Environment.GetEnvironmentVariable("POSTUREPOMODORO_AGENT");
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            return Path.GetFullPath(explicitPath);
        }

        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "Agent", GuardianConstants.AgentExeName),
            Path.Combine(AppContext.BaseDirectory, GuardianConstants.AgentExeName),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Agent", GuardianConstants.AgentExeName)),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "Agent", GuardianConstants.AgentExeName))
        };

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return candidates[0];
    }
}
