using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace LuciRift.SSH;

public partial class App : Application
{
    /// <summary>The one window.</summary>
    public static MainWindow? Window { get; private set; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        /*
         * An unhandled exception on the UI thread would otherwise take the
         * window down, and every open session with it. It is logged and the
         * window is left standing, as on Windows.
         */
        Dispatcher.UIThread.UnhandledException += (_, args) =>
        {
            Services.AppLog.Write("Unhandled: " + args.Exception.Message);
            System.Diagnostics.Debug.WriteLine("[ssh] unhandled: " + args.Exception);
            args.Handled = true;
        };

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            Window = new MainWindow();
            desktop.MainWindow = Window;
        }

        base.OnFrameworkInitializationCompleted();
    }
}
