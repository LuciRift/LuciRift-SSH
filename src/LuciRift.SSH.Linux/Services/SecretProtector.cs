using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace LuciRift.SSH.Services;

/// <summary>
/// Seals saved passwords and key passphrases to the current Linux user: the
/// Linux stand-in for the DPAPI version the Windows build uses.
/// </summary>
/// <remarks>
/// <para>
/// DPAPI works by keeping a master key that only the logged-in user can
/// open and encrypting each blob under it. This does the same: a random
/// 256-bit key lives in the desktop keyring (GNOME Keyring on Zorin, through
/// libsecret and the Secret Service), and every blob is AES-256-GCM under
/// it. Copying the database to another machine or account gets nobody a
/// password, and there is no master password to forget, because the keyring
/// is unlocked with the login.
/// </para>
/// <para>
/// Where there is no keyring at all (a desktop without a Secret Service),
/// the key is kept instead in a file in the data folder readable only by
/// this user. That is weaker, as anything running as the user can read it,
/// and the diagnostics log says so when it happens.
/// </para>
/// <para>
/// Each blob records which key sealed it, so a session that once fell back
/// to the file key does not lose the passwords sealed by the keyring key, or
/// the other way round. A key that is not found is only ever created, never
/// replaced: replacing it would make every saved password unreadable.
/// </para>
/// </remarks>
public static class SecretProtector
{
    private const byte Version = 1;
    private const byte FromKeyring = 1;
    private const byte FromFile = 2;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int Header = 2 + NonceSize + TagSize;

    private static readonly byte[] Associated = Encoding.UTF8.GetBytes("LuciRift.SSH/v1/secret");
    private static readonly Lazy<byte[]?> KeyringKey = new(LoadKeyringKey);
    private static readonly Lazy<byte[]?> FileKey = new(LoadFileKey);

    /// <summary>Where new secrets are sealed, for the Settings page.</summary>
    public static string Store => KeyringKey.Value is not null
        ? "the GNOME Keyring"
        : "a key file readable only by your user";

    /// <summary>Opens the keyring off the UI thread at startup, so the first
    /// save does not wait on it (or on an unlock prompt).</summary>
    public static void Warm() => _ = Task.Run(() => _ = KeyringKey.Value);

