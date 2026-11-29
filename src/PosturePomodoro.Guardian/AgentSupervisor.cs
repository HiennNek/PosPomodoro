using System.Diagnostics;
using Microsoft.Extensions.Logging;
using PosturePomodoro.Core.Ipc;
using PosturePomodoro.Guardian.Interop;

namespace PosturePomodoro.Guardian;

/// <summary>Relaunches the agent in the active user session if it disappears.</summary>
public sealed class AgentSupervisor
{
    private readonly GuardianOptions _options;
    private readonly GuardianState _state;
    private readonly ILogger<AgentSupervisor> _logger;
    private DateTimeOffset _nextAttemptUtc = DateTimeOffset.MinValue;
    private int _backoffSeconds = 1;
    private bool _missingLogged;

    public AgentSupervisor(GuardianOptions options, GuardianState state, ILogger<AgentSupervisor> logger)
    {
        _options = options;
        _state = state;
        _logger = logger;
    }

    public void Tick(DateTimeOffset now)
    {
        if (!_state.Settings.AutoStart)
        {
            return;
        }

        if (IsAgentRunning() || now < _nextAttemptUtc)
        {
            return;
        }

        if (!File.Exists(_options.AgentPath))
        {
            if (!_missingLogged)
            {
                _missingLogged = true;
                _logger.LogError("Agent executable not found at {Path}.", _options.AgentPath);
            }

            _nextAttemptUtc = now.AddSeconds(10);
            return;
        }

        var session = WtsSession.GetActiveSessionId();
        if (session is null)
        {
            _nextAttemptUtc = now.AddSeconds(2);
            return;
        }

        try
        {
            var pid = UserProcessLauncher.Launch(session.Value, _options.AgentPath, "--background");
            if (pid is null)
            {
                throw new InvalidOperationException("The agent process was not created.");
            }

            if (pid == 0)
            {
                _logger.LogInformation("Asked the shell to start the agent in session {Session}.", session.Value);
            }
            else
            {
                _logger.LogInformation("Started agent (pid {Pid}) in session {Session}.", pid, session.Value);
            }

            _backoffSeconds = 1;
            _nextAttemptUtc = now.AddSeconds(2);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Could not start the agent in session {Session}; retrying in {Delay}s.",
                session.Value,
                _backoffSeconds);
            _nextAttemptUtc = now.AddSeconds(_backoffSeconds);
            _backoffSeconds = Math.Min(10, _backoffSeconds * 2);
        }
    }

    private bool IsAgentRunning()
    {
        foreach (var process in Process.GetProcessesByName("PosturePomodoro.Agent"))
        {
            try
            {
                var path = process.MainModule?.FileName;
                if (path is null ||
                    path.EndsWith(GuardianConstants.AgentExeName, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return true;
            }
            finally
            {
                process.Dispose();
            }
        }

        return false;
    }
}
