using PosturePomodoro.Core.Security;
using Xunit;

namespace PosturePomodoro.Core.Tests;

public sealed class SecurityTests
{
    [Fact]
    public void Argon2HashRoundTrips()
    {
        var encoded = PasswordHasher.Hash("correct horse battery", memoryKb: 8192, iterations: 1, parallelism: 1);

        Assert.StartsWith("$argon2id$v=19$", encoded);
        Assert.True(PasswordHasher.Verify("correct horse battery", encoded));
        Assert.False(PasswordHasher.Verify("wrong password", encoded));
    }

    [Fact]
    public void EncodedHashContainsParameters()
    {
        var encoded = PasswordHasher.Hash("password123", memoryKb: 4096, iterations: 2, parallelism: 1);

        Assert.Contains("m=4096,t=2,p=1", encoded);
        Assert.Equal(6, encoded.Split('$').Length);
    }

    [Fact]
    public void MalformedHashDoesNotThrow()
    {
        Assert.False(PasswordHasher.Verify("anything", "not-a-hash"));
        Assert.False(PasswordHasher.Verify("anything", "$argon2id$v=19$bad$bad$bad$bad"));
        Assert.False(PasswordHasher.Verify("anything", string.Empty));
    }

    [Fact]
    public void RecoveryCodeHasReadableFormat()
    {
        var code = RecoveryCode.Generate();

        Assert.Equal(19, code.Length);
        Assert.Equal(4, code.Split('-').Length);
        Assert.True(RecoveryCode.IsWellFormed(code));
        Assert.Equal(16, RecoveryCode.Normalize(code).Length);
        Assert.Equal(RecoveryCode.Normalize(code), RecoveryCode.Normalize(code.ToLowerInvariant()));
    }

    [Fact]
    public void RecoveryCodeNormalizationIgnoresSeparators()
    {
        Assert.Equal("ABCD1234EFGH5678", RecoveryCode.Normalize("abcd-1234 efgh_5678"));
    }

    [Fact]
    public void ThrottleGrowsExponentiallyAndCaps()
    {
        Assert.Equal(0, PasswordThrottle.ComputeDelaySeconds(0));
        Assert.Equal(5, PasswordThrottle.ComputeDelaySeconds(1));
        Assert.Equal(10, PasswordThrottle.ComputeDelaySeconds(2));
        Assert.Equal(20, PasswordThrottle.ComputeDelaySeconds(3));
        Assert.Equal(300, PasswordThrottle.ComputeDelaySeconds(20));
    }

    [Theory]
    [InlineData("", "trống")]
    [InlineData("short", "ít nhất")]
    [InlineData("longenough", null)]
    public void PasswordPolicyValidates(string password, string? expectedFragment)
    {
        var error = PasswordPolicy.Validate(password);

        if (expectedFragment is null)
        {
            Assert.Null(error);
        }
        else
        {
            Assert.NotNull(error);
            Assert.Contains(expectedFragment, error);
        }
    }
}
