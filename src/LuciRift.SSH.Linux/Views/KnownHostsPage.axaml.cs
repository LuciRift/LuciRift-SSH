using Avalonia.Controls;
using Avalonia.Interactivity;
using LuciRift.SSH.ViewModels;

namespace LuciRift.SSH.Views;

/// <summary>The trusted host keys: three numbers, then the table.</summary>
public sealed partial class KnownHostsPage : UserControl
{
    public KnownHostsPage() => InitializeComponent();

    public void Attach(ShellViewModel shell) => DataContext = shell.KnownHosts;

    private async void OnForget(object? sender, RoutedEventArgs args)
    {
        if (sender is Control { Tag: KnownHostRow row } && DataContext is KnownHostsViewModel hosts)
        {
            await hosts.ForgetAsync(row);
        }
    }
}
