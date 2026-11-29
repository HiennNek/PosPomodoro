using System.Buffers.Binary;
using System.Text.Json;
using PosturePomodoro.Core.Pomodoro;
using PosturePomodoro.Core.Settings;

namespace PosturePomodoro.Core.Ipc;

public sealed record IpcMessage
{
    public string Type { get; init; } = string.Empty;
    public string? RequestId { get; init; }
    public JsonElement? Payload { get; init; }
    public bool Ok { get; init; } = true;
    public string? ErrorCode { get; init; }
    public string? ErrorMessage { get; init; }

    public static IpcMessage Request(string type, string requestId, object? payload = null) => new()
    {
        Type = type,
        RequestId = requestId,
        Payload = payload is null ? null : JsonSerializer.SerializeToElement(payload, JsonDefaults.Options)
    };

    public static IpcMessage Response(string requestId, object? payload = null) => new()
    {
        Type = "response",
        RequestId = requestId,
        Payload = payload is null ? null : JsonSerializer.SerializeToElement(payload, JsonDefaults.Options)
    };

    public static IpcMessage Failure(string requestId, string code, string message) => new()
    {
        Type = "response",
        RequestId = requestId,
        Ok = false,
        ErrorCode = code,
        ErrorMessage = message
    };

    public static IpcMessage Notification(string type, object? payload = null) => new()
    {
        Type = type,
        Payload = payload is null ? null : JsonSerializer.SerializeToElement(payload, JsonDefaults.Options)
    };

    public T? PayloadAs<T>() =>
        Payload is { } element ? element.Deserialize<T>(JsonDefaults.Options) : default;
}

public static class IpcProtocol
{
    public const int MaxMessageBytes = 1024 * 1024;

    public static async Task WriteAsync(Stream stream, IpcMessage message, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(message, JsonDefaults.Options);
        if (json.Length <= 0 || json.Length > MaxMessageBytes)
        {
            throw new InvalidDataException("IPC message is too large.");
        }

        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, json.Length);
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(json, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task<IpcMessage?> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        var header = new byte[4];
        var read = await ReadAtMostAsync(stream, header, cancellationToken).ConfigureAwait(false);
        if (read == 0)
        {
            return null;
        }

        if (read != header.Length)
        {
            throw new EndOfStreamException("Truncated IPC header.");
        }

        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length <= 0 || length > MaxMessageBytes)
        {
            throw new InvalidDataException($"Invalid IPC message length: {length}.");
        }

        var payload = new byte[length];
        await stream.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize<IpcMessage>(payload, JsonDefaults.Options)
               ?? throw new InvalidDataException("IPC message could not be deserialized.");
    }

    private static async Task<int> ReadAtMostAsync(Stream stream, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer[total..], cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }
}

public static class GuardianPipe
{
    public const string Prefix = "PosturePomodoro.Guardian.v1";

    public static string ForSid(string sid) => $"{Prefix}.{sid}";
}

public static class GuardianConstants
{
    public const string ServiceName = "PosturePomodoroGuardian";
    public const string DisplayName = "Posture Pomodoro Guardian";
    public const string ProductName = "Posture Pomodoro";
    public const string AgentExeName = "PosturePomodoro.Agent.exe";
    public const string GuardianExeName = "PosturePomodoro.Guardian.exe";
    public const string ProgramDataFolder = "PosturePomodoro";
    public const string Version = "1.0.0";
}

public static class IpcCommands
{
    public const string GetSnapshot = "getSnapshot";
    public const string StartFocus = "startFocus";
    public const string Pause = "pause";
    public const string Resume = "resume";
    public const string Stop = "stop";
    public const string SkipBreak = "skipBreak";
    public const string BeginBreakSkip = "beginBreakSkip";
    public const string UpdateSettings = "updateSettings";
    public const string SetPassword = "setPassword";
    public const string ChangePassword = "changePassword";
    public const string RemovePassword = "removePassword";
    public const string VerifyPassword = "verifyPassword";
    public const string Recover = "recover";
    public const string Heartbeat = "heartbeat";
    public const string Shutdown = "shutdown";
}

public static class IpcNotifications
{
    public const string Snapshot = "snapshot";
    public const string BreakStarted = "breakStarted";
    public const string BreakEnded = "breakEnded";
    public const string LockNow = "lockNow";
}

public static class IpcErrorCodes
{
    public const string PasswordRequired = "passwordRequired";
    public const string PasswordInvalid = "passwordInvalid";
    public const string PasswordLocked = "passwordLocked";
    public const string Validation = "validation";
    public const string InvalidState = "invalidState";
    public const string Internal = "internal";
}

public sealed record HeartbeatRequest(bool BreakOverlayActive, bool PostureRunning, int Fps);

/// <summary>
/// Requests to end a break early. With no password set, the Guardian only accepts
/// this after it has measured a 10-second hold that began with <see cref="IpcCommands.BeginBreakSkip"/>.
/// </summary>
public sealed record SkipBreakRequest(string? Password);

public sealed record UpdateSettingsRequest(AppSettings Settings, string? Password);

public sealed record SetPasswordRequest(string NewPassword);

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

public sealed record RemovePasswordRequest(string CurrentPassword);

public sealed record VerifyPasswordRequest(string Password);

public sealed record RecoverRequest(string RecoveryCode, string NewPassword);

public sealed record PasswordVerificationResponse(bool Valid, int RetryAfterSeconds, string? Error);

public sealed record SetPasswordResponse(string RecoveryCode);

public sealed record SnapshotResponse(
    PomodoroSnapshot Pomodoro,
    AppSettings Settings,
    bool PasswordEnabled,
    DateTimeOffset? PasswordLockedUntilUtc,
    string GuardianVersion,
    DateTimeOffset ServerTimeUtc);

public sealed record BreakNotification(
    PomodoroPhase Phase,
    DateTimeOffset EndsAtUtc,
    int RemainingSeconds,
    bool PasswordRequired,
    bool CanSkipWithHold);

public sealed record LockNowNotification(string Reason);

public sealed record SimpleResponse(bool Success, string? Message = null);
