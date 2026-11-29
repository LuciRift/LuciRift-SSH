using System.Text;
using System.Text.Json.Nodes;
using LuciRift.SSH.Models;
using LuciRift.SSH.Services;

namespace LuciRift.SSH.Tests;

public sealed class ServerBackupTests
{
    private static BackupContents Sample() => new(
        [
            new BackupServer("Web", "10.0.0.5", 2222, "deploy", AuthMode.Password, "s3cret-pass", null, null, "Prod", "notes", DateTimeOffset.Now, null),
            new BackupServer("Pi", "pi.lan", 22, "pi", AuthMode.Key, null, @"C:\keys\id_ed25519", "key-phrase", null, null, null, null),
        ],
        [new KnownHost { Host = "10.0.0.5", Port = 2222, KeyType = "ssh-ed25519", Fingerprint = "abc" }],
        DateTimeOffset.Now,
        "test");

    [Fact]
    public void An_encrypted_backup_round_trips_with_every_secret()
    {
        var text = ServerBackup.Write(Sample(), "backup password");
        Assert.True(ServerBackup.IsEncrypted(text));

        var back = ServerBackup.Read(text, "backup password");
        Assert.Equal(2, back.Servers.Count);
        Assert.Equal("s3cret-pass", back.Servers[0].Password);
        Assert.Equal(2222, back.Servers[0].Port);
        Assert.Equal("deploy", back.Servers[0].Username);
        Assert.Equal("Prod", back.Servers[0].Group);
        Assert.Equal("key-phrase", back.Servers[1].Passphrase);
        Assert.Equal(@"C:\keys\id_ed25519", back.Servers[1].KeyPath);
        Assert.Equal("abc", Assert.Single(back.KnownHosts).Fingerprint);
    }

    [Fact]
    public void Nothing_readable_is_left_in_an_encrypted_file()
    {
        var text = ServerBackup.Write(Sample(), "pw");
        Assert.DoesNotContain("s3cret-pass", text);
        Assert.DoesNotContain("10.0.0.5", text);
        Assert.DoesNotContain("deploy", text);
    }

    [Fact]
    public void A_wrong_password_is_refused()
    {
        var text = ServerBackup.Write(Sample(), "right");
        Assert.Throws<BackupPasswordException>(() => ServerBackup.Read(text, "wrong"));
        Assert.Throws<BackupPasswordException>(() => ServerBackup.Read(text, null));
    }

    [Fact]
    public void A_tampered_file_is_refused()
    {
        var text = ServerBackup.Write(Sample(), "pw");
        var node = JsonNode.Parse(text)!.AsObject();
        var data = Convert.FromBase64String((string)node["data"]!);
        data[5] ^= 0x01;
        node["data"] = Convert.ToBase64String(data);
        Assert.Throws<BackupPasswordException>(() => ServerBackup.Read(node.ToJsonString(), "pw"));
    }

    [Fact]
    public void Without_a_password_the_secrets_are_left_out()
    {
        var text = ServerBackup.Write(Sample(), null);
        Assert.False(ServerBackup.IsEncrypted(text));
        Assert.DoesNotContain("s3cret-pass", text);
        Assert.DoesNotContain("key-phrase", text);

        var back = ServerBackup.Read(text, null);
        Assert.Equal(2, back.Servers.Count);
        Assert.Null(back.Servers[0].Password);
        Assert.Equal("10.0.0.5", back.Servers[0].Host);
        Assert.False(back.HasSecrets);
    }

    [Fact]
    public void The_old_export_format_still_restores()
    {
        const string old = """[{"name":"Old","host":"h.example","port":2200,"username":"u","auth":0,"keyPath":null,"group":"G","notes":null}]""";
        var back = ServerBackup.Read(old, null);
        var server = Assert.Single(back.Servers);
        Assert.Equal("h.example", server.Host);
        Assert.Equal(2200, server.Port);
        Assert.Equal("G", server.Group);
    }

    [Fact]
    public void Something_else_is_not_a_backup()
    {
        Assert.Throws<FormatException>(() => ServerBackup.Read("not json", null));
        Assert.Throws<FormatException>(() => ServerBackup.Read("""{"hello":1}""", null));
        Assert.Throws<FormatException>(() => ServerBackup.Read("""{"format":"lucirift-ssh-backup","version":99}""", null));
    }

    [Fact]
    public void Each_backup_uses_a_fresh_salt_and_nonce()
    {
        var a = JsonNode.Parse(ServerBackup.Write(Sample(), "pw"))!;
        var b = JsonNode.Parse(ServerBackup.Write(Sample(), "pw"))!;
        Assert.NotEqual((string)a["salt"]!, (string)b["salt"]!);
        Assert.NotEqual((string)a["nonce"]!, (string)b["nonce"]!);
    }
}
