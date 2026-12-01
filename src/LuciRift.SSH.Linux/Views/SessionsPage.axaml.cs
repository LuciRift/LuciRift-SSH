using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LuciRift.SSH.Design;
using LuciRift.SSH.ViewModels;

namespace LuciRift.SSH.Views;

/// <summary>
/// The open sessions: a tab per session, the terminal of the one in front,
/// and its SFTP pane.
/// </summary>
/// <remarks>
/// Each tab's terminal is made once, when the tab opens, and kept with only
/// the front one visible, so switching never reloads a terminal or loses its
/// scrollback.
/// </remarks>
public sealed partial class SessionsPage : UserControl
{
    private readonly Dictionary<SessionTab, TerminalView> _views = [];
    private readonly Dictionary<SessionTab, RadioButton> _tabs = [];
    private SessionTab? _current;
    private ShellViewModel? _shell;
    private Dialogs? _dialogs;

    public SessionsPage()
    {
        InitializeComponent();
        DragDrop.AddDragOverHandler(SftpPane, OnSftpDragOver);
        DragDrop.AddDropHandler(SftpPane, OnSftpDrop);
    }

    public static readonly DirectProperty<SessionsPage, SessionsViewModel?> SessionsProperty =
        AvaloniaProperty.RegisterDirect<SessionsPage, SessionsViewModel?>(nameof(Sessions), o => o.Sessions);

    public static readonly DirectProperty<SessionsPage, SessionTab?> CurrentProperty =
        AvaloniaProperty.RegisterDirect<SessionsPage, SessionTab?>(nameof(Current), o => o.Current);

    public SessionsViewModel? Sessions => _shell?.Sessions;

    /// <summary>The session in front, for the header and the SFTP pane.</summary>
    public SessionTab? Current
    {
        get => _current;
        private set
        {
            if (_current == value) return;
            var old = _current;
            if (old is not null) old.PropertyChanged -= OnCurrentProperty;
            _current = value;
            if (_current is not null) _current.PropertyChanged += OnCurrentProperty;
            RaisePropertyChanged(CurrentProperty, old, value);
            PaintState();
            SyncSftpPane();
        }
    }

    public void Attach(ShellViewModel shell, Dialogs dialogs)
    {
        _shell = shell;
        _dialogs = dialogs;
        shell.Sessions.Opened += OnOpened;
        shell.Sessions.Closed += OnClosed;
        shell.Sessions.PropertyChanged += OnSessionsProperty;
        DataContext = this;
        RaisePropertyChanged(SessionsProperty, null, shell.Sessions);
        PaintState();
    }

    // ---- Tabs ---------------------------------------------------------------

    private void OnOpened(SessionTab tab)
    {
        if (_shell is null || _dialogs is null) return;
        var view = new TerminalView(tab, _shell.Settings, _dialogs) { IsVisible = false };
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
        if (Current == tab) Current = null;
    }

    private RadioButton BuildTab(SessionTab tab)
    {
        var dot = new Ellipse { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center, Fill = Tone.Ink(tab.Tone) };
        var title = new TextBlock { Text = tab.Title, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 160, TextTrimming = TextTrimming.CharacterEllipsis };
        var close = new Button
        {
            Classes = { "ghost" },
            Width = 20,
            Height = 20,
            MinHeight = 20,
            Padding = new Thickness(5),
            Margin = new Thickness(2, -4, -6, -4),
            Content = new Icon { Kind = "close", Width = 10, Height = 10 },
        };
        ToolTip.SetTip(close, "Close session");
        close.Click += async (_, _) =>
        {
            if (Sessions is not null) await Sessions.CloseAsync(tab);
        };

        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        content.Children.Add(dot);
        content.Children.Add(title);
        content.Children.Add(close);

        var button = new RadioButton { Classes = { "tab" }, GroupName = "SessionTabs", Content = content, Tag = tab };
        button.IsCheckedChanged += (_, _) =>
        {
            if (button.IsChecked == true && Sessions is not null) Sessions.Selected = tab;
        };
        // Middle-click closes, as in a browser.
        button.PointerReleased += async (_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Middle && Sessions is not null) await Sessions.CloseAsync(tab);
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
        if (Sessions is null || args.PropertyName != nameof(SessionsViewModel.Selected)) return;

        var selected = Sessions.Selected;
        foreach (var (tab, view) in _views) view.IsVisible = tab == selected;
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
        Dispatcher.UIThread.Post(view.FocusTerminal, DispatcherPriority.Background);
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
        ToolTip.SetTip(StateChip, string.IsNullOrEmpty(Current?.Reason) ? null : Current.Reason);
    }

