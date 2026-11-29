using System.Text;
using LuciRift.SSH.Models;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace LuciRift.SSH.Services;

/// <summary>The state of one session, for the status pill and the tab.</summary>
public enum SessionState
{
    Connecting,
    Connected,
    Disconnected,
    Failed,
}

/// <summary>
/// Asked on a background thread when a server presents a key that is not
/// trusted yet. Returns whether to trust it (and remember it).
/// </summary>
public delegate Task<bool> HostKeyPrompt(string host, int port, string keyType, string fingerprint, HostKeyVerdict verdict);

/// <summary>Opened secrets for one connection attempt; never stored.</summary>
public sealed record Credentials(string? Password, string? Passphrase);

/// <summary>
/// One interactive SSH session: an <see cref="SshClient"/> with an
/// <c>xterm-256color</c> shell, and an SFTP client on demand.
/// </summary>
/// <remarks>
/// <para>
/// Connecting happens on a thread-pool thread with the synchronous API. The
/// host key check is a synchronous event in SSH.NET, and asking the person
/// means waiting on the UI; doing that from a pool thread is a plain wait,
/// where doing it from inside an async continuation on the UI thread would
/// deadlock.
/// </para>
/// <para>
/// Output is raised as raw bytes, never decoded here: a UTF-8 character can
/// be split across two reads, and xterm.js decodes a byte stream correctly
/// where decoding chunk by chunk would mangle it.
/// </para>
/// </remarks>
public sealed class SshSession : IDisposable
{
    private readonly ServerRecord _server;
    private readonly Database _database;
    private readonly HostKeyPrompt _prompt;
    private readonly AppSettings _settings;
    private SshClient? _client;
    private ShellStream? _shell;
    private SftpClient? _sftp;
    private Credentials? _credentials;
    private Timer? _watchdog;
    private uint _cols = 120;
    private uint _rows = 32;
    private bool _disposed;

    public SshSession(ServerRecord server, Database database, AppSettings settings, HostKeyPrompt prompt)
    {
        _server = server;
        _database = database;
        _settings = settings;
        _prompt = prompt;
    }

    public ServerRecord Server => _server;

    public SessionState State { get; private set; } = SessionState.Disconnected;

    /// <summary>Bytes from the remote shell, on a background thread.</summary>
    public event Action<byte[]>? Output;

    /// <summary>Raised on a background thread whenever <see cref="State"/>
    /// changes; the string is a reason when there is one.</summary>
    public event Action<SessionState, string?>? StateChanged;

    public bool IsConnected => _client?.IsConnected == true && _shell is not null;

    private void SetState(SessionState state, string? reason = null)
    {
        State = state;
        StateChanged?.Invoke(state, reason);
    }

    /// <summary>Connects and opens a shell. Throws nothing: failures land in
    /// <see cref="StateChanged"/> with a reason a person can act on.</summary>
    public async Task ConnectAsync(Credentials credentials, CancellationToken cancel = default)
    {
        _credentials = credentials;
        SetState(SessionState.Connecting);
        WriteLocal($"\x1b[38;2;110;116;140mConnecting to {_server.Address}…\x1b[0m\r\n");
        try
        {
            await Task.Run(() =>
            {
                var client = new SshClient(BuildConnectionInfo(credentials));
                client.HostKeyReceived += OnHostKey;
                client.KeepAliveInterval = TimeSpan.FromSeconds(Math.Max(0, _settings.KeepAliveSeconds));
                client.ErrorOccurred += (_, e) => Drop("Connection error: " + e.Exception.Message);
                client.Connect();
                cancel.ThrowIfCancellationRequested();

                var modes = new Dictionary<TerminalModes, uint> { [TerminalModes.ECHO] = 1 };
                var shell = client.CreateShellStream("xterm-256color", _cols, _rows, 0, 0, 64 * 1024, modes);
                shell.DataReceived += (_, e) => Output?.Invoke(e.Data);
                shell.Closed += (_, _) => Drop("The server closed the session.");
                _client = client;
                _shell = shell;
            }, cancel);

            StartWatchdog();
            _database.TouchServer(_server.Id, DateTimeOffset.Now);
            _server.LastConnected = DateTimeOffset.Now;
            AppLog.Write($"Connected to {_server.Address}");
            SetState(SessionState.Connected);
        }
        catch (Exception error)
        {
            var reason = Explain(error);
            AppLog.Write($"Could not connect to {_server.Address}: {reason}");
            Cleanup();
            WriteLocal($"\r\n\x1b[38;2;248;113;113m{reason}\x1b[0m\r\n");
            SetState(SessionState.Failed, reason);
        }
    }

