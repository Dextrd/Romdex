using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Romdex.Client;
using Romdex.Contracts.Plugins;
using Romdex.Contracts.Plugins.Catalogue;
using Romdex.Contracts.Plugins.Retrieval;
using Romdex.Core.Catalogue;
using Romdex.Core.Data;
using DownloadState = Romdex.Client.DownloadState;
using HoldReason = Romdex.Client.HoldReason;
using Romdex.Core.Downloads;
using Romdex.Core.Plugins;
using Romdex.Core.Tests.Support;

namespace Romdex.Core.Tests;

/// <summary>
/// Getting a game by its name (retrieval contract 1.1): the retrievers are asked for the catalogue's game on a
/// platform, and what arrives is taken by its name and the platform's formats, or, where a verifier knows it, as the
/// DAT's dump. The catalogue, the plugin and the worker are stand-ins; every game is made up.
/// </summary>
public sealed class EditionDownloadTests : IDisposable
{
    private const string GameBoy = "Nintendo - Game Boy";

    private readonly MadeUpDats _dats = new();
    private readonly string _staging;
    private readonly FakeWorker _worker;
    private readonly FakeRetriever _plugin;
    private readonly Catalogue _catalogue = new();
    private readonly WebApplicationFactory<Program> _factory;
    private readonly RomdexClient _api;

