using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Romdex.Client;
using Romdex.Contracts.Plugins.Catalogue;
using Romdex.Core.Catalogue;
using Romdex.Core.Data;
using Romdex.Core.Tests.Support;

namespace Romdex.Core.Tests;

/// <summary>
/// Review through the API: each tab's list, and deferring, hiding and keeping. Deleting needs the igir worker, so it's
/// with the download tests. Every dump is made up, and the catalogue is a stand-in.
/// </summary>
public sealed class ReviewApiTests : IDisposable
{
    private const string Handheld = "Test - Handheld";
    private const string Disc = "Sony - PlayStation";
    private const string GameBoy = "Nintendo - Game Boy";

    private readonly MadeUpDats _dats = new();
    private readonly StandInCatalogue _catalogue = new();
    private readonly WebApplicationFactory<Program> _factory;
    private readonly RomdexClient _api;

    public ReviewApiTests()
    {
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder
            .UseSetting("Romdex:DataPath", _dats.Data)
            .UseSetting("Romdex:LibraryPath", _dats.Roms)
            .UseSetting("Romdex:DatPath", _dats.Dats)
            .UseSetting("Romdex:ScheduledTasks", "false")
            .ConfigureServices(services => services.AddScoped(sp => new CatalogueGames(sp.GetRequiredService<RomdexDbContext>(),
                _ => Task.FromResult<ICataloguePlugin?>(_catalogue), NullLogger<CatalogueGames>.Instance))));
        _api = new RomdexClient(_factory.CreateSignedInClient());
    }

    public void Dispose()
    {
        _factory.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        _dats.Dispose();
    }

    [Fact]
    public async Task Each_file_is_under_the_one_tab_that_says_what_can_be_done_about_it()
    {
        var named = _dats.Dump(GameBoy, "Name Only (USA)", [".gb"]);
        var drift = _dats.Dump(GameBoy, "Drift Racer (USA)", [".gb"]);
        var disc = _dats.Dump(Disc, "Half Track (Europe)", [".cue", ".bin", ".bin"]);
        _dats.WriteDats();
        _dats.Put("gb/Name Only (USA).gb", [.. named[0].Data[..^1], 0]);
        _dats.Put("gb/drift.gb", drift[0].Data);
        _dats.Put("Handheld/homebrew.gb", [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(_dats.Roms, "Handheld", "Drift Racer (USA).zip"), [80, 75, 3, 4, 1, 2]);
        _dats.Put($"Disc/Half Track (Europe)/{disc[0].Name}", disc[0].Data);
        _dats.Put($"Disc/Half Track (Europe)/{disc[1].Name}", disc[1].Data);
        await RefreshAndScanAsync();
        _dats.Redump(GameBoy, "Drift Racer (USA)");
        _dats.WriteDats("20261108-000000");
        await RunAsync(await _api.UpdateVerifiersAsync());
        // The disc's sheet linked to its game, which links the DAT's title of that name too.
        var sheet = (await _api.GetGameReviewAsync()).Items.Single(f => f.Path.EndsWith(".cue")).FileId;
        var halfTrack = (await _api.LinkFileGameAsync(sheet, new LinkFileRequest("Half Track", "PS1"))).EditionId;

        // Matching counts what its tab lists: files with no game, whatever their bytes; a copy named as a dump is but
        // with other bytes, and one a new DAT changed, among them.
        var noGame = (await _api.GetGameReviewAsync()).Items.Select(f => f.Path).ToList();
        var summary = await _api.GetReviewSummaryAsync();
        Assert.Equal((noGame.Count, 0, 1, 1, 0), (summary.Matching, summary.Unverified, summary.Corrupted, summary.Incomplete, summary.CouldntFetch));
        Assert.Null(summary.NoTool);
        Assert.Contains("gb/Name Only (USA).gb", noGame);
        Assert.Contains("gb/drift.gb", noGame);
        // The file that matches nothing waits for its game with the others nothing has given one; the damaged archive,
        // which couldn't be read, doesn't, nor does the sheet now it has its game.
        Assert.Contains("Handheld/homebrew.gb", noGame);
        Assert.DoesNotContain("Handheld/Drift Racer (USA).zip", noGame);
        Assert.DoesNotContain(noGame, p => p.EndsWith(".cue"));
        Assert.Empty(await _api.ListUnmatchedArrivalsAsync());

        // Given their games, they're unverified: no verifier knows them. One a new DAT changed says what it was, and
        // each has the verifier's dump of its game in its region to fetch instead.
        var listed = (await _api.GetGameReviewAsync()).Items.ToDictionary(f => f.Path, f => f.FileId);
        await _api.LinkFileGameAsync(listed["gb/Name Only (USA).gb"], new LinkFileRequest("Name Only", "GB", "USA"));
        await _api.LinkFileGameAsync(listed["gb/drift.gb"], new LinkFileRequest("Drift Racer", "GB", "USA"));
        var unverified = await _api.ListUnverifiedAsync();
        Assert.Equal(["gb/Name Only (USA).gb", "gb/drift.gb"], unverified.Items.Select(f => f.Path));
        Assert.Equal((2, 2), (unverified.Total, (await _api.GetReviewSummaryAsync()).Unverified));
        var bad = unverified.Items[0];
        Assert.Equal(("Name Only", "Name Only (USA)"), (bad.Game.Name, bad.Replacement!.Name));
        Assert.Null(bad.Was);
        var outdated = unverified.Items[1];
        Assert.Equal(("Drift Racer (USA)", "20261101-000000"), (outdated.Was!.Dump, outdated.Was.DatVersion));
        Assert.Equal("Drift Racer (USA)", outdated.Was.Now!.Name);
        Assert.Equal("Drift Racer (USA)", outdated.Replacement!.Name);

        // A damaged archive, with the dump its name suggests to fetch again.
        var corrupted = Assert.Single((await _api.ListCorruptedAsync()).Items);
        Assert.Equal((ReadFailure.Damaged, "Drift Racer (USA)"), (corrupted.Failure!.Value, corrupted.LooksLike!.Name));

        // An incomplete dump, as the game it's of on its platform, to get whole by.
        var incomplete = Assert.Single((await _api.ListIncompleteAsync()).Items);
        Assert.Equal(("Half Track (Europe)", "Half Track", "PS1"), (incomplete.Dump.Name, incomplete.Game, incomplete.Platform));
        Assert.Equal(((Guid?)halfTrack, (Guid?)halfTrack), (incomplete.EditionId, incomplete.Dump.EditionId));
        Assert.Equal([disc[2].Name], incomplete.Missing);
        Assert.Equal(2, incomplete.Have.Count);
    }

    [Fact]
    public async Task A_deferred_file_waits_aside_still_matched_and_a_hidden_one_is_gone_until_put_back()
    {
        _dats.Dump(Handheld, "Later Listed (USA)", [".gb"]);
        var hopper = _dats.Dump(GameBoy, "Hopper Quest (USA)", [".gb"]);
        _dats.WriteDats();
        byte[] homebrew = [1, 2, 3];
        _dats.Put("Handheld/homebrew.gb", homebrew);
        _dats.Put("Handheld/odd.gb", [4, 5, 6]);
        _dats.Put("gb/hopper.gb", hopper[0].Data);
        await RefreshAndScanAsync();
        var files = (await _api.GetGameReviewAsync()).Items.ToDictionary(f => f.Path, f => f.FileId);
        Assert.Equal(3, (await _api.GetReviewSummaryAsync()).Matching);

        await _api.DeferFileAsync(files["Handheld/homebrew.gb"]);
        await _api.HideFileAsync(files["Handheld/odd.gb"]);
        // The matched file still waits for its game, as nothing has said which it is, and is counted; the two set aside aren't.
        Assert.Equal(["gb/hopper.gb"], (await _api.GetGameReviewAsync()).Items.Select(f => f.Path));
        Assert.Equal("Handheld/homebrew.gb", Assert.Single((await _api.ListDeferredAsync()).Items).Path);
        Assert.Equal("Handheld/odd.gb", Assert.Single((await _api.ListHiddenAsync()).Items).Path);
        var summary = await _api.GetReviewSummaryAsync();
        Assert.Equal((1, 1, 1), (summary.Matching, summary.Deferred, summary.Hidden));

        // A file a verifier confirms the game of isn't Review's to defer or hide.
        await _api.LinkFileGameAsync(files["gb/hopper.gb"], new LinkFileRequest("Hopper Quest", "GB"));
        Assert.Contains("verifier confirms", (await Assert.ThrowsAsync<RomdexApiException>(() => _api.HideFileAsync(files["gb/hopper.gb"]))).Message);
        Assert.Contains("verifier confirms", (await Assert.ThrowsAsync<RomdexApiException>(() => _api.DeferFileAsync(files["gb/hopper.gb"]))).Message);

        // Deferred, it's still matched: a DAT that lists it later finds it.
        _dats.Redump(Handheld, "Later Listed (USA)", data: homebrew);
        _dats.WriteDats("20261108-000000");
        await RunAsync(await _api.UpdateVerifiersAsync());
        Assert.Equal(TitleStatus.Owned, (await _factory.TitleAsync("Later Listed")).Status);

        await _api.PutBackFileAsync(files["Handheld/odd.gb"]);
        Assert.Equal(1, (await _api.GetReviewSummaryAsync()).Matching);
        Assert.Contains("Handheld/odd.gb", (await _api.GetGameReviewAsync()).Items.Select(f => f.Path));
        Assert.Empty((await _api.ListHiddenAsync()).Items);
    }

    [Fact]
    public async Task Each_tab_sorts_as_asked()
    {
        var zed = _dats.Dump(Handheld, "Zed Run (USA)", [".gb", ".sav"]);
        var ace = _dats.Dump(Disc, "Ace Pilot (Europe)", [".cue", ".bin"]);
        _dats.WriteDats();
        // Damaged archives, each a different size.
        _dats.Put("Handheld/a/Zebra (USA).zip", [80, 75, 3, 4, .. new byte[300]]);
        _dats.Put("Handheld/b/Apple (USA).zip", [80, 75, 3, 4, .. new byte[100]]);
        _dats.Put("Handheld/c/Mango (USA).zip", [80, 75, 3, 4, .. new byte[200]]);
        // Incomplete dumps, one on each platform.
        _dats.Put($"Handheld/Zed Run (USA)/{zed[0].Name}", zed[0].Data);
        _dats.Put($"Disc/Ace Pilot (Europe)/{ace[1].Name}", ace[1].Data);
        await RefreshAndScanAsync();

        Assert.Equal(["Handheld/a/Zebra (USA).zip", "Handheld/b/Apple (USA).zip", "Handheld/c/Mango (USA).zip"], (await _api.ListCorruptedAsync()).Items.Select(f => f.Path));
        Assert.Equal(["Apple (USA).zip", "Mango (USA).zip", "Zebra (USA).zip"], (await _api.ListCorruptedAsync(sort: "name")).Items.Select(f => Path.GetFileName(f.Path)));
        Assert.Equal([304L, 204, 104], (await _api.ListCorruptedAsync(sort: "size", descending: true)).Items.Select(f => f.Size));
        // Paged, the order holds across pages.
        Assert.Equal("Mango (USA).zip", Path.GetFileName(Assert.Single((await _api.ListCorruptedAsync(skip: 1, take: 1, sort: "name")).Items).Path));

        // Dumps by their names, or by their platforms' short names.
        Assert.Equal(["Ace Pilot (Europe)", "Zed Run (USA)"], (await _api.ListIncompleteAsync()).Items.Select(d => d.Dump.Name));
        Assert.Equal([("Handheld", "Zed Run (USA)"), ("PS1", "Ace Pilot (Europe)")],
            (await _api.ListIncompleteAsync(sort: "system")).Items.Select(d => (d.Platform, d.Dump.Name)));
    }

    [Fact]
    public async Task An_incomplete_dump_kept_as_it_is_counts_as_whole_until_its_let_go()
    {
        var disc = _dats.Dump(Disc, "Half Track (Europe)", [".cue", ".bin", ".bin"]);
        _dats.WriteDats();
        _dats.Put($"Disc/Half Track (Europe)/{disc[0].Name}", disc[0].Data);
        _dats.Put($"Disc/Half Track (Europe)/{disc[1].Name}", disc[1].Data);
        await RefreshAndScanAsync();

        var dump = Assert.Single((await _api.ListIncompleteAsync()).Items).Dump;
        await _api.KeepIncompleteAsync(dump.Id);
        Assert.Empty((await _api.ListIncompleteAsync()).Items);
        Assert.Equal(TitleStatus.Owned, (await _factory.TitleAsync("Half Track")).Status);
        await Assert.ThrowsAsync<RomdexApiException>(() => _api.KeepIncompleteAsync(dump.Id));

        await _api.UnkeepIncompleteAsync(dump.Id);
        Assert.Single((await _api.ListIncompleteAsync()).Items);
        Assert.Equal(TitleStatus.Bad, (await _factory.TitleAsync("Half Track")).Status);
    }

    private async Task RefreshAndScanAsync()
    {
        await RunAsync(await _api.UpdateVerifiersAsync());
        await RunAsync(await _api.ScanLibraryAsync());
    }

    private async Task<TaskInfo> RunAsync(TaskInfo task)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (task.State is TaskState.Queued or TaskState.Running && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100);
            task = (await _api.GetTaskAsync(task.Id))!;
        }
        Assert.True(task.State == TaskState.Succeeded, $"{task.Kind}: {task.State} {task.Error} {task.Progress}");
        return task;
    }
}
