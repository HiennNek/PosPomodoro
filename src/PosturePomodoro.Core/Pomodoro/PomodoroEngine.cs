using PosturePomodoro.Core.Settings;

namespace PosturePomodoro.Core.Pomodoro;

/// <summary>
/// Deterministic Pomodoro state machine. Time is supplied by the caller so the
/// service can catch up after sleep/hibernate and the tests can run instantly.
/// </summary>
public sealed class PomodoroEngine
{
    private readonly object _gate = new();
    private PomodoroSettings _settings;
    private PomodoroPhase _phase = PomodoroPhase.Idle;
    private bool _paused;
    private TimeSpan _remaining;
    private DateTimeOffset? _deadlineUtc;
    private DateTimeOffset? _phaseStartedUtc;
    private int _cyclePosition;
    private int _focusSessionsToday;
    private int _focusMinutesToday;
    private DateOnly _day;
    private DateTimeOffset _lastTickUtc;

    public PomodoroEngine(PomodoroSettings settings, DateTimeOffset now)
    {
        _settings = settings.Normalized();
        _day = LocalDay(now);
        _lastTickUtc = now;
    }

    public PomodoroSettings Settings
    {
        get
        {
            lock (_gate)
            {
                return _settings.Clone();
            }
        }
    }

    public PomodoroPhase Phase
    {
        get
        {
            lock (_gate)
            {
                return _phase;
            }
        }
    }

    public PomodoroTickResult Start(DateTimeOffset now)
    {
        lock (_gate)
        {
            RolloverDay(now);
            var events = new List<PomodoroEvent>();
            if (_phase == PomodoroPhase.Idle)
            {
                StartPhase(PomodoroPhase.Focus, now, events);
            }
            else if (_paused && _phase == PomodoroPhase.Focus)
            {
                ResumeCore(now, events);
            }

            _lastTickUtc = now;
            return Result(events);
        }
    }

    public PomodoroTickResult Pause(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_phase != PomodoroPhase.Focus || _paused)
            {
                return PomodoroTickResult.None;
            }

