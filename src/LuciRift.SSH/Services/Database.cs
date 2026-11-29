using System.Text.Json;
using LuciRift.SSH.Models;
using Microsoft.Data.Sqlite;

namespace LuciRift.SSH.Services;

/// <summary>
/// The local SQLite database: saved servers, trusted host keys, settings.
/// </summary>
/// <remarks>
/// <para>
/// Small and synchronous on purpose. Every query here touches a handful of
/// rows on a local file, and keeping it synchronous means callers can wrap a
/// call in <c>Task.Run</c> when they care and not otherwise.
/// </para>
/// <para>
/// The schema is versioned with <c>PRAGMA user_version</c>, and each step in
/// <see cref="Migrations"/> runs once, in order, inside a transaction. A new
/// release adds a step at the end and never edits an old one, so an install
/// that is several versions behind upgrades straight through.
/// </para>
/// </remarks>
public sealed class Database
{
    private static readonly string[] Migrations =
    [
        """
        CREATE TABLE servers (
            id              INTEGER PRIMARY KEY AUTOINCREMENT,
            name            TEXT    NOT NULL DEFAULT '',
            host            TEXT    NOT NULL,
            port            INTEGER NOT NULL DEFAULT 22,
            username        TEXT    NOT NULL DEFAULT '',
            auth_mode       INTEGER NOT NULL DEFAULT 0,
            password_blob   BLOB,
            key_path        TEXT,
            passphrase_blob BLOB,
            grp             TEXT,
            notes           TEXT,
            created         TEXT    NOT NULL,
            last_connected  TEXT
        );
        CREATE TABLE known_hosts (
            host        TEXT    NOT NULL,
            port        INTEGER NOT NULL,
            key_type    TEXT    NOT NULL,
            fingerprint TEXT    NOT NULL,
            first_seen  TEXT    NOT NULL,
            PRIMARY KEY (host, port, key_type)
        );
        CREATE TABLE settings (
            key   TEXT PRIMARY KEY,
            value TEXT NOT NULL
        );
        """,
    ];

    private readonly string _connectionString;

    public Database(string path)
    {
        Path = path;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString();
        Migrate();
    }

    public string Path { get; }

