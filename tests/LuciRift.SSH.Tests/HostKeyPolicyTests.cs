using LuciRift.SSH.Models;
using LuciRift.SSH.Services;

namespace LuciRift.SSH.Tests;

public sealed class HostKeyPolicyTests
{
    private static KnownHost Key(string type, string fp) => new() { Host = "h", Port = 22, KeyType = type, Fingerprint = fp };

    [Fact]
    public void Nothing_stored_is_unknown() =>
        Assert.Equal(HostKeyVerdict.Unknown, HostKeyPolicy.Judge([], "ssh-ed25519", "abc"));

    [Fact]
    public void The_same_key_is_trusted() =>
        Assert.Equal(HostKeyVerdict.Trusted, HostKeyPolicy.Judge([Key("ssh-ed25519", "abc")], "ssh-ed25519", "SHA256:abc="));

    [Fact]
    public void A_different_key_of_the_same_type_is_changed() =>
        Assert.Equal(HostKeyVerdict.Changed, HostKeyPolicy.Judge([Key("ssh-ed25519", "abc")], "ssh-ed25519", "xyz"));

    [Fact]
    public void A_new_key_type_asks_again_rather_than_alarming() =>
        Assert.Equal(HostKeyVerdict.Unknown, HostKeyPolicy.Judge([Key("ssh-rsa", "abc")], "ssh-ed25519", "xyz"));

    [Theory]
    [InlineData("SHA256:AbC+/1==", "AbC+/1")]
    [InlineData("sha256:AbC", "AbC")]
    [InlineData("  AbC=  ", "AbC")]
    public void Fingerprints_are_normalised(string input, string expected) =>
        Assert.Equal(expected, HostKeyPolicy.Normalise(input));

    [Fact]
    public void Display_uses_the_openssh_form() =>
        Assert.Equal("SHA256:AbC", HostKeyPolicy.Display("AbC=="));
}