    public static byte[]? Protect(string? secret)
    {
        if (string.IsNullOrEmpty(secret)) return null;

        var source = FromKeyring;
        var key = KeyringKey.Value;
        if (key is null)
        {
            source = FromFile;
            key = FileKey.Value;
        }
        if (key is null) return null;

        var clear = Encoding.UTF8.GetBytes(secret);
        try
        {
            var blob = new byte[Header + clear.Length];
            blob[0] = Version;
            blob[1] = source;
            var nonce = blob.AsSpan(2, NonceSize);
            var tag = blob.AsSpan(2 + NonceSize, TagSize);
            RandomNumberGenerator.Fill(nonce);
            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(nonce, clear, blob.AsSpan(Header), tag, Associated);
            return blob;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clear);
        }
    }

    public static string? Unprotect(byte[]? blob)
    {
        if (blob is not { Length: > Header } || blob[0] != Version) return null;

        // Sealed on Windows with DPAPI and carried over in a copied database,
        // or damaged: treat it as not saved, and the person is asked.
        var key = blob[1] switch
        {
            FromKeyring => KeyringKey.Value,
            FromFile => FileKey.Value,
            _ => null,
        };
        if (key is null) return null;

        var clear = new byte[blob.Length - Header];
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(blob.AsSpan(2, NonceSize), blob.AsSpan(Header), blob.AsSpan(2 + NonceSize, TagSize), clear, Associated);
            return Encoding.UTF8.GetString(clear);
        }
        catch (CryptographicException)
        {
            return null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clear);
        }
    }

    // ---- The keyring ------------------------------------------------------

    private static byte[]? LoadKeyringKey()
    {
        try
        {
            var found = Keyring.Lookup(out var lookupError);
            if (lookupError is not null)
            {
                AppLog.Write("The keyring could not be opened (" + lookupError + "). Passwords are sealed with a key file instead.");
                return null;
            }
            if (found is not null) return Decode(found);

            var fresh = RandomNumberGenerator.GetBytes(32);
            if (!Keyring.Store(Convert.ToBase64String(fresh), out var storeError))
            {
                AppLog.Write("The keyring refused a new key (" + storeError + "). Passwords are sealed with a key file instead.");
                return null;
            }

            // Read it back, so a keyring that accepts and then forgets is
            // caught now rather than when every password has gone.
            var check = Keyring.Lookup(out _);
            if (check is null || Decode(check) is not { } stored || !stored.AsSpan().SequenceEqual(fresh))
            {
                AppLog.Write("The keyring did not keep the new key. Passwords are sealed with a key file instead.");
                return null;
            }
            AppLog.Write("Created the password key in the keyring.");
            return fresh;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            AppLog.Write("libsecret is not installed, so the keyring cannot be used. Passwords are sealed with a key file instead.");
            return null;
        }
    }

    private static byte[]? Decode(string text)
    {
        try
        {
            var key = Convert.FromBase64String(text);
            return key.Length == 32 ? key : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    // ---- The fallback file -------------------------------------------------

    private static byte[]? LoadFileKey()
    {
        var path = Path.Combine(AppPaths.Folder, "secret.key");
        try
        {
            if (File.Exists(path))
            {
                var existing = File.ReadAllBytes(path);
                return existing.Length == 32 ? existing : null;
            }

            var fresh = RandomNumberGenerator.GetBytes(32);
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(path, options))
            {
                stream.Write(fresh);
            }
            AppLog.Write("Created a password key file at " + path + ", readable only by you.");
            return fresh;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            AppLog.Write("No key for saving passwords: " + error.Message);
            return null;
        }
    }

    /// <summary>
    /// libsecret's synchronous password calls, by P/Invoke.
    /// </summary>
    /// <remarks>
    /// The usual entry points are C varargs, which P/Invoke cannot call, so
    /// this uses the <c>…v</c> forms that take a GHashTable of attributes.
    /// One item, found by two attributes; it shows in Passwords and Keys as
    /// "LuciRift SSH password key".
    /// </remarks>
    private static class Keyring
    {
        private const string Secret = "libsecret-1.so.0";
        private const string Glib = "libglib-2.0.so.0";
        private const string SchemaName = "com.lucirift.ssh.MasterKey";

        [DllImport(Secret)] private static extern IntPtr secret_schema_newv(string name, int flags, IntPtr attributeNamesAndTypes);
        [DllImport(Secret)] private static extern void secret_schema_unref(IntPtr schema);
        [DllImport(Secret)] private static extern IntPtr secret_password_lookupv_sync(IntPtr schema, IntPtr attributes, IntPtr cancellable, out IntPtr error);
        [DllImport(Secret)] private static extern int secret_password_storev_sync(IntPtr schema, IntPtr attributes, IntPtr collection, string label, string password, IntPtr cancellable, out IntPtr error);
        [DllImport(Secret)] private static extern void secret_password_free(IntPtr password);
        [DllImport(Glib)] private static extern IntPtr g_hash_table_new(IntPtr hash, IntPtr equal);
        [DllImport(Glib)] private static extern void g_hash_table_insert(IntPtr table, IntPtr key, IntPtr value);
        [DllImport(Glib)] private static extern void g_hash_table_unref(IntPtr table);
        [DllImport(Glib)] private static extern void g_error_free(IntPtr error);

        private static readonly (string Name, string Value)[] Attributes =
        [
            ("application", "lucirift-ssh"),
            ("purpose", "password-key"),
        ];

        public static string? Lookup(out string? error)
        {
            using var call = new Call();
            var result = secret_password_lookupv_sync(call.Schema, call.Values, IntPtr.Zero, out var gerror);
            error = TakeError(gerror);
            if (result == IntPtr.Zero) return null;
            try
            {
                return Marshal.PtrToStringUTF8(result);
            }
            finally
            {
                secret_password_free(result);
            }
        }

        public static bool Store(string value, out string? error)
        {
            using var call = new Call();
            var ok = secret_password_storev_sync(call.Schema, call.Values, IntPtr.Zero, "LuciRift SSH password key", value, IntPtr.Zero, out var gerror);
            error = TakeError(gerror);
            return ok != 0 && error is null;
        }

        private static string? TakeError(IntPtr gerror)
        {
            if (gerror == IntPtr.Zero) return null;
            // struct GError { GQuark domain; gint code; gchar *message; }
            var message = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(gerror, 8)) ?? "unknown error";
            g_error_free(gerror);
            return message;
        }

        /// <summary>The schema and the attribute table for one call, and the
        /// native strings behind them, freed together.</summary>
        private sealed class Call : IDisposable
        {
            private readonly List<IntPtr> _strings = [];
            private readonly IntPtr _names;

            public Call()
            {
                var glib = NativeLibrary.Load(Glib);
                var hash = NativeLibrary.GetExport(glib, "g_str_hash");
                var equal = NativeLibrary.GetExport(glib, "g_str_equal");

                // Name -> SECRET_SCHEMA_ATTRIBUTE_STRING (0) for the schema,
                // name -> value for the lookup.
                _names = g_hash_table_new(hash, equal);
                Values = g_hash_table_new(hash, equal);
                foreach (var (name, value) in Attributes)
                {
                    g_hash_table_insert(_names, Utf8(name), IntPtr.Zero);
                    g_hash_table_insert(Values, Utf8(name), Utf8(value));
                }
                Schema = secret_schema_newv(SchemaName, 0, _names);
            }

            public IntPtr Schema { get; }

            public IntPtr Values { get; }

            private IntPtr Utf8(string text)
            {
                var pointer = Marshal.StringToCoTaskMemUTF8(text);
                _strings.Add(pointer);
                return pointer;
            }

            public void Dispose()
            {
                if (Schema != IntPtr.Zero) secret_schema_unref(Schema);
                g_hash_table_unref(Values);
                g_hash_table_unref(_names);
                foreach (var pointer in _strings) Marshal.FreeCoTaskMem(pointer);
            }
        }
    }
}