            _remaining = Max(TimeSpan.Zero, (_deadlineUtc ?? now) - now);
            _deadlineUtc = null;
            _paused = true;
            _lastTickUtc = now;
            return Result(new[] { new PomodoroEvent(PomodoroEventKind.Paused, _phase, now) });
        }
    }

    public PomodoroTickResult Resume(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (!_paused)
            {
                return PomodoroTickResult.None;
            }

            var events = new List<PomodoroEvent>();
            ResumeCore(now, events);
            _lastTickUtc = now;
            return Result(events);
        }
    }

    private void ResumeCore(DateTimeOffset now, List<PomodoroEvent> events)
    {
        _paused = false;
        _deadlineUtc = now + _remaining;
        events.Add(new PomodoroEvent(PomodoroEventKind.Resumed, _phase, now));
    }

    /// <summary>Stops a focus block. Breaks cannot be stopped this way (they need a password skip).</summary>
    public PomodoroTickResult Stop(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_phase == PomodoroPhase.Idle || _phase is PomodoroPhase.ShortBreak or PomodoroPhase.LongBreak)
            {
                return PomodoroTickResult.None;
            }

            var finished = _phase;
            SetIdle();
            _lastTickUtc = now;
            return Result(new[] { new PomodoroEvent(PomodoroEventKind.Stopped, finished, now) });
        }
    }

    /// <summary>Skips a break after the caller has authenticated the request.</summary>
    public PomodoroTickResult SkipBreak(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_phase is not (PomodoroPhase.ShortBreak or PomodoroPhase.LongBreak))
            {
                return PomodoroTickResult.None;
            }

            var events = new List<PomodoroEvent>();
            var skipped = _phase;
            if (skipped == PomodoroPhase.LongBreak)
            {
                _cyclePosition = 0;
            }

            events.Add(new PomodoroEvent(PomodoroEventKind.BreakSkipped, skipped, now));
            SetIdle();

            if (_settings.AutoStartFocus)
            {
                StartPhase(PomodoroPhase.Focus, now, events);
            }

            _lastTickUtc = now;
            return Result(events);
        }
    }

    public PomodoroTickResult ResetCycle(DateTimeOffset now)
    {
        lock (_gate)
        {
            _cyclePosition = 0;
            _lastTickUtc = now;
            return Result(Array.Empty<PomodoroEvent>());
        }
    }

    /// <summary>Advances the state machine and returns any phase transitions.</summary>
    public PomodoroTickResult Tick(DateTimeOffset now)
    {
        lock (_gate)
        {
            RolloverDay(now);
            var events = new List<PomodoroEvent>();

            if (_phase == PomodoroPhase.Idle || _paused)
            {
                _lastTickUtc = now;
                return PomodoroTickResult.None;
            }

            // Consume every phase that elapsed while the service was suspended.
            for (var guard = 0; guard < 64; guard++)
            {
                if (_deadlineUtc is null)
                {
                    break;
                }

                var remaining = _deadlineUtc.Value - now;
                if (remaining > TimeSpan.Zero)
                {
                    _remaining = remaining;
                    break;
                }

                var finished = _phase;
                var finishedAt = _deadlineUtc.Value;
                _remaining = TimeSpan.Zero;
                _deadlineUtc = null;

                if (finished == PomodoroPhase.Focus)
                {
                    CompleteFocus(finishedAt);
                }
                else if (finished == PomodoroPhase.LongBreak)
                {
                    _cyclePosition = 0;
                }

                var next = NextPhase(finished);
                events.Add(new PomodoroEvent(PomodoroEventKind.PhaseCompleted, finished, finishedAt, next));

                if (next is null)
                {
                    SetIdle();
                    break;
                }

                StartPhase(next.Value, finishedAt, events);
            }

            _lastTickUtc = now;
            return Result(events);
        }
    }

    public bool ApplySettings(PomodoroSettings settings)
    {
        lock (_gate)
        {
            var normalized = settings.Normalized();
            if (normalized.FocusMinutes == _settings.FocusMinutes &&
                normalized.ShortBreakMinutes == _settings.ShortBreakMinutes &&
                normalized.LongBreakMinutes == _settings.LongBreakMinutes &&
                normalized.LongBreakInterval == _settings.LongBreakInterval &&
                normalized.AutoStartFocus == _settings.AutoStartFocus &&
                normalized.Preset == _settings.Preset)
            {
                return false;
            }

            _settings = normalized;
            return true;
        }
    }

    public PomodoroSnapshot GetSnapshot(DateTimeOffset now)
    {
        lock (_gate)
        {
            RolloverDay(now);
            var remaining = CurrentRemaining(now);
            var total = PhaseDuration(_phase);
            var progress = total.TotalSeconds <= 0
                ? 0
                : Math.Clamp(1d - remaining.TotalSeconds / total.TotalSeconds, 0d, 1d);

            var interval = _settings.LongBreakInterval;
            var position = _phase == PomodoroPhase.LongBreak ? 0 : _cyclePosition % interval;

            return new PomodoroSnapshot
            {
                Phase = _phase,
                IsPaused = _paused,
                RemainingSeconds = (int)Math.Ceiling(remaining.TotalSeconds),
                TotalSeconds = (int)Math.Round(total.TotalSeconds),
                Progress = progress,
                CyclePosition = position,
                LongBreakInterval = interval,
                SessionsUntilLongBreak = Math.Max(1, interval - (_cyclePosition % interval)),
                FocusSessionsToday = _focusSessionsToday,
                FocusMinutesToday = _focusMinutesToday,
                NextPhase = NextPhase(_phase),
                PhaseEndsAtUtc = _phase == PomodoroPhase.Idle ? null : _deadlineUtc,
                ServerTimeUtc = now
            };
        }
    }

    public PomodoroStateDto ExportState(DateTimeOffset now)
    {
        lock (_gate)
        {
            return new PomodoroStateDto
            {
                Phase = _phase,
                IsPaused = _paused,
                RemainingSeconds = (int)Math.Ceiling(CurrentRemaining(now).TotalSeconds),
                DeadlineUtc = _deadlineUtc,
                CyclePosition = _cyclePosition,
                FocusSessionsToday = _focusSessionsToday,
                FocusMinutesToday = _focusMinutesToday,
                DayKey = _day.ToString("yyyy-MM-dd"),
                PhaseStartedUtc = _phaseStartedUtc
            };
        }
    }

    /// <summary>Restores persisted state and immediately catches up to <paramref name="now"/>.</summary>
    public PomodoroTickResult Restore(PomodoroStateDto state, DateTimeOffset now)
    {
        lock (_gate)
        {
            _phase = Enum.IsDefined(state.Phase) ? state.Phase : PomodoroPhase.Idle;
            _paused = state.IsPaused && _phase == PomodoroPhase.Focus;
            _cyclePosition = Math.Clamp(state.CyclePosition, 0, 1000);
            _focusSessionsToday = Math.Max(0, state.FocusSessionsToday);
            _focusMinutesToday = Math.Max(0, state.FocusMinutesToday);
            _phaseStartedUtc = state.PhaseStartedUtc;

            if (DateOnly.TryParse(state.DayKey, out var day))
            {
                _day = day;
            }

            _remaining = TimeSpan.FromSeconds(Math.Max(0, state.RemainingSeconds));
            _deadlineUtc = state.DeadlineUtc;

            if (_phase == PomodoroPhase.Idle)
            {
                SetIdle();
            }
            else if (_paused)
            {
                _deadlineUtc = null;
            }
            else if (_deadlineUtc is null)
            {
                if (_remaining <= TimeSpan.Zero)
                {
                    SetIdle();
                }
                else
                {
                    _deadlineUtc = now + _remaining;
                }
            }

            _lastTickUtc = now;
            return Tick(now);
        }
    }

    private PomodoroPhase? NextPhase(PomodoroPhase phase)
    {
        return phase switch
        {
            PomodoroPhase.Focus => _cyclePosition >= _settings.LongBreakInterval
                ? PomodoroPhase.LongBreak
                : PomodoroPhase.ShortBreak,
            PomodoroPhase.ShortBreak or PomodoroPhase.LongBreak =>
                _settings.AutoStartFocus ? PomodoroPhase.Focus : null,
            _ => null
        };
    }

    private void CompleteFocus(DateTimeOffset at)
    {
        RolloverDay(at);
        _focusSessionsToday++;
        _focusMinutesToday += _settings.FocusMinutes;
        _cyclePosition++;
    }

    private void StartPhase(PomodoroPhase phase, DateTimeOffset at, List<PomodoroEvent> events)
    {
        _phase = phase;
        _paused = false;
        _phaseStartedUtc = at;
        _remaining = PhaseDuration(phase);
        _deadlineUtc = at + _remaining;
        events.Add(new PomodoroEvent(PomodoroEventKind.PhaseStarted, phase, at));
    }

    private TimeSpan PhaseDuration(PomodoroPhase phase) => phase switch
    {
        PomodoroPhase.Focus => TimeSpan.FromMinutes(_settings.FocusMinutes),
        PomodoroPhase.ShortBreak => TimeSpan.FromMinutes(_settings.ShortBreakMinutes),
        PomodoroPhase.LongBreak => TimeSpan.FromMinutes(_settings.LongBreakMinutes),
        _ => TimeSpan.Zero
    };

    private TimeSpan CurrentRemaining(DateTimeOffset now)
    {
        if (_phase == PomodoroPhase.Idle)
        {
            return TimeSpan.Zero;
        }

        if (_paused || _deadlineUtc is null)
        {
            return Max(TimeSpan.Zero, _remaining);
        }

        return Max(TimeSpan.Zero, _deadlineUtc.Value - now);
    }

    private void SetIdle()
    {
        _phase = PomodoroPhase.Idle;
        _paused = false;
        _remaining = TimeSpan.Zero;
        _deadlineUtc = null;
        _phaseStartedUtc = null;
    }

    private void RolloverDay(DateTimeOffset now)
    {
        var day = LocalDay(now);
        if (day == _day)
        {
            return;
        }

        _day = day;
        _focusSessionsToday = 0;
        _focusMinutesToday = 0;
    }

    private static DateOnly LocalDay(DateTimeOffset now) => DateOnly.FromDateTime(now.LocalDateTime);

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    private static PomodoroTickResult Result(IReadOnlyList<PomodoroEvent> events) =>
        events.Count == 0 ? PomodoroTickResult.None : new PomodoroTickResult(events);
}
