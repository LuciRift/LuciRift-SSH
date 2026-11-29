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

    private async void OnExport(object sender, RoutedEventArgs args)
    {
        if (Shell is null) return;
        var picker = new FileSavePicker { SuggestedFileName = "lucirift-ssh-servers" };
        picker.FileTypeChoices.Add("JSON", [".json"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHandle);
        var file = await picker.PickSaveFileAsync();
        if (file is null) return;
        try
        {
            await FileIO.WriteTextAsync(file, Shell.Servers.Export());
            Say($"Exported {Shell.Servers.Total} servers to {file.Path}. Passwords were not included.");
        }
        catch (Exception error)
        {
            Say("Could not export: " + error.Message, NoticeKind.Bad);
        }
    }

    private async void OnImport(object sender, RoutedEventArgs args)
    {
        if (Shell is null) return;
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".json");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHandle);
        var file = await picker.PickSingleFileAsync();
        if (file is null) return;
        try
        {
            var added = Shell.Servers.Import(await FileIO.ReadTextAsync(file));
            Say(added == 0
                ? "Nothing new to import: every server in that file is already here."
                : $"Imported {added} servers. Add their passwords when you first connect.");
        }
        catch (Exception error)
        {
            Say("That file could not be read as a server export: " + error.Message, NoticeKind.Bad);
        }
    }

    private async void OnOpenRepository(object sender, RoutedEventArgs args)
    {
        if (Shell is not null) await Windows.System.Launcher.LaunchUriAsync(new Uri(Shell.Settings.Repository));
    }
}
