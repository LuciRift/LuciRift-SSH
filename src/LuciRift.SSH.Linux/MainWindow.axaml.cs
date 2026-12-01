using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using LuciRift.SSH.Design;
using LuciRift.SSH.Services;
using LuciRift.SSH.ViewModels;
using LuciRift.SSH.Views;

namespace LuciRift.SSH;

/// <summary>
/// The window: the header strip, the sidebar, and the four pages.
/// </summary>
/// <remarks>
/// The window keeps the desktop's own title bar and buttons. On Windows the
/// title bar is drawn by the app; on Linux the window manager's is what
/// people expect, and it keeps tiling, snapping and the window menu working.
/// </remarks>
public sealed partial class MainWindow : Window
{
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMinutes(1) };

    public MainWindow()
    {
        InitializeComponent();

        AppLog.OnUi = RunOnUi;
        Dialogs = new Dialogs(this);
        Shell = new ShellViewModel(RunOnUi, Dialogs);
        DataContext = Shell;
        SecretProtector.Warm();

        ServersView.Attach(Shell);
        SessionsView.Attach(Shell, Dialogs);
        HostsView.Attach(Shell);
        SettingsView.Attach(Shell, Dialogs);

        VersionLine.Text = $"v{Shell.Settings.Version} · Open source";
        Shell.ConnectRequested += _ => SessionsTab.IsChecked = true;
        Shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShellViewModel.Live)) PaintStatus();
        };
        PaintStatus();

        foreach (var tab in new[] { ServersTab, SessionsTab, HostsTab, SettingsTab })
        {
            tab.IsCheckedChanged += OnTabChecked;
        }

        Root.SizeChanged += (_, args) =>
        {
            Canvas.SetLeft(AuroraCompanion, args.NewSize.Width - 820);
            DrawGrid(args.NewSize.Width, args.NewSize.Height);
        };

        // Once a minute, so "last connected 3 min ago" stays true.
        _tick.Tick += (_, _) => Shell.Servers.Tick();
        _tick.Start();

        AppLog.Write($"LuciRift SSH {Shell.Settings.Version} started. Data in {AppPaths.Folder}");
    }

    public ShellViewModel Shell { get; }

    public Dialogs Dialogs { get; }

    private static void RunOnUi(Action work)
    {
        if (Dispatcher.UIThread.CheckAccess()) work();
        else Dispatcher.UIThread.Post(work);
    }

    private void PaintStatus()
    {
        var tone = Shell.Live ? "ok" : "muted";
        StatusDot.Fill = Tone.Ink(tone);
        StatusPill.Background = Tone.Fill(tone);
        StatusPill.BorderBrush = Tone.Edge(tone);
    }

    /// <summary>The 72 pixel hairline grid, fading out towards the bottom,
    /// redrawn only when the window changes size.</summary>
    private void DrawGrid(double width, double height)
    {
        const double step = 72;
        GridLines.Children.Clear();

        var fade = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0x0C, 0xFF, 0xFF, 0xFF), 0),
                new GradientStop(Color.FromArgb(0x05, 0xFF, 0xFF, 0xFF), 0.45),
                new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.8),
            },
        };

        for (var x = step; x < width; x += step)
        {
            var line = new Rectangle { Width = 1, Height = height, Fill = fade };
            Canvas.SetLeft(line, Math.Round(x));
            GridLines.Children.Add(line);
        }

        for (var y = step; y < height * 0.8; y += step)
        {
            var strength = 1 - y / (height * 0.8);
            var line = new Rectangle
            {
                Width = width,
                Height = 1,
                Fill = new SolidColorBrush(Color.FromArgb((byte)Math.Round(0x0C * strength), 0xFF, 0xFF, 0xFF)),
            };
            Canvas.SetTop(line, Math.Round(y));
            GridLines.Children.Add(line);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _tick.Stop();
        Shell.Dispose();
        base.OnClosed(e);
    }

    private void OnTabChecked(object? sender, RoutedEventArgs args)
    {
        if (sender is not RadioButton { IsChecked: true, Tag: string which }) return;

        ServersView.IsVisible = which == "servers";
        SessionsView.IsVisible = which == "sessions";
        HostsView.IsVisible = which == "hosts";
        SettingsView.IsVisible = which == "settings";

        if (which == "hosts") Shell.KnownHosts.Load();
        if (which == "sessions") SessionsView.FocusTerminal();
    }

    /// <summary>For the Sessions page's empty state.</summary>
    public void ShowServers() => ServersTab.IsChecked = true;
}
