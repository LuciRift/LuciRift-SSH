using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LuciRift.SSH.Models;

namespace LuciRift.SSH.Services;

/// <summary>One server as it sits in a backup: secrets in clear, because the
/// backup itself is what is encrypted.</summary>
public sealed record BackupServer(
    string? Name,
    string Host,
    int Port,
    string? Username,
    AuthMode Auth,
    string? Password,
    string? KeyPath,
    string? Passphrase,
    string? Group,
    string? Notes,
    DateTimeOffset? Created,
    DateTimeOffset? LastConnected);

/// <summary>Everything a backup carries.</summary>
public sealed record BackupContents(
    List<BackupServer> Servers,
    List<KnownHost> KnownHosts,
    DateTimeOffset CreatedAt,
    string AppVersion)
{
    public bool HasSecrets => Servers.Any(s => !string.IsNullOrEmpty(s.Password) || !string.IsNullOrEmpty(s.Passphrase));
}

/// <summary>The backup password was wrong, or the file was changed.</summary>
public sealed class BackupPasswordException() : Exception("The backup password is wrong, or the file has been changed since it was made.");

/// <summary>
/// The backup file: every saved server with its password, and the trusted
/// host keys, in one file that can be restored on any PC.
/// </summary>
/// <remarks>
/// <para>
/// Saved passwords are sealed with DPAPI, which only opens for the same
/// Windows account on the same PC, so a backup cannot just copy those blobs:
/// it would be useless after a reinstall, which is when a backup matters.
/// Instead the passwords are opened and the whole backup is encrypted again
/// with a password the person chooses.
/// </para>
/// <para>
/// AES-256-GCM, with the key derived from the backup password by
/// PBKDF2-HMAC-SHA256 at 600,000 iterations (OWASP's current figure) and a
/// random 16-byte salt. GCM authenticates as well as encrypts, so a wrong
/// password and a tampered file are both refused rather than producing
/// garbage. The format name and version are the associated data, so the
/// header cannot be swapped onto another file.
/// </para>
/// <para>
/// A backup made without a password leaves every secret out and is plain
/// JSON. The older server export (a plain JSON array) still restores.
/// </para>
/// </remarks>
public static class ServerBackup
{
    public const string Format = "lucirift-ssh-backup";
    public const int Version = 1;
    public const int Iterations = 600_000;
    public const string Extension = ".lrssh";

    private static readonly byte[] Associated = Encoding.UTF8.GetBytes($"{Format}/{Version}");

    private static readonly JsonSerializerOptions Options = new(Json.Options) { WriteIndented = true };

    /// <summary>Writes a backup. With a password, everything is encrypted;
    /// without one, passwords and passphrases are left out.</summary>
    public static string Write(BackupContents contents, string? password)
    {
        if (string.IsNullOrEmpty(password))
        {
            var stripped = contents with
            {
                Servers = contents.Servers.Select(s => s with { Password = null, Passphrase = null }).ToList(),
            };
            var plain = new JsonObject
            {
                ["format"] = Format,
                ["version"] = Version,
                ["encrypted"] = false,
                ["data"] = JsonSerializer.SerializeToNode(stripped, Options),
            };
            return plain.ToJsonString(Options);
        }

        var clear = JsonSerializer.SerializeToUtf8Bytes(contents, Options);
        var salt = RandomNumberGenerator.GetBytes(16);
        var nonce = RandomNumberGenerator.GetBytes(AesGcm.NonceByteSizes.MaxSize);
        var tag = new byte[AesGcm.TagByteSizes.MaxSize];
        var cipher = new byte[clear.Length];
        var key = DeriveKey(password, salt, Iterations);
        try
        {
            using var aes = new AesGcm(key, tag.Length);
            aes.Encrypt(nonce, clear, cipher, tag, Associated);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(clear);
        }

        var envelope = new JsonObject
        {
            ["format"] = Format,
            ["version"] = Version,
            ["encrypted"] = true,
            ["kdf"] = "PBKDF2-HMAC-SHA256",
            ["iterations"] = Iterations,
            ["salt"] = Convert.ToBase64String(salt),
            ["nonce"] = Convert.ToBase64String(nonce),
            ["tag"] = Convert.ToBase64String(tag),
            ["data"] = Convert.ToBase64String(cipher),
        };
        return envelope.ToJsonString(Options);
    }

    /// <summary>Whether a file needs a password to restore.</summary>
    public static bool IsEncrypted(string text)
    {
        try
        {
            return JsonNode.Parse(text) is JsonObject o && (bool?)o["encrypted"] == true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Reads a backup, an unencrypted backup, or an old export.</summary>
    /// <exception cref="BackupPasswordException">Wrong password or tampered file.</exception>
    /// <exception cref="FormatException">Not a backup at all.</exception>
    public static BackupContents Read(string text, string? password)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            throw new FormatException("That file is not a LuciRift SSH backup.");
        }

        // The first export format: a bare array of servers without secrets.
        if (root is JsonArray)
        {
            var old = root.Deserialize<List<OldExport>>(Json.Options) ?? [];
            return new BackupContents(
                old.Where(o => !string.IsNullOrWhiteSpace(o.Host))
                   .Select(o => new BackupServer(o.Name, o.Host!, o.Port is > 0 and < 65536 ? o.Port : 22, o.Username, o.Auth, null, o.KeyPath, null, o.Group, o.Notes, null, null))
                   .ToList(),
                [],
                DateTimeOffset.Now,
                "export");
        }

        if (root is not JsonObject envelope || (string?)envelope["format"] != Format)
        {
            throw new FormatException("That file is not a LuciRift SSH backup.");
        }
        if ((int?)envelope["version"] is not { } version || version > Version)
        {
            throw new FormatException("This backup was made by a newer version of LuciRift SSH. Update the app to restore it.");
        }

        if ((bool?)envelope["encrypted"] != true)
        {
            return envelope["data"].Deserialize<BackupContents>(Json.Options)
                ?? throw new FormatException("The backup is empty.");
        }

        if (string.IsNullOrEmpty(password)) throw new BackupPasswordException();

        byte[] salt, nonce, tag, cipher;
        int iterations;
        try
        {
            salt = Convert.FromBase64String((string)envelope["salt"]!);
            nonce = Convert.FromBase64String((string)envelope["nonce"]!);
            tag = Convert.FromBase64String((string)envelope["tag"]!);
            cipher = Convert.FromBase64String((string)envelope["data"]!);
            iterations = (int?)envelope["iterations"] ?? Iterations;
        }
        catch (Exception error) when (error is FormatException or NullReferenceException or InvalidOperationException)
        {
            throw new FormatException("The backup file is damaged.");
        }

        var clear = new byte[cipher.Length];
        var key = DeriveKey(password, salt, iterations);
        try
        {
            using var aes = new AesGcm(key, tag.Length);
            aes.Decrypt(nonce, cipher, tag, clear, Associated);
            return JsonSerializer.Deserialize<BackupContents>(clear, Json.Options)
                ?? throw new FormatException("The backup is empty.");
        }
        catch (AuthenticationTagMismatchException)
        {
            throw new BackupPasswordException();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(clear);
        }
    }

    private static byte[] DeriveKey(string password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, Math.Clamp(iterations, 100_000, 10_000_000), HashAlgorithmName.SHA256, 32);

    private sealed record OldExport(string? Name, string? Host, int Port, string? Username, AuthMode Auth, string? KeyPath, string? Group, string? Notes);
}
