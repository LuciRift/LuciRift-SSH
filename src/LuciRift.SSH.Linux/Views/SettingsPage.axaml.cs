using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LuciRift.SSH.Services;
using LuciRift.SSH.ViewModels;

namespace LuciRift.SSH.Views;

/// <summary>Settings: the terminal, the clipboard, connection timing, data.</summary>
public sealed partial class SettingsPage : UserControl
{
    private ShellViewModel? _shell;
    private Dialogs? _dialogs;

    public SettingsPage()
    {
        InitializeComponent();
        DiagnosticsList.ItemsSource = AppLog.Lines;
    }

    public void Attach(ShellViewModel shell, Dialogs dialogs)
    {
        _shell = shell;
        _dialogs = dialogs;
        DataContext = shell.Settings;
        VersionLabel.Text = "v" + shell.Settings.Version;
        DataBlurb.Text = "Everything lives in one SQLite database on this computer, with passwords encrypted under a key kept in your login keyring. "
            + "A backup file carries every server, username, password and trusted host key, encrypted with a password you choose, "
            + "and restores on this computer or any other, Windows or Linux.";
        var target = shell.Settings.CursorIndex switch { 1 => CursorBlock, 2 => CursorUnderline, _ => CursorBar };
        target.IsChecked = true;
    }

    private void OnCursorChecked(object? sender, RoutedEventArgs args)
    {
        if (sender is RadioButton { IsChecked: true, Tag: string tag } && _shell is not null && int.TryParse(tag, out var index))
        {
            _shell.Settings.CursorIndex = index;
        }
    }

    private void Say(string text, string kind = "")
    {
        DataNotice.Classes.Set("bad", kind == "bad");
        DataNotice.Classes.Set("warn", kind == "warn");
        DataNoticeText.Text = text;
        DataNotice.IsVisible = true;
    }

    private IStorageProvider? Storage => TopLevel.GetTopLevel(this)?.StorageProvider;

    private async void OnOpenFolder(object? sender, RoutedEventArgs args)
    {
        if (TopLevel.GetTopLevel(this)?.Launcher is { } launcher)
        {
            await launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(AppPaths.Folder));
        }
    }

    private async void OnBackup(object? sender, RoutedEventArgs args)
    {
        if (_shell is null || _dialogs is null || Storage is not { } storage) return;
        var contents = _shell.Servers.CreateBackup(_shell.Settings.Version);
        if (contents.Servers.Count == 0)
        {
            Say("There are no servers to back up yet.", "warn");
            return;
        }

        var withPasswords = contents.Servers.Count(s => !string.IsNullOrEmpty(s.Password) || !string.IsNullOrEmpty(s.Passphrase));
        var password = await _dialogs.AskBackupPasswordAsync(contents.Servers.Count, withPasswords);
        if (password is null) return;

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save the backup",
            SuggestedFileName = $"lucirift-ssh-backup-{DateTime.Now:yyyy-MM-dd}{ServerBackup.Extension}",
            DefaultExtension = ServerBackup.Extension.TrimStart('.'),
            FileTypeChoices = [new FilePickerFileType("LuciRift SSH backup") { Patterns = ["*" + ServerBackup.Extension] }],
        });
        if (file?.TryGetLocalPath() is not { } path) return;

        try
        {
            // The key derivation is deliberately slow; keep it off the UI thread.
            var text = await Task.Run(() => ServerBackup.Write(contents, password.Length == 0 ? null : password));
            await File.WriteAllTextAsync(path, text);
            AppLog.Write($"Backed up {contents.Servers.Count} servers to {path}");
            Say(password.Length == 0
                ? $"Backed up {contents.Servers.Count} servers to {path}. Passwords were left out."
                : $"Backed up {contents.Servers.Count} servers with their passwords to {path}. Keep the backup password somewhere safe: it cannot be recovered.");
        }
        catch (Exception error)
        {
            Say("Could not save the backup: " + error.Message, "bad");
        }
    }

    private async void OnRestore(object? sender, RoutedEventArgs args)
    {
        if (_shell is null || _dialogs is null || Storage is not { } storage) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Restore a backup",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("LuciRift SSH backup") { Patterns = ["*" + ServerBackup.Extension, "*.json"] },
                FilePickerFileTypes.All,
            ],
        });
        if (files is not [var file] || file.TryGetLocalPath() is not { } path) return;

        BackupContents contents;
        try
        {
            var text = await File.ReadAllTextAsync(path);
            string? password = null;
            string? problem = null;
            while (true)
            {
                if (ServerBackup.IsEncrypted(text))
                {
                    password = await _dialogs.AskRestorePasswordAsync(problem);
                    if (password is null) return;
                }
                try
                {
                    var attempt = password;
                    contents = await Task.Run(() => ServerBackup.Read(text, attempt));
                    break;
                }
                catch (BackupPasswordException error)
                {
                    problem = error.Message;
                }
            }
        }
        catch (Exception error)
        {
            Say(error.Message, "bad");
            return;
        }

        var sure = await _dialogs.ConfirmAsync(
            $"Restore {contents.Servers.Count} servers?",
            "Servers already here with the same address, port and username are updated from the backup, including their passwords. The others are added. Nothing is deleted.",
            "Restore",
            danger: false);
        if (!sure) return;

        try
        {
            var result = _shell.Servers.Restore(contents);
            _shell.KnownHosts.Load();
            Say($"Restored: {result.Added} added, {result.Updated} updated, {result.Passwords} passwords and {result.HostKeys} host keys."
                + (contents.HasSecrets ? string.Empty : " This backup had no passwords, so you will be asked for them when you connect."));
        }
        catch (Exception error)
        {
            Say("Could not restore: " + error.Message, "bad");
        }
    }

    private async void OnOpenRepository(object? sender, RoutedEventArgs args)
    {
        if (_shell is not null && TopLevel.GetTopLevel(this)?.Launcher is { } launcher)
        {
            await launcher.LaunchUriAsync(new Uri(_shell.Settings.Repository));
        }
    }
}
