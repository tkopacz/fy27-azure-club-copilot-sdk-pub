using Azure.Storage.Blobs;
using AzureClub.Tickets.Sessions;

namespace P3.Tickets.Tests;

public class BlobFileSystemKeyTests
{
    [Fact]
    public void Session_prefix_contains_tenant_and_session_id()
    {
        BlobFileSystem.Prefix("contoso", "contoso-anna-0123456789abcdef0123456789abcdef")
            .ShouldBe("sesje/contoso/contoso-anna-0123456789abcdef0123456789abcdef/");
    }

    [Theory]
    [InlineData("../inny", "x")]
    [InlineData("contoso", "../x")]
    [InlineData("con/toso", "x")]
    [InlineData("contoso", "a\\b")]
    [InlineData("", "x")]
    [InlineData("contoso", "")]
    public void Prefix_rejects_unsafe_segments(string tenant, string sessionId)
    {
        Should.Throw<ArgumentException>(() => BlobFileSystem.Prefix(tenant, sessionId));
    }

    [Theory]
    [InlineData("/state/workspace.yaml", "p/state/workspace.yaml")]
    [InlineData("\\state\\workspace.yaml", "p/state/workspace.yaml")]
    [InlineData("state//checkpoints/", "p/state/checkpoints")]
    [InlineData("/state/./files", "p/state/files")]
    [InlineData("/", "p")]
    [InlineData("", "p")]
    public void Runtime_paths_are_normalized_to_blob_keys_under_prefix(string path, string expected)
    {
        BlobFileSystem.Key("p/", path).ShouldBe(expected);
    }

    [Theory]
    [InlineData("/state/../../inna-sesja/events.jsonl")]
    [InlineData("..\\inna-sesja")]
    [InlineData("/../x")]
    public void Escaping_session_prefix_is_impossible(string path)
    {
        Should.Throw<ArgumentException>(() => BlobFileSystem.Key("p/", path));
    }
}

/// <summary>Wymaga Azurite na porcie 10000: <c>podman run -d --name azurite-p3 -p 10000:10000 mcr.microsoft.com/azure-storage/azurite azurite-blob --blobHost 0.0.0.0 --skipApiVersionCheck --loose</c>.</summary>
[Trait("Category", "Integracja")]
public sealed class BlobFileSystemAzuriteTests : IAsyncLifetime
{
    private readonly BlobContainerClient _container =
        new BlobServiceClient("UseDevelopmentStorage=true").GetBlobContainerClient("p3-test-" + Guid.NewGuid().ToString("N"));

    private BlobFileSystem Fs(string sessionId = "contoso-anna-0123456789abcdef0123456789abcdef") =>
        new(_container, BlobFileSystem.Prefix("contoso", sessionId));

    public async Task InitializeAsync() => await _container.CreateIfNotExistsAsync();

    public async Task DisposeAsync() => await _container.DeleteIfExistsAsync();

    [Fact]
    public async Task Write_and_read_preserve_polish_characters_and_blob_lands_under_tenant_prefix()
    {
        var fs = Fs();

        await fs.WriteAsync("/state/workspace.yaml", "tytuł: zażółć gęślą jaźń\n");

        (await fs.ReadAsync("/state/workspace.yaml")).ShouldBe("tytuł: zażółć gęślą jaźń\n");
        var blobs = await BlobNamesAsync();
        blobs.ShouldBe(["sesje/contoso/contoso-anna-0123456789abcdef0123456789abcdef/state/workspace.yaml"]);
    }

    [Fact]
    public async Task Reading_missing_file_throws_FileNotFound()
    {
        await Should.ThrowAsync<FileNotFoundException>(() => Fs().ReadAsync("/state/brak.json"));
    }

    [Fact]
    public async Task Append_creates_file_and_appends_lines_like_events_jsonl()
    {
        var fs = Fs();

        await fs.AppendAsync("/state/events.jsonl", "{\"a\":1}\n");
        await fs.AppendAsync("/state/events.jsonl", "{\"a\":2}\n");
        await fs.AppendAsync("/state/events.jsonl", "{\"a\":3}\n");

        (await fs.ReadAsync("/state/events.jsonl")).ShouldBe("{\"a\":1}\n{\"a\":2}\n{\"a\":3}\n");
        (await fs.StatAsync("/state/events.jsonl")).Size.ShouldBe(24);
    }

    [Fact]
    public async Task Append_to_file_previously_written_normally_also_works()
    {
        var fs = Fs();
        await fs.WriteAsync("/state/log.txt", "a\n");

        await fs.AppendAsync("/state/log.txt", "b\n");

        (await fs.ReadAsync("/state/log.txt")).ShouldBe("a\nb\n");
    }

