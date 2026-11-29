using System.Reflection;
using LuciRift.SSH.Models;
using LuciRift.SSH.Services;

namespace LuciRift.SSH.ViewModels;

/// <summary>
/// The Settings page: terminal look and feel, connection timing, data.
/// </summary>
/// <remarks>Every change is saved straight away and pushed to the open
/// terminals, so there is no Apply button to forget.</remarks>
public sealed class SettingsViewModel : Observable
{
    private readonly Database _database;

    public SettingsViewModel(Database database)
    {
        _database = database;
        Current = database.LoadSettings();
    }

    /// <summary>Raised after any change, for the open terminals.</summary>
    public event Action? Changed;

    public AppSettings Current { get; }

    public string Folder => AppPaths.Folder;

    public string DatabasePath => _database.Path;

    public string Version
    {
        get
        {
            var info = typeof(SettingsViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (string.IsNullOrEmpty(info)) return "dev";
            var plus = info.IndexOf('+');
            return plus > 0 ? info[..plus] : info;
        }
    }

    public string Repository => "https://github.com/LuciRift/LuciRift-SSH";

    private void Save([System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        _database.SaveSettings(Current);
        Raise(name);
        Changed?.Invoke();
    }

    public double FontSize
    {
        get => Current.FontSize;
        set
        {
            var v = (int)Math.Clamp(Math.Round(value), 9, 28);
            if (v == Current.FontSize) return;
            Current.FontSize = v;
            Save();
        }
    }

    /// <summary>0 bar, 1 block, 2 underline: the segment index.</summary>
    public int CursorIndex
    {
        get => Current.CursorStyle switch { "block" => 1, "underline" => 2, _ => 0 };
        set
        {
            var style = value switch { 1 => "block", 2 => "underline", _ => "bar" };
            if (style == Current.CursorStyle) return;
            Current.CursorStyle = style;
            Save();
        }
    }

    public bool CursorBlink
    {
        get => Current.CursorBlink;
        set
        {
            if (value == Current.CursorBlink) return;
            Current.CursorBlink = value;
            Save();
        }
    }

    public double Scrollback
    {
        get => Current.Scrollback;
        set
        {
            var v = (int)Math.Clamp(Math.Round(value / 1000) * 1000, 1000, 100000);
            if (v == Current.Scrollback) return;
            Current.Scrollback = v;
            Save();
        }
    }

    public bool CopyOnSelect
    {
        get => Current.CopyOnSelect;
        set
        {
            if (value == Current.CopyOnSelect) return;
            Current.CopyOnSelect = value;
            Save();
        }
    }

    public bool RightClickPaste
    {
        get => Current.RightClickPaste;
        set
        {
            if (value == Current.RightClickPaste) return;
            Current.RightClickPaste = value;
            Save();
        }
    }

    public bool ConfirmMultilinePaste
    {
        get => Current.ConfirmMultilinePaste;
        set
        {
            if (value == Current.ConfirmMultilinePaste) return;
            Current.ConfirmMultilinePaste = value;
            Save();
        }
    }

    public double KeepAliveSeconds
    {
        get => Current.KeepAliveSeconds;
        set
        {
            var v = (int)Math.Clamp(Math.Round(value), 0, 300);
            if (v == Current.KeepAliveSeconds) return;
            Current.KeepAliveSeconds = v;
            Save();
        }
    }

    public double ConnectTimeoutSeconds
    {
        get => Current.ConnectTimeoutSeconds;
        set
        {
            var v = (int)Math.Clamp(Math.Round(value), 3, 120);
            if (v == Current.ConnectTimeoutSeconds) return;
            Current.ConnectTimeoutSeconds = v;
            Save();
        }
    }
}
