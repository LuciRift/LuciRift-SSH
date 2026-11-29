using System.Text;
using LuciRift.SSH.Services;

namespace LuciRift.SSH.Tests;

public sealed class SecretProtectorTests
{
    [Theory]
    [InlineData("p@ss w0rd")]
    [InlineData("ünïcødé 🔑")]
    public void A_secret_round_trips(string secret)
    {
        var blob = SecretProtector.Protect(secret);
        Assert.NotNull(blob);
        Assert.Equal(secret, SecretProtector.Unprotect(blob));
    }

    [Fact]
    public void The_blob_does_not_contain_the_secret()
    {
        var blob = SecretProtector.Protect("visible-secret")!;
        Assert.DoesNotContain("visible-secret", Encoding.UTF8.GetString(blob));
        Assert.DoesNotContain("visible-secret", Encoding.Unicode.GetString(blob));
    }

    [Fact]
    public void Empty_means_nothing_saved()
    {
        Assert.Null(SecretProtector.Protect(""));
        Assert.Null(SecretProtector.Protect(null));
        Assert.Null(SecretProtector.Unprotect(null));
        Assert.Null(SecretProtector.Unprotect([]));
    }

    [Fact]
    public void A_damaged_blob_reads_as_not_saved_rather_than_throwing()
    {
        var blob = SecretProtector.Protect("x")!;
        blob[^1] ^= 0xFF;
        Assert.Null(SecretProtector.Unprotect(blob));
    }
}
