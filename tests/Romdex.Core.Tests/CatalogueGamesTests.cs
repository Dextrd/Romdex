using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Romdex.Contracts.Plugins;
using Romdex.Contracts.Plugins.Catalogue;
using Romdex.Core.Catalogue;
using Romdex.Core.Data;
using Romdex.Core.Tests.Support;

namespace Romdex.Core.Tests;

/// <summary>
/// The catalogue of games: matching a catalogue's platforms to Romdex's, searching it live, and keeping only the games
/// asked for, updated in place. The games are made up; the platforms are named as IGDB names them.
/// </summary>
public sealed class CatalogueGamesTests : IDisposable
{
    private readonly MadeUpDats _dats = new();
    private readonly WebApplicationFactory<Program> _factory;
    private readonly FakeCatalogue _catalogue = new(IgdbPlatforms);

    public CatalogueGamesTests()
    {
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder
            .UseSetting("Romdex:DataPath", _dats.Data)
            .UseSetting("Romdex:LibraryPath", _dats.Roms)
            .UseSetting("Romdex:DatPath", _dats.Dats)
            .UseSetting("Romdex:ScheduledTasks", "false"));
        _factory.CreateClient().Dispose();
    }

    public void Dispose()
    {
        _factory.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        _dats.Dispose();
    }

    private static readonly CataloguePlatform[] IgdbPlatforms =
    [
        new("18", "Nintendo Entertainment System", "NES"),
        new("99", "Family Computer", "Famicom"),
        new("8", "PlayStation 2", "PS2"),
        new("7", "PlayStation", "PS1"),
        new("29", "Sega Mega Drive/Genesis", "Genesis/MegaDrive"),
        new("21", "Nintendo GameCube", "NGC"),
        new("33", "Game Boy", "GB"),
        new("24", "Game Boy Advance", "GBA"),
        new("6", "PC (Microsoft Windows)", "PC"),
    ];

    private static readonly CatalogueGame KiteStory = new("1001", "Kite Story", CatalogueGameKind.Game,
    [
        new("8", CatalogueRegions.NorthAmerica, "2004-09-28"), new("8", CatalogueRegions.Europe, "2004-10"),
        new("21", CatalogueRegions.Japan, "2005"),
        // A platform Romdex doesn't know: no edition.
        new("6", CatalogueRegions.Worldwide, "2006"),
    ], [new CatalogueName("Kaito Sutōrī", "Japanese title")], Ids: new Dictionary<string, string> { ["igdb-slug"] = "kite-story" });

    [Fact]
    public void A_catalogue_s_platforms_are_Romdex_s_by_their_names_short_names_and_other_names()
    {
        var mapped = PlatformMatcher.Map(IgdbPlatforms);

        Assert.Equal("NES", mapped["18"].Short);
        // Two of the catalogue's platforms can be one of Romdex's.
        Assert.Equal("NES", mapped["99"].Short);
        Assert.Equal("PS2", mapped["8"].Short);
        Assert.Equal("PS1", mapped["7"].Short);
        // Written as two names at once.
        Assert.Equal("MD", mapped["29"].Short);
        Assert.Equal("GC", mapped["21"].Short);
        // Game Boy isn't Game Boy Advance, though one name starts the other.
        Assert.Equal("GB", mapped["33"].Short);
        Assert.Equal("GBA", mapped["24"].Short);
        // One Romdex doesn't know is left out.
        Assert.False(mapped.ContainsKey("6"));
    }

    [Fact]
    public async Task Searching_keeps_nothing_and_asks_on_every_catalogue_platform_that_is_the_one_asked_for()
    {
        _catalogue.Games = [KiteStory, new("2001", "Kite Runner", CatalogueGameKind.Game, [new("18"), new("99", CatalogueRegions.Japan, "1987")])];

        var found = await GamesAsync(g => g.SearchAsync("Kite", "NES", 10, default));

        Assert.Equal(["18", "99"], _catalogue.Searched[^1].Platforms!.Order());
        var runner = Assert.Single(found!);
        Assert.Equal(["NES"], runner.Platforms);
        Assert.Null(runner.KeptId);
        await using var scope = Scope(out var db);
        Assert.Equal(0, await db.Games.CountAsync());
        // The platforms are paired once, not on every search.
        await GamesAsync(g => g.SearchAsync("Kite", null, 10, default));
        Assert.Equal(1, _catalogue.PlatformsListed);
    }

    [Fact]
    public async Task A_kept_game_has_an_edition_on_each_platform_holding_its_releases()
    {
        _catalogue.Games = [KiteStory, new("1002", "Kite Story: Windy Day", CatalogueGameKind.Dlc, [new("8")], ParentId: "1001")];

        await GamesAsync(g => g.KeepAsync("1002", default));
        var id = await GamesAsync(g => g.KeepAsync("1001", default));

        await using var scope = Scope(out var db);
        var game = await db.Games.Include(g => g.Editions).ThenInclude(e => e.Releases).Include(g => g.ExternalIds)
            .SingleAsync(g => g.SourceId == "1001");
        Assert.Equal(id, game.Id);
        Assert.Equal("Kite Story", game.Name);
        Assert.Equal("igdb", game.Scheme);
        Assert.Equal("Kaito Sutōrī", JsonSerializer.Deserialize<List<CatalogueName>>(game.OtherNamesJson, JsonSerializerOptions.Web)!.Single().Name);
        Assert.Equal(new Dictionary<string, string> { ["igdb"] = "1001", ["igdb-slug"] = "kite-story" },
            game.ExternalIds.ToDictionary(i => i.Scheme, i => i.Value));

        var platforms = await db.Platforms.ToDictionaryAsync(p => p.Id, p => p.Key);
        Assert.Equal(["GC", "PS2"], game.Editions.Select(e => platforms[e.PlatformId]).Order());
        var ps2 = game.Editions.Single(e => platforms[e.PlatformId] == "PS2");
        Assert.Equal([(CatalogueRegions.Europe, "2004-10"), (CatalogueRegions.NorthAmerica, "2004-09-28")],
            ps2.Releases.Select(r => (r.Region, r.Date)).OrderBy(r => r.Region));

        // A DLC kept first points at its game once that's kept too.
        var dlc = await db.Games.SingleAsync(g => g.SourceId == "1002");
        Assert.Equal(CatalogueGameKind.Dlc, dlc.Kind);
        Assert.Equal(game.Id, dlc.ParentGameId);
        // Only what was asked for is kept.
        Assert.Equal(2, await db.Games.CountAsync());
    }

    [Fact]
    public async Task Keeping_a_game_kept_lately_doesn_t_ask_the_catalogue_again()
    {
        _catalogue.Games = [KiteStory];
        var first = await GamesAsync(g => g.KeepAsync("1001", default));
        var asked = _catalogue.LookedUp;

        Assert.Equal(first, await GamesAsync(g => g.KeepAsync("1001", default)));
        Assert.Equal(asked, _catalogue.LookedUp);
        Assert.Null(await GamesAsync(g => g.KeepAsync("404", default)));
    }

    [Fact]
    public async Task Kept_games_due_a_look_up_are_updated_in_place()
    {
        _catalogue.Games = [new("1001", "Kite Story", CatalogueGameKind.Game, [new("8", CatalogueRegions.Europe, "2004"), new("21", CatalogueRegions.Japan, "2005")])];
        var id = await GamesAsync(g => g.KeepAsync("1001", default));
        await AgeAsync();

        // Renamed, and no longer said to be on the GameCube.
        _catalogue.Games = [new("1001", "Kite Story HD", CatalogueGameKind.Game, [new("8", CatalogueRegions.Europe, "2004-10")])];
        var result = await GamesAsync(g => g.RefreshAsync(null, default));

        Assert.Equal((1, 0, (string?)null), (result.LookedUp, result.Gone, result.Error));
        await using var scope = Scope(out var db);
        var game = await db.Games.Include(g => g.Editions).ThenInclude(e => e.Releases).SingleAsync();
        Assert.Equal(id, game.Id);
        Assert.Equal("Kite Story HD", game.Name);
        Assert.Equal("2004-10", Assert.Single(Assert.Single(game.Editions).Releases).Date);
        Assert.True(DateTime.UtcNow - game.LookedUpAt < TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task A_game_the_catalogue_no_longer_has_is_kept_as_it_was()
    {
        _catalogue.Games = [KiteStory];
        await GamesAsync(g => g.KeepAsync("1001", default));
        await AgeAsync();
        _catalogue.Games = [];

        var result = await GamesAsync(g => g.RefreshAsync(null, default));

        Assert.Equal(1, result.Gone);
        await using var scope = Scope(out var db);
        Assert.Equal("Kite Story", (await db.Games.SingleAsync()).Name);
    }

    [Fact]
    public async Task A_busy_catalogue_stops_the_look_ups_and_keeps_what_there_is()
    {
        _catalogue.Games = [KiteStory];
        await GamesAsync(g => g.KeepAsync("1001", default));
        await AgeAsync();
        _catalogue.Busy = true;

        var result = await GamesAsync(g => g.RefreshAsync(null, default));

        Assert.NotNull(result.Error);
        await using var scope = Scope(out var db);
        var game = await db.Games.SingleAsync();
        Assert.Equal("Kite Story", game.Name);
        // Still due, so it's tried next time.
        Assert.True(DateTime.UtcNow - game.LookedUpAt > CatalogueGames.LookUpEvery);
    }

    [Fact]
    public async Task The_API_searches_live_and_says_which_games_are_kept()
    {
        _catalogue.Games = [KiteStory];
        await using (var scope = Scope(out var db))
            await scope.ServiceProvider.GetRequiredService<CatalogueGames>().PairPlatformsAsync(_catalogue, default);
        var client = new Romdex.Client.RomdexClient(_factory.CreateSignedInClient());

        // No catalogue plugin is on: the API says so.
        await Assert.ThrowsAsync<Romdex.Client.RomdexApiException>(() => client.SearchCatalogueOfGamesAsync("Kite"));
        var summary = await client.GetCatalogueOfGamesAsync();
        Assert.Null(summary.Plugin);
        Assert.Equal(0, summary.Kept);
        Assert.True(summary.Platforms >= 6);
    }

    [Fact]
    public async Task An_API_address_without_its_version_is_an_API_404_not_the_web_app()
    {
        using var http = _factory.CreateSignedInClient();
        var response = await http.GetAsync("/api/catalogue/games/search?q=Kite");

        Assert.Equal(System.Net.HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("/api/v1", await response.Content.ReadAsStringAsync());
        Assert.Equal(System.Net.HttpStatusCode.OK, (await http.GetAsync("/api/v1/catalogue/games")).StatusCode);
    }

    [Fact]
    public async Task A_series_games_are_found_by_name_and_kept_as_tiles_not_as_games()
    {
        var kiteStoryDlc = new CatalogueGame("1003", "Kite Story", CatalogueGameKind.Dlc, [new("8", CatalogueRegions.Europe, "2005")]);
        var kiteStory2 = new CatalogueGame("1002", "Kite Story 2", CatalogueGameKind.Game, [new("8", CatalogueRegions.Europe, "2006")],
            Cover: "https://images.example/kite-2.jpg");
        _catalogue.Games = [kiteStoryDlc, KiteStory, kiteStory2];

        // Only what was found before, until searching is asked for.
        Assert.Empty(await GamesAsync(g => g.TilesAsync(["Kite Story", "Kite Story 2", "Kite Story 3"], search: false, default)));
        Assert.Empty(_catalogue.Searched);

        var found = await GamesAsync(g => g.TilesAsync(["Kite Story", "Kite Story 2", "Kite Story 3"], search: true, default));

        // The game proper, not its DLC of the same name; one not found by its name word for word isn't a tile.
        Assert.Equal("1001", found[Games.Key("Kite Story")].Game.Id);
        Assert.Equal(["GC", "PS2"], found[Games.Key("Kite Story")].Platforms.Order());
        Assert.Equal("1002", found[Games.Key("Kite Story 2")].Game.Id);
        Assert.False(found.ContainsKey(Games.Key("Kite Story 3")));
        Assert.Equal(3, _catalogue.Searched.Count);
        await using (var scope = Scope(out var db))
        {
            // Kept as tiles, found or not, and not as games.
            Assert.Equal(3, await db.SeriesTiles.CountAsync());
            Assert.Empty(await db.Games.ToListAsync());
        }

        // Asked again, what was found is given without searching again, and its cover without looking it up.
        var again = await GamesAsync(g => g.TilesAsync(["Kite Story 2", "Kite Story 3"], search: true, default));
        Assert.Equal(3, _catalogue.Searched.Count);
        Assert.Equal("1002", Assert.Single(again).Value.Game.Id);
        Assert.Equal("https://images.example/kite-2.jpg", await GamesAsync(g => g.CoverUrlAsync("1002", default)));
        Assert.Equal(0, _catalogue.LookedUp);
    }

    [Fact]
    public void A_series_name_with_an_encyclopedia_s_brackets_is_the_game_without_them()
    {
        Assert.Equal("1001", CatalogueGames.Named("Kite Story (2004 video game)", [KiteStory])?.Id);
        // Another name, word for word.
        Assert.Equal("1001", CatalogueGames.Named("Kaito Sutori", [KiteStory])?.Id);
        Assert.Null(CatalogueGames.Named("Kite", [KiteStory]));
    }

    // A catalogue after the core one, as NoPayStation would be: its games are named by their serials.
    private readonly FakeCatalogue _gaps = new([new("ps2", "Sony PlayStation 2")], "nps");

    private static readonly CatalogueGame GapKiteStory = new("SLUS-20001", "KITE STORY", CatalogueGameKind.Game,
    [
        // A region the core catalogue has, with a serial, and one it doesn't.
        new("ps2", CatalogueRegions.NorthAmerica, "2004-09-30", Serial: "slus-20001"),
        new("ps2", CatalogueRegions.Japan, "2004-08-01", Serial: "SLPS-20001"),
    ], Ids: new Dictionary<string, string> { ["nps-content"] = "UP0001-SLUS20001", ["igdb"] = "999" });

    [Fact]
    public async Task A_game_another_catalogue_knows_is_one_game_with_what_that_one_adds()
    {
        _catalogue.Games = [KiteStory, new("1002", "Kite Story: Windy Day", CatalogueGameKind.Dlc, [new("8")], ParentId: "1001")];
        _gaps.Games =
        [
            GapKiteStory,
            new("UP0001-WINDY", "Kite Story - Windy Day", CatalogueGameKind.Pack, [new("ps2", CatalogueRegions.NorthAmerica)], ParentId: "SLUS-20001",
                Files: [new CatalogueFile("UP0001-WINDY", 1024)]),
            new("SLUS-20001:1.01", "Kite Story", CatalogueGameKind.Update, [new("ps2", CatalogueRegions.NorthAmerica, "2004-11-02")], ParentId: "SLUS-20001",
                Version: "1.01", Files: [new CatalogueFile("SLUS-20001-V0101.pkg", 2048, new Dictionary<string, string> { ["sha1"] = "ab12" })]),
        ];

        var id = await GamesAsync(g => g.KeepAsync("1001", default), gaps: true);

        await using (var scope = Scope(out var db))
        {
            var games = await db.Games.Include(g => g.ExternalIds).Include(g => g.Editions).ThenInclude(e => e.Releases)
                .Include(g => g.Editions).ThenInclude(e => e.Serials).AsSplitQuery().ToListAsync();
            // The game, its DLC from both catalogues as one, and the update only the second knows.
            Assert.Equal(3, games.Count);
            var game = games.Single(g => g.Id == id);
            var ids = game.ExternalIds.ToDictionary(i => i.Scheme, i => i.Value);
            Assert.Equal("SLUS-20001", ids["nps"]);
            Assert.Equal("UP0001-SLUS20001", ids["nps-content"]);
            // Its own catalogue's ID isn't another's to change.
            Assert.Equal("1001", ids["igdb"]);
            var ps2 = game.Editions.Single(e => e.Releases.Any(r => r.Region == CatalogueRegions.Europe));
            // Its own date for North America stands; Japan, which it doesn't have, is added.
            Assert.Equal([(CatalogueRegions.Europe, "2004-10", null), (CatalogueRegions.Japan, "2004-08-01", "nps"), (CatalogueRegions.NorthAmerica, "2004-09-28", null)],
                ps2.Releases.Select(r => (r.Region, r.Date, r.Source)).OrderBy(r => r.Region));
            // Kept as letters and digits, as sources write them differently.
            Assert.Equal([("SLPS20001", CatalogueRegions.Japan), ("SLUS20001", CatalogueRegions.NorthAmerica)],
                ps2.Serials.Select(s => (s.Serial, s.Region)).OrderBy(s => s.Serial));

            var dlc = games.Single(g => g.SourceId == "1002");
            Assert.Equal(id, dlc.ParentGameId);
            Assert.Equal("UP0001-WINDY", dlc.ExternalIds.Single(i => i.Scheme == "nps").Value);
            Assert.Contains("UP0001-WINDY", dlc.FilesJson);

            var update = games.Single(g => g.Kind == CatalogueGameKind.Update);
            Assert.Equal(("nps", id, "1.01"), (update.Scheme, update.ParentGameId, update.Version));
            Assert.Contains("ab12", update.FilesJson);
        }

        // Looked up again, it's still one game with the same add-ons, and keeps what the second catalogue said.
        await AgeAsync();
        await GamesAsync(g => g.RefreshAsync(null, default), gaps: true);
        await using (var scope = Scope(out var db))
        {
            Assert.Equal(3, await db.Games.CountAsync());
            Assert.Equal("SLUS-20001", (await db.GameExternalIds.SingleAsync(i => i.GameId == id && i.Scheme == "nps")).Value);
            // The game's Japanese release, and the DLC's North American one: neither twice.
            Assert.Equal(2, await db.EditionReleases.CountAsync(r => r.Source == "nps"));
            Assert.Equal(2, await db.EditionSerials.CountAsync());
            Assert.Equal(id, (await db.Games.SingleAsync(g => g.Kind == CatalogueGameKind.Update)).ParentGameId);
        }
        // Found again by its ID there, not searched for.
        Assert.Single(_gaps.Searched);

        // With the second catalogue not answering, the game is still looked up, and keeps what it had from it.
        await AgeAsync();
        _gaps.Busy = true;
        await GamesAsync(g => g.RefreshAsync(null, default), gaps: true);
        await using (var scope = Scope(out var db))
        {
            Assert.Equal("SLUS-20001", (await db.GameExternalIds.SingleAsync(i => i.GameId == id && i.Scheme == "nps")).Value);
            Assert.Equal(id, (await db.Games.SingleAsync(g => g.Kind == CatalogueGameKind.Update)).ParentGameId);
        }
    }

    [Fact]
    public async Task A_serial_pins_a_game_in_another_catalogue_and_two_games_of_one_name_with_other_serials_are_two()
    {
        // The core catalogue knows the game's serial; the second has a game of the same name with another, and the game
        // itself under another name.
        _catalogue.Games = [KiteStory with { Releases = [new("8", CatalogueRegions.NorthAmerica, "2004-09-28", Serial: "SLUS-20001")] }];
        _gaps.Games =
        [
            new("SLUS-29999", "Kite Story", CatalogueGameKind.Game, [new("ps2", CatalogueRegions.NorthAmerica, Serial: "SLUS-29999")]),
            new("SLUS-20001", "Kite Tale", CatalogueGameKind.Game, [new("ps2", CatalogueRegions.NorthAmerica, Serial: "SLUS-20001")]),
        ];

        var id = await GamesAsync(g => g.KeepAsync("1001", default), gaps: true);

        await using var scope = Scope(out var db);
        Assert.Equal("SLUS-20001", (await db.GameExternalIds.SingleAsync(i => i.GameId == id && i.Scheme == "nps")).Value);

        // Without a serial to find it by, the one of the same name but another serial isn't taken for it.
        _gaps.BySerial = false;
        await db.GameExternalIds.Where(i => i.Scheme == "nps").ExecuteDeleteAsync();
        await AgeAsync();
        await GamesAsync(g => g.RefreshAsync(null, default), gaps: true);
        Assert.False(await db.GameExternalIds.AnyAsync(i => i.Scheme == "nps"));
    }

    [Fact]
    public async Task A_game_another_catalogue_lists_as_a_title_for_each_region_is_one_game_with_every_region_s_add_ons()
    {
        _catalogue.Games = [KiteStory with { Releases = [new("8", CatalogueRegions.NorthAmerica, Serial: "SLUS-20001"), new("8", CatalogueRegions.Europe, Serial: "SLES-50001")] }];
        _gaps.Games =
        [
            new("SLUS20001", "Kite Story", CatalogueGameKind.Game, [new("ps2", CatalogueRegions.NorthAmerica, Serial: "SLUS20001")]),
            new("SLES50001", "Kite Story", CatalogueGameKind.Game, [new("ps2", CatalogueRegions.Europe, Serial: "SLES50001")]),
            new("SLUS20001:1.01", "Kite Story", CatalogueGameKind.Update, [new("ps2", CatalogueRegions.NorthAmerica)], ParentId: "SLUS20001", Version: "1.01"),
            new("SLES50001:1.01", "Kite Story", CatalogueGameKind.Update, [new("ps2", CatalogueRegions.Europe)], ParentId: "SLES50001", Version: "1.01"),
        ];

        var id = await GamesAsync(g => g.KeepAsync("1001", default), gaps: true);
        await AgeAsync();
        await GamesAsync(g => g.RefreshAsync(null, default), gaps: true);

        await using var scope = Scope(out var db);
        // Each region's update, though they share a name and version: they're two regions' updates, both the game's.
        var updates = await db.Games.Where(g => g.Kind == CatalogueGameKind.Update).OrderBy(g => g.SourceId).ToListAsync();
        Assert.Equal([("SLES50001:1.01", id), ("SLUS20001:1.01", id)], updates.Select(u => (u.SourceId, u.ParentGameId)));
        Assert.Equal(3, await db.Games.CountAsync());
    }


    private async Task<T> GamesAsync<T>(Func<CatalogueGames, Task<T>> run, bool gaps)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RomdexDbContext>();
        var games = new CatalogueGames(db, _ => Task.FromResult<IReadOnlyList<ICataloguePlugin>>(gaps ? [_catalogue, _gaps] : [_catalogue]),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<CatalogueGames>.Instance);
        return await run(games);
    }

    // Runs something of the catalogue of games against the made-up catalogue.
    private async Task<T> GamesAsync<T>(Func<CatalogueGames, Task<T>> run)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RomdexDbContext>();
        // The made-up catalogue stands in for the plugin that's on.
        var games = new CatalogueGames(db, _ => Task.FromResult<ICataloguePlugin?>(_catalogue),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<CatalogueGames>.Instance);
        return await run(games);
    }

    // Makes every kept game due a look-up.
    private async Task AgeAsync()
    {
        await using var scope = Scope(out var db);
        await db.Games.ExecuteUpdateAsync(s => s.SetProperty(g => g.LookedUpAt, DateTime.UtcNow - CatalogueGames.LookUpEvery - TimeSpan.FromDays(1)));
    }

    private AsyncServiceScope Scope(out RomdexDbContext db)
    {
        var scope = _factory.Services.CreateAsyncScope();
        db = scope.ServiceProvider.GetRequiredService<RomdexDbContext>();
        return scope;
    }

    /// <summary>A catalogue that has the games it's given, and remembers what it was asked.</summary>
    private sealed class FakeCatalogue(IReadOnlyList<CataloguePlatform> platforms, string scheme = "igdb")
        : ICataloguePlugin, ICatalogueAddOns, ICatalogueSerials
    {
        public List<CatalogueGame> Games { get; set; } = [];
        public bool BySerial { get; set; } = true;

        public Task<IReadOnlyList<CatalogueGame>> ListAddOnsAsync(string gameId, CancellationToken cancellationToken) =>
            Busy ? throw new CatalogueUnavailableException("Busy.") : Task.FromResult<IReadOnlyList<CatalogueGame>>(Games.Where(g => g.ParentId == gameId).ToList());

        public Task<IReadOnlyList<CatalogueGame>> FindBySerialAsync(string serial, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<CatalogueGame>>(BySerial
                ? Games.Where(g => g.Releases.Any(r => r.Serial is { } own && string.Concat(own.Where(char.IsAsciiLetterOrDigit)) == serial)).ToList()
                : []);
        public List<(string Text, IReadOnlyList<string>? Platforms)> Searched { get; } = [];
        public int PlatformsListed { get; private set; }
        public int LookedUp { get; private set; }
        public bool Busy { get; set; }

        public string Scheme => scheme;

        public Task<HealthReport> CheckHealthAsync(CancellationToken cancellationToken) => Task.FromResult(HealthReport.Healthy());

        public Task<IReadOnlyList<CataloguePlatform>> ListPlatformsAsync(CancellationToken cancellationToken)
        {
            PlatformsListed++;
            return Task.FromResult(platforms);
        }

        public Task<CataloguePage> ListGamesAsync(string platformId, DateTimeOffset? changedSince, string? cursor, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Romdex asks live: it never lists a platform's games.");

        public Task<CatalogueGame?> GetGameAsync(string gameId, CancellationToken cancellationToken)
        {
            LookedUp++;
            if (Busy)
                throw new CatalogueUnavailableException("IGDB is busy (429).");
            return Task.FromResult(Games.FirstOrDefault(g => g.Id == gameId));
        }

        public Task<IReadOnlyList<CatalogueGame>> SearchAsync(string text, IReadOnlyList<string>? platformIds, int limit, CancellationToken cancellationToken)
        {
            if (Busy)
                throw new CatalogueUnavailableException("Busy.");
            Searched.Add((text, platformIds));
            return Task.FromResult<IReadOnlyList<CatalogueGame>>(Games
                .Where(g => g.Name.Contains(text, StringComparison.OrdinalIgnoreCase))
                .Where(g => platformIds is null || g.Releases.Any(r => platformIds.Contains(r.PlatformId)))
                .Take(limit).ToList());
        }
    }
}