    public EditionDownloadTests()
    {
        _staging = Path.Combine(_dats.Root, "staging");
        Directory.CreateDirectory(_staging);
        _worker = new FakeWorker(_staging, _dats.Roms);
        _plugin = new FakeRetriever(_staging) { Lists = false };
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder
            .UseSetting("Romdex:DataPath", _dats.Data)
            .UseSetting("Romdex:LibraryPath", _dats.Roms)
            .UseSetting("Romdex:DatPath", _dats.Dats)
            .UseSetting("Romdex:StagingPath", _staging)
            .UseSetting("Romdex:ScheduledTasks", "false")
            .UseSetting("Romdex:DownloadCheckMinutes", "0")
            .UseSetting("Romdex:WorkerUrl", "http://fake-worker")
            .ConfigureServices(services =>
            {
                services.RemoveAll<IFilingWorker>();
                services.AddSingleton<IFilingWorker>(_worker);
                services.AddHttpClient(RetrievalPlugins.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => _plugin);
                services.AddScoped(sp => new CatalogueGames(sp.GetRequiredService<RomdexDbContext>(),
                    _ => Task.FromResult<ICataloguePlugin?>(_catalogue), NullLogger<CatalogueGames>.Instance));
            }));
        _api = new RomdexClient(_factory.CreateSignedInClient());
    }

    public void Dispose()
    {
        _factory.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        _dats.Dispose();
    }

    [Fact]
    public async Task A_game_no_verifier_knows_is_fetched_by_its_name_and_filed_as_the_catalogue_names_it()
    {
        // The DAT knows another Game Boy game, so the platform takes .gb files; it doesn't know Kite Story.
        _dats.Dump(GameBoy, "Moss Maze (Japan)", [".gb"]);
        _dats.WriteDats();
        _catalogue.Games = [new CatalogueGame("1", "Kite Story: Return", CatalogueGameKind.Game, [new("33", CatalogueRegions.NorthAmerica, "1990-04-01")])];
        await SetUpAsync();
        var edition = await KeepAsync("1");

        _plugin.Drop("kite", ("Kite Story - Return (USA) (Rev 1).gb", [7, 7, 7, 7]), ("readme.txt", "hi"u8.ToArray()));
        var started = await _api.GetEditionAsync(edition);
        var request = await SettleAsync(Assert.Single(started.Requests!).Id);

        Assert.Equal(RequestState.Done, request.State);
        Assert.Equal(("Kite Story: Return", edition), (request.Game.Name, request.Edition!.Id));
        Assert.Equal(("1", "GB"), (request.Edition.CatalogueId, request.Edition.Platform));
        // The retriever was asked for the game by its name, on the platform, in the formats it takes.
        var target = Assert.Single(_plugin.Searches).Target;
        Assert.Equal(("Kite Story: Return", "GB", GameBoy), (target.Game!.Name, target.Platform!.Short, target.System));
        Assert.Equal("1", target.Game.Ids["igdb"]);
        Assert.Empty(target.Dumps);
        Assert.Equal([new TargetRelease("USA", "1990-04-01")], target.Releases);
        // Its formats are built in, not read from a DAT.
        Assert.Equal(["gb", "sgb"], target.Formats);
        Assert.False(target.VerifiedOnly);

        // Filed under the catalogue's name, with its own name's tags; what came beside it is left out.
        var attempt = Assert.Single(request.Attempts);
        Assert.Equal(DownloadState.Filed, attempt.State);
        Assert.Equal(["romm/Kite Story - Return (USA) (Rev 1).gb"], attempt.Filed);
        Assert.Equal(edition, attempt.Edition!.Id);
        Assert.Contains("no verifier knows it", attempt.Message);
        Assert.True(File.Exists(Path.Combine(_dats.Roms, "romm", "Kite Story - Return (USA) (Rev 1).gb")));
        Assert.DoesNotContain("readme", _worker.Filed.Single().Dat);

        // It's yours now, linked as the retriever brought it, and unchecked.
        var page = (await _api.GetEditionPageAsync(edition))!;
        var copy = Assert.Single(page.Copies);
        var linked = (await _api.GetFileGameAsync(copy.FileId))!;
        Assert.Equal(("Retriever", "Unchecked"), (linked.Method, linked.Check));
        Assert.Equal(["USA"], linked.DatRegions);
        Assert.Contains((await _api.ListLibraryEditionsAsync("GB")).Items, e => e.Name == "Kite Story: Return");

        // Asked for again, there's nothing more to get.
        var again = await _api.GetEditionAsync(edition);
        Assert.Empty(again.Requests!);
        Assert.Equal(["You have it in every region you want."], again.Problems);
    }

    [Fact]
    public async Task Offers_that_are_not_the_game_or_not_a_format_the_platform_takes_are_passed_over()
    {
        _dats.Dump(GameBoy, "Moss Maze (Japan)", [".gb"]);
        _dats.WriteDats();
        _catalogue.Games = [new CatalogueGame("1", "Kite Story", CatalogueGameKind.Game, [new("33", CatalogueRegions.Europe)])];
        await SetUpAsync();
        var edition = await KeepAsync("1");

        // In the order offered: another game, the game as a NES file, then the game.
        _plugin.Drop("plane", ("Paper Plane (Europe).gb", [1, 1, 1, 1]));
        _plugin.Drop("nes", ("Kite Story (Europe).nes", [2, 2, 2, 2]));
        _plugin.Drop("kite", ("kite.zip", Zips.Of(("Kite Story (Europe).gb", [3, 3, 3, 3]))));
        var request = await SettleAsync(Assert.Single((await _api.GetEditionAsync(edition)).Requests!).Id);

        Assert.Equal(RequestState.Done, request.State);
        Assert.Equal(3, request.Attempts.Count);
        // Each turned away, and, once the game is in, thrown away: another game is kept to accept only until then.
        Assert.Equal(["plane", "nes", "kite"], request.Attempts.Select(a => a.Name));
        Assert.Equal(DownloadState.Rejected, request.Attempts[0].State);
        Assert.Equal(DownloadState.Rejected, request.Attempts[1].State);
        Assert.Equal(DownloadState.Filed, request.Attempts[2].State);
        // An archive is written afresh, so its file takes the name.
        Assert.Equal(FilingMode.Zip, _worker.Filed.Single().Mode);
        Assert.Equal(["romm/Kite Story (Europe).zip"], request.Attempts[2].Filed);
    }

    [Fact]
    public async Task A_platform_that_takes_verified_dumps_only_holds_what_no_verifier_knows()
    {
        _dats.Dump(GameBoy, "Moss Maze (Japan)", [".gb"]);
        _dats.WriteDats();
        _catalogue.Games = [new CatalogueGame("1", "Kite Story", CatalogueGameKind.Game, [new("33", CatalogueRegions.Europe)])];
        await SetUpAsync();
        var edition = await KeepAsync("1");
        var prefs = (await _api.GetPlatformPreferencesAsync("GB")).Preferences;
        await _api.SetPlatformPreferencesAsync("GB", prefs with { VerifiedOnly = true });

        _plugin.Drop("kite", ("Kite Story (Europe).gb", [3, 3, 3, 3]));
        var request = await SettleAsync(Assert.Single((await _api.GetEditionAsync(edition)).Requests!).Id);

        Assert.Equal(RequestState.Failed, request.State);
        Assert.All(_plugin.Searches, s => Assert.True(s.Target.VerifiedOnly));
        var held = Assert.Single(request.Attempts);
        Assert.Equal(HoldReason.Unverified, held.HeldFor);
        Assert.Contains("verified dumps only", held.Message);
        // Under Couldn't fetch, with its request.
        Assert.Contains(held.Id, (await _api.ListCouldntFetchAsync()).Requests.SelectMany(r => r.Attempts).Select(a => a.Id));

        // Accepted, it's filed by its name all the same.
        Assert.True(held.CanAccept);
        await _api.AcceptDownloadAsync(held.Id);
        var filed = await WaitAsync(held.Id);
        Assert.Equal(DownloadState.Filed, filed.State);
        Assert.Equal(["romm/Kite Story (Europe).gb"], filed.Filed);
    }

    [Fact]
    public async Task A_game_a_verifier_knows_is_filed_as_its_DAT_names_it_and_confirmed()
    {
        var kite = _dats.Dump(GameBoy, "Kite Story (Europe)", [".gb"]);
        var maze = _dats.Dump(GameBoy, "Moss Maze (Japan)", [".gb"]);
        _dats.WriteDats();
        _catalogue.Games = [new CatalogueGame("1", "Kite Story", CatalogueGameKind.Game, [new("33", CatalogueRegions.Europe)])];
        await SetUpAsync();
        var edition = await KeepAsync("1");

        _plugin.Drop("maze", ("whatever.gb", maze[0].Data));
        _plugin.Drop("kite", ("whatever.gb", kite[0].Data));
        var request = await SettleAsync(Assert.Single((await _api.GetEditionAsync(edition)).Requests!).Id);

        Assert.Equal(RequestState.Done, request.State);
        Assert.Equal(("maze", DownloadState.Rejected), (request.Attempts[0].Name, request.Attempts[0].State));
        var filed = request.Attempts[1];
        Assert.Equal(DownloadState.Filed, filed.State);
        Assert.Equal(["romm/Kite Story (Europe).gb"], Assert.Single(filed.Dumps).Filed);
        // The verifier's dump was in what the retriever was told.
        Assert.Equal("Kite Story (Europe)", Assert.Single(_plugin.Searches[0].Target.Dumps).Name);
        var copy = Assert.Single((await _api.GetEditionPageAsync(edition))!.Copies);
        Assert.Equal(("Retriever", "Confirmed"), ((await _api.GetFileGameAsync(copy.FileId))!.Method, (await _api.GetFileGameAsync(copy.FileId))!.Check));
    }

    [Fact]
    public async Task A_dump_not_found_by_its_name_is_looked_for_by_the_game_s_name_in_its_regions()
    {
        var kite = _dats.Dump(GameBoy, "Kite Story (Europe)", [".gb"]);
        _dats.Dump(GameBoy, "Kite Story (USA)", [".gb"]);
        _dats.WriteDats();
        _catalogue.Games = [new CatalogueGame("1", "Kite Story", CatalogueGameKind.Game,
            [new("33", CatalogueRegions.Europe), new("33", CatalogueRegions.NorthAmerica)])];
        await SetUpAsync();
        var edition = await KeepAsync("1");
        var europe = (await _api.GetEditionPageAsync(edition))!.Dumps.Single(d => d.Name == "Kite Story (Europe)");

        // This retriever finds nothing when asked for the dump by its name, only for the game.
        _plugin.Finds = search => search.Target.DumpName is null;
        _plugin.Drop("Kite Story (Europe)", ("whatever.gb", kite[0].Data));
        var request = await SettleAsync(Assert.Single((await _api.GetEditionAsync(edition, dumpId: europe.Id)).Requests!).Id);

        Assert.Equal(RequestState.Done, request.State);
        Assert.Equal(["Europe"], request.Regions);
        Assert.Equal(["Kite Story (Europe)", null], _plugin.Searches.Select(s => s.Target.DumpName));
        Assert.Equal(["Europe"], _plugin.Searches[1].Target.Releases!.Select(r => r.Region));
        Assert.Equal(["romm/Kite Story (Europe).gb"], Assert.Single(request.Attempts.Single(a => a.State == DownloadState.Filed).Dumps).Filed);
    }

    [Fact]
    public async Task A_region_asked_for_alone_gives_way_to_no_other()
    {
        _dats.Dump(GameBoy, "Moss Maze (Japan)", [".gb"]);
        _dats.WriteDats();
        _catalogue.Games = [new CatalogueGame("1", "Kite Story", CatalogueGameKind.Game,
            [new("33", CatalogueRegions.Europe), new("33", CatalogueRegions.NorthAmerica)])];
        await SetUpAsync();
        var edition = await KeepAsync("1");

        _plugin.Drop("Kite Story (USA)", ("Kite Story (USA).gb", [1, 2, 3, 4]));
        var request = await SettleAsync(Assert.Single((await _api.GetEditionAsync(edition, CatalogueRegions.Europe, only: true)).Requests!).Id);

        Assert.Equal(RequestState.Failed, request.State);
        Assert.Empty(request.Attempts);
        Assert.Contains("Nothing offered is of Europe", request.Message);
    }

    [Fact]
    public void Offers_rank_by_the_platform_s_region_tiers_then_verified_then_format()
    {
        var target = new RetrievalTarget(GameBoy, "Kite Story", [], Formats: ["gb", "zip"]);
        var prefs = SystemPreferences.Default with { Wanted = ["Europe"], Fallback = ["USA"] };
        DownloadOffer Offer(string name, bool? verified = null, string? format = null) =>
            new(Guid.Empty, "p", new Candidate(name, name, "s", Verified: verified, Format: format));
        var ranked = RetrievalSearch.Rank([
            Offer("Kite Story (USA)", verified: true),
            Offer("Kite Story"),
            Offer("Kite Story (Europe)", format: "zip"),
            Offer("Kite Story (Europe)", format: "gb"),
            Offer("Kite Story (Europe)", verified: true, format: "zip"),
        ], target, prefs);
        Assert.Equal([("Kite Story (Europe)", true, "zip"), ("Kite Story (Europe)", null, "gb"), ("Kite Story (Europe)", null, "zip"), ("Kite Story (USA)", true, null), ("Kite Story", null, null)],
            ranked.Select(o => (o.Candidate.Name, o.Candidate.Verified, o.Candidate.Format)));
        Assert.Equal("(USA) (Rev 1) [!]", DownloadPipeline.Tags("Kite_Story_(USA)_(Rev 1)_[!].gb"));
        Assert.Equal("Kite Story - Return", DownloadPipeline.FileName("Kite Story: Return?"));
    }

    [Fact]
    public void Formats_are_told_from_the_files_that_came()
    {
        var ps3 = new PlatformFormats();
        var formats = new[]
        {
            new CopyFormat("iso", "A disc image", [".iso"]),
            new CopyFormat("folder", "The game's folder", [], Folder: "PS3_GAME"),
            new CopyFormat("pkg+rap", "A PKG with its RAP", [".pkg"], With: ".rap"),
        };
        Assert.Equal("folder", PlatformFormats.Of(formats, ["BLUS1/PS3_GAME/PARAM.SFO", "BLUS1/PS3_GAME/USRDIR/EBOOT.BIN"])!.Token);
        Assert.Equal("pkg+rap", PlatformFormats.Of(formats, ["game.pkg", "game.rap"])!.Token);
        Assert.Null(PlatformFormats.Of(formats, ["game.pkg"]));
        Assert.Null(PlatformFormats.Of(formats, ["notes.txt"]));
        Assert.Equal("any", PlatformFormats.Of([new CopyFormat("any", "Any", [])], ["game.bin", "notes.txt"])!.Token);
        Assert.Null(PlatformFormats.Of([new CopyFormat("any", "Any", [])], ["cover.jpg"]));
        Assert.NotNull(ps3);
    }

    [Fact]
    public async Task Each_platform_s_formats_and_storage_are_built_in_without_a_verifier()
    {
        KnownSystem Platform(string shortName) => KnownSystems.All.Single(s => s.Short == shortName);

        // A cartridge's extensions, the most wanted first.
        Assert.Equal(["gb", "sgb"], PlatformFormats.For(Platform("GB")).Select(f => f.Token));
        // A disc's cue sheet goes with its tracks, and a CHD is taken; Dolphin's discs are taken as an RVZ.
        Assert.Equal(["cue+bin", "iso", "ccd", "img", "pbp", "chd"], PlatformFormats.For(Platform("PS1")).Select(f => f.Token));
        Assert.Equal("rvz", PlatformFormats.For(Platform("GC"))[^1].Token);
        Assert.Equal(["any"], PlatformFormats.For(Platform("XONE")).Select(f => f.Token));

        // Kept as CHDs, as RVZs, or as cartridges are, without a DAT to say which they are.
        var filing = new Filing(null!);
        Assert.Equal([StorageFormat.Keep, StorageFormat.Chd], await filing.FormatsForPlatformAsync(Platform("PS2"), default));
        Assert.Equal([StorageFormat.Keep, StorageFormat.Rvz], await filing.FormatsForPlatformAsync(Platform("Wii"), default));
        Assert.Equal([StorageFormat.Keep, StorageFormat.Loose, StorageFormat.Zip], await filing.FormatsForPlatformAsync(Platform("GBA"), default));
        Assert.Equal([StorageFormat.Keep], await filing.FormatsForPlatformAsync(Platform("PS3"), default));

        // An extension only one platform's games have says the platform; one many have, or that's often something else, doesn't.
        Assert.Equal("GBA", PlatformFiles.PlatformOf("misc/Kite.gba"));
        Assert.Null(PlatformFiles.PlatformOf("misc/Kite.bin"));
        Assert.Null(PlatformFiles.PlatformOf("README.md"));
        Assert.True(PlatformFiles.IsBios("bios/SCPH5501.BIN"));
        Assert.False(PlatformFiles.IsBios("psx/Kite Story (USA).bin"));
    }

    private async Task SetUpAsync()
    {
        await RunAsync(await _api.UpdateVerifiersAsync());
        await RunAsync(await _api.ScanLibraryAsync());
        await _api.AddPluginAsync(new AddPlugin(Endpoint: FakeRetriever.Endpoint));
    }

    // Keeps a catalogue game on the Game Boy, as starring it does, and gives Romdex's ID for it there.
    private async Task<Guid> KeepAsync(string id)
    {
        await _api.MarkCatalogueGameAsync(id, "GB", new SetMark(Starred: true));
        return (await _api.GetCatalogueGamePageAsync(id, "GB"))!.EditionId!.Value;
    }

    private async Task<RequestInfo> SettleAsync(Guid id)
    {
        var deadline = DateTime.UtcNow.AddSeconds(45);
        while (true)
        {
            var request = (await _api.GetRequestAsync(id))!;
            if (!request.Active && request.Attempts.All(a => a.State is not (DownloadState.Fetching or DownloadState.Queued or DownloadState.Working)))
                return request;
            Assert.True(DateTime.UtcNow < deadline, $"Request {id}: {request.State} {request.Message}");
            await Task.Delay(200);
        }
    }

    private async Task<DownloadInfo> WaitAsync(Guid id)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            var item = (await _api.GetDownloadAsync(id))!;
            if (item.State is not (DownloadState.Fetching or DownloadState.Queued or DownloadState.Working))
                return item;
            Assert.True(DateTime.UtcNow < deadline, $"{item.Name}: {item.State} {item.Message}");
            await Task.Delay(100);
        }
    }

    private async Task RunAsync(TaskInfo task)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (task.State is TaskState.Queued or TaskState.Running && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100);
            task = (await _api.GetTaskAsync(task.Id))!;
        }
        Assert.True(task.State == TaskState.Succeeded, $"{task.Kind}: {task.State} {task.Error} {task.Progress}");
    }

    /// <summary>A catalogue with the games it's given, on the Game Boy, searched by words.</summary>
    private sealed class Catalogue : ICataloguePlugin
    {
        public List<CatalogueGame> Games { get; set; } = [];

        public string Scheme => "igdb";

        public Task<HealthReport> CheckHealthAsync(CancellationToken cancellationToken) => Task.FromResult(HealthReport.Healthy());

        public Task<IReadOnlyList<CataloguePlatform>> ListPlatformsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<CataloguePlatform>>([new("33", "Game Boy", "GB")]);

        public Task<CataloguePage> ListGamesAsync(string platformId, DateTimeOffset? changedSince, string? cursor, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Romdex asks live.");

        public Task<CatalogueGame?> GetGameAsync(string gameId, CancellationToken cancellationToken) =>
            Task.FromResult(Games.FirstOrDefault(g => g.Id == gameId));

        public Task<IReadOnlyList<CatalogueGame>> SearchAsync(string text, IReadOnlyList<string>? platformIds, int limit, CancellationToken cancellationToken)
        {
            var words = text.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return Task.FromResult<IReadOnlyList<CatalogueGame>>(Games.Where(g => words.All(w => g.Name.Contains(w, StringComparison.OrdinalIgnoreCase))).Take(limit).ToList());
        }
    }
}
