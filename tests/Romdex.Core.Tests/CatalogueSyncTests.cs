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
/// The catalogue of games: matching a catalogue's platforms to Romdex's, and syncing their games into it, in place.
/// The games are made up; the platforms are named as IGDB names them.
/// </summary>
public sealed class CatalogueSyncTests : IDisposable
{
    private readonly MadeUpDats _dats = new();
    private readonly WebApplicationFactory<Program> _factory;

    public CatalogueSyncTests()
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
    public async Task Games_are_saved_with_an_edition_on_each_platform_holding_its_releases()
    {
        var catalogue = new FakeCatalogue(IgdbPlatforms);
        catalogue.Games["8"] =
        [
            new("1001", "Kite Story", CatalogueGameKind.Game,
            [
                new("8", CatalogueRegions.NorthAmerica, "2004-09-28"), new("8", CatalogueRegions.Europe, "2004-10"),
                new("21", CatalogueRegions.Japan, "2005"),
                // A platform Romdex doesn't know: no edition.
                new("6", CatalogueRegions.Worldwide, "2006"),
            ], [new CatalogueName("Kaito Sutōrī", "Japanese title")], Ids: new Dictionary<string, string> { ["igdb-slug"] = "kite-story" }),
            new("1002", "Kite Story: Windy Day", CatalogueGameKind.Dlc, [new("8")], ParentId: "1001"),
        ];

        await SyncAsync(catalogue, "PS2");

        await using var scope = Scope(out var db);
        var game = await db.Games.Include(g => g.Editions).ThenInclude(e => e.Releases).Include(g => g.ExternalIds)
            .SingleAsync(g => g.SourceId == "1001");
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

        // A DLC points at its game once both are in.
        var dlc = await db.Games.SingleAsync(g => g.SourceId == "1002");
        Assert.Equal(CatalogueGameKind.Dlc, dlc.Kind);
        Assert.Equal(game.Id, dlc.ParentGameId);
    }

    [Fact]
    public async Task A_second_sync_asks_only_for_what_changed_and_updates_games_in_place()
    {
        var catalogue = new FakeCatalogue(IgdbPlatforms);
        catalogue.Games["8"] = [new("1001", "Kite Story", CatalogueGameKind.Game, [new("8", CatalogueRegions.Europe, "2004"), new("21", CatalogueRegions.Japan, "2005")])];
        await SyncAsync(catalogue, "PS2");
        Guid id;
        await using (var scope = Scope(out var db))
            id = (await db.Games.SingleAsync()).Id;

        // Renamed, and no longer said to be on the GameCube.
        catalogue.Games["8"] = [new("1001", "Kite Story HD", CatalogueGameKind.Game, [new("8", CatalogueRegions.Europe, "2004-10")])];
        Assert.Null(Assert.Single(await SyncAsync(catalogue, "PS2")).Error);

        Assert.Null(catalogue.Asked[0].Since);
        Assert.NotNull(catalogue.Asked[^1].Since);
        await using (var scope = Scope(out var db))
        {
            var game = await db.Games.Include(g => g.Editions).ThenInclude(e => e.Releases).SingleAsync();
            Assert.Equal(id, game.Id);
            Assert.Equal("Kite Story HD", game.Name);
            Assert.Equal("2004-10", Assert.Single(Assert.Single(game.Editions).Releases).Date);
        }
    }

    [Fact]
    public async Task Every_page_is_read_until_there_are_no_more()
    {
        var catalogue = new FakeCatalogue(IgdbPlatforms) { PageSize = 2 };
        catalogue.Games["18"] = Enumerable.Range(1, 5).Select(i => new CatalogueGame($"{i}", $"Game {i}", CatalogueGameKind.Game, [new("18")])).ToList();

        var result = await SyncAsync(catalogue, "NES");

        Assert.Contains(result, r => r.Source == "Nintendo Entertainment System" && r.Games == 5 && r.Error is null);
        await using var scope = Scope(out var db);
        Assert.Equal(5, await db.Games.CountAsync());
        Assert.Equal(5, await db.Editions.CountAsync());
    }

    [Fact]
    public async Task A_busy_catalogue_keeps_what_was_synced_and_tries_the_whole_platform_again_next_time()
    {
        var catalogue = new FakeCatalogue(IgdbPlatforms);
        catalogue.Games["8"] = [new("1001", "Kite Story", CatalogueGameKind.Game, [new("8")])];
        await SyncAsync(catalogue, "PS2");

        catalogue.Busy = true;
        var result = Assert.Single(await SyncAsync(catalogue, "PS2"));
        Assert.True(result.Unavailable);

        await using var scope = Scope(out var db);
        Assert.Equal(1, await db.Games.CountAsync());
        var source = await db.PlatformSources.SingleAsync(s => s.SourceId == "8");
        Assert.NotNull(source.FullSyncAt);
    }

