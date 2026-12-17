using System.Text;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;

namespace AzureClub.Tickets.Sessions;

public sealed record StatEntry(bool IsFile, bool IsDirectory, long Size, DateTimeOffset Mtime, DateTimeOffset Birthtime);

public sealed record DirectoryEntry(string Name, bool IsDirectory);

/// <summary>
/// System plików sesji w Azure Blob Storage pod prefiksem <c>sesje/{tenant}/{sessionId}/</c>. Ścieżki runtime (POSIX) są mapowane na klucze
/// blobów i nie mogą wyjść poza prefiks sesji. Katalogi są wirtualne (prefiksy), a pusty katalog utrzymuje ukryty znacznik.
/// Gdy <paramref name="isSessionDeleted"/> zwraca true, zapisy są ignorowane: runtime potrafi dopisać zdarzenie zamknięcia już po
/// usunięciu sesji i bez tej blokady odtworzyłby jej bloby.
/// </summary>
public sealed class BlobFileSystem(BlobContainerClient container, string prefix, Func<bool>? isSessionDeleted = null)
{
    private const string DirectoryMarker = ".katalog";
    private const int MaxAppendBlockSize = 4 * 1024 * 1024;

    private readonly string _root = prefix.TrimEnd('/');

    private bool WritesBlocked => isSessionDeleted?.Invoke() == true;

    public static string Prefix(string tenant, string sessionId)
    {
        ValidateSegment(tenant, nameof(tenant));
        ValidateSegment(sessionId, nameof(sessionId));
        return $"sesje/{tenant}/{sessionId}/";
    }

    /// <summary>Klucz bloba dla ścieżki runtime; <c>..</c> wychodzące ponad korzeń sesji kończy się wyjątkiem.</summary>
    public static string Key(string prefix, string path)
    {
        var segments = new List<string>();
        foreach (var part in (path ?? "").Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            if (part == "..")
            {
                if (segments.Count == 0) throw new ArgumentException($"Ścieżka wychodzi poza katalog sesji: {path}", nameof(path));
                segments.RemoveAt(segments.Count - 1);
                continue;
            }
            segments.Add(part);
        }
        var root = prefix.TrimEnd('/');
        return segments.Count == 0 ? root : root + "/" + string.Join('/', segments);
    }

    public async Task<string> ReadAsync(string path, CancellationToken ct = default)
    {
        try
        {
            var result = await Blob(path).DownloadContentAsync(ct).ConfigureAwait(false);
            return result.Value.Content.ToString();
        }
        catch (RequestFailedException e) when (e.Status == 404)
        {
            throw new FileNotFoundException($"Brak pliku: {path}", path, e);
        }
    }

    public async Task WriteAsync(string path, string content, CancellationToken ct = default)
    {
        if (WritesBlocked) return;
        await Blob(path).UploadAsync(BinaryData.FromString(content), overwrite: true, ct).ConfigureAwait(false);
    }

    public async Task AppendAsync(string path, string content, CancellationToken ct = default)
    {
        if (WritesBlocked) return;
        var bytes = Encoding.UTF8.GetBytes(content);
        var appendBlob = container.GetAppendBlobClient(Key(prefix, path));
        try
        {
            await AppendInBlocksAsync(appendBlob, bytes, ct).ConfigureAwait(false);
        }
        catch (RequestFailedException e) when (e.Status == 404)
        {
            await appendBlob.CreateIfNotExistsAsync(cancellationToken: ct).ConfigureAwait(false);
            await AppendInBlocksAsync(appendBlob, bytes, ct).ConfigureAwait(false);
        }
        catch (RequestFailedException e) when (e.ErrorCode == "InvalidBlobType")
        {
            // Plik zapisany wcześniej zwykłym zapisem to blob blokowy: dopisanie przez odczyt i ponowny zapis.
            var current = await container.GetBlobClient(Key(prefix, path)).DownloadContentAsync(ct).ConfigureAwait(false);
            await Blob(path).UploadAsync(BinaryData.FromBytes([.. current.Value.Content.ToArray(), .. bytes]), overwrite: true, ct).ConfigureAwait(false);
        }
    }

    public async Task<StatEntry> StatAsync(string path, CancellationToken ct = default)
    {
        var key = Key(prefix, path);
        if (key == _root)
            return new StatEntry(false, true, 0, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);

        try
        {
            var properties = (await container.GetBlobClient(key).GetPropertiesAsync(cancellationToken: ct).ConfigureAwait(false)).Value;
            return new StatEntry(true, false, properties.ContentLength, properties.LastModified, properties.CreatedOn);
        }
        catch (RequestFailedException e) when (e.Status == 404)
        {
        }

        await foreach (var blob in container.GetBlobsAsync(BlobTraits.None, BlobStates.None, key + "/", ct).ConfigureAwait(false))
            return new StatEntry(false, true, 0, blob.Properties.LastModified ?? DateTimeOffset.UnixEpoch, blob.Properties.CreatedOn ?? DateTimeOffset.UnixEpoch);

        throw new FileNotFoundException($"Brak pliku lub katalogu: {path}", path);
    }

