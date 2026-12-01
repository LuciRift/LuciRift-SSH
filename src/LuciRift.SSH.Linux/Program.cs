using Avalonia;
using Avalonia.Media;

namespace LuciRift.SSH;

/// <summary>The entry point for the Linux build.</summary>
/// <remarks>
/// No installer hooks run here, unlike the Windows build: on Linux the app is
/// installed and removed by the package manager, which needs nothing from
/// the app itself.
/// </remarks>
public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // The terminal is WebKitGTK embedded through X11, so Avalonia and GTK
        // both run on X11, under XWayland on a Wayland session.
        Environment.SetEnvironmentVariable("GDK_BACKEND", "x11");

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new X11PlatformOptions { WmClass = "lucirift-ssh" })
            .With(new FontManagerOptions { DefaultFamilyName = "avares://LuciRift.SSH/Assets/Fonts#Geist" })
            .LogToTrace();
}
