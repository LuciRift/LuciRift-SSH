using LuciRift.SSH.Services;

namespace LuciRift.SSH.ViewModels;

/// <summary>
/// The whole app: one database, and the four places on the rail.
/// </summary>
/// <remarks>
/// Built by the window and handed to each page. No container: there are
/// five objects and one way to make each.
/// </remarks>
public sealed class ShellViewModel : Observable
{
    public ShellViewModel(Action<Action> onUi, IDialogs dialogs, Database? database = null)
    {
        Database = database ?? new Database(AppPaths.Database);
        Settings = new SettingsViewModel(Database);
        Servers = new ServersViewModel(Database, () => Settings.Current, dialogs);
        Sessions = new SessionsViewModel(Database, () => Settings.Current, dialogs, onUi);
        KnownHosts = new KnownHostsViewModel(Database, dialogs);

        Servers.CountChanged += RaiseSummary;
        Sessions.Changed += RaiseSummary;
        Sessions.Connected += id =>
        {
            Servers.Touched(id);
            KnownHosts.Load();
        };
        Servers.ConnectRequested += (server, credentials) => ConnectRequested?.Invoke(Sessions.Open(server, credentials));

        Servers.Load();
        KnownHosts.Load();
    }

    public Database Database { get; }

    public SettingsViewModel Settings { get; }

    public ServersViewModel Servers { get; }

    public SessionsViewModel Sessions { get; }

    public KnownHostsViewModel KnownHosts { get; }

    /// <summary>Raised when a new session tab opens, so the window can bring
    /// the Sessions page forward.</summary>
    public event Action<SessionTab>? ConnectRequested;

    /// <summary>Beside the app name in the title bar: the session in front,
    /// or how many servers are saved.</summary>
    public string Subtitle => Sessions.Selected is { } tab
        ? tab.Title
        : Servers.Total == 1 ? "1 server saved" : $"{Servers.Total} servers saved";

    public string Connection
    {
        get
        {
            var total = Sessions.Count;
            var live = Sessions.ConnectedCount;
            if (total == 0) return "No sessions";
            if (live == 0)
            {
                return Sessions.Tabs.Any(t => t.State == SessionState.Connecting) ? "Connecting…" : "Not connected";
            }
            if (live == total) return live == 1 ? "Connected · 1 session" : $"Connected · {live} sessions";
            return $"{live} of {total} connected";
        }
    }

    public bool Live => Sessions.ConnectedCount > 0;

    private void RaiseSummary()
    {
        Raise(nameof(Subtitle));
        Raise(nameof(Connection));
        Raise(nameof(Live));
    }

    public void Dispose() => Sessions.DisposeAll();
}
