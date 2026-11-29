using Microsoft.Extensions.Logging;
using PosturePomodoro.Core.Ipc;

namespace PosturePomodoro.Guardian;

public sealed class CommandRouter
{
    private readonly GuardianState _state;
    private readonly ILogger<CommandRouter> _logger;

    public CommandRouter(GuardianState state, ILogger<CommandRouter> logger)
    {
        _state = state;
        _logger = logger;
    }

    public IpcMessage Handle(IpcMessage request)
    {
        var requestId = request.RequestId ?? Guid.NewGuid().ToString("N");
        try
        {
            var now = DateTimeOffset.UtcNow;
            switch (request.Type)
            {
                case IpcCommands.GetSnapshot:
                    return IpcMessage.Response(requestId, _state.GetSnapshot(now));

                case IpcCommands.StartFocus:
                    return Map(requestId, _state.StartFocus(now));

                case IpcCommands.Pause:
                    return Map(requestId, _state.Pause(now));

                case IpcCommands.Resume:
                    return Map(requestId, _state.Resume(now));

                case IpcCommands.Stop:
                    return Map(requestId, _state.Stop(now));

                case IpcCommands.BeginBreakSkip:
                    return Map(requestId, _state.BeginBreakSkip(now));

                case IpcCommands.SkipBreak:
                {
                    var payload = request.PayloadAs<SkipBreakRequest>();
                    if (payload is null)
                    {
                        return Invalid(requestId);
                    }

                    return Map(requestId, _state.SkipBreak(payload.Password, now));
                }

                case IpcCommands.UpdateSettings:
                {
                    var payload = request.PayloadAs<UpdateSettingsRequest>();
                    if (payload?.Settings is null)
                    {
                        return Invalid(requestId);
                    }

                    return Map(requestId, _state.UpdateSettings(payload.Settings, payload.Password, now));
                }

                case IpcCommands.SetPassword:
                {
                    var payload = request.PayloadAs<SetPasswordRequest>();
                    if (payload is null)
                    {
                        return Invalid(requestId);
                    }

                    return Map(requestId, _state.SetPassword(payload.NewPassword, now));
                }

                case IpcCommands.ChangePassword:
                {
                    var payload = request.PayloadAs<ChangePasswordRequest>();
                    if (payload is null)
                    {
                        return Invalid(requestId);
                    }

                    return Map(requestId, _state.ChangePassword(payload.CurrentPassword, payload.NewPassword, now));
                }

                case IpcCommands.RemovePassword:
                {
                    var payload = request.PayloadAs<RemovePasswordRequest>();
                    if (payload is null)
                    {
                        return Invalid(requestId);
                    }

                    return Map(requestId, _state.RemovePassword(payload.CurrentPassword, now));
                }

                case IpcCommands.VerifyPassword:
                {
                    var payload = request.PayloadAs<VerifyPasswordRequest>();
                    if (payload is null)
                    {
                        return Invalid(requestId);
                    }

                    return IpcMessage.Response(requestId, _state.VerifyPassword(payload.Password, now));
                }

                case IpcCommands.Recover:
                {
                    var payload = request.PayloadAs<RecoverRequest>();
                    if (payload is null)
                    {
                        return Invalid(requestId);
                    }

                    return Map(requestId, _state.Recover(payload.RecoveryCode, payload.NewPassword, now));
                }

                case IpcCommands.Heartbeat:
                {
                    var payload = request.PayloadAs<HeartbeatRequest>();
                    if (payload is null)
                    {
                        return Invalid(requestId);
                    }

                    _state.Heartbeat(payload, now);
                    return IpcMessage.Response(requestId, new SimpleResponse(true));
                }

                default:
                    return IpcMessage.Failure(
                        requestId,
                        IpcErrorCodes.Validation,
                        $"Lệnh không xác định '{request.Type}'.");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Command {Command} failed.", request.Type);
            return IpcMessage.Failure(requestId, IpcErrorCodes.Internal, "Guardian không thể hoàn tất yêu cầu.");
        }
    }

    private static IpcMessage Map(string requestId, GuardianActionResult result)
    {
        return result.Success
            ? IpcMessage.Response(requestId, result.Payload ?? new SimpleResponse(true))
            : IpcMessage.Failure(
                requestId,
                result.ErrorCode ?? IpcErrorCodes.Internal,
                result.ErrorMessage ?? "Yêu cầu thất bại.");
    }

    private static IpcMessage Invalid(string requestId) =>
        IpcMessage.Failure(requestId, IpcErrorCodes.Validation, "Dữ liệu yêu cầu không hợp lệ.");
}
