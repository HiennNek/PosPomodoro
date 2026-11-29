using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PosturePomodoro.Core.Settings;

namespace PosturePomodoro.Core.Settings;

public sealed class SettingsTamperException : Exception
{
    public SettingsTamperException(string message, Exception? inner = null) : base(message, inner)
    {
    }
}

/// <summary>
/// DPAPI-encrypted, HMAC-protected settings file. The HMAC key is stored in a
/// separate DPAPI-protected file; ACLs on ProgramData keep both away from
/// standard users. This detects edits and corruption, not a local administrator.
/// </summary>
public sealed class SettingsStore
{
    private static readonly byte[] SettingsEntropy = Encoding.UTF8.GetBytes("PosturePomodoro.Settings.v1");
    private static readonly byte[] KeyEntropy = Encoding.UTF8.GetBytes("PosturePomodoro.Key.v1");
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("PPS1");
    private const int MacBytes = 32;
    private readonly object _gate = new();

    public SettingsStore(string directory)
    {
        Directory = directory;
        SettingsPath = Path.Combine(directory, "settings.bin");
        KeyPath = Path.Combine(directory, "settings.key");
    }

    public string Directory { get; }
    public string SettingsPath { get; }
    public string KeyPath { get; }

    public bool Exists => File.Exists(SettingsPath);

    public PersistedSettings Load()
    {
        lock (_gate)
        {
            if (!File.Exists(SettingsPath))
            {
                return new PersistedSettings();
            }

            try
            {
                var raw = File.ReadAllBytes(SettingsPath);
                if (raw.Length < Magic.Length + MacBytes + 16)
                {
                    throw new SettingsTamperException("Settings file is truncated.");
                }

                if (!raw.AsSpan(0, Magic.Length).SequenceEqual(Magic))
                {
                    throw new SettingsTamperException("Settings file has an unknown format.");
                }

                var mac = raw.AsSpan(Magic.Length, MacBytes);
                var payload = raw.AsSpan(Magic.Length + MacBytes);
                var key = LoadOrCreateKey();
                var computed = HMACSHA256.HashData(key, payload);
                if (!CryptographicOperations.FixedTimeEquals(computed, mac))
                {
                    throw new SettingsTamperException("Settings integrity check failed.");
                }

                var plaintext = ProtectedData.Unprotect(
                    payload.ToArray(),
                    SettingsEntropy,
                    DataProtectionScope.LocalMachine);
                var json = JsonSerializer.Deserialize<PersistedSettings>(plaintext, JsonDefaults.Options);
                if (json is null)
                {
                    throw new SettingsTamperException("Settings payload is empty.");
                }

                json.App = (json.App ?? new AppSettings()).Normalized();
                return json;
            }
            catch (SettingsTamperException)
            {
                throw;
            }
            catch (Exception ex) when (ex is CryptographicException or JsonException or IOException)
            {
                throw new SettingsTamperException("Settings could not be read or decrypted.", ex);
            }
        }
    }

    public void Save(PersistedSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_gate)
        {
            System.IO.Directory.CreateDirectory(Directory);
            settings.App = (settings.App ?? new AppSettings()).Normalized();
            var plaintext = JsonSerializer.SerializeToUtf8Bytes(settings, JsonDefaults.Options);
            var payload = ProtectedData.Protect(plaintext, SettingsEntropy, DataProtectionScope.LocalMachine);
            var key = LoadOrCreateKey();
            var mac = HMACSHA256.HashData(key, payload);

            var output = new byte[Magic.Length + MacBytes + payload.Length];
            Magic.CopyTo(output, 0);
            mac.CopyTo(output, Magic.Length);
            payload.CopyTo(output, Magic.Length + MacBytes);
            AtomicFile.WriteAllBytes(SettingsPath, output);
        }
    }

    private byte[] LoadOrCreateKey()
    {
        System.IO.Directory.CreateDirectory(Directory);
        if (File.Exists(KeyPath))
        {
            try
            {
                var protectedKey = File.ReadAllBytes(KeyPath);
                var key = ProtectedData.Unprotect(protectedKey, KeyEntropy, DataProtectionScope.LocalMachine);
                if (key.Length != 32)
                {
                    throw new SettingsTamperException("Settings key has an invalid length.");
                }

                return key;
            }
            catch (SettingsTamperException)
            {
                throw;
            }
            catch (CryptographicException ex)
            {
                throw new SettingsTamperException("Settings key could not be decrypted.", ex);
            }
        }

        var newKey = RandomNumberGenerator.GetBytes(32);
        var protectedNewKey = ProtectedData.Protect(newKey, KeyEntropy, DataProtectionScope.LocalMachine);
        AtomicFile.WriteAllBytes(KeyPath, protectedNewKey);
        return newKey;
    }
}

public static class AtomicFile
{
    public static void WriteAllBytes(string path, ReadOnlySpan<byte> data)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            System.IO.Directory.CreateDirectory(directory);
        }

        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var stream = new FileStream(
                   temp,
                   FileMode.CreateNew,
                   FileAccess.Write,
                   FileShare.None,
                   4096,
                   FileOptions.WriteThrough))
        {
            stream.Write(data);
            stream.Flush(flushToDisk: true);
        }

        if (File.Exists(path))
        {
            var backup = path + ".bak";
            try
            {
                File.Replace(temp, path, backup, ignoreMetadataErrors: true);
            }
            catch (IOException)
            {
                File.Copy(temp, path, overwrite: true);
                File.Delete(temp);
            }
        }
        else
        {
            File.Move(temp, path);
        }
    }
}
