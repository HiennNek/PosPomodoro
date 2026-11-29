using System.Runtime.InteropServices;
using System.Security.Principal;

namespace PosturePomodoro.Guardian.Interop;

internal static class WtsSession
{
    private const int WtsUserName = 5;
    private const int WtsDomainName = 7;
    private const int WtsActive = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct WtsSessionInfo
    {
        public int SessionId;
        public IntPtr WinStationName;
        public int State;
    }

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSEnumerateSessions(
        IntPtr server,
        int reserved,
        int version,
        out IntPtr sessionInfo,
        out int count);

    [DllImport("wtsapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool WTSQuerySessionInformation(
        IntPtr server,
        int sessionId,
        int infoClass,
        out IntPtr buffer,
        out int bytesReturned);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    public static uint? GetActiveSessionId()
    {
        if (WTSEnumerateSessions(IntPtr.Zero, 0, 1, out var pointer, out var count))
        {
            try
            {
                var size = Marshal.SizeOf<WtsSessionInfo>();
                for (var i = 0; i < count; i++)
                {
                    var info = Marshal.PtrToStructure<WtsSessionInfo>(IntPtr.Add(pointer, i * size));
                    if (info.SessionId != 0 && info.State == WtsActive)
                    {
                        return (uint)info.SessionId;
                    }
                }
            }
            finally
            {
                WTSFreeMemory(pointer);
            }
        }

        var console = WTSGetActiveConsoleSessionId();
        return console == uint.MaxValue ? null : console;
    }

    public static string? GetActiveUserSid()
    {
        var session = GetActiveSessionId();
        if (session is null)
        {
            return null;
        }

        var user = QueryString((int)session.Value, WtsUserName);
        if (string.IsNullOrWhiteSpace(user))
        {
            return null;
        }

        var domain = QueryString((int)session.Value, WtsDomainName);
        try
        {
            var account = string.IsNullOrWhiteSpace(domain)
                ? new NTAccount(user)
                : new NTAccount(domain, user);
            return account.Translate(typeof(SecurityIdentifier)).Value;
        }
        catch (IdentityNotMappedException)
        {
            return null;
        }
    }

    public static string? GetActiveUserName()
    {
        var session = GetActiveSessionId();
        return session is null ? null : QueryString((int)session.Value, WtsUserName);
    }

    private static string? QueryString(int sessionId, int infoClass)
    {
        if (!WTSQuerySessionInformation(IntPtr.Zero, sessionId, infoClass, out var buffer, out _))
        {
            return null;
        }

        try
        {
            return Marshal.PtrToStringUni(buffer);
        }
        finally
        {
            WTSFreeMemory(buffer);
        }
    }
}
