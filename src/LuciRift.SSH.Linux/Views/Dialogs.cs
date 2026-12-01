using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LuciRift.SSH.Models;
using LuciRift.SSH.Services;
using LuciRift.SSH.ViewModels;

namespace LuciRift.SSH.Views;

/// <summary>
/// The app's questions, as small modal windows in the app's own style.
/// </summary>
/// <remarks>
/// <para>
/// Real windows rather than overlays inside the main window: the terminal is
/// a native WebKitGTK window embedded in the app, and it would be drawn on
/// top of anything Avalonia painted over it, so a question raised while a
/// terminal is showing would be hidden behind it.
/// </para>
/// <para>
/// The host key question can arrive from a background thread while another
/// question is up, so every dialog goes through one gate and onto the UI
/// thread, as on Windows.
/// </para>
/// </remarks>
public sealed class Dialogs : IDialogs
{
    private readonly Window _owner;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public Dialogs(Window owner) => _owner = owner;

    private static IBrush Find(string key) =>
        Application.Current?.TryGetResource(key, null, out var value) == true && value is IBrush brush ? brush : Brushes.Transparent;

    /// <summary>Runs a dialog on the UI thread, one at a time, from any
    /// thread.</summary>
    private async Task<T> OnUi<T>(Func<Task<T>> work)
    {
        await _gate.WaitAsync();
        try
        {
            return await Dispatcher.UIThread.InvokeAsync(work);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// A sheet: eyebrow, title, body, then the buttons on the right.
    /// Returns the index of the button pressed, or -1 for Escape or closing.
    /// </summary>
    private Task<int> ShowAsync(string eyebrow, string title, Control body, params (string Label, string Kind)[] buttons) =>
        ShowAsync(eyebrow, title, body, null, buttons);

    private async Task<int> ShowAsync(string eyebrow, string title, Control body, Action<Action<int>>? hook, params (string Label, string Kind)[] buttons)
    {
        var result = -1;
        var window = new Window
        {
            Title = title,
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Find("StrongFillBrush"),
            MinWidth = 480,
            MaxWidth = 640,
        };

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right };
        Button? main = null;
        for (var i = 0; i < buttons.Length; i++)
        {
            var index = i;
            var button = new Button { Content = buttons[i].Label };
            if (buttons[i].Kind.Length > 0) button.Classes.Add(buttons[i].Kind);
            button.Click += (_, _) =>
            {
                result = index;
                window.Close();
            };
            row.Children.Add(button);
            if (buttons[i].Kind is "primary" or "danger") main ??= button;
        }

        var heading = new StackPanel { Spacing = 4 };
        heading.Children.Add(Text(eyebrow, "eyebrow"));
        heading.Children.Add(new TextBlock { Classes = { "sectionTitle" }, Text = title, TextWrapping = TextWrapping.Wrap });

        var content = new StackPanel { Spacing = 18, Margin = new Thickness(28, 26, 28, 24), Width = 520 };
        content.Children.Add(heading);
        content.Children.Add(body);
        content.Children.Add(row);
        window.Content = content;

        window.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                result = -1;
                window.Close();
            }
        };

        hook?.Invoke(index =>
        {
            result = index;
            window.Close();
        });

        // A sheet with a field focuses the field; otherwise the main button
        // takes focus, so Enter answers it.
        window.Opened += (_, _) =>
        {
            var field = FirstField(body);
            if (hook is not null && field is not null) field.Focus();
            else main?.Focus();
        };