    public async Task<bool> ExistsAsync(string path, CancellationToken ct = default)
    {
        try
        {
            await StatAsync(path, ct).ConfigureAwait(false);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
    }

    public async Task CreateDirectoryAsync(string path, CancellationToken ct = default)
    {
        if (WritesBlocked) return;
        var key = Key(prefix, path);
        if (key == _root) return;
        await container.GetBlobClient(key + "/" + DirectoryMarker).UploadAsync(BinaryData.FromString(""), overwrite: true, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DirectoryEntry>> ListAsync(string path, CancellationToken ct = default)
    {
        var key = Key(prefix, path);
        var entries = new List<DirectoryEntry>();
        var seen = false;
        await foreach (var item in container.GetBlobsByHierarchyAsync(BlobTraits.None, BlobStates.None, "/", key + "/", ct).ConfigureAwait(false))
        {
            seen = true;
            if (item.IsPrefix)
                entries.Add(new DirectoryEntry(LastSegment(item.Prefix), true));
            else if (LastSegment(item.Blob.Name) != DirectoryMarker)
                entries.Add(new DirectoryEntry(LastSegment(item.Blob.Name), false));
        }

        if (!seen && key != _root)
            throw new DirectoryNotFoundException($"Brak katalogu: {path}");
        return entries;
    }

    public async Task DeleteAsync(string path, bool recursive, bool force, CancellationToken ct = default)
    {
        var key = Key(prefix, path);
        if (key != _root)
        {
            var deleted = await container.GetBlobClient(key).DeleteIfExistsAsync(cancellationToken: ct).ConfigureAwait(false);
            if (deleted.Value) return;
        }

        var blobs = new List<string>();
        var hasContent = false;
        await foreach (var blob in container.GetBlobsAsync(BlobTraits.None, BlobStates.None, key + "/", ct).ConfigureAwait(false))
        {
            blobs.Add(blob.Name);
            hasContent |= LastSegment(blob.Name) != DirectoryMarker;
        }

        if (blobs.Count == 0)
        {
            if (force) return;
            throw new FileNotFoundException($"Brak pliku lub katalogu: {path}", path);
        }
        if (hasContent && !recursive)
            throw new IOException($"Katalog nie jest pusty: {path}");

        foreach (var blobName in blobs)
            await container.GetBlobClient(blobName).DeleteIfExistsAsync(cancellationToken: ct).ConfigureAwait(false);
    }

    public async Task RenameAsync(string source, string destination, CancellationToken ct = default)
    {
        if (WritesBlocked) return;
        var sourceKey = Key(prefix, source);
        var destinationKey = Key(prefix, destination);
        try
        {
            var file = await container.GetBlobClient(sourceKey).DownloadContentAsync(ct).ConfigureAwait(false);
            await container.GetBlobClient(destinationKey).UploadAsync(file.Value.Content, overwrite: true, ct).ConfigureAwait(false);
            await container.GetBlobClient(sourceKey).DeleteIfExistsAsync(cancellationToken: ct).ConfigureAwait(false);
            return;
        }
        catch (RequestFailedException e) when (e.Status == 404)
        {
        }

        var moved = false;
        var names = new List<string>();
        await foreach (var blob in container.GetBlobsAsync(BlobTraits.None, BlobStates.None, sourceKey + "/", ct).ConfigureAwait(false))
            names.Add(blob.Name);
        foreach (var blobName in names)
        {
            var file = await container.GetBlobClient(blobName).DownloadContentAsync(ct).ConfigureAwait(false);
            await container.GetBlobClient(destinationKey + blobName[sourceKey.Length..]).UploadAsync(file.Value.Content, overwrite: true, ct).ConfigureAwait(false);
            await container.GetBlobClient(blobName).DeleteIfExistsAsync(cancellationToken: ct).ConfigureAwait(false);
            moved = true;
        }
        if (!moved)
            throw new FileNotFoundException($"Brak pliku lub katalogu: {source}", source);
    }

    /// <summary>Usuwa wszystkie bloby sesji (po usunięciu sesji przez właściciela); zwraca liczbę usuniętych blobów.</summary>
    public async Task<int> DeleteAllAsync(CancellationToken ct = default)
    {
        var names = new List<string>();
        await foreach (var blob in container.GetBlobsAsync(BlobTraits.None, BlobStates.None, _root + "/", ct).ConfigureAwait(false))
            names.Add(blob.Name);
        foreach (var blobName in names)
            await container.GetBlobClient(blobName).DeleteIfExistsAsync(cancellationToken: ct).ConfigureAwait(false);
        return names.Count;
    }

    private BlobClient Blob(string path) => container.GetBlobClient(Key(prefix, path));

    private static async Task AppendInBlocksAsync(Azure.Storage.Blobs.Specialized.AppendBlobClient blob, byte[] bytes, CancellationToken ct)
    {
        for (var offset = 0; offset < bytes.Length; offset += MaxAppendBlockSize)
        {
            var length = Math.Min(MaxAppendBlockSize, bytes.Length - offset);
            using var stream = new MemoryStream(bytes, offset, length, writable: false);
            await blob.AppendBlockAsync(stream, cancellationToken: ct).ConfigureAwait(false);
        }
    }

    private static string LastSegment(string key) => key.TrimEnd('/').Split('/')[^1];

    private static void ValidateSegment(string value, string paramName)
    {
        var valid = !string.IsNullOrEmpty(value) && value is not ("." or "..") && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');
        if (!valid) throw new ArgumentException($"Niedozwolony segment ścieżki blobów: '{value}'", paramName);
    }
}
