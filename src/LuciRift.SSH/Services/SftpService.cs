using Renci.SshNet;

namespace LuciRift.SSH.Services;

/// <summary>One row of a remote directory listing.</summary>
public sealed record RemoteEntry(string Name, string FullName, bool IsDirectory, bool IsLink, long Length, DateTime Modified, string Permissions);

/// <summary>
/// Remote file operations on top of a session's SFTP client.
/// </summary>
/// <remarks>Every call is async and off the UI thread; transfers report
/// progress as a fraction from 0 to 1.</remarks>
public sealed class SftpService
{
    private readonly SshSession _session;

    public SftpService(SshSession session) => _session = session;

    public async Task<string> HomeAsync()
    {
        var sftp = await _session.GetSftpAsync();
        return sftp.WorkingDirectory;
    }

    public async Task<List<RemoteEntry>> ListAsync(string path, CancellationToken cancel = default)
    {
        var sftp = await _session.GetSftpAsync();
        var list = new List<RemoteEntry>();
        await foreach (var file in sftp.ListDirectoryAsync(path, cancel))
        {
            if (file.Name is "." or "..") continue;
            list.Add(new RemoteEntry(
                file.Name,
                file.FullName,
                file.IsDirectory,
                file.IsSymbolicLink,
                file.Length,
                file.LastWriteTime,
                Permissions(file)));
        }
        return list
            .OrderByDescending(e => e.IsDirectory)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task UploadAsync(string localPath, string remoteDirectory, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        var sftp = await _session.GetSftpAsync();
        var remote = Combine(remoteDirectory, Path.GetFileName(localPath));
        await using var stream = File.OpenRead(localPath);
        var total = Math.Max(1, stream.Length);
        await Task.Run(() => sftp.UploadFile(stream, remote, true, sent => progress?.Report((double)sent / total)), cancel);
        progress?.Report(1);
    }

    public async Task DownloadAsync(string remotePath, long length, string localPath, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        var sftp = await _session.GetSftpAsync();
        await using var stream = File.Create(localPath);
        var total = Math.Max(1, length);
        await Task.Run(() => sftp.DownloadFile(remotePath, stream, got => progress?.Report((double)got / total)), cancel);
        progress?.Report(1);
    }

    public async Task CreateDirectoryAsync(string path)
    {
        var sftp = await _session.GetSftpAsync();
        await sftp.CreateDirectoryAsync(path);
    }

    public async Task DeleteAsync(RemoteEntry entry)
    {
        var sftp = await _session.GetSftpAsync();
        if (entry.IsDirectory && !entry.IsLink) await sftp.DeleteDirectoryAsync(entry.FullName);
        else await sftp.DeleteFileAsync(entry.FullName, CancellationToken.None);
    }

    public async Task RenameAsync(string from, string to)
    {
        var sftp = await _session.GetSftpAsync();
        await sftp.RenameFileAsync(from, to, CancellationToken.None);
    }

    /// <summary>Joins remote paths with forward slashes whatever this
    /// machine uses.</summary>
    public static string Combine(string directory, string name) =>
        directory.EndsWith('/') ? directory + name : directory + "/" + name;

    /// <summary>The parent of a remote path, stopping at the root.</summary>
    public static string Parent(string path)
    {
        var trimmed = path.TrimEnd('/');
        var cut = trimmed.LastIndexOf('/');
        return cut <= 0 ? "/" : trimmed[..cut];
    }

    private static string Permissions(Renci.SshNet.Sftp.ISftpFile f)
    {
        static char Bit(bool on, char c) => on ? c : '-';
        return string.Concat(
            f.IsDirectory ? 'd' : f.IsSymbolicLink ? 'l' : '-',
            Bit(f.OwnerCanRead, 'r'), Bit(f.OwnerCanWrite, 'w'), Bit(f.OwnerCanExecute, 'x'),
            Bit(f.GroupCanRead, 'r'), Bit(f.GroupCanWrite, 'w'), Bit(f.GroupCanExecute, 'x'),
            Bit(f.OthersCanRead, 'r'), Bit(f.OthersCanWrite, 'w'), Bit(f.OthersCanExecute, 'x'));
    }
}
