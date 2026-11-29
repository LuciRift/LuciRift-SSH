using LuciRift.SSH.Models;
using LuciRift.SSH.Services;
using Microsoft.Data.Sqlite;

namespace LuciRift.SSH.Tests;

public sealed class DatabaseTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "lucirift-ssh-tests-" + Guid.NewGuid().ToString("N"));

    public DatabaseTests() => Directory.CreateDirectory(_folder);

    private Database Open() => new(Path.Combine(_folder, "test.db"));

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public void A_new_database_is_migrated_to_the_latest_schema()
    {
        var db = Open();
        Assert.Equal(Database.SchemaVersion, db.ReadSchemaVersion());
        Assert.Empty(db.LoadServers());
    }

    [Fact]
    public void Migrating_twice_is_harmless()
    {
        Open().SaveServer(new ServerRecord { Host = "a", Username = "u" });
        var again = Open();
        Assert.Single(again.LoadServers());
        Assert.Equal(Database.SchemaVersion, again.ReadSchemaVersion());
    }

    [Fact]
    public void A_server_round_trips_with_every_field()
    {
        var db = Open();
        var blob = SecretProtector.Protect("hunter2");
        var record = new ServerRecord
        {
            Name = "Web",
            Host = "10.0.0.5",
            Port = 2222,
            Username = "deploy",
            Auth = AuthMode.KeyAndPassword,
            PasswordBlob = blob,
            KeyPath = @"C:\keys\id_ed25519",
            Group = "Prod",
            Notes = "Behind the VPN",
        };
        var id = db.SaveServer(record);
        Assert.True(id > 0);

        var loaded = Assert.Single(db.LoadServers());
        Assert.Equal("Web", loaded.Name);
        Assert.Equal("10.0.0.5", loaded.Host);
        Assert.Equal(2222, loaded.Port);
        Assert.Equal("deploy", loaded.Username);
        Assert.Equal(AuthMode.KeyAndPassword, loaded.Auth);
        Assert.Equal(blob, loaded.PasswordBlob);
        Assert.Equal(@"C:\keys\id_ed25519", loaded.KeyPath);
        Assert.Equal("Prod", loaded.Group);
        Assert.Equal("Behind the VPN", loaded.Notes);
        Assert.Equal("hunter2", SecretProtector.Unprotect(loaded.PasswordBlob));
    }

    [Fact]
    public void Updating_keeps_the_id_and_deleting_removes_the_row()
    {
        var db = Open();
        var record = new ServerRecord { Host = "h", Username = "u" };
        var id = db.SaveServer(record);
        record.Name = "Renamed";
        Assert.Equal(id, db.SaveServer(record));
        Assert.Equal("Renamed", Assert.Single(db.LoadServers()).Name);

        db.DeleteServer(id);
        Assert.Empty(db.LoadServers());
    }

    [Fact]
    public void The_password_is_never_stored_in_clear()
    {
        var path = Path.Combine(_folder, "test.db");
        var db = new Database(path);
        db.SaveServer(new ServerRecord { Host = "h", Username = "u", PasswordBlob = SecretProtector.Protect("correct horse battery staple") });
        SqliteConnection.ClearAllPools();

        // Check the database file and its WAL for the clear text.
        var bytes = File.ReadAllBytes(path).Concat(File.Exists(path + "-wal") ? File.ReadAllBytes(path + "-wal") : []).ToArray();
        var text = System.Text.Encoding.UTF8.GetString(bytes);
        Assert.DoesNotContain("correct horse battery staple", text);
    }

    [Fact]
    public void Known_hosts_are_trusted_replaced_and_forgotten()
    {
        var db = Open();
        db.TrustHost(new KnownHost { Host = "Example.COM", Port = 22, KeyType = "ssh-ed25519", Fingerprint = "abc" });
        var found = Assert.Single(db.FindKnownHosts("example.com", 22));
        Assert.Equal("abc", found.Fingerprint);
        Assert.Empty(db.FindKnownHosts("example.com", 2222));

        db.TrustHost(new KnownHost { Host = "example.com", Port = 22, KeyType = "ssh-ed25519", Fingerprint = "def" });
        Assert.Equal("def", Assert.Single(db.FindKnownHosts("example.com", 22)).Fingerprint);

        db.ForgetHost("example.com", 22, "ssh-ed25519");
        Assert.Empty(db.LoadKnownHosts());
    }

    [Fact]
    public void Settings_round_trip_and_default_when_missing()
    {
        var db = Open();
        Assert.Equal(14, db.LoadSettings().FontSize);
        db.SaveSettings(new AppSettings { FontSize = 18, CopyOnSelect = true, CursorStyle = "block" });
        var loaded = db.LoadSettings();
        Assert.Equal(18, loaded.FontSize);
        Assert.True(loaded.CopyOnSelect);
        Assert.Equal("block", loaded.CursorStyle);
    }
}
