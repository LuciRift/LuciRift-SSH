using LuciRift.SSH.Design;
using LuciRift.SSH.Models;

namespace LuciRift.SSH.ViewModels;

/// <summary>One server in the list.</summary>
public sealed class ServerRow : Observable
{
    public ServerRow(ServerRecord record) => Record = record;

    public ServerRecord Record { get; private set; }

    public long Id => Record.Id;

    public string Title => Record.DisplayName;

    public string Initial => string.IsNullOrEmpty(Title) ? "?" : char.ToUpperInvariant(Title[0]).ToString();

    public string Address => Record.Address;

    public string Group => Record.Group ?? string.Empty;

    public string AuthLabel => Record.Auth switch
    {
        AuthMode.Key => "Key",
        AuthMode.KeyAndPassword => "Key + password",
        _ => Record.HasPassword ? "Password" : "Password · ask",
    };

    public string AuthTone => Record.Auth == AuthMode.Password && !Record.HasPassword ? "muted" : "accent";

    public string When => Humanise.Ago(Record.LastConnected);

    public string Stamp => Record.LastConnected is null ? "Never connected" : "Last connected " + Humanise.FullStamp(Record.LastConnected);

    public void Update(ServerRecord record)
    {
        Record = record;
        Raise(string.Empty);
    }

    /// <summary>Re-reads the relative time, for the once-a-minute tick.</summary>
    public void Tick()
    {
        Raise(nameof(When));
        Raise(nameof(Stamp));
    }

    public bool Matches(string filter, string tab)
    {
        var inTab = tab switch
        {
            "password" => Record.Auth is AuthMode.Password or AuthMode.KeyAndPassword,
            "key" => Record.Auth is AuthMode.Key or AuthMode.KeyAndPassword,
            "recent" => Record.LastConnected is not null,
            _ => true,
        };
        if (!inTab) return false;
        if (string.IsNullOrWhiteSpace(filter)) return true;
        var f = filter.Trim();
        return Title.Contains(f, StringComparison.OrdinalIgnoreCase)
            || Record.Host.Contains(f, StringComparison.OrdinalIgnoreCase)
            || Record.Username.Contains(f, StringComparison.OrdinalIgnoreCase)
            || Group.Contains(f, StringComparison.OrdinalIgnoreCase);
    }
}
