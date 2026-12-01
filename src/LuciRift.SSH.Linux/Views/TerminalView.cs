using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using LuciRift.SSH.Design;
using LuciRift.SSH.Services;
using LuciRift.SSH.ViewModels;

namespace LuciRift.SSH.Views;

/// <summary>
/// One terminal: the same xterm.js page as on Windows, in WebKitGTK, wired
/// to one SSH session.
/// </summary>
/// <remarks>
/// <para>
/// The page is loaded from the app's own folder as a file. Messages from the
/// page arrive through <c>invokeCSharpAction</c>; messages to it are posted
/// by calling <c>window.luciriftReceive</c>. The shapes are the ones
/// terminal.js documents, so the page is shared with Windows unchanged.
/// </para>
/// <para>
/// Output is queued from the session's background thread and sent in
/// batches on the UI thread, as on Windows, so a burst like <c>cat</c> of a
/// big file is a few dozen calls into the page rather than thousands.
/// </para>
/// </remarks>
public sealed class TerminalView : Grid
{
    private const int BatchLimit = 192 * 1024;
    private readonly ConcurrentQueue<byte[]> _pending = new();
    private readonly SettingsViewModel _settings;
    private readonly IDialogs _dialogs;
    private readonly NativeWebView _web;
    private readonly TextBlock _failure;
    private bool _loaded;
    private bool _ready;
    private bool _started;
    private int _flushQueued;
    private bool _flushing;

