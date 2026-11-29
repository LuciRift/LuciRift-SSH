using LuciRift.SSH.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LuciRift.SSH.Views;

/// <summary>The trusted host keys, laid out like the support console's
/// visitor list: three numbers, then the table.</summary>
public sealed partial class KnownHostsPage : UserControl
{
    public KnownHostsPage()
    {
        InitializeComponent();
        Loaded += (_, _) => Bindings.Update();
    }

    public static readonly DependencyProperty ShellProperty =
        DependencyProperty.Register(nameof(Shell), typeof(ShellViewModel), typeof(KnownHostsPage),
            new PropertyMetadata(null, (s, _) => ((KnownHostsPage)s).Bindings.Update()));

    public ShellViewModel? Shell
    {
        get => (ShellViewModel?)GetValue(ShellProperty);
        set => SetValue(ShellProperty, value);
    }

    private async void OnForget(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { Tag: KnownHostRow row } && Shell is not null)
        {
            await Shell.KnownHosts.ForgetAsync(row);
        }
    }
}
