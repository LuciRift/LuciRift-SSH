using LuciRift.SSH.Services;
using LuciRift.SSH.ViewModels;
using LuciRift.SSH.Views.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace LuciRift.SSH.Views;

/// <summary>Settings, in the support console's sheet layout.</summary>
public sealed partial class SettingsPage : UserControl
{
    public SettingsPage()
    {
        InitializeComponent();
        DiagnosticsList.ItemsSource = AppLog.Lines;
        Loaded += (_, _) =>
        {
            Bindings.Update();
            SyncCursor();
        };
    }

    public static readonly DependencyProperty ShellProperty =
        DependencyProperty.Register(nameof(Shell), typeof(ShellViewModel), typeof(SettingsPage),
            new PropertyMetadata(null, (s, _) =>
            {
                var page = (SettingsPage)s;
                page.Bindings.Update();
                page.SyncCursor();
            }));

    public ShellViewModel? Shell
    {
        get => (ShellViewModel?)GetValue(ShellProperty);
        set => SetValue(ShellProperty, value);
    }

    public string VersionLabel => "v" + (Shell?.Settings.Version ?? "dev");

    private void SyncCursor()
    {
        if (Shell is null) return;
        var target = Shell.Settings.CursorIndex switch { 1 => CursorBlock, 2 => CursorUnderline, _ => CursorBar };
        if (target.IsChecked != true) target.IsChecked = true;
    }

    private void OnCursorChecked(object sender, RoutedEventArgs args)
    {
        if (sender is RadioButton { Tag: string tag } && Shell is not null && int.TryParse(tag, out var index))
        {
            Shell.Settings.CursorIndex = index;
        }
    }

    private static nint WindowHandle => WinRT.Interop.WindowNative.GetWindowHandle(App.Window!);

    private void Say(string text, NoticeKind kind = NoticeKind.Info)
    {
        DataNotice.Kind = kind;
        DataNotice.Text = text;
        DataNotice.Visibility = Visibility.Visible;
    }

    private async void OnOpenFolder(object sender, RoutedEventArgs args) =>
        await Windows.System.Launcher.LaunchFolderPathAsync(AppPaths.Folder);

    private async void OnBackup(object sender, RoutedEventArgs args)
    {
        if (Shell is null || App.Window is null) return;
        var contents = Shell.Servers.CreateBackup(Shell.Settings.Version);
        if (contents.Servers.Count == 0)
        {
            Say("There are no servers to back up yet.", NoticeKind.Warn);
            return;
        }

        var withPasswords = contents.Servers.Count(s => !string.IsNullOrEmpty(s.Password) || !string.IsNullOrEmpty(s.Passphrase));
        var password = await App.Window.Dialogs.AskBackupPasswordAsync(contents.Servers.Count, withPasswords);
        if (password is null) return;

        var picker = new FileSavePicker { SuggestedFileName = $"lucirift-ssh-backup-{DateTime.Now:yyyy-MM-dd}" };
        picker.FileTypeChoices.Add("LuciRift SSH backup", [ServerBackup.Extension]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHandle);
        var file = await picker.PickSaveFileAsync();
        if (file is null) return;

        try
        {
            // The key derivation is deliberately slow; keep it off the UI thread.
            var text = await Task.Run(() => ServerBackup.Write(contents, password.Length == 0 ? null : password));
            await FileIO.WriteTextAsync(file, text);
            AppLog.Write($"Backed up {contents.Servers.Count} servers to {file.Path}");
            Say(password.Length == 0
                ? $"Backed up {contents.Servers.Count} servers to {file.Path}. Passwords were left out."
                : $"Backed up {contents.Servers.Count} servers with their passwords to {file.Path}. Keep the backup password somewhere safe: it cannot be recovered.",
                NoticeKind.Info);
        }
        catch (Exception error)
        {
            Say("Could not save the backup: " + error.Message, NoticeKind.Bad);
        }
    }

    private async void OnRestore(object sender, RoutedEventArgs args)
    {
        if (Shell is null || App.Window is null) return;
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(ServerBackup.Extension);
        picker.FileTypeFilter.Add(".json");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHandle);
        var file = await picker.PickSingleFileAsync();
        if (file is null) return;

        BackupContents contents;
        try
        {
            var text = await FileIO.ReadTextAsync(file);
            string? password = null;
            string? problem = null;
            while (true)
            {
                if (ServerBackup.IsEncrypted(text))
                {
                    password = await App.Window.Dialogs.AskRestorePasswordAsync(problem);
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
            Say(error.Message, NoticeKind.Bad);
            return;
        }

        var sure = await App.Window.Dialogs.ConfirmAsync(
            $"Restore {contents.Servers.Count} servers?",
            "Servers already here with the same address, port and username are updated from the backup, including their passwords. The others are added. Nothing is deleted.",
            "Restore",
            danger: false);
        if (!sure) return;

        try
        {
            // On the UI thread: it refreshes the bound server list. The
            // database work is a few rows.
            var result = Shell.Servers.Restore(contents);
            Shell.KnownHosts.Load();
            Say($"Restored: {result.Added} added, {result.Updated} updated, {result.Passwords} passwords and {result.HostKeys} host keys."
                + (contents.HasSecrets ? string.Empty : " This backup had no passwords, so you will be asked for them when you connect."));
        }
        catch (Exception error)
        {
            Say("Could not restore: " + error.Message, NoticeKind.Bad);
        }
    }

    private async void OnOpenRepository(object sender, RoutedEventArgs args)
    {
        if (Shell is not null) await Windows.System.Launcher.LaunchUriAsync(new Uri(Shell.Settings.Repository));
    }
}
