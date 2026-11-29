using System.Collections.ObjectModel;
using LuciRift.SSH.Design;
using LuciRift.SSH.Models;
using LuciRift.SSH.Services;

namespace LuciRift.SSH.ViewModels;

/// <summary>One trusted host key in the table.</summary>
public sealed class KnownHostRow
{
    public KnownHostRow(KnownHost key) => Key = key;

    public KnownHost Key { get; }

    public string Endpoint => Key.Port == 22 ? Key.Host : $"{Key.Host}:{Key.Port}";

    public string KeyType => Key.KeyType;

    public string Fingerprint => HostKeyPolicy.Display(Key.Fingerprint);

    public string FirstSeen => Humanise.FullStamp(Key.FirstSeen);

    public string Initial => string.IsNullOrEmpty(Key.Host) ? "?" : char.ToUpperInvariant(Key.Host[0]).ToString();
}

/// <summary>The host keys this PC trusts, with a way to forget one.</summary>
public sealed class KnownHostsViewModel : Observable
{
    private readonly Database _database;
    private readonly IDialogs _dialogs;

    public KnownHostsViewModel(Database database, IDialogs dialogs)
    {
        _database = database;
        _dialogs = dialogs;
        Refresh = new Command(Load);
    }

    public ObservableCollection<KnownHostRow> Rows { get; } = [];

    public Command Refresh { get; }

    public int Total => Rows.Count;

    public int HostCount => Rows.Select(r => (r.Key.Host, r.Key.Port)).Distinct().Count();

    public string NewestLabel => Rows.Count == 0 ? "-" : Humanise.Ago(Rows.Max(r => r.Key.FirstSeen));

    public bool ShowEmpty => Rows.Count == 0;

    public void Load()
    {
        Rows.Clear();
        foreach (var key in _database.LoadKnownHosts()) Rows.Add(new KnownHostRow(key));
        Raise(nameof(Total));
        Raise(nameof(HostCount));
        Raise(nameof(NewestLabel));
        Raise(nameof(ShowEmpty));
    }

    public async Task ForgetAsync(KnownHostRow row)
    {
        var sure = await _dialogs.ConfirmAsync(
            "Forget this host key?",
            $"The next connection to {row.Endpoint} will show its fingerprint and ask again before trusting it.",
            "Forget",
            danger: true);
        if (!sure) return;
        _database.ForgetHost(row.Key.Host, row.Key.Port, row.Key.KeyType);
        AppLog.Write($"Forgot {row.KeyType} key for {row.Endpoint}");
        Load();
    }
}