    public static int SchemaVersion => Migrations.Length;

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys = ON; PRAGMA journal_mode = WAL;";
        pragma.ExecuteNonQuery();
        return connection;
    }

    private void Migrate()
    {
        using var connection = Open();
        var version = Convert.ToInt32(Scalar(connection, "PRAGMA user_version"));
        for (var step = version; step < Migrations.Length; step++)
        {
            using var transaction = connection.BeginTransaction();
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = Migrations[step];
                command.ExecuteNonQuery();
            }
            using (var bump = connection.CreateCommand())
            {
                bump.Transaction = transaction;
                bump.CommandText = $"PRAGMA user_version = {step + 1}";
                bump.ExecuteNonQuery();
            }
            transaction.Commit();
        }
    }

    public int ReadSchemaVersion()
    {
        using var connection = Open();
        return Convert.ToInt32(Scalar(connection, "PRAGMA user_version"));
    }

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    // ---- Servers -----------------------------------------------------------

    public List<ServerRecord> LoadServers()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, name, host, port, username, auth_mode, password_blob, key_path,
                   passphrase_blob, grp, notes, created, last_connected
            FROM servers ORDER BY name COLLATE NOCASE, host COLLATE NOCASE
            """;
        using var reader = command.ExecuteReader();
        var list = new List<ServerRecord>();
        while (reader.Read())
        {
            list.Add(new ServerRecord
            {
                Id = reader.GetInt64(0),
                Name = reader.GetString(1),
                Host = reader.GetString(2),
                Port = reader.GetInt32(3),
                Username = reader.GetString(4),
                Auth = (AuthMode)reader.GetInt32(5),
                PasswordBlob = reader.IsDBNull(6) ? null : (byte[])reader[6],
                KeyPath = reader.IsDBNull(7) ? null : reader.GetString(7),
                PassphraseBlob = reader.IsDBNull(8) ? null : (byte[])reader[8],
                Group = reader.IsDBNull(9) ? null : reader.GetString(9),
                Notes = reader.IsDBNull(10) ? null : reader.GetString(10),
                Created = DateTimeOffset.Parse(reader.GetString(11), System.Globalization.CultureInfo.InvariantCulture),
                LastConnected = reader.IsDBNull(12)
                    ? null
                    : DateTimeOffset.Parse(reader.GetString(12), System.Globalization.CultureInfo.InvariantCulture),
            });
        }
        return list;
    }

    /// <summary>Inserts a new server (Id 0) or updates an existing one, and
    /// returns its id.</summary>
    public long SaveServer(ServerRecord server)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = server.Id == 0
            ? """
              INSERT INTO servers (name, host, port, username, auth_mode, password_blob, key_path,
                                   passphrase_blob, grp, notes, created, last_connected)
              VALUES ($name, $host, $port, $user, $auth, $pw, $key, $pp, $grp, $notes, $created, $last);
              SELECT last_insert_rowid();
              """
            : """
              UPDATE servers SET name=$name, host=$host, port=$port, username=$user, auth_mode=$auth,
                     password_blob=$pw, key_path=$key, passphrase_blob=$pp, grp=$grp, notes=$notes,
                     last_connected=$last
              WHERE id=$id;
              SELECT $id;
              """;
        command.Parameters.AddWithValue("$id", server.Id);
        command.Parameters.AddWithValue("$name", server.Name.Trim());
        command.Parameters.AddWithValue("$host", server.Host.Trim());
        command.Parameters.AddWithValue("$port", server.Port);
        command.Parameters.AddWithValue("$user", server.Username.Trim());
        command.Parameters.AddWithValue("$auth", (int)server.Auth);
        command.Parameters.AddWithValue("$pw", (object?)server.PasswordBlob ?? DBNull.Value);
        command.Parameters.AddWithValue("$key", (object?)Blank(server.KeyPath) ?? DBNull.Value);
        command.Parameters.AddWithValue("$pp", (object?)server.PassphraseBlob ?? DBNull.Value);
        command.Parameters.AddWithValue("$grp", (object?)Blank(server.Group) ?? DBNull.Value);
        command.Parameters.AddWithValue("$notes", (object?)Blank(server.Notes) ?? DBNull.Value);
        command.Parameters.AddWithValue("$created", server.Created.ToString("O"));
        command.Parameters.AddWithValue("$last", (object?)server.LastConnected?.ToString("O") ?? DBNull.Value);
        server.Id = Convert.ToInt64(command.ExecuteScalar());
        return server.Id;
    }

    public void TouchServer(long id, DateTimeOffset when)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE servers SET last_connected=$last WHERE id=$id";
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$last", when.ToString("O"));
        command.ExecuteNonQuery();
    }

    public void DeleteServer(long id)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM servers WHERE id=$id";
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    // ---- Known hosts -------------------------------------------------------

    public List<KnownHost> LoadKnownHosts()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT host, port, key_type, fingerprint, first_seen FROM known_hosts ORDER BY host, port";
        using var reader = command.ExecuteReader();
        var list = new List<KnownHost>();
        while (reader.Read())
        {
            list.Add(new KnownHost
            {
                Host = reader.GetString(0),
                Port = reader.GetInt32(1),
                KeyType = reader.GetString(2),
                Fingerprint = reader.GetString(3),
                FirstSeen = DateTimeOffset.Parse(reader.GetString(4), System.Globalization.CultureInfo.InvariantCulture),
            });
        }
        return list;
    }

    /// <summary>Every key trusted for one host and port, whatever its type.</summary>
    public List<KnownHost> FindKnownHosts(string host, int port) =>
        LoadKnownHosts().Where(k => string.Equals(k.Host, host, StringComparison.OrdinalIgnoreCase) && k.Port == port).ToList();

    public void TrustHost(KnownHost key)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO known_hosts (host, port, key_type, fingerprint, first_seen)
            VALUES ($host, $port, $type, $fp, $seen)
            ON CONFLICT(host, port, key_type) DO UPDATE SET fingerprint=excluded.fingerprint, first_seen=excluded.first_seen
            """;
        command.Parameters.AddWithValue("$host", key.Host.ToLowerInvariant());
        command.Parameters.AddWithValue("$port", key.Port);
        command.Parameters.AddWithValue("$type", key.KeyType);
        command.Parameters.AddWithValue("$fp", key.Fingerprint);
        command.Parameters.AddWithValue("$seen", key.FirstSeen.ToString("O"));
        command.ExecuteNonQuery();
    }

    public void ForgetHost(string host, int port, string keyType)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM known_hosts WHERE host=$host AND port=$port AND key_type=$type";
        command.Parameters.AddWithValue("$host", host.ToLowerInvariant());
        command.Parameters.AddWithValue("$port", port);
        command.Parameters.AddWithValue("$type", keyType);
        command.ExecuteNonQuery();
    }

    // ---- Settings ----------------------------------------------------------

    public AppSettings LoadSettings()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM settings WHERE key='app'";
        var json = command.ExecuteScalar() as string;
        if (string.IsNullOrEmpty(json)) return new AppSettings();
        try
        {
            return JsonSerializer.Deserialize<AppSettings>(json, Json.Options) ?? new AppSettings();
        }
        catch (JsonException)
        {
            return new AppSettings();
        }
    }

    public void SaveSettings(AppSettings settings)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO settings (key, value) VALUES ('app', $v) ON CONFLICT(key) DO UPDATE SET value=excluded.value";
        command.Parameters.AddWithValue("$v", JsonSerializer.Serialize(settings, Json.Options));
        command.ExecuteNonQuery();
    }
}