    [Fact]
    public async Task The_platforms_synced_are_those_the_DATs_have()
    {
        await using var scope = Scope(out var db);
        db.Systems.Add(new CatalogueSystem { Name = "Sony - PlayStation 2", Source = "redump", DatVersion = "1", PluginSystemId = "ps2" });
        db.Systems.Add(new CatalogueSystem { Name = "Nintendo - Game Boy (Headered)", Source = "no-intro", DatVersion = "1", PluginSystemId = "gb" });
        await db.SaveChangesAsync();

        var wanted = await scope.ServiceProvider.GetRequiredService<CatalogueSync>().WantedAsync(default);

        Assert.Equal(["GB", "PS2"], wanted.Order());
    }

    [Fact]
    public async Task The_API_says_how_many_games_each_platform_has_and_which_are_synced()
    {
        await using (var scope = Scope(out var db))
        {
            db.Systems.Add(new CatalogueSystem { Name = "Sony - PlayStation 2", Source = "redump", DatVersion = "1", PluginSystemId = "ps2" });
            await db.SaveChangesAsync();
        }
        var catalogue = new FakeCatalogue(IgdbPlatforms);
        catalogue.Games["8"] = [new("1001", "Kite Story", CatalogueGameKind.Game, [new("8"), new("21")]), new("1002", "Paper Plane", CatalogueGameKind.Game, [new("8")])];
        await SyncAsync(catalogue, "PS2");

        var found = await new Romdex.Client.RomdexClient(_factory.CreateSignedInClient()).GetCatalogueOfGamesAsync();

        Assert.Equal(2, found.Games);
        var ps2 = found.Platforms[0];
        Assert.Equal(("PS2", 2, true), (ps2.Key, ps2.Games, ps2.Synced));
        Assert.NotNull(ps2.SyncedAt);
        var nes = Assert.Single(found.Platforms, p => p.Key == "NES");
        Assert.Equal(["Family Computer", "Nintendo Entertainment System"], nes.Sources);
        Assert.False(nes.Synced);
        Assert.Equal(1, Assert.Single(found.Platforms, p => p.Key == "GC").Games);
    }

    // Syncs the catalogue's platforms that are these of Romdex's.
    private async Task<IReadOnlyList<CatalogueSync.PlatformResult>> SyncAsync(FakeCatalogue catalogue, params string[] keys)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var sync = scope.ServiceProvider.GetRequiredService<CatalogueSync>();
        var results = new List<CatalogueSync.PlatformResult>();
        foreach (var source in await sync.MapPlatformsAsync(catalogue, default))
            if (await sync.KeyOfAsync(source.PlatformId, default) is { } key && Array.IndexOf(keys, key) >= 0)
                results.Add(await sync.SyncPlatformAsync(catalogue, source, null, default));
        await sync.LinkParentsAsync(default);
        return results;
    }

    private AsyncServiceScope Scope(out RomdexDbContext db)
    {
        var scope = _factory.Services.CreateAsyncScope();
        db = scope.ServiceProvider.GetRequiredService<RomdexDbContext>();
        return scope;
    }

    /// <summary>A catalogue that has the games it's given, a page at a time, and remembers what it was asked.</summary>
    private sealed class FakeCatalogue(IReadOnlyList<CataloguePlatform> platforms) : ICataloguePlugin
    {
        public Dictionary<string, List<CatalogueGame>> Games { get; } = [];
        public List<(string Platform, DateTimeOffset? Since, string? Cursor)> Asked { get; } = [];
        public int PageSize { get; init; } = 100;
        public bool Busy { get; set; }

        public string Scheme => "igdb";

        public Task<HealthReport> CheckHealthAsync(CancellationToken cancellationToken) => Task.FromResult(HealthReport.Healthy());

        public Task<IReadOnlyList<CataloguePlatform>> ListPlatformsAsync(CancellationToken cancellationToken) => Task.FromResult(platforms);

        public Task<CataloguePage> ListGamesAsync(string platformId, DateTimeOffset? changedSince, string? cursor, CancellationToken cancellationToken)
        {
            Asked.Add((platformId, changedSince, cursor));
            if (Busy)
                throw new CatalogueUnavailableException("IGDB is busy (429).");
            var all = Games.GetValueOrDefault(platformId) ?? [];
            var from = cursor is null ? 0 : int.Parse(cursor);
            var page = all.Skip(from).Take(PageSize).ToList();
            return Task.FromResult(new CataloguePage(page, from + PageSize < all.Count ? $"{from + PageSize}" : null));
        }

        public Task<CatalogueGame?> GetGameAsync(string gameId, CancellationToken cancellationToken) =>
            Task.FromResult(Games.Values.SelectMany(g => g).FirstOrDefault(g => g.Id == gameId));

        public Task<IReadOnlyList<CatalogueGame>> SearchAsync(string text, string? platformId, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<CatalogueGame>>([]);
    }
}
