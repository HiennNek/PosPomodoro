using System.Security.Cryptography;
using System.Text;
using Konscious.Security.Cryptography;

namespace PosturePomodoro.Core.Security;

/// <summary>Argon2id password hashing with a self-describing encoded format.</summary>
public static class PasswordHasher
{
    public const int DefaultMemoryKb = 65536;
    public const int DefaultIterations = 3;
    public const int DefaultParallelism = 1;
    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    public static string Hash(
        string password,
        int memoryKb = DefaultMemoryKb,
        int iterations = DefaultIterations,
        int parallelism = DefaultParallelism)
    {
        ArgumentNullException.ThrowIfNull(password);
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Derive(password, salt, memoryKb, iterations, parallelism, HashBytes);
        return $"$argon2id$v=19$m={memoryKb},t={iterations},p={parallelism}$" +
               $"{Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public static bool Verify(string password, string encoded)
    {
        if (string.IsNullOrEmpty(encoded))
        {
            return false;
        }

        try
        {
            var parts = encoded.Split('$');
            if (parts.Length != 6 || parts[1] != "argon2id" || parts[2] != "v=19")
            {
                return false;
            }

            var parameters = parts[3].Split(',');
            if (parameters.Length != 3)
            {
                return false;
            }

            var memory = int.Parse(parameters[0].AsSpan(2));
            var iterations = int.Parse(parameters[1].AsSpan(2));
            var parallelism = int.Parse(parameters[2].AsSpan(2));
            var salt = Convert.FromBase64String(parts[4]);
            var expected = Convert.FromBase64String(parts[5]);
            if (salt.Length < 8 || expected.Length < 16 ||
                memory < 1024 || memory > 1_048_576 ||
                iterations < 1 || iterations > 20 ||
                parallelism < 1 || parallelism > 16)
            {
                return false;
            }

            var actual = Derive(password, salt, memory, iterations, parallelism, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or OverflowException)
        {
            return false;
        }
    }

    private static byte[] Derive(
        string password,
        byte[] salt,
        int memoryKb,
        int iterations,
        int parallelism,
        int length)
    {
        using var argon2 = new Argon2id(Encoding.UTF8.GetBytes(password))
        {
            Salt = salt,
            MemorySize = memoryKb,
            Iterations = iterations,
            DegreeOfParallelism = parallelism
        };
        return argon2.GetBytes(length);
    }
}

public static class PasswordPolicy
{
    public const int MinLength = 8;
    public const int MaxLength = 128;

    public static string? Validate(string? password)
    {
        if (string.IsNullOrEmpty(password))
        {
            return "Mật khẩu không được để trống.";
        }

        if (password.Length < MinLength)
        {
            return $"Mật khẩu phải có ít nhất {MinLength} ký tự.";
        }

        if (password.Length > MaxLength)
        {
            return $"Mật khẩu không được vượt quá {MaxLength} ký tự.";
        }

        return null;
    }
}
