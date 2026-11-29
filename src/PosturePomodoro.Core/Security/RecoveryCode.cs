using System.Security.Cryptography;

namespace PosturePomodoro.Core.Security;

public static class RecoveryCode
{
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    public const int Characters = 16;
    public const int Groups = 4;

    public static string Generate()
    {
        var bytes = RandomNumberGenerator.GetBytes(Characters);
        var chars = new char[Characters + Groups - 1];
        var index = 0;
        for (var i = 0; i < Characters; i++)
        {
            if (i > 0 && i % 4 == 0)
            {
                chars[index++] = '-';
            }

            chars[index++] = Alphabet[bytes[i] % Alphabet.Length];
        }

        return new string(chars);
    }

    public static string Normalize(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return string.Empty;
        }

        Span<char> buffer = stackalloc char[code.Length];
        var length = 0;
        foreach (var ch in code)
        {
            if (char.IsLetterOrDigit(ch))
            {
                buffer[length++] = char.ToUpperInvariant(ch);
            }
        }

        return new string(buffer[..length]);
    }

    public static bool IsWellFormed(string? code) => Normalize(code).Length == Characters;
}

/// <summary>Exponential backoff after wrong password attempts (persisted by the service).</summary>
public static class PasswordThrottle
{
    public const int MaxDelaySeconds = 300;

    public static int ComputeDelaySeconds(int failedAttempts)
    {
        if (failedAttempts <= 0)
        {
            return 0;
        }

        var exponent = Math.Min(6, failedAttempts - 1);
        return (int)Math.Min(MaxDelaySeconds, 5 * Math.Pow(2, exponent));
    }
}
