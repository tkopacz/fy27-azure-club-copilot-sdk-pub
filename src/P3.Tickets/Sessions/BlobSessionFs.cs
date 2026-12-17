using Azure.Storage.Blobs;
using Microsoft.Copilot;
using Microsoft.Copilot.Rpc;

namespace AzureClub.Tickets.Sessions;

/// <summary>
/// Provider sessionFs dla jednej sesji: runtime Copilota zapisuje stan sesji (<c>/state</c>: events.jsonl, workspace.yaml…)
/// nie na dysku instancji, lecz w blobach pod prefiksem tenanta, więc każda instancja może wznowić sesję innej.
/// </summary>
public sealed class BlobSessionFs(BlobContainerClient container, string tenant, string sessionId, Func<bool>? isSessionDeleted = null) : SessionFsProvider
{
    private readonly BlobFileSystem _fs = new(container, BlobFileSystem.Prefix(tenant, sessionId), isSessionDeleted);

    public Task<int> DeleteAllAsync(CancellationToken ct = default) => _fs.DeleteAllAsync(ct);

    protected override Task<string> ReadFileAsync(string path, CancellationToken cancellationToken) => _fs.ReadAsync(path, cancellationToken);

    protected override Task WriteFileAsync(string path, string content, int? mode, CancellationToken cancellationToken) =>
        _fs.WriteAsync(path, content, cancellationToken);

    protected override Task AppendFileAsync(string path, string content, int? mode, CancellationToken cancellationToken) =>
        _fs.AppendAsync(path, content, cancellationToken);

    protected override async Task<bool> ExistsAsync(string path, CancellationToken cancellationToken) =>
        IsVirtual(path) || await _fs.ExistsAsync(path, cancellationToken).ConfigureAwait(false);

    protected override async Task<SessionFsStatResult> StatAsync(string path, CancellationToken cancellationToken)
    {
        if (IsVirtual(path) && !await _fs.ExistsAsync(path, cancellationToken).ConfigureAwait(false))
            return new SessionFsStatResult { IsFile = false, IsDirectory = true, Size = 0, Mtime = DateTime.UtcNow, Birthtime = DateTime.UtcNow };

        var entry = await _fs.StatAsync(path, cancellationToken).ConfigureAwait(false);
        return new SessionFsStatResult { IsFile = entry.IsFile, IsDirectory = entry.IsDirectory, Size = entry.Size, Mtime = entry.Mtime.UtcDateTime, Birthtime = entry.Birthtime.UtcDateTime };
    }

    protected override Task MakeDirectoryAsync(string path, bool recursive, int? mode, CancellationToken cancellationToken) =>
        _fs.CreateDirectoryAsync(path, cancellationToken);

    protected override async Task<IList<string>> ReadDirectoryAsync(string path, CancellationToken cancellationToken) =>
        (await ListEntriesAsync(path, cancellationToken).ConfigureAwait(false)).Select(w => w.Name).ToList();

    protected override async Task<IList<SessionFsReaddirWithTypesEntry>> ReadDirectoryWithTypesAsync(string path, CancellationToken cancellationToken) =>
        (await ListEntriesAsync(path, cancellationToken).ConfigureAwait(false)).Select(w => new SessionFsReaddirWithTypesEntry
        {
            Name = w.Name,
            Type = w.IsDirectory ? SessionFsReaddirWithTypesEntryType.Directory : SessionFsReaddirWithTypesEntryType.File,
        }).ToList();

    protected override Task RemoveAsync(string path, bool recursive, bool force, CancellationToken cancellationToken) =>
        _fs.DeleteAsync(path, recursive, force, cancellationToken);

    protected override Task RenameAsync(string src, string dest, CancellationToken cancellationToken) =>
        _fs.RenameAsync(src, dest, cancellationToken);

    // Korzenie sesji istnieją zawsze, nawet zanim cokolwiek do nich zapisano.
    private static bool IsVirtual(string path) => path.Replace('\\', '/').TrimEnd('/') is "/work" or "/state" or "";

    private async Task<IReadOnlyList<DirectoryEntry>> ListEntriesAsync(string path, CancellationToken ct)
    {
        try
        {
            return await _fs.ListAsync(path, ct).ConfigureAwait(false);
        }
        catch (DirectoryNotFoundException) when (IsVirtual(path))
        {
            return [];
        }
    }
}