    /// <summary>
    /// Notices a connection that died without saying so.
    /// </summary>
    /// <remarks>
    /// A server that is killed, rebooted or drops off the network often
    /// closes nothing on its way out, and SSH.NET can sit on such a socket
    /// without raising anything. Every few seconds the socket is asked
    /// whether it is still there, so the tab turns to Disconnected and
    /// offers Reconnect instead of claiming to be connected.
    /// </remarks>
    private void StartWatchdog()
    {
        _watchdog?.Dispose();
        _watchdog = new Timer(_ =>
        {
            var client = _client;
            if (client is null || State != SessionState.Connected) return;
            bool alive;
            try
            {
                alive = client.IsConnected;
            }
            catch (Exception)
            {
                alive = false;
            }
            if (!alive) Drop("The connection to the server was lost.");
        }, null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
    }

    /// <summary>Reconnects with the same credentials as last time.</summary>
    public Task ReconnectAsync()
    {
        Cleanup();
        return ConnectAsync(_credentials ?? new Credentials(null, null));
    }

    /// <summary>Opens a fresh connection with the same details, for a quick
    /// "can this log in" check from the editor. Disposes itself.</summary>
    public static async Task<string?> TestAsync(ServerRecord server, Database database, AppSettings settings, Credentials credentials, HostKeyPrompt prompt)
    {
        using var session = new SshSession(server, database, settings, prompt);
        try
        {
            await Task.Run(() =>
            {
                using var client = new SshClient(session.BuildConnectionInfo(credentials));
                client.HostKeyReceived += session.OnHostKey;
                client.Connect();
                client.Disconnect();
            });
            return null;
        }
        catch (Exception error)
        {
            return Explain(error);
        }
    }

    internal ConnectionInfo BuildConnectionInfo(Credentials credentials)
    {
        var methods = new List<AuthenticationMethod>();

        if (_server.Auth is AuthMode.Key or AuthMode.KeyAndPassword && !string.IsNullOrWhiteSpace(_server.KeyPath))
        {
            var key = string.IsNullOrEmpty(credentials.Passphrase)
                ? new PrivateKeyFile(_server.KeyPath)
                : new PrivateKeyFile(_server.KeyPath, credentials.Passphrase);
            methods.Add(new PrivateKeyAuthenticationMethod(_server.Username, key));
        }

        if (_server.Auth is AuthMode.Password or AuthMode.KeyAndPassword && !string.IsNullOrEmpty(credentials.Password))
        {
            methods.Add(new PasswordAuthenticationMethod(_server.Username, credentials.Password));

            // Many servers only offer keyboard-interactive for passwords
            // (PAM). Answer every prompt with the same password, as PuTTY
            // and OpenSSH effectively do for the common one-prompt case.
            var interactive = new KeyboardInteractiveAuthenticationMethod(_server.Username);
            var password = credentials.Password;
            interactive.AuthenticationPrompt += (_, e) =>
            {
                foreach (var prompt in e.Prompts) prompt.Response = password;
            };
            methods.Add(interactive);
        }

        if (methods.Count == 0)
        {
            throw new InvalidOperationException(_server.Auth == AuthMode.Password
                ? "No password is saved for this server. Enter one to connect."
                : "No private key file is set for this server.");
        }

        return new ConnectionInfo(_server.Host, _server.Port, _server.Username, methods.ToArray())
        {
            Timeout = TimeSpan.FromSeconds(Math.Clamp(_settings.ConnectTimeoutSeconds, 3, 120)),
        };
    }

    private void OnHostKey(object? sender, HostKeyEventArgs e)
    {
        var fingerprint = HostKeyPolicy.Normalise(e.FingerPrintSHA256);
        var keyType = e.HostKeyName;
        var verdict = HostKeyPolicy.Judge(_database.FindKnownHosts(_server.Host, _server.Port), keyType, fingerprint);
        if (verdict == HostKeyVerdict.Trusted)
        {
            e.CanTrust = true;
            return;
        }

        // A plain wait: this runs on a pool thread inside Connect().
        var trust = _prompt(_server.Host, _server.Port, keyType, fingerprint, verdict).GetAwaiter().GetResult();
        if (trust)
        {
            _database.TrustHost(new KnownHost
            {
                Host = _server.Host,
                Port = _server.Port,
                KeyType = keyType,
                Fingerprint = fingerprint,
                FirstSeen = DateTimeOffset.Now,
            });
            AppLog.Write($"Trusted {keyType} key for {_server.Host}:{_server.Port} ({HostKeyPolicy.Display(fingerprint)})");
        }
        e.CanTrust = trust;
    }

    /// <summary>Keystrokes and pastes from the terminal, already encoded the
    /// way xterm.js produced them.</summary>
    public void Send(string data)
    {
        var shell = _shell;
        if (shell is null || string.IsNullOrEmpty(data)) return;
        try
        {
            var bytes = Encoding.UTF8.GetBytes(data);
            shell.Write(bytes, 0, bytes.Length);
            shell.Flush();
        }
        catch (Exception error)
        {
            Drop("Could not send: " + error.Message);
        }
    }

    public void Resize(int cols, int rows)
    {
        if (cols <= 0 || rows <= 0) return;
        _cols = (uint)cols;
        _rows = (uint)rows;
        try
        {
            _shell?.ChangeWindowSize(_cols, _rows, 0, 0);
        }
        catch (Exception)
        {
            // A resize that races a disconnect is not worth reporting.
        }
    }

    /// <summary>The SFTP client for this session, connected on first use
    /// with the same credentials as the shell.</summary>
    public async Task<SftpClient> GetSftpAsync()
    {
        if (_sftp is { IsConnected: true }) return _sftp;
        var credentials = _credentials ?? new Credentials(null, null);
        var sftp = await Task.Run(() =>
        {
            var client = new SftpClient(BuildConnectionInfo(credentials));
            client.HostKeyReceived += OnHostKey;
            client.Connect();
            return client;
        });
        _sftp?.Dispose();
        _sftp = sftp;
        return sftp;
    }

    public void Disconnect()
    {
        if (State == SessionState.Disconnected) return;
        Cleanup();
        WriteLocal("\r\n\x1b[38;2;110;116;140mDisconnected.\x1b[0m\r\n");
        AppLog.Write($"Disconnected from {_server.Address}");
        SetState(SessionState.Disconnected);
    }

    private void Drop(string reason)
    {
        if (_disposed || State is SessionState.Disconnected or SessionState.Failed) return;
        Cleanup();
        WriteLocal($"\r\n\x1b[38;2;110;116;140m{reason}\x1b[0m\r\n");
        AppLog.Write($"{_server.Address}: {reason}");
        SetState(SessionState.Disconnected, reason);
    }

    /// <summary>A line drawn by the app itself, not the server.</summary>
    private void WriteLocal(string text) => Output?.Invoke(Encoding.UTF8.GetBytes(text));

    /// <summary>
    /// Lets go of the connection.
    /// </summary>
    /// <remarks>
    /// The fields are cleared at once, and the disposing happens on a pool
    /// thread. Disposing an SshClient waits for its message listener to
    /// finish, and a dropped connection is reported from that very thread,
    /// so disposing inline from the error handler would wait on itself
    /// forever and the session would never say it was disconnected.
    /// </remarks>
    private void Cleanup()
    {
        _watchdog?.Dispose();
        _watchdog = null;
        var shell = _shell;
        var client = _client;
        var sftp = _sftp;
        _shell = null;
        _client = null;
        _sftp = null;
        if (shell is null && client is null && sftp is null) return;
        _ = Task.Run(() =>
        {
            try { shell?.Dispose(); } catch (Exception) { }
            try { sftp?.Dispose(); } catch (Exception) { }
            try
            {
                if (client?.IsConnected == true) client.Disconnect();
            }
            catch (Exception) { }
            try { client?.Dispose(); } catch (Exception) { }
        });
    }

    /// <summary>Turns SSH.NET's exceptions into a sentence a person can do
    /// something about.</summary>
    public static string Explain(Exception error) => error switch
    {
        SshAuthenticationException => "The server refused the login. Check the username, password or key.",
        SshConnectionException e when e.Message.Contains("host key", StringComparison.OrdinalIgnoreCase)
            => "Not connected: the server's host key was not trusted.",
        SshConnectionException e => "The connection failed: " + e.Message,
        SshOperationTimeoutException => "The server did not answer in time.",
        System.Net.Sockets.SocketException e => e.SocketErrorCode switch
        {
            System.Net.Sockets.SocketError.HostNotFound or System.Net.Sockets.SocketError.NoData
                => "That host name could not be found.",
            System.Net.Sockets.SocketError.ConnectionRefused => "The server refused the connection. Is SSH running on that port?",
            System.Net.Sockets.SocketError.TimedOut => "The server did not answer in time.",
            System.Net.Sockets.SocketError.NetworkUnreachable or System.Net.Sockets.SocketError.HostUnreachable
                => "The server cannot be reached from this network.",
            _ => "Network error: " + e.Message,
        },
        SshException e when e.Message.Contains("passphrase", StringComparison.OrdinalIgnoreCase)
            => "The key's passphrase is missing or wrong.",
        FileNotFoundException => "The private key file could not be found.",
        InvalidOperationException e => e.Message,
        OperationCanceledException => "Cancelled.",
        _ => error.Message,
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Cleanup();
    }
}
