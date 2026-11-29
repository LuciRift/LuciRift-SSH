using System.ComponentModel;
using LuciRift.SSH.ViewModels;
using LuciRift.SSH.Views.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Storage.Pickers;
using Windows.System;

namespace LuciRift.SSH.Views;

/// <summary>
/// Saved servers beside the editor for the chosen one: the support
/// console's queue-and-thread layout, with a form where the thread was.
/// </summary>
public sealed partial class ServersPage : UserControl
{
    public ServersPage()
    {
        InitializeComponent();
        Loaded += (_, _) => Bindings.Update();

        // Ctrl+S saves, Ctrl+Enter connects, from anywhere on the page.
        AddAccelerator(VirtualKey.S, () => Servers?.Save.Execute(null));
        AddAccelerator(VirtualKey.Enter, () => Servers?.Connect.Execute(null));
        AddAccelerator(VirtualKey.N, () => Servers?.New.Execute(null));
    }

    private void AddAccelerator(VirtualKey key, Action run)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = VirtualKeyModifiers.Control };
        accelerator.Invoked += (_, e) =>
        {
            run();
            e.Handled = true;
        };
        KeyboardAccelerators.Add(accelerator);
    }

    public static readonly DependencyProperty ShellProperty =
        DependencyProperty.Register(nameof(Shell), typeof(ShellViewModel), typeof(ServersPage), new PropertyMetadata(null, OnShellChanged));

    public ShellViewModel? Shell
    {
        get => (ShellViewModel?)GetValue(ShellProperty);
        set => SetValue(ShellProperty, value);
    }

    public ServersViewModel? Servers => Shell?.Servers;

    private static void OnShellChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var page = (ServersPage)sender;
        if (args.OldValue is ShellViewModel old) old.Servers.PropertyChanged -= page.OnServersProperty;
        if (args.NewValue is ShellViewModel next) next.Servers.PropertyChanged += page.OnServersProperty;
        page.Bindings.Update();
        page.SyncAuth();
    }

    private void OnServersProperty(object? sender, PropertyChangedEventArgs args)
    {
        if (Servers is null) return;
        switch (args.PropertyName)
        {
            case nameof(ServersViewModel.AuthIndex):
                SyncAuth();
                break;
            case nameof(ServersViewModel.Password):
                if (Servers.Password.Length == 0 && PasswordField.Password.Length > 0) PasswordField.Password = string.Empty;
                break;
            case nameof(ServersViewModel.Passphrase):
                if (Servers.Passphrase.Length == 0 && PassphraseField.Password.Length > 0) PassphraseField.Password = string.Empty;
                break;
            case nameof(ServersViewModel.TestOk):
            case nameof(ServersViewModel.TestResult):
                TestNotice.Kind = Servers.TestOk ? NoticeKind.Info : NoticeKind.Bad;
                break;
        }
    }

    private void SyncAuth()
    {
        if (Servers is null) return;
        var target = Servers.AuthIndex switch { 1 => AuthKey, 2 => AuthBoth, _ => AuthPassword };
        if (target.IsChecked != true) target.IsChecked = true;
    }

    private void OnFilterChecked(object sender, RoutedEventArgs args)
    {
        if (sender is RadioButton { Tag: string tab } && Servers is not null) Servers.Tab = tab;
    }

    private void OnAuthChecked(object sender, RoutedEventArgs args)
    {
        if (sender is RadioButton { Tag: string tag } && Servers is not null && int.TryParse(tag, out var index))
        {
            Servers.AuthIndex = index;
        }
    }

    private void OnPasswordChanged(object sender, RoutedEventArgs args)
    {
        if (Servers is not null) Servers.Password = PasswordField.Password;
    }

    private void OnPassphraseChanged(object sender, RoutedEventArgs args)
    {
        if (Servers is not null) Servers.Passphrase = PassphraseField.Password;
    }

    private async void OnBrowseKey(object sender, RoutedEventArgs args)
    {
        if (Servers is null || App.Window is null) return;
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.Window));
        var file = await picker.PickSingleFileAsync();
        if (file is not null) Servers.KeyPath = file.Path;
    }

    private async void OnRowDoubleTapped(object sender, DoubleTappedRoutedEventArgs args)
    {
        if (Servers is null) return;
        if ((args.OriginalSource as FrameworkElement)?.DataContext is ServerRow row)
        {
            await Servers.ConnectRowAsync(row);
        }
    }
}