    [Fact]
    public async Task Atomic_write_via_temp_file_and_rename()
    {
        var fs = Fs();
        await fs.WriteAsync("/state/workspace.yaml", "stare");

        await fs.WriteAsync("/state/workspace.yaml.tmp.1", "nowe");
        await fs.RenameAsync("/state/workspace.yaml.tmp.1", "/state/workspace.yaml");

        (await fs.ReadAsync("/state/workspace.yaml")).ShouldBe("nowe");
        (await fs.ExistsAsync("/state/workspace.yaml.tmp.1")).ShouldBeFalse();
    }

    [Fact]
    public async Task Directories_exist_via_prefixes_and_markers_and_stat_distinguishes_files_from_directories()
    {
        var fs = Fs();
        await fs.CreateDirectoryAsync("/state/checkpoints");
        await fs.WriteAsync("/state/files/a.txt", "x");

        (await fs.ExistsAsync("/state/checkpoints")).ShouldBeTrue();
        (await fs.ExistsAsync("/state/files")).ShouldBeTrue();
        (await fs.ExistsAsync("/state/nie-ma")).ShouldBeFalse();
        (await fs.StatAsync("/state/files")).IsDirectory.ShouldBeTrue();
        (await fs.StatAsync("/state/files/a.txt")).IsFile.ShouldBeTrue();
        await Should.ThrowAsync<FileNotFoundException>(() => fs.StatAsync("/state/nie-ma"));
    }

    [Fact]
    public async Task Directory_listing_shows_files_and_subdirectories_without_markers()
    {
        var fs = Fs();
        await fs.CreateDirectoryAsync("/state/checkpoints");
        await fs.WriteAsync("/state/workspace.yaml", "x");
        await fs.WriteAsync("/state/files/a.txt", "x");

        var entries = await fs.ListAsync("/state");

        entries.Select(w => (w.Name, w.IsDirectory)).ShouldBe(
            [("checkpoints", true), ("files", true), ("workspace.yaml", false)], ignoreOrder: true);
        (await fs.ListAsync("/state/checkpoints")).ShouldBeEmpty();
        await Should.ThrowAsync<DirectoryNotFoundException>(() => fs.ListAsync("/state/nie-ma"));
    }

    [Fact]
    public async Task Deleting_file_and_directory_recursively_and_force_flag()
    {
        var fs = Fs();
        await fs.WriteAsync("/state/files/a.txt", "x");
        await fs.WriteAsync("/state/files/b/c.txt", "x");

        await Should.ThrowAsync<IOException>(() => fs.DeleteAsync("/state/files", recursive: false, force: false));
        await fs.DeleteAsync("/state/files/a.txt", recursive: false, force: false);
        await fs.DeleteAsync("/state/files", recursive: true, force: false);
        await fs.DeleteAsync("/state/files", recursive: true, force: true);

        (await fs.ExistsAsync("/state/files")).ShouldBeFalse();
        await Should.ThrowAsync<FileNotFoundException>(() => fs.DeleteAsync("/state/files", recursive: true, force: false));
    }

    [Fact]
    public async Task Sessions_are_isolated_by_prefixes_and_session_delete_clears_only_its_blobs()
    {
        var anna = Fs("contoso-anna-0123456789abcdef0123456789abcdef");
        var piotr = Fs("contoso-piotr-0123456789abcdef0123456789abcdef");
        await anna.WriteAsync("/state/events.jsonl", "anna");
        await anna.WriteAsync("/state/files/a.txt", "anna");
        await piotr.WriteAsync("/state/events.jsonl", "piotr");

        var deletedCount = await anna.DeleteAllAsync();

        deletedCount.ShouldBe(2);
        (await piotr.ReadAsync("/state/events.jsonl")).ShouldBe("piotr");
        (await BlobNamesAsync()).ShouldBe(["sesje/contoso/contoso-piotr-0123456789abcdef0123456789abcdef/state/events.jsonl"]);
    }

    [Fact]
    public async Task After_session_marked_deleted_late_runtime_writes_do_not_resurrect_blobs()
    {
        var deleted = false;
        var fs = new BlobFileSystem(_container, BlobFileSystem.Prefix("contoso", "contoso-anna-0123456789abcdef0123456789abcdef"), () => deleted);
        await fs.WriteAsync("/state/events.jsonl", "start");

        deleted = true;
        await fs.DeleteAllAsync();
        await fs.AppendAsync("/state/events.jsonl", "session.shutdown");
        await fs.WriteAsync("/state/workspace.yaml", "tytul: x");
        await fs.CreateDirectoryAsync("/state/files");

        (await BlobNamesAsync()).ShouldBeEmpty();
    }

    private async Task<List<string>> BlobNamesAsync()
    {
        var result = new List<string>();
        await foreach (var b in _container.GetBlobsAsync()) result.Add(b.Name);
        return result;
    }
}
