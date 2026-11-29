using System.Collections.Specialized;
using System.ComponentModel;
using LuciRift.SSH.Design;
using LuciRift.SSH.ViewModels;
using LuciRift.SSH.Views.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace LuciRift.SSH.Views;

/// <summary>
/// The open sessions: a tab per session, the terminal of the one in front,
/// and its SFTP pane.
/// </summary>
/// <remarks>
/// Each tab's terminal is made once, when the tab opens, and kept in the
/// host grid with only the front one visible. A WebView2 reloaded on every
/// tab switch would lose its scrollback and flash; kept, switching is
/// instant.
/// </remarks>
public sealed partial class SessionsPage : UserControl, INotifyPropertyChanged
{
    private readonly Dictionary<SessionTab, TerminalView> _views = [];
    private readonly Dictionary<SessionTab, RadioButton> _tabs = [];
    private SessionTab? _current;

    public SessionsPage()
    {
        InitializeComponent();
        Loaded += (_, _) => Bindings.Update();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public static readonly DependencyProperty ShellProperty =
        DependencyProperty.Register(nameof(Shell), typeof(ShellViewModel), typeof(SessionsPage), new PropertyMetadata(null, OnShellChanged));

    public ShellViewModel? Shell
    {
        get => (ShellViewModel?)GetValue(ShellProperty);
        set => SetValue(ShellProperty, value);
    }

    public SessionsViewModel? Sessions => Shell?.Sessions;

    /// <summary>The session in front, for the header and the SFTP pane.</summary>
    public SessionTab? Current
    {
        get => _current;
        private set
        {
            if (_current == value) return;
            if (_current is not null) _current.PropertyChanged -= OnCurrentProperty;
            _current = value;
            if (_current is not null) _current.PropertyChanged += OnCurrentProperty;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Current)));
            PaintState();
            SyncSftpPane();
        }
    }

    private static void OnShellChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var page = (SessionsPage)sender;
        if (args.NewValue is not ShellViewModel shell) return;
        shell.Sessions.Opened += page.OnOpened;
        shell.Sessions.Closed += page.OnClosed;
        shell.Sessions.PropertyChanged += page.OnSessionsProperty;
        page.Bindings.Update();
    }

    private Dialogs? Dialogs => App.Window?.Dialogs;

    // ---- Tabs ---------------------------------------------------------------

    private void OnOpened(SessionTab tab)
    {
        if (Shell is null || Dialogs is null) return;
        var view = new TerminalView(tab, Shell.Settings, Dialogs) { Visibility = Visibility.Collapsed };
        _views[tab] = view;
        TerminalHost.Children.Add(view);

        var button = BuildTab(tab);
        _tabs[tab] = button;
        TabStrip.Children.Add(button);
        tab.PropertyChanged += OnTabProperty;
    }

    private void OnClosed(SessionTab tab)
    {
        tab.PropertyChanged -= OnTabProperty;
        if (_views.Remove(tab, out var view))
        {
            view.Detach();
            TerminalHost.Children.Remove(view);
        }
        if (_tabs.Remove(tab, out var button)) TabStrip.Children.Remove(button);
    }

    private RadioButton BuildTab(SessionTab tab)
    {
        var dot = new Ellipse { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center, Fill = Tone.Ink(tab.Tone) };
        var title = new TextBlock { Text = tab.Title, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 160, TextTrimming = TextTrimming.CharacterEllipsis };
        var close = new PillButton
        {
            Style = (Style)Application.Current.Resources["IconButtonSmall"],
            Width = 20,
            Height = 20,
            MinHeight = 20,
            Padding = new Thickness(0),
            Margin = new Thickness(2, -4, -6, -4),
            Content = new FontIcon { Glyph = "", FontSize = 8 },
        };
        ToolTipService.SetToolTip(close, "Close session");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(close, "Close " + tab.Title);
        close.Click += async (_, _) =>
        {
            if (Sessions is not null) await Sessions.CloseAsync(tab);
        };

        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        content.Children.Add(dot);
        content.Children.Add(title);
        content.Children.Add(close);

        var button = new RadioButton
        {
            Style = (Style)Application.Current.Resources["FilterTab"],
            GroupName = "SessionTabs",
            Content = content,
            Tag = tab,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, tab.Title);
        button.Checked += (_, _) =>
        {
            if (Sessions is not null) Sessions.Selected = tab;
        };
        // Middle-click closes, as in a browser.
        button.PointerReleased += async (_, e) =>
        {
            if (e.GetCurrentPoint(button).Properties.PointerUpdateKind == Microsoft.UI.Input.PointerUpdateKind.MiddleButtonReleased && Sessions is not null)
            {
                await Sessions.CloseAsync(tab);
            }
        };
        return button;
    }

    private void OnTabProperty(object? sender, PropertyChangedEventArgs args)
    {
        if (sender is not SessionTab tab || !_tabs.TryGetValue(tab, out var button)) return;
        if (args.PropertyName == nameof(SessionTab.Tone) && button.Content is StackPanel { Children: [Ellipse dot, ..] })
        {
            dot.Fill = Tone.Ink(tab.Tone);
        }
    }

    private void OnSessionsProperty(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(SessionsViewModel.Selected) || Sessions is null) return;
        var selected = Sessions.Selected;
        foreach (var (tab, view) in _views)
        {
            view.Visibility = tab == selected ? Visibility.Visible : Visibility.Collapsed;
        }
        if (selected is not null && _tabs.TryGetValue(selected, out var button) && button.IsChecked != true)
        {
            button.IsChecked = true;
        }
        Current = selected;
        FocusTerminal();
    }

    public void FocusTerminal()
    {
        if (Current is null || !_views.TryGetValue(Current, out var view)) return;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, view.FocusTerminal);
    }

    private void OnCurrentProperty(object? sender, PropertyChangedEventArgs args)
    {
        switch (args.PropertyName)
        {
            case nameof(SessionTab.State):
            case nameof(SessionTab.Tone):
                PaintState();
                break;
            case nameof(SessionTab.SftpOpen):
                SyncSftpPane();
                break;
        }
    }

    private void PaintState()
    {
        var tone = Current?.Tone ?? "muted";
        StateChip.Background = Tone.Fill(tone);
        StateChip.BorderBrush = Tone.Edge(tone);
        StateText.Foreground = Tone.Ink(tone);
        StateText.Text = Current?.StateLabel ?? string.Empty;
        ToolTipService.SetToolTip(StateChip, string.IsNullOrEmpty(Current?.Reason) ? null : Current.Reason);
    }

    private void SyncSftpPane() =>
        SftpPane.Visibility = Current?.SftpOpen == true ? Visibility.Visible : Visibility.Collapsed;

    private void OnNewSession(object sender, RoutedEventArgs args) => App.Window?.ShowServers();

    // ---- SFTP -------------------------------------------------------------

    private void OnCloseSftp(object sender, RoutedEventArgs args)
    {
        if (Current is not null) Current.SftpOpen = false;
        FocusTerminal();
    }

    private static nint WindowHandle => WinRT.Interop.WindowNative.GetWindowHandle(App.Window!);

    private async void OnUpload(object sender, RoutedEventArgs args)
    {
        if (Current is null) return;
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHandle);
        var files = await picker.PickMultipleFilesAsync();
        if (files is { Count: > 0 }) await Current.Sftp.UploadAsync(files.Select(f => f.Path).ToList());
    }

    private async void OnDownload(object sender, RoutedEventArgs args)
    {
        if (Current?.Sftp.Selected is not { IsDirectory: false } row) return;
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHandle);
        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return;
        await Current.Sftp.DownloadAsync(row, System.IO.Path.Combine(folder.Path, row.Name));
    }

    private async void OnNewFolder(object sender, RoutedEventArgs args)
    {
        if (Current is null || Dialogs is null) return;
        var name = await Dialogs.AskTextAsync("New folder", "Folder name", string.Empty);
        if (name is not null) await Current.Sftp.CreateFolderAsync(name);
    }

    private async void OnRename(object sender, RoutedEventArgs args)
    {
        if (Current?.Sftp.Selected is not { } row || Dialogs is null) return;
        var name = await Dialogs.AskTextAsync("Rename " + row.Name, "New name", row.Name);
        if (name is not null) await Current.Sftp.RenameAsync(row, name);
    }

    private async void OnDelete(object sender, RoutedEventArgs args)
    {
        if (Current?.Sftp.Selected is not { } row || Dialogs is null) return;
        var sure = await Dialogs.ConfirmAsync(
            "Delete " + row.Name + "?",
            row.IsDirectory
                ? "The folder is deleted from the server. It must be empty, and this cannot be undone."
                : "The file is deleted from the server. This cannot be undone.",
            "Delete",
            danger: true);
        if (sure) await Current.Sftp.DeleteAsync(row);
    }

    private async void OnFileDoubleTapped(object sender, DoubleTappedRoutedEventArgs args)
    {
        if (Current is null) return;
        if ((args.OriginalSource as FrameworkElement)?.DataContext is RemoteRow row) await Current.Sftp.OpenRowAsync(row);
    }

    private void OnSftpDragOver(object sender, DragEventArgs args)
    {
        if (!args.DataView.Contains(StandardDataFormats.StorageItems)) return;
        args.AcceptedOperation = DataPackageOperation.Copy;
        args.DragUIOverride.Caption = "Upload to " + (Current?.Sftp.Path ?? "the server");
    }

    private async void OnSftpDrop(object sender, DragEventArgs args)
    {
        if (Current is null || !args.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var items = await args.DataView.GetStorageItemsAsync();
        var files = items.OfType<StorageFile>().Select(f => f.Path).ToList();
        if (files.Count > 0) await Current.Sftp.UploadAsync(files);
    }
}
