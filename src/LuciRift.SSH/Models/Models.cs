namespace LuciRift.SSH.Models;

/// <summary>How a server is logged in to.</summary>
public enum AuthMode
{
    /// <summary>Password only (also offered as keyboard-interactive).</summary>
    Password = 0,

    /// <summary>A private key file, optionally with a passphrase.</summary>
    Key = 1,

    /// <summary>The key first, then the password if the key is refused.</summary>
    KeyAndPassword = 2,
}

/// <summary>
/// One saved server, as it is stored.
/// </summary>
/// <remarks>
/// The password and the key passphrase are never held here in clear: they
/// are DPAPI blobs, sealed to the current Windows user by
/// <see cref="Services.SecretProtector"/>, and only opened at the moment of
/// connecting.
/// </remarks>
public sealed class ServerRecord
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 22;
    public string Username { get; set; } = string.Empty;
    public AuthMode Auth { get; set; } = AuthMode.Password;
    public byte[]? PasswordBlob { get; set; }
    public string? KeyPath { get; set; }
    public byte[]? PassphraseBlob { get; set; }
    public string? Group { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset Created { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? LastConnected { get; set; }

    public bool HasPassword => PasswordBlob is { Length: > 0 };

    /// <summary>The name, or the address when no name was given.</summary>
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Host : Name;

    /// <summary><c>user@host:port</c>, with the port left off when it is 22.</summary>
    public string Address => Port == 22 ? $"{Username}@{Host}" : $"{Username}@{Host}:{Port}";

    public ServerRecord Clone() => (ServerRecord)MemberwiseClone();
}

/// <summary>A host key this machine has been told to trust.</summary>
public sealed class KnownHost
{
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 22;
    public string KeyType { get; set; } = string.Empty;

    /// <summary>The SHA-256 fingerprint, base64 without padding, the way
    /// OpenSSH prints it after <c>SHA256:</c>.</summary>
    public string Fingerprint { get; set; } = string.Empty;

    public DateTimeOffset FirstSeen { get; set; } = DateTimeOffset.Now;

    public string Endpoint => Port == 22 ? Host : $"[{Host}]:{Port}";
}

/// <summary>
/// Everything a person can change on the Settings page.
/// </summary>
/// <remarks>Stored as one JSON value in the settings table, so adding a
/// setting never needs a migration.</remarks>
public sealed class AppSettings
{
    public int FontSize { get; set; } = 14;
    public string CursorStyle { get; set; } = "bar";
    public bool CursorBlink { get; set; } = true;
    public int Scrollback { get; set; } = 10000;
    public bool CopyOnSelect { get; set; }
    public bool RightClickPaste { get; set; } = true;
    public bool ConfirmMultilinePaste { get; set; } = true;
    public int KeepAliveSeconds { get; set; } = 30;
    public int ConnectTimeoutSeconds { get; set; } = 15;
}
