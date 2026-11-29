using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using LuciRift.SSH.Services;
using LuciRift.SSH.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.Web.WebView2.Core;
using Windows.ApplicationModel.DataTransfer;

namespace LuciRift.SSH.Views;

/// <summary>
/// One terminal: xterm.js in a WebView2, wired to one SSH session.
/// </summary>
/// <remarks>
/// <para>
/// Output from the server arrives on a background thread in many small
/// reads. It is queued and sent to the page in batches on the UI thread, so
/// a burst like <c>cat</c> of a big file is a few dozen messages rather than
/// thousands, and nothing is lost before the page says it is ready.
/// </para>
/// <para>
/// The clipboard is the host's job. The page asks to copy or paste; this
/// reads and writes the Windows clipboard and, for a paste of several lines,
/// can ask first, because a pasted line ending in a newline runs the moment
/// it lands in a shell.
/// </para>
/// </remarks>
public sealed partial class TerminalView : UserControl
{
    private const int BatchLimit = 256 * 1024;
    private readonly ConcurrentQueue<byte[]> _pending = new();
    private readonly SettingsViewModel _settings;
    private readonly IDialogs _dialogs;
    private bool _ready;
    private bool _started;
    private int _flushQueued;

    public TerminalView(SessionTab tab, SettingsViewModel settings, IDialogs dialogs)
    {
        Tab = tab;
        _settings = settings;
        _dialogs = dialogs;
        InitializeComponent();

        // The panel tone behind the glass, so the terminal reads as part of the
        // pane and there is no white flash before the page paints.
        Web.DefaultBackgroundColor = Windows.UI.Color.FromArgb(255, 0x0B, 0x0D, 0x15);
        tab.Session.Output += OnOutput;
        settings.Changed += PushSettings;
        Loaded += OnLoaded;
    }

