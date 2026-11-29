using System.Collections.ObjectModel;
using LuciRift.SSH.Models;
using LuciRift.SSH.Services;

namespace LuciRift.SSH.ViewModels;

/// <summary>The open sessions, as tabs, and which one is in front.</summary>
public sealed class SessionsViewModel : Observable
{
    private readonly Database _database;
    private readonly Func<AppSettings> _settings;
    private readonly IDialogs _dialogs;
    private readonly Action<Action> _onUi;
    private SessionTab? _selected;

    public SessionsViewModel(Database database, Func<AppSettings> settings, IDialogs dialogs, Action<Action> onUi)
    {
        _database = database;
        _settings = settings;
        _dialogs = dialogs;
        _onUi = onUi;
    }

    public ObservableCollection<SessionTab> Tabs { get; } = [];

    /// <summary>Raised when a tab is added, for the page to build its terminal.</summary>
    public event Action<SessionTab>? Opened;

    /// <summary>Raised when a tab is closed, for the page to drop its terminal.</summary>
    public event Action<SessionTab>? Closed;

    /// <summary>Raised whenever the summary might have changed.</summary>
    public event Action? Changed;

    /// <summary>Raised when a session connects, so its server's "last
    /// connected" can move.</summary>
    public event Action<long>? Connected;

    public SessionTab? Selected
    {
        get => _selected;
        set
        {
            var old = _selected;
            if (!Set(ref _selected, value)) return;
            if (old is not null) old.IsSelected = false;
            if (value is not null) value.IsSelected = true;
            Raise(nameof(HasSelection));
            Changed?.Invoke();
        }
    }

    public bool HasSelection => _selected is not null;

    public int Count => Tabs.Count;

    public int ConnectedCount => Tabs.Count(t => t.IsConnected);

    public bool HasAny => Tabs.Count > 0;

    public SessionTab Open(ServerRecord server, Credentials credentials)
    {
        var session = new SshSession(server, _database, _settings(), _dialogs.ConfirmHostKeyAsync);
        var tab = new SessionTab(session, credentials, _onUi);
        tab.Changed += () =>
        {
            if (tab.IsConnected) Connected?.Invoke(server.Id);
            Raise(nameof(ConnectedCount));
            Changed?.Invoke();
        };
        Tabs.Add(tab);
        Raise(nameof(Count));
        Raise(nameof(HasAny));
        Opened?.Invoke(tab);
        Selected = tab;
        return tab;
    }

    /// <summary>Starts connecting once the terminal is ready to show output,
    /// so the first lines from the server are never lost.</summary>
    public static Task StartAsync(SessionTab tab) => tab.Session.ConnectAsync(tab.Credentials);

    public async Task CloseAsync(SessionTab tab)
    {
        if (tab.IsConnected)
        {
            var sure = await _dialogs.ConfirmAsync(
                "Close " + tab.Title + "?",
                "The session is still connected. Closing the tab ends it, and anything running in the foreground on the server stops.",
                "Close session",
                danger: true);
            if (!sure) return;
        }

        var index = Tabs.IndexOf(tab);
        Tabs.Remove(tab);
        Closed?.Invoke(tab);
        _ = Task.Run(tab.Dispose);
        if (Selected == tab) Selected = Tabs.Count == 0 ? null : Tabs[Math.Clamp(index, 0, Tabs.Count - 1)];
        Raise(nameof(Count));
        Raise(nameof(HasAny));
        Raise(nameof(ConnectedCount));
        Changed?.Invoke();
    }

    public void DisposeAll()
    {
        foreach (var tab in Tabs) tab.Dispose();
    }
}
