using LuciRift.SSH.Models;
using LuciRift.SSH.Services;

namespace LuciRift.SSH.ViewModels;

/// <summary>The answer to a password prompt.</summary>
public sealed record PasswordAnswer(string Password, bool Remember);

/// <summary>
/// Everything the view models need to ask a person, implemented by the
/// window with glass-styled dialogs.
/// </summary>
/// <remarks>An interface so view models never touch XAML and the questions
/// they ask can be answered by a test.</remarks>
public interface IDialogs
{
    Task<bool> ConfirmHostKeyAsync(string host, int port, string keyType, string fingerprint, HostKeyVerdict verdict);

    Task<PasswordAnswer?> AskPasswordAsync(ServerRecord server, string? reason);

    Task<bool> ConfirmAsync(string title, string message, string primary, bool danger);

    Task<string?> AskTextAsync(string title, string label, string initial);

    Task<bool> ConfirmPasteAsync(string text);
}
