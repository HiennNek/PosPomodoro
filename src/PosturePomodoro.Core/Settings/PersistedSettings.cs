namespace PosturePomodoro.Core.Settings;

public sealed record PasswordRecord(string Hash, DateTimeOffset UpdatedUtc);

/// <summary>The encrypted payload kept in ProgramData. Never sent over IPC as-is.</summary>
public sealed class PersistedSettings
{
    public AppSettings App { get; set; } = new();

    /// <summary>Argon2id encoded hash. Null means no password is configured.</summary>
    public PasswordRecord? Password { get; set; }

    /// <summary>Argon2id encoded hash of the one-time recovery code.</summary>
    public string? RecoveryHash { get; set; }

    public int FailedAttempts { get; set; }
    public DateTimeOffset? LockedUntilUtc { get; set; }

    public PersistedSettings Clone() => new()
    {
        App = App.Clone(),
        Password = Password,
        RecoveryHash = RecoveryHash,
        FailedAttempts = FailedAttempts,
        LockedUntilUtc = LockedUntilUtc
    };
}