    public SessionTab Tab { get; }

    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        Loaded -= OnLoaded;
        try
        {
            await Web.EnsureCoreWebView2Async();
            var core = Web.CoreWebView2;
            var folder = Path.Combine(AppContext.BaseDirectory, "Assets", "Terminal");
            core.SetVirtualHostNameToFolderMapping("terminal.local", folder, CoreWebView2HostResourceAccessKind.DenyCors);

            var s = core.Settings;
            s.AreDefaultContextMenusEnabled = false;
            s.AreBrowserAcceleratorKeysEnabled = false;
            s.IsStatusBarEnabled = false;
            s.IsZoomControlEnabled = false;
            s.IsPinchZoomEnabled = false;
            s.IsSwipeNavigationEnabled = false;
            s.IsGeneralAutofillEnabled = false;
            s.IsPasswordAutosaveEnabled = false;
#if DEBUG
            s.AreDevToolsEnabled = true;
#else
            s.AreDevToolsEnabled = false;
#endif
            core.WebMessageReceived += OnMessage;

            // Nothing but the terminal page may load in here.
            core.NavigationStarting += (_, e) =>
            {
                if (!e.Uri.StartsWith("https://terminal.local/", StringComparison.OrdinalIgnoreCase)) e.Cancel = true;
            };
            core.NewWindowRequested += (_, e) => e.Handled = true;

            core.Navigate("https://terminal.local/terminal.html");
        }
        catch (Exception error)
        {
            Failure.Text = "The terminal could not start. LuciRift SSH needs the Microsoft Edge WebView2 Runtime, which comes with Windows 11 and can be installed from Microsoft for Windows 10. (" + error.Message + ")";
            Failure.Visibility = Visibility.Visible;
            AppLog.Write("WebView2 failed: " + error.Message);
            Start();
        }
    }

    /// <summary>Connects once, as soon as the terminal can show what the
    /// server says.</summary>
    private void Start()
    {
        if (_started) return;
        _started = true;
        _ = SessionsViewModel.StartAsync(Tab);
    }

    public void FocusTerminal()
    {
        if (!_ready) return;
        Web.Focus(FocusState.Programmatic);
        Post(new JsonObject { ["type"] = "focus" });
    }

    public void Detach()
    {
        Tab.Session.Output -= OnOutput;
        _settings.Changed -= PushSettings;
        try
        {
            Web.Close();
        }
        catch (Exception)
        {
            // Already gone.
        }
    }

    // ---- Output -------------------------------------------------------------

    private void OnOutput(byte[] data)
    {
        _pending.Enqueue(data);
        if (Interlocked.Exchange(ref _flushQueued, 1) == 0)
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, Flush);
        }
    }

    private void Flush()
    {
        Interlocked.Exchange(ref _flushQueued, 0);
        if (!_ready || Web.CoreWebView2 is null) return;

        using var batch = new MemoryStream();
        while (_pending.TryPeek(out var chunk))
        {
            if (batch.Length > 0 && batch.Length + chunk.Length > BatchLimit) break;
            _pending.TryDequeue(out _);
            batch.Write(chunk);
        }

        if (batch.Length > 0)
        {
            Post(new JsonObject { ["type"] = "output", ["data"] = Convert.ToBase64String(batch.GetBuffer(), 0, (int)batch.Length) });
        }

        if (!_pending.IsEmpty && Interlocked.Exchange(ref _flushQueued, 1) == 0)
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Flush);
        }
    }

    private void Post(JsonObject message)
    {
        try
        {
            Web.CoreWebView2?.PostWebMessageAsJson(message.ToJsonString());
        }
        catch (Exception)
        {
            // The view is closing.
        }
    }

    private void PushSettings()
    {
        var s = _settings.Current;
        Post(new JsonObject
        {
            ["type"] = "settings",
            ["fontSize"] = s.FontSize,
            ["cursorStyle"] = s.CursorStyle,
            ["cursorBlink"] = s.CursorBlink,
            ["scrollback"] = s.Scrollback,
            ["copyOnSelect"] = s.CopyOnSelect,
            ["rightClickPaste"] = s.RightClickPaste,
        });
    }

    // ---- Messages from the page ----------------------------------------

    private async void OnMessage(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        JsonNode? message;
        try
        {
            message = JsonNode.Parse(args.WebMessageAsJson);
        }
        catch (JsonException)
        {
            return;
        }
        if (message is null) return;

        try
        {
            await HandleAsync(message);
        }
        catch (Exception error)
        {
            AppLog.Write($"Terminal bridge error ({(string?)message["type"]}): {error.Message}");
        }
    }

    private async Task HandleAsync(JsonNode message)
    {
        switch ((string?)message["type"])
        {
            case "ready":
                _ready = true;
                PushSettings();
                Flush();
                Start();
                break;
            case "input":
                Tab.Session.Send((string?)message["data"] ?? string.Empty);
                break;
            case "resize":
                Tab.Session.Resize((int?)message["cols"] ?? 0, (int?)message["rows"] ?? 0);
                break;
            case "title":
                Tab.RemoteTitle = (string?)message["title"] ?? string.Empty;
                break;
            case "copy":
                Copy((string?)message["text"]);
                break;
            case "pasteRequest":
                await PasteAsync();
                break;
            case "contextMenu":
                ShowMenu((double?)message["x"] ?? 0, (double?)message["y"] ?? 0, (bool?)message["hasSelection"] ?? false);
                break;
            case "link":
                await OpenLinkAsync((string?)message["url"]);
                break;
        }
    }

    private static void Copy(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
    }

    private async Task PasteAsync()
    {
        string text;
        try
        {
            var content = Clipboard.GetContent();
            if (!content.Contains(StandardDataFormats.Text)) return;
            text = await content.GetTextAsync();
        }
        catch (Exception)
        {
            return;
        }
        if (string.IsNullOrEmpty(text)) return;

        var trimmed = text.TrimEnd('\r', '\n');
        if (_settings.Current.ConfirmMultilinePaste && trimmed.Contains('\n'))
        {
            if (!await _dialogs.ConfirmPasteAsync(text))
            {
                FocusTerminal();
                return;
            }
        }

        Post(new JsonObject { ["type"] = "paste", ["text"] = text });
    }

    private void ShowMenu(double x, double y, bool hasSelection)
    {
        var menu = new MenuFlyout();
        var copy = new MenuFlyoutItem { Text = "Copy", Icon = new FontIcon { Glyph = "" }, IsEnabled = hasSelection };
        copy.KeyboardAcceleratorTextOverride = "Ctrl+Shift+C";
        copy.Click += (_, _) => Post(new JsonObject { ["type"] = "copySelection" });
        var paste = new MenuFlyoutItem { Text = "Paste", Icon = new FontIcon { Glyph = "" }, KeyboardAcceleratorTextOverride = "Ctrl+V" };
        paste.Click += async (_, _) => await PasteAsync();
        var all = new MenuFlyoutItem { Text = "Select all", Icon = new FontIcon { Glyph = "" }, KeyboardAcceleratorTextOverride = "Ctrl+Shift+A" };
        all.Click += (_, _) => Post(new JsonObject { ["type"] = "selectAll" });
        var clear = new MenuFlyoutItem { Text = "Clear scrollback", Icon = new FontIcon { Glyph = "" } };
        clear.Click += (_, _) => Post(new JsonObject { ["type"] = "clear" });
        menu.Items.Add(copy);
        menu.Items.Add(paste);
        menu.Items.Add(all);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(clear);
        menu.ShowAt(Web, new FlyoutShowOptions { Position = new Windows.Foundation.Point(x, y) });
    }

    private static async Task OpenLinkAsync(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return;
        await Windows.System.Launcher.LaunchUriAsync(uri);
    }
}
