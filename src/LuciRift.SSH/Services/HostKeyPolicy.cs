using LuciRift.SSH.Models;

namespace LuciRift.SSH.Services;

/// <summary>What to do with a host key a server has just presented.</summary>
public enum HostKeyVerdict
{
    /// <summary>Seen and trusted before, unchanged.</summary>
    Trusted,

    /// <summary>Never seen for this host and port: ask.</summary>
    Unknown,

    /// <summary>A key of this type was trusted before and this one is
    /// different. Possibly a reinstall, possibly someone in the middle.</summary>
    Changed,
}

/// <summary>
/// Trust on first use, as OpenSSH does it.
/// </summary>
/// <remarks>
/// Pure, so it can be tested without a server: given what is stored for a
/// host and what it just presented, say what to do. A host that has
/// changed its key type entirely (for example RSA → ed25519) is treated as
/// unknown rather than changed, which is what OpenSSH does too: it is the
/// usual shape of an upgrade, and still asks before trusting.
/// </remarks>
public static class HostKeyPolicy
{
    public static HostKeyVerdict Judge(IEnumerable<KnownHost> stored, string keyType, string fingerprint)
    {
        var sameType = stored.FirstOrDefault(k => string.Equals(k.KeyType, keyType, StringComparison.Ordinal));
        if (sameType is null) return HostKeyVerdict.Unknown;
        return string.Equals(sameType.Fingerprint, Normalise(fingerprint), StringComparison.Ordinal)
            ? HostKeyVerdict.Trusted
            : HostKeyVerdict.Changed;
    }

    /// <summary>Strips an <c>SHA256:</c> prefix and base64 padding, so a
    /// fingerprint compares equal however it was written.</summary>
    public static string Normalise(string fingerprint)
    {
        var value = fingerprint.Trim();
        if (value.StartsWith("SHA256:", StringComparison.OrdinalIgnoreCase)) value = value[7..];
        return value.TrimEnd('=');
    }

    /// <summary>The fingerprint as a person compares it: <c>SHA256:…</c>.</summary>
    public static string Display(string fingerprint) => "SHA256:" + Normalise(fingerprint);
}
