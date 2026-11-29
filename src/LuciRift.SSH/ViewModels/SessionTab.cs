using LuciRift.SSH.Models;
using LuciRift.SSH.Services;

namespace LuciRift.SSH.ViewModels;

/// <summary>
/// One open session: the SSH connection, its tab, and its SFTP pane.
/// </summary>
/// <remarks>The terminal view for a tab is made once by the Sessions page
/// and kept for the tab's life, so switching tabs never reloads a terminal
/// or loses its scrollback.</remarks>
public sealed class SessionTab : Observable, IDisposable
{
    private readonly Action<Action> _onUi;
    private SessionState _state = SessionState.Connecting;
    private string _reason = string.Empty;
    private string _remoteTitle = string.Empty;
    private bool _sftpOpen;
    private bool _isSelected;

    public SessionTab(SshSession session, Credentials credentials, Action<Action> onUi)
    {
        Session = session;
        Credentials = credentials;
        _onUi = onUi;
        Sftp = new SftpViewModel(new SftpService(session), onUi);
        session.StateChanged += (state, reason) => _onUi(() =>
        {
            State = state;
            Reason = reason ?? string.Empty;
        });
        Disconnect = new Command(() => Session.Disconnect(), () => State is SessionState.Connected or SessionState.Connecting);
        Reconnect = new AsyncCommand(() => Session.ReconnectAsync(), () => State is SessionState.Disconnected or SessionState.Failed);
        ToggleSftp = new Command(() => SftpOpen = !SftpOpen, () => State == SessionState.Connected);
    }

    public SshSession Session { get; }

    public Credentials Credentials { get; }

    public ServerRecord Server => Session.Server;

    public SftpViewModel Sftp { get; }

    public Command Disconnect { get; }

    public AsyncCommand Reconnect { get; }

    public Command ToggleSftp { get; }

    public string Title => Server.DisplayName;

    public string Initial => string.IsNullOrEmpty(Title) ? "?" : char.ToUpperInvariant(Title[0]).ToString();

    public string Address => Server.Address;

    public SessionState State
    {
        get => _state;
        private set
        {
            if (!Set(ref _state, value)) return;
            Raise(nameof(StateLabel));
            Raise(nameof(IsConnected));
            Raise(nameof(IsDown));
            Raise(nameof(Tone));
            Disconnect.Refresh();
            Reconnect.Refresh();
            ToggleSftp.Refresh();
            if (value != SessionState.Connected) SftpOpen = false;
            Changed?.Invoke();
        }
    }

    /// <summary>Raised when the state changes, for the shell's summary.</summary>
    public event Action? Changed;

    public string Reason
    {
        get => _reason;
        private set => Set(ref _reason, value);
    }

    public bool IsConnected => State == SessionState.Connected;

    public bool IsDown => State is SessionState.Disconnected or SessionState.Failed;

    public string StateLabel => State switch
    {
        SessionState.Connecting => "Connecting",
        SessionState.Connected => "Connected",
        SessionState.Failed => "Failed",
        _ => "Disconnected",
    };

    public string Tone => State switch
    {
        SessionState.Connected => "ok",
        SessionState.Connecting => "warn",
        SessionState.Failed => "bad",
        _ => "muted",
    };

    /// <summary>What the remote shell has set as its title, if anything.</summary>
    public string RemoteTitle
    {
        get => _remoteTitle;
        set => Set(ref _remoteTitle, value);
    }

    public bool SftpOpen
    {
        get => _sftpOpen;
        set
        {
            if (!Set(ref _sftpOpen, value)) return;
            if (value) _ = Sftp.OpenAsync();
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value);
    }

    public void Dispose() => Session.Dispose();
}