        await window.ShowDialog(_owner);
        return result;
    }

    private static TextBox? FirstField(Control control) => control switch
    {
        TextBox box when box.IsVisible => box,
        Panel panel => panel.Children.OfType<Control>().Select(FirstField).FirstOrDefault(f => f is not null),
        Decorator { Child: Control child } => FirstField(child),
        ContentControl { Content: Control content } => FirstField(content),
        _ => null,
    };

    private static TextBlock Text(string text, string kind) => new() { Classes = { kind }, Text = text };

    private static TextBlock Body(string text) => new() { Classes = { "body" }, Text = text, TextWrapping = TextWrapping.Wrap };

    private static TextBox Password(string placeholder) => new()
    {
        PasswordChar = '•',
        PlaceholderText = placeholder,
        Classes = { "revealPasswordButton" },
    };

    private static Border Notice(string text, string kind)
    {
        var border = new Border { Classes = { "notice" }, Child = new TextBlock { Text = text } };
        if (kind.Length > 0) border.Classes.Add(kind);
        return border;
    }

    private static void EnterFinishes(TextBox box, Action<int> finish) =>
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                finish(1);
            }
        };

    private static string Count(int n, string one, string many) => n == 1 ? "1 " + one : n + " " + many;

    public Task<bool> ConfirmAsync(string title, string message, string primary, bool danger) =>
        OnUi(async () =>
        {
            var pick = await ShowAsync(
                danger ? "ARE YOU SURE" : "CONFIRM",
                title,
                Body(message),
                ("Cancel", string.Empty),
                (primary, danger ? "danger" : "primary"));
            return pick == 1;
        });

    public Task<bool> ConfirmHostKeyAsync(string host, int port, string keyType, string fingerprint, HostKeyVerdict verdict) =>
        OnUi(async () =>
        {
            var endpoint = port == 22 ? host : $"{host}:{port}";
            var body = new StackPanel { Spacing = 14 };

            if (verdict == HostKeyVerdict.Changed)
            {
                body.Children.Add(Notice(
                    "This server's host key is different from the one trusted before. That happens when a server is reinstalled, but it is also exactly what someone intercepting the connection would look like. Only continue if you know why it changed.",
                    "bad"));
            }
            else
            {
                body.Children.Add(Body($"This is the first connection to {endpoint} from this computer. Check the fingerprint against the server (for example, ssh-keygen -lf /etc/ssh/ssh_host_{ShortType(keyType)}_key.pub) before trusting it."));
            }

            var lines = new StackPanel { Spacing = 6 };
            lines.Children.Add(Text(keyType.ToUpperInvariant() + " KEY", "label"));
            lines.Children.Add(new SelectableTextBlock
            {
                Classes = { "mono" },
                Foreground = Find("FgBrush"),
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                Text = HostKeyPolicy.Display(fingerprint),
            });
            body.Children.Add(new Border { Classes = { "inset" }, Child = lines });

            var pick = await ShowAsync(
                verdict == HostKeyVerdict.Changed ? "HOST KEY CHANGED" : "NEW HOST",
                verdict == HostKeyVerdict.Changed ? $"Warning: {endpoint} has a new key" : $"Trust {endpoint}?",
                body,
                ("Cancel", string.Empty),
                verdict == HostKeyVerdict.Changed ? ("Trust the new key", "danger") : ("Trust and connect", "primary"));
            return pick == 1;
        });

    private static string ShortType(string keyType) => keyType switch
    {
        var t when t.Contains("ed25519", StringComparison.OrdinalIgnoreCase) => "ed25519",
        var t when t.Contains("ecdsa", StringComparison.OrdinalIgnoreCase) => "ecdsa",
        _ => "rsa",
    };

    public Task<PasswordAnswer?> AskPasswordAsync(ServerRecord server, string? reason) =>
        OnUi(async () =>
        {
            var body = new StackPanel { Spacing = 12 };
            body.Children.Add(Body(reason ?? $"Enter the password for {server.Address}."));
            var box = Password("Password");
            var remember = new CheckBox { Content = "Save the password on this computer", IsChecked = true };
            body.Children.Add(box);
            body.Children.Add(remember);

            var pick = await ShowAsync("PASSWORD", server.DisplayName, body, finish => EnterFinishes(box, finish),
                ("Cancel", string.Empty), ("Connect", "primary"));
            var typed = box.Text ?? string.Empty;
            return pick == 1 && typed.Length > 0 ? new PasswordAnswer(typed, remember.IsChecked == true) : null;
        });

    public Task<string?> AskTextAsync(string title, string label, string initial) =>
        OnUi(async () =>
        {
            var box = new TextBox { Text = initial, PlaceholderText = label };
            box.AttachedToVisualTree += (_, _) => box.SelectAll();
            var body = new StackPanel { Spacing = 8 };
            body.Children.Add(Text(label.ToUpperInvariant(), "label"));
            body.Children.Add(box);
            var pick = await ShowAsync("SFTP", title, body, finish => EnterFinishes(box, finish),
                ("Cancel", string.Empty), ("OK", "primary"));
            return pick == 1 && !string.IsNullOrWhiteSpace(box.Text) ? box.Text.Trim() : null;
        });

    public Task<bool> ConfirmPasteAsync(string text) =>
        OnUi(async () =>
        {
            var lines = text.TrimEnd('\r', '\n').Split('\n');
            var body = new StackPanel { Spacing = 12 };
            body.Children.Add(Body($"You are about to paste {lines.Length} lines. Each line that ends in a newline may run as a command as soon as it arrives."));
            body.Children.Add(new Border
            {
                Classes = { "inset" },
                Padding = new Thickness(0),
                Child = new ScrollViewer
                {
                    MaxHeight = 180,
                    Padding = new Thickness(16, 12),
                    HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                    Content = new TextBlock
                    {
                        Classes = { "mono" },
                        Foreground = Find("FgBrush"),
                        Text = string.Join('\n', lines.Take(40)) + (lines.Length > 40 ? "\n…" : string.Empty),
                    },
                },
            });
            body.Children.Add(Text("This check can be turned off in Settings.", "hint"));
            var pick = await ShowAsync("PASTE", "Paste several lines?", body, ("Cancel", string.Empty), ("Paste", "primary"));
            return pick == 1;
        });

    public Task<string?> AskBackupPasswordAsync(int servers, int withPasswords) =>
        OnUi(async () =>
        {
            string? problem = null;
            while (true)
            {
                var body = new StackPanel { Spacing = 12 };
                if (problem is not null) body.Children.Add(Notice(problem, "bad"));
                body.Children.Add(Body(withPasswords == 0
                    ? $"The backup will hold {Count(servers, "server", "servers")} and the trusted host keys. None of them has a saved password."
                    : $"The backup will hold {Count(servers, "server", "servers")}, {Count(withPasswords, "saved password", "saved passwords")} and the trusted host keys. Choose a password for the file: it is needed to restore it, on this computer or any other, Windows or Linux."));

                var include = new CheckBox { Content = "Include saved passwords (encrypted with the backup password)", IsChecked = withPasswords > 0 };
                var first = Password("Backup password");
                var second = Password("Type it again");
                var fields = new StackPanel { Spacing = 8 };
                fields.Children.Add(first);
                fields.Children.Add(second);
                fields.Children.Add(new TextBlock
                {
                    Classes = { "hint" },
                    TextWrapping = TextWrapping.Wrap,
                    Text = "AES-256 with a key derived from this password. There is no way to recover a forgotten backup password.",
                });
                void Sync() => fields.IsVisible = include.IsChecked == true;
                include.IsCheckedChanged += (_, _) => Sync();
                Sync();
                body.Children.Add(include);
                body.Children.Add(fields);

                var pick = await ShowAsync("BACKUP", "Back up your servers", body, finish => EnterFinishes(second, finish),
                    ("Cancel", string.Empty), ("Save backup", "primary"));
                if (pick != 1) return null;
                if (include.IsChecked != true) return string.Empty;
                var password = first.Text ?? string.Empty;
                if (password.Length < 8)
                {
                    problem = "Use a backup password of at least 8 characters.";
                    continue;
                }
                if (password != (second.Text ?? string.Empty))
                {
                    problem = "The two passwords are not the same.";
                    continue;
                }
                return password;
            }
        });

    public Task<string?> AskRestorePasswordAsync(string? problem) =>
        OnUi(async () =>
        {
            var body = new StackPanel { Spacing = 12 };
            if (problem is not null) body.Children.Add(Notice(problem, "bad"));
            body.Children.Add(Body("This backup is encrypted. Enter the password it was saved with."));
            var box = Password("Backup password");
            body.Children.Add(box);
            var pick = await ShowAsync("RESTORE", "Unlock the backup", body, finish => EnterFinishes(box, finish),
                ("Cancel", string.Empty), ("Unlock", "primary"));
            var typed = box.Text ?? string.Empty;
            return pick == 1 && typed.Length > 0 ? typed : null;
        });
}
