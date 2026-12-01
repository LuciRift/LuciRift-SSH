using System.Collections.ObjectModel;
using LuciRift.SSH.Models;
using LuciRift.SSH.Services;

namespace LuciRift.SSH.ViewModels;

/// <summary>
/// The saved-server list beside the editor for the chosen one.
/// </summary>
/// <remarks>
/// <para>
/// The editor works on loose fields rather than the record itself, so typing
/// in it changes nothing until Save, and choosing another server throws an
/// unsaved edit away the way closing a form would.
/// </para>
/// <para>
/// A saved password is never read back into the editor. The password box is
/// for a new one; left empty, the saved one is kept. That way the clear
/// text exists only while somebody is typing it and at the moment of
/// connecting.
/// </para>
/// </remarks>
public sealed class ServersViewModel : Observable
{
    private readonly Database _database;
    private readonly Func<AppSettings> _settings;
    private readonly IDialogs _dialogs;
    private readonly List<ServerRow> _all = [];
    private string _filter = string.Empty;
    private string _tab = "all";
    private ServerRow? _selected;
    private bool _editing;
    private bool _isNew;
    private string _problem = string.Empty;
    private string _testResult = string.Empty;
    private bool _testOk;

    private string _name = string.Empty;
    private string _host = string.Empty;
    private string _port = "22";
    private string _username = string.Empty;
    private int _authIndex;
    private string _password = string.Empty;
    private bool _savePassword = true;
    private bool _hasSavedPassword;
    private string _keyPath = string.Empty;
    private string _passphrase = string.Empty;
    private bool _hasSavedPassphrase;
    private string _group = string.Empty;
    private string _notes = string.Empty;

    public ServersViewModel(Database database, Func<AppSettings> settings, IDialogs dialogs)
    {
        _database = database;
        _settings = settings;
        _dialogs = dialogs;
        New = new Command(StartNew);
        Save = new AsyncCommand(() => SaveAsync(), () => Editing);
        Delete = new AsyncCommand(DeleteAsync, () => Editing && !IsNew);
        Connect = new AsyncCommand(ConnectAsync, () => Editing);
        Test = new AsyncCommand(TestAsync, () => Editing);
        ForgetPassword = new Command(() =>
        {
            HasSavedPassword = false;
            Password = string.Empty;
        });
    }

    /// <summary>Raised when a session should open for a server.</summary>
    public event Action<ServerRecord, Credentials>? ConnectRequested;

    /// <summary>Raised when the list changes size, for the title bar.</summary>
    public event Action? CountChanged;

    public ObservableCollection<ServerRow> Visible { get; } = [];

    public Command New { get; }
    public AsyncCommand Save { get; }
    public AsyncCommand Delete { get; }
    public AsyncCommand Connect { get; }
    public AsyncCommand Test { get; }
    public Command ForgetPassword { get; }

    public int Total => _all.Count;

    public bool ShowEmpty => Visible.Count == 0;

    public string EmptyTitle => _all.Count == 0 ? "No servers yet" : "Nothing matches";

    public string EmptyMessage => _all.Count == 0
        ? OperatingSystem.IsWindows()
            ? "Add the first one with New server. Its details and password stay on this PC, sealed to your Windows account."
            : "Add the first one with New server. Its details and password stay on this computer, sealed with your login keyring."
        : "Nothing in this list matches. Try another word, or another tab.";

    public string Filter
    {
        get => _filter;
        set
        {
            if (Set(ref _filter, value)) Apply();
        }
    }

    public string Tab
    {
        get => _tab;
        set
        {
            if (Set(ref _tab, value)) Apply();
        }
    }

    public ServerRow? Selected
    {
        get => _selected;
        set
        {
            if (!Set(ref _selected, value)) return;
            if (value is not null) Edit(value.Record);
        }
    }

    // ---- Editor state ----------------------------------------------------

    public bool Editing
    {
        get => _editing;
        private set
        {
            if (Set(ref _editing, value)) RefreshCommands();
        }
    }

    public bool IsNew
    {
        get => _isNew;
        private set
        {
            if (!Set(ref _isNew, value)) return;
            Raise(nameof(EditorEyebrow));
            RefreshCommands();
        }
    }

