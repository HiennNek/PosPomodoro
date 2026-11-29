using System.Text.Json;
using PosturePomodoro.Core;
using PosturePomodoro.Core.Pomodoro;
using PosturePomodoro.Core.Settings;

namespace PosturePomodoro.Guardian;

/// <summary>Non-secret timer state. ProgramData ACLs keep it away from standard users.</summary>
public sealed class TimerStateStore
{
    private readonly string _path;
    private readonly object _gate = new();

    public TimerStateStore(string dataDirectory)
    {
        _path = Path.Combine(dataDirectory, "timer.json");
    }

    public PomodoroStateDto? Load()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_path))
                {
                    return null;
                }

                return JsonSerializer.Deserialize<PomodoroStateDto>(
                    File.ReadAllText(_path),
                    JsonDefaults.Options);
            }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                return null;
            }
        }
    }

    public void Save(PomodoroStateDto state)
    {
        lock (_gate)
        {
            try
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(state, JsonDefaults.Options);
                AtomicFile.WriteAllBytes(_path, bytes);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