    public TerminalView(SessionTab tab, SettingsViewModel settings, IDialogs dialogs)
    {
        Tab = tab;
        _settings = settings;
        _dialogs = dialogs;

        Background = Find("TerminalBrush");
        _web = new NativeWebView { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
        _web.EnvironmentRequested += OnEnvironment;
        _web.WebMessageReceived += OnMessage;
        _web.NavigationStarted += OnNavigationStarted;
        _web.NavigationCompleted += OnNavigationCompleted;
        _web.NewWindowRequested += (_, e) => e.Handled = true;
        Children.Add(_web);

        _failure = new TextBlock
        {
            Margin = new Thickness(24),
            TextWrapping = TextWrapping.Wrap,
            Foreground = Find("BadBrush"),
            IsVisible = false,
        };
        Children.Add(_failure);

        tab.Session.Output += OnOutput;
        settings.Changed += PushSettings;

        var page = Path.Combine(AppContext.BaseDirectory, "Assets", "Terminal", "terminal.html");
        if (File.Exists(page))
        {
            _web.Source = new Uri(page);
        }
        else
        {
            Fail("The terminal page is missing from the install (" + page + "). Reinstall LuciRift SSH.");
        }
    }

    public SessionTab Tab { get; }

    private static IBrush Find(string key) =>
        Application.Current?.TryGetResource(key, null, out var value) == true && value is IBrush brush ? brush : Brushes.Black;

    private void OnEnvironment(object? sender, WebViewEnvironmentRequestedEventArgs args)
    {
#if DEBUG
        args.EnableDevTools = true;
#else
        args.EnableDevTools = false;
#endif
        if (args is GtkWebViewEnvironmentRequestedEventArgs gtk)
        {
            // Nothing the terminal page stores is worth keeping, and nothing
            // should be written to disk on its behalf.
            gtk.EphemeralDataManager = true;
            gtk.ForceX11GdkBackend = true;
        }
    }

    private void Fail(string message)
    {
        _failure.Text = message;
        _failure.IsVisible = true;
        _web.IsVisible = false;
        AppLog.Write("Terminal: " + message);
        Start();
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
        _web.Focus();
        Post(new JsonObject { ["type"] = "focus" });
    }

    public void Detach()
    {
        Tab.Session.Output -= OnOutput;
        _settings.Changed -= PushSettings;
    }

    // ---- Navigation ----------------------------------------------------------

    private void OnNavigationStarted(object? sender, WebViewNavigationStartingEventArgs args)
    {
        // Nothing but the terminal page may load in here. Links are opened in
        // the browser by the page asking, never by navigating.
        if (args.Request is { IsFile: true }) return;
        args.Cancel = true;
    }

    private void OnNavigationCompleted(object? sender, WebViewNavigationCompletedEventArgs args)
    {
        _loaded = true;
        // In case the page said "ready" before the bridge was listening.
        if (!_ready) Post(new JsonObject { ["type"] = "hello" }, force: true);
    }

    // ---- Output --------------------------------------------------------------

    private void OnOutput(byte[] data)
    {
        _pending.Enqueue(data);
        if (Interlocked.Exchange(ref _flushQueued, 1) == 0)
        {
            Dispatcher.UIThread.Post(() => _ = FlushAsync(), DispatcherPriority.Background);
        }
    }

    private async Task FlushAsync()
    {
        Interlocked.Exchange(ref _flushQueued, 0);
        if (!_ready || _flushing) return;
        _flushing = true;
        try
        {
            while (!_pending.IsEmpty)
            {
                using var batch = new MemoryStream();
                while (_pending.TryPeek(out var chunk))
                {
                    if (batch.Length > 0 && batch.Length + chunk.Length > BatchLimit) break;
                    _pending.TryDequeue(out _);
                    batch.Write(chunk);
                }
                if (batch.Length == 0) break;
                await PostAsync(new JsonObject
                {
                    ["type"] = "output",
                    ["data"] = Convert.ToBase64String(batch.GetBuffer(), 0, (int)batch.Length),
                });
            }
        }
        finally
        {
            _flushing = false;
        }
    }

    private void Post(JsonObject message, bool force = false) => _ = PostAsync(message, force);

    /// <summary>Hands a message to the page. Awaited for output, so batches
    /// arrive in order and the page is never flooded.</summary>
    private async Task PostAsync(JsonObject message, bool force = false)
    {
        if (!_loaded || (!_ready && !force)) return;
        try
        {
            // The JSON is a valid JavaScript expression as it stands.
            await _web.InvokeScript("window.luciriftReceive && window.luciriftReceive(" + message.ToJsonString() + ")");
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

    // ---- Messages from the page ------------------------------------------

    private async void OnMessage(object? sender, WebMessageReceivedEventArgs args)
    {
        JsonNode? message;
        try
        {
            message = JsonNode.Parse(args.Body ?? string.Empty);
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
                _loaded = true;
                PushSettings();
                await FlushAsync();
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
                await CopyAsync((string?)message["text"]);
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

    private async Task CopyAsync(string? text)
    {
        if (string.IsNullOrEmpty(text) || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        await clipboard.SetTextAsync(text);
    }

    private async Task PasteAsync()
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        string? text;
        try
        {
            text = await clipboard.TryGetTextAsync();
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
        static MenuItem Item(string header, string icon, string? gesture) => new()
        {
            Header = header,
            Icon = new Icon { Kind = icon },
            InputGesture = gesture is null ? null : Avalonia.Input.KeyGesture.Parse(gesture),
        };

        var copy = Item("Copy", "copy", "Ctrl+Shift+C");
        copy.IsEnabled = hasSelection;
        copy.Click += (_, _) => Post(new JsonObject { ["type"] = "copySelection" });
        var paste = Item("Paste", "paste", "Ctrl+V");
        paste.Click += async (_, _) => await PasteAsync();
        var all = Item("Select all", "select", "Ctrl+Shift+A");
        all.Click += (_, _) => Post(new JsonObject { ["type"] = "selectAll" });
        var clear = Item("Clear scrollback", "eraser", null);
        clear.Click += (_, _) => Post(new JsonObject { ["type"] = "clear" });

        var menu = new ContextMenu
        {
            ItemsSource = new object[] { copy, paste, all, new Separator(), clear },
            Placement = PlacementMode.Pointer,
            HorizontalOffset = 0,
            VerticalOffset = 0,
        };
        menu.PlacementRect = new Rect(x, y, 1, 1);
        menu.Placement = PlacementMode.AnchorAndGravity;
        menu.PlacementAnchor = Avalonia.Controls.Primitives.PopupPositioning.PopupAnchor.TopLeft;
        menu.PlacementGravity = Avalonia.Controls.Primitives.PopupPositioning.PopupGravity.BottomRight;
        menu.Open(this);
    }

    private async Task OpenLinkAsync(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return;
        if (TopLevel.GetTopLevel(this)?.Launcher is { } launcher) await launcher.LaunchUriAsync(uri);
    }
}