    private void SyncSftpPane() => SftpPane.IsVisible = Current?.SftpOpen == true;

    private void OnNewSession(object? sender, RoutedEventArgs args) => App.Window?.ShowServers();

    // ---- SFTP -------------------------------------------------------------

    private IStorageProvider? Storage => TopLevel.GetTopLevel(this)?.StorageProvider;

    private void OnCloseSftp(object? sender, RoutedEventArgs args)
    {
        if (Current is not null) Current.SftpOpen = false;
        FocusTerminal();
    }

    private async void OnUpload(object? sender, RoutedEventArgs args)
    {
        if (Current is null || Storage is not { } storage) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Upload files", AllowMultiple = true });
        var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        if (paths.Count > 0) await Current.Sftp.UploadAsync(paths);
    }

    private async void OnDownload(object? sender, RoutedEventArgs args)
    {
        if (Current?.Sftp.Selected is not { IsDirectory: false } row || Storage is not { } storage) return;
        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Download " + row.Name + " to", AllowMultiple = false });
        if (folders is not [var folder] || folder.TryGetLocalPath() is not { } path) return;
        await Current.Sftp.DownloadAsync(row, System.IO.Path.Combine(path, row.Name));
    }

    private async void OnNewFolder(object? sender, RoutedEventArgs args)
    {
        if (Current is null || _dialogs is null) return;
        var name = await _dialogs.AskTextAsync("New folder", "Folder name", string.Empty);
        if (name is not null) await Current.Sftp.CreateFolderAsync(name);
    }

    private async void OnRename(object? sender, RoutedEventArgs args)
    {
        if (Current?.Sftp.Selected is not { } row || _dialogs is null) return;
        var name = await _dialogs.AskTextAsync("Rename " + row.Name, "New name", row.Name);
        if (name is not null) await Current.Sftp.RenameAsync(row, name);
    }

    private async void OnDelete(object? sender, RoutedEventArgs args)
    {
        if (Current?.Sftp.Selected is not { } row || _dialogs is null) return;
        var sure = await _dialogs.ConfirmAsync(
            "Delete " + row.Name + "?",
            row.IsDirectory
                ? "The folder is deleted from the server. It must be empty, and this cannot be undone."
                : "The file is deleted from the server. This cannot be undone.",
            "Delete",
            danger: true);
        if (sure) await Current.Sftp.DeleteAsync(row);
    }

    private async void OnFileDoubleTapped(object? sender, TappedEventArgs args)
    {
        if (Current is null) return;
        var item = (args.Source as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        if (item?.DataContext is RemoteRow row) await Current.Sftp.OpenRowAsync(row);
    }

    private void OnSftpDragOver(object? sender, DragEventArgs args)
    {
        args.DragEffects = args.DataTransfer.Contains(DataFormat.File) && Current is not null
            ? DragDropEffects.Copy
            : DragDropEffects.None;
    }

    private async void OnSftpDrop(object? sender, DragEventArgs args)
    {
        if (Current is null || args.DataTransfer.TryGetFiles() is not { } items) return;
        var files = items.OfType<IStorageFile>().Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        if (files.Count > 0) await Current.Sftp.UploadAsync(files);
    }
}
