using System.Collections.ObjectModel;
using LuciRift.SSH.Design;
using LuciRift.SSH.Services;

namespace LuciRift.SSH.ViewModels;

/// <summary>One row of the SFTP file list.</summary>
public sealed class RemoteRow
{
    public RemoteRow(RemoteEntry entry) => Entry = entry;

    public RemoteEntry Entry { get; }

    public string Name => Entry.Name;

    public bool IsDirectory => Entry.IsDirectory;

    /// <summary>Folder, link or document glyph from Segoe Fluent Icons.</summary>
    public string Glyph => Entry.IsDirectory ? "" : Entry.IsLink ? "" : "";

    public string Size => Entry.IsDirectory ? "Folder" : Humanise.Size(Entry.Length);

    public string Modified => Entry.Modified.ToString("d MMM yyyy, HH:mm", System.Globalization.CultureInfo.CurrentCulture);

    public string Detail => $"{Size} · {Entry.Permissions}";
}

/// <summary>
/// The SFTP pane beside a terminal: one remote folder at a time.
/// </summary>
public sealed class SftpViewModel : Observable
{
    private readonly SftpService _sftp;
    private readonly Action<Action> _onUi;
    private string _path = string.Empty;
    private bool _loading;
    private string _problem = string.Empty;
    private double _progress;
    private string _transfer = string.Empty;
    private RemoteRow? _selected;
    private bool _opened;

    public SftpViewModel(SftpService sftp, Action<Action> onUi)
    {
        _sftp = sftp;
        _onUi = onUi;
        Refresh = new AsyncCommand(() => LoadAsync(Path));
        Up = new AsyncCommand(() => LoadAsync(SftpService.Parent(Path)), () => Path != "/" && Path.Length > 0);
    }

    public SftpService Service => _sftp;

    public ObservableCollection<RemoteRow> Entries { get; } = [];

    public AsyncCommand Refresh { get; }

    public AsyncCommand Up { get; }

    public string Path
    {
        get => _path;
        private set
        {
            if (Set(ref _path, value)) Up.Refresh();
        }
    }

    public bool Loading
    {
        get => _loading;
        private set => Set(ref _loading, value);
    }

    public string Problem
    {
        get => _problem;
        set
        {
            if (Set(ref _problem, value)) Raise(nameof(HasProblem));
        }
    }

    public bool HasProblem => !string.IsNullOrEmpty(Problem);

    public RemoteRow? Selected
    {
        get => _selected;
        set
        {
            if (!Set(ref _selected, value)) return;
            Raise(nameof(HasSelection));
            Raise(nameof(CanDownload));
        }
    }

    public bool HasSelection => _selected is not null;

    public bool CanDownload => _selected is { IsDirectory: false };

    public double Progress
    {
        get => _progress;
        private set => Set(ref _progress, value);
    }

    public string Transfer
    {
        get => _transfer;
        private set
        {
            if (Set(ref _transfer, value)) Raise(nameof(Transferring));
        }
    }

    public bool Transferring => !string.IsNullOrEmpty(Transfer);

    public bool ShowEmpty => !Loading && !HasProblem && Entries.Count == 0;

    /// <summary>Opens at the home folder the first time the pane is shown.</summary>
    public async Task OpenAsync()
    {
        if (_opened) return;
        _opened = true;
        try
        {
            Loading = true;
            var home = await _sftp.HomeAsync();
            await LoadAsync(home);
        }
        catch (Exception error)
        {
            _opened = false;
            Loading = false;
            Problem = SshSession.Explain(error);
        }
    }

    public async Task LoadAsync(string path)
    {
        if (string.IsNullOrEmpty(path)) path = "/";
        Loading = true;
        Problem = string.Empty;
        Raise(nameof(ShowEmpty));
        try
        {
            var list = await _sftp.ListAsync(path);
            Entries.Clear();
            foreach (var entry in list) Entries.Add(new RemoteRow(entry));
            Path = path;
            Selected = null;
        }
        catch (Exception error)
        {
            Problem = "Could not open " + path + ": " + SshSession.Explain(error);
        }
        finally
        {
            Loading = false;
            Raise(nameof(ShowEmpty));
        }
    }

    public Task OpenRowAsync(RemoteRow row) =>
        row.IsDirectory ? LoadAsync(row.Entry.FullName) : Task.CompletedTask;

    private Progress<double> Track(string label)
    {
        Transfer = label;
        Progress = 0;
        return new Progress<double>(p => _onUi(() => Progress = Math.Clamp(p, 0, 1) * 100));
    }

    public async Task UploadAsync(IReadOnlyList<string> files)
    {
        foreach (var file in files)
        {
            try
            {
                await _sftp.UploadAsync(file, Path, Track("Uploading " + System.IO.Path.GetFileName(file)));
                AppLog.Write($"Uploaded {System.IO.Path.GetFileName(file)} to {Path}");
            }
            catch (Exception error)
            {
                Problem = "Upload failed: " + SshSession.Explain(error);
                break;
            }
        }
        Transfer = string.Empty;
        await LoadAsync(Path);
    }

    public async Task DownloadAsync(RemoteRow row, string localPath)
    {
        try
        {
            await _sftp.DownloadAsync(row.Entry.FullName, row.Entry.Length, localPath, Track("Downloading " + row.Name));
            AppLog.Write($"Downloaded {row.Entry.FullName}");
        }
        catch (Exception error)
        {
            Problem = "Download failed: " + SshSession.Explain(error);
        }
        Transfer = string.Empty;
    }

    public async Task CreateFolderAsync(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Contains('/')) return;
        try
        {
            await _sftp.CreateDirectoryAsync(SftpService.Combine(Path, name.Trim()));
            await LoadAsync(Path);
        }
        catch (Exception error)
        {
            Problem = "Could not create the folder: " + SshSession.Explain(error);
        }
    }

    public async Task RenameAsync(RemoteRow row, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Contains('/') || name == row.Name) return;
        try
        {
            await _sftp.RenameAsync(row.Entry.FullName, SftpService.Combine(Path, name.Trim()));
            await LoadAsync(Path);
        }
        catch (Exception error)
        {
            Problem = "Could not rename: " + SshSession.Explain(error);
        }
    }

    public async Task DeleteAsync(RemoteRow row)
    {
        try
        {
            await _sftp.DeleteAsync(row.Entry);
            AppLog.Write($"Deleted {row.Entry.FullName}");
            await LoadAsync(Path);
        }
        catch (Exception error)
        {
            Problem = "Could not delete: " + SshSession.Explain(error)
                + (row.IsDirectory ? " (folders must be empty)" : string.Empty);
        }
    }
}
