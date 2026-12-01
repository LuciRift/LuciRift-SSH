using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using LuciRift.SSH.ViewModels;

namespace LuciRift.SSH.Views;

/// <summary>Saved servers beside the editor for the chosen one.</summary>
public sealed partial class ServersPage : UserControl
{
    public ServersPage() => InitializeComponent();

    private ServersViewModel? Servers => DataContext as ServersViewModel;

    public void Attach(ShellViewModel shell)
    {
        DataContext = shell.Servers;
        shell.Servers.PropertyChanged += OnServersProperty;
        SyncAuth();
    }

    private void OnServersProperty(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ServersViewModel.AuthIndex)) SyncAuth();
    }

    private void SyncAuth()
    {
        if (Servers is null) return;
        var target = Servers.AuthIndex switch { 1 => AuthKey, 2 => AuthBoth, _ => AuthPassword };
        if (target.IsChecked != true) target.IsChecked = true;
    }

    private void OnFilterChecked(object? sender, RoutedEventArgs args)
    {
        if (sender is RadioButton { IsChecked: true, Tag: string tab } && Servers is not null) Servers.Tab = tab;
    }

    private void OnAuthChecked(object? sender, RoutedEventArgs args)
    {
        if (sender is RadioButton { IsChecked: true, Tag: string tag } && Servers is not null && int.TryParse(tag, out var index))
        {
            Servers.AuthIndex = index;
        }
    }

    private async void OnBrowseKey(object? sender, RoutedEventArgs args)
    {
        if (Servers is null || TopLevel.GetTopLevel(this) is not { } top) return;
        var ssh = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");
        var options = new FilePickerOpenOptions { Title = "Choose the private key", AllowMultiple = false };
        if (Directory.Exists(ssh)) options.SuggestedStartLocation = await top.StorageProvider.TryGetFolderFromPathAsync(ssh);
        var files = await top.StorageProvider.OpenFilePickerAsync(options);
        if (files is [var file] && file.TryGetLocalPath() is { } path) Servers.KeyPath = path;
    }

    private async void OnRowDoubleTapped(object? sender, TappedEventArgs args)
    {
        if (Servers is null) return;
        var item = (args.Source as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        if (item?.DataContext is ServerRow row) await Servers.ConnectRowAsync(row);
    }
}