    public string EditorEyebrow => IsNew ? "NEW SERVER" : "SERVER";

    public string EditorTitle => string.IsNullOrWhiteSpace(Name) ? (string.IsNullOrWhiteSpace(Host) ? "Untitled server" : Host) : Name;

    public string EditorInitial => string.IsNullOrEmpty(EditorTitle) ? "?" : char.ToUpperInvariant(EditorTitle[0]).ToString();

    public string EditorAddress
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Host)) return "Fill in the address to connect";
            var user = string.IsNullOrWhiteSpace(Username) ? "user" : Username.Trim();
            return Port.Trim() is "" or "22" ? $"{user}@{Host.Trim()}" : $"{user}@{Host.Trim()}:{Port.Trim()}";
        }
    }

    public string Problem
    {
        get => _problem;
        private set
        {
            if (Set(ref _problem, value)) Raise(nameof(HasProblem));
        }
    }

    public bool HasProblem => !string.IsNullOrEmpty(Problem);

    public string TestResult
    {
        get => _testResult;
        private set
        {
            if (Set(ref _testResult, value)) Raise(nameof(HasTestResult));
        }
    }

    public bool HasTestResult => !string.IsNullOrEmpty(TestResult);

    public bool TestOk
    {
        get => _testOk;
        private set => Set(ref _testOk, value);
    }

    public string Name
    {
        get => _name;
        set
        {
            if (Set(ref _name, value)) RaiseHeader();
        }
    }

    public string Host
    {
        get => _host;
        set
        {
            if (Set(ref _host, value)) RaiseHeader();
        }
    }

    public string Port
    {
        get => _port;
        set
        {
            if (Set(ref _port, value)) RaiseHeader();
        }
    }

    public string Username
    {
        get => _username;
        set
        {
            if (Set(ref _username, value)) RaiseHeader();
        }
    }

    /// <summary>0 password, 1 key, 2 key then password: the segment index.</summary>
    public int AuthIndex
    {
        get => _authIndex;
        set
        {
            if (!Set(ref _authIndex, value)) return;
            Raise(nameof(UsesPassword));
            Raise(nameof(UsesKey));
        }
    }

    public bool UsesPassword => AuthIndex is 0 or 2;

    public bool UsesKey => AuthIndex is 1 or 2;

    public string Password
    {
        get => _password;
        set => Set(ref _password, value);
    }

    public bool SavePassword
    {
        get => _savePassword;
        set => Set(ref _savePassword, value);
    }

    public bool HasSavedPassword
    {
        get => _hasSavedPassword;
        private set
        {
            if (!Set(ref _hasSavedPassword, value)) return;
            Raise(nameof(PasswordPlaceholder));
        }
    }

    public string PasswordPlaceholder => HasSavedPassword ? "Saved · type to replace it" : "Password";

    public string KeyPath
    {
        get => _keyPath;
        set => Set(ref _keyPath, value);
    }

    public string Passphrase
    {
        get => _passphrase;
        set => Set(ref _passphrase, value);
    }

    public string PassphrasePlaceholder => _hasSavedPassphrase ? "Saved · type to replace it" : "Passphrase, if the key has one";

    public string Group
    {
        get => _group;
        set => Set(ref _group, value);
    }

    public string Notes
    {
        get => _notes;
        set => Set(ref _notes, value);
    }

    private void RaiseHeader()
    {
        Raise(nameof(EditorTitle));
        Raise(nameof(EditorInitial));
        Raise(nameof(EditorAddress));
    }

    private void RefreshCommands()
    {
        Save.Refresh();
        Delete.Refresh();
        Connect.Refresh();
        Test.Refresh();
    }

    // ---- Loading and filtering ------------------------------------------

    public void Load()
    {
        _all.Clear();
        foreach (var record in _database.LoadServers()) _all.Add(new ServerRow(record));
        Apply();
        CountChanged?.Invoke();
    }

    private void Apply()
    {
        var keep = _selected;
        var rows = _all.Where(r => r.Matches(_filter, _tab));
        if (_tab == "recent") rows = rows.OrderByDescending(r => r.Record.LastConnected);
        var list = rows.ToList();

        Visible.Clear();
        foreach (var row in list) Visible.Add(row);

        // Keep the selection if it is still in view; the editor stays open
        // either way, so a filter never throws away an unsaved edit.
        if (keep is not null && !list.Contains(keep))
        {
            _selected = null;
            Raise(nameof(Selected));
        }
        else if (keep is not null)
        {
            Raise(nameof(Selected));
        }

        Raise(nameof(ShowEmpty));
        Raise(nameof(EmptyTitle));
        Raise(nameof(EmptyMessage));
        Raise(nameof(Total));
    }

    public void Tick()
    {
        foreach (var row in _all) row.Tick();
    }

    /// <summary>Called after a session connects, so "last connected" moves.</summary>
    public void Touched(long id)
    {
        var row = _all.FirstOrDefault(r => r.Id == id);
        if (row is null) return;
        row.Record.LastConnected = DateTimeOffset.Now;
        row.Tick();
        if (_tab == "recent") Apply();
    }

    // ---- Editing ----------------------------------------------------------

    private void StartNew()
    {
        _selected = null;
        Raise(nameof(Selected));
        IsNew = true;
        Name = string.Empty;
        Host = string.Empty;
        Port = "22";
        Username = string.Empty;
        AuthIndex = 0;
        Password = string.Empty;
        SavePassword = true;
        HasSavedPassword = false;
        KeyPath = string.Empty;
        Passphrase = string.Empty;
        _hasSavedPassphrase = false;
        Raise(nameof(PassphrasePlaceholder));
        Group = string.Empty;
        Notes = string.Empty;
        Problem = string.Empty;
        TestResult = string.Empty;
        Editing = true;
    }

    private void Edit(ServerRecord record)
    {
        IsNew = false;
        Name = record.Name;
        Host = record.Host;
        Port = record.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Username = record.Username;
        AuthIndex = (int)record.Auth;
        Password = string.Empty;
        HasSavedPassword = record.HasPassword;
        SavePassword = record.HasPassword || record.Auth == AuthMode.Key;
        KeyPath = record.KeyPath ?? string.Empty;
        Passphrase = string.Empty;
        _hasSavedPassphrase = record.PassphraseBlob is { Length: > 0 };
        Raise(nameof(PassphrasePlaceholder));
        Group = record.Group ?? string.Empty;
        Notes = record.Notes ?? string.Empty;
        Problem = string.Empty;
        TestResult = string.Empty;
        Editing = true;
    }

    /// <summary>Checks the fields and returns a record built from them, or
    /// null with <see cref="Problem"/> set.</summary>
    private ServerRecord? Build()
    {
        var host = Host.Trim();
        if (host.Length == 0)
        {
            Problem = "Enter the server's IP address or host name.";
            return null;
        }
        if (host.Contains(' ') || host.Contains('@'))
        {
            Problem = "The host should be just an address, like 192.168.1.20 or server.example.com. Put the user name in Username.";
            return null;
        }
        if (!int.TryParse(Port.Trim(), out var port) || port is < 1 or > 65535)
        {
            Problem = "The port must be a number from 1 to 65535. SSH is usually 22.";
            return null;
        }
        if (string.IsNullOrWhiteSpace(Username))
        {
            Problem = "Enter the user name to log in as.";
            return null;
        }
        if (UsesKey && string.IsNullOrWhiteSpace(KeyPath))
        {
            Problem = "Choose the private key file, or switch to password login.";
            return null;
        }
        if (UsesKey && !File.Exists(KeyPath.Trim()))
        {
            Problem = "That private key file does not exist.";
            return null;
        }

        var existing = _selected?.Record;
        var record = existing?.Clone() ?? new ServerRecord();
        record.Name = Name.Trim();
        record.Host = host;
        record.Port = port;
        record.Username = Username.Trim();
        record.Auth = (AuthMode)AuthIndex;
        record.KeyPath = UsesKey ? KeyPath.Trim() : null;
        record.Group = Group;
        record.Notes = Notes;

        // Password: a newly typed one replaces the saved one if Save
        // password is on; with it off, nothing is kept.
        if (!UsesPassword || !SavePassword)
        {
            record.PasswordBlob = null;
        }
        else if (Password.Length > 0)
        {
            record.PasswordBlob = SecretProtector.Protect(Password);
        }
        else if (!HasSavedPassword)
        {
            record.PasswordBlob = null;
        }

        if (!UsesKey)
        {
            record.PassphraseBlob = null;
        }
        else if (Passphrase.Length > 0)
        {
            record.PassphraseBlob = SavePassword ? SecretProtector.Protect(Passphrase) : null;
        }

        Problem = string.Empty;
        return record;
    }

    private async Task<ServerRecord?> SaveAsync()
    {
        var record = Build();
        if (record is null) return null;
        try
        {
            await Task.Run(() => _database.SaveServer(record));
        }
        catch (Exception error)
        {
            Problem = "Could not save: " + error.Message;
            return null;
        }

        var row = _all.FirstOrDefault(r => r.Id == record.Id);
        if (row is null)
        {
            row = new ServerRow(record);
            _all.Add(row);
            _all.Sort((a, b) => string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase));
            CountChanged?.Invoke();
        }
        else
        {
            row.Update(record);
        }

        Apply();
        _selected = row;
        Raise(nameof(Selected));
        Edit(record);
        AppLog.Write($"Saved {record.Address}");
        return record;
    }

    private async Task DeleteAsync()
    {
        var row = _selected;
        if (row is null) return;
        var sure = await _dialogs.ConfirmAsync(
            "Delete " + row.Title + "?",
            "Its details and saved password are removed from this PC. Open sessions to it stay open.",
            "Delete",
            danger: true);
        if (!sure) return;

        await Task.Run(() => _database.DeleteServer(row.Id));
        _all.Remove(row);
        _selected = null;
        Raise(nameof(Selected));
        Editing = false;
        Apply();
        CountChanged?.Invoke();
        AppLog.Write($"Deleted {row.Address}");
    }

    /// <summary>
    /// The password to use for a server, asking when nothing is saved.
    /// </summary>
    public async Task<Credentials?> ResolveCredentialsAsync(ServerRecord record, string? typedPassword = null, string? typedPassphrase = null)
    {
        string? password = null;
        if (record.Auth is AuthMode.Password or AuthMode.KeyAndPassword)
        {
            password = !string.IsNullOrEmpty(typedPassword) ? typedPassword : SecretProtector.Unprotect(record.PasswordBlob);
            if (string.IsNullOrEmpty(password) && record.Auth == AuthMode.Password)
            {
                var answer = await _dialogs.AskPasswordAsync(record, null);
                if (answer is null) return null;
                password = answer.Password;
                if (answer.Remember)
                {
                    record.PasswordBlob = SecretProtector.Protect(password);
                    await Task.Run(() => _database.SaveServer(record));
                    var row = _all.FirstOrDefault(r => r.Id == record.Id);
                    row?.Update(record);
                    if (_selected?.Id == record.Id) HasSavedPassword = true;
                }
            }
        }

        string? passphrase = null;
        if (record.Auth is AuthMode.Key or AuthMode.KeyAndPassword)
        {
            passphrase = !string.IsNullOrEmpty(typedPassphrase) ? typedPassphrase : SecretProtector.Unprotect(record.PassphraseBlob);
        }

        return new Credentials(password, passphrase);
    }

    private async Task ConnectAsync()
    {
        // Saving first means the session, the list and the database all
        // agree on what was connected to.
        var typed = Password;
        var typedPassphrase = Passphrase;
        var record = await SaveAsync();
        if (record is null) return;
        var credentials = await ResolveCredentialsAsync(record, typed, typedPassphrase);
        if (credentials is null) return;
        ConnectRequested?.Invoke(record, credentials);
    }

    /// <summary>Connects a server from its row, without opening the editor.</summary>
    public async Task ConnectRowAsync(ServerRow row)
    {
        var credentials = await ResolveCredentialsAsync(row.Record);
        if (credentials is null) return;
        ConnectRequested?.Invoke(row.Record, credentials);
    }

    private async Task TestAsync()
    {
        TestResult = string.Empty;
        var typed = Password;
        var typedPassphrase = Passphrase;
        var record = Build();
        if (record is null) return;
        var credentials = await ResolveCredentialsAsync(record, typed, typedPassphrase);
        if (credentials is null) return;

        TestResult = "Testing…";
        TestOk = true;
        var problem = await SshSession.TestAsync(record, _database, _settings(), credentials, _dialogs.ConfirmHostKeyAsync);
        TestOk = problem is null;
        TestResult = problem ?? "Logged in successfully.";
    }

    // ---- Backup and restore ----------------------------------------------

    /// <summary>
    /// Everything needed to rebuild the server list elsewhere, with saved
    /// passwords opened so the backup can carry them.
    /// </summary>
    /// <remarks>The result holds clear-text secrets; it is only ever handed
    /// straight to <see cref="ServerBackup.Write"/>, which encrypts them or
    /// leaves them out.</remarks>
    public BackupContents CreateBackup(string appVersion) => new(
        _all.Select(r => r.Record).Select(s => new BackupServer(
            s.Name, s.Host, s.Port, s.Username, s.Auth,
            SecretProtector.Unprotect(s.PasswordBlob),
            s.KeyPath,
            SecretProtector.Unprotect(s.PassphraseBlob),
            s.Group, s.Notes, s.Created, s.LastConnected)).ToList(),
        _database.LoadKnownHosts(),
        DateTimeOffset.Now,
        appVersion);

    /// <summary>
    /// Puts a backup back: servers that already exist (same host, port and
    /// user) are brought up to date, the rest are added, and trusted host
    /// keys this PC does not have yet are trusted again.
    /// </summary>
    /// <remarks>A key this PC already trusts is kept even if the backup has
    /// a different one: the newer trust decision wins, and a changed key
    /// still warns on the next connection.</remarks>
    public RestoreResult Restore(BackupContents backup)
    {
        int added = 0, updated = 0, passwords = 0, hosts = 0;
        foreach (var item in backup.Servers)
        {
            if (string.IsNullOrWhiteSpace(item.Host)) continue;
            var port = item.Port is > 0 and < 65536 ? item.Port : 22;
            var existing = _all.FirstOrDefault(r =>
                string.Equals(r.Record.Host, item.Host, StringComparison.OrdinalIgnoreCase)
                && r.Record.Port == port
                && string.Equals(r.Record.Username, item.Username ?? string.Empty, StringComparison.Ordinal))?.Record.Clone();

            var record = existing ?? new ServerRecord { Created = item.Created ?? DateTimeOffset.Now };
            record.Name = item.Name ?? string.Empty;
            record.Host = item.Host.Trim();
            record.Port = port;
            record.Username = item.Username ?? string.Empty;
            record.Auth = item.Auth;
            record.KeyPath = item.KeyPath;
            record.Group = item.Group;
            record.Notes = item.Notes;
            record.LastConnected ??= item.LastConnected;
            if (!string.IsNullOrEmpty(item.Password))
            {
                record.PasswordBlob = SecretProtector.Protect(item.Password);
                passwords++;
            }
            if (!string.IsNullOrEmpty(item.Passphrase)) record.PassphraseBlob = SecretProtector.Protect(item.Passphrase);

            _database.SaveServer(record);
            if (existing is null) added++;
            else updated++;
        }

        var known = _database.LoadKnownHosts();
        foreach (var key in backup.KnownHosts)
        {
            var have = known.Any(k => string.Equals(k.Host, key.Host, StringComparison.OrdinalIgnoreCase) && k.Port == key.Port && k.KeyType == key.KeyType);
            if (have || string.IsNullOrEmpty(key.Fingerprint)) continue;
            _database.TrustHost(key);
            hosts++;
        }

        var selected = _selected?.Id;
        Load();
        if (selected is { } id && _all.FirstOrDefault(r => r.Id == id) is { } row) Selected = row;
        AppLog.Write($"Restored a backup: {added} added, {updated} updated, {passwords} passwords, {hosts} host keys");
        return new RestoreResult(added, updated, passwords, hosts);
    }
}

/// <summary>What a restore changed, for the message afterwards.</summary>
public sealed record RestoreResult(int Added, int Updated, int Passwords, int HostKeys);
