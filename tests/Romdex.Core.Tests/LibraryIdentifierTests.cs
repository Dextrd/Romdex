using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Romdex.Client;
using Romdex.Contracts.Plugins;
using Romdex.Contracts.Plugins.Catalogue;
using Romdex.Core.Catalogue;
using Romdex.Core.Data;
using Romdex.Core.Downloads;
using Romdex.Core.Library;
using Romdex.Core.Tests.Support;

namespace Romdex.Core.Tests;

/// <summary>
/// Which game each library file is: matched by name in the catalogue on its platform, and checked, never matched, by
/// the verifiers. The catalogue and its games are made up; the platforms are named as IGDB names them.
/// </summary>
public sealed class LibraryIdentifierTests : IDisposable
{
    private const string GameBoy = "Nintendo - Game Boy";

    private readonly MadeUpDats _dats = new();
    private readonly WebApplicationFactory<Program> _factory;
    private readonly FakeCatalogue _catalogue = new();

    // A second catalogue, filling in what the first lacks, such as updates, when a test sets it.
    private FakeCatalogue? _gaps;
    private readonly RomdexClient _api;

    public LibraryIdentifierTests()
    {
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder
            .UseSetting("Romdex:DataPath", _dats.Data)
            .UseSetting("Romdex:LibraryPath", _dats.Roms)
            .UseSetting("Romdex:DatPath", _dats.Dats)
            .UseSetting("Romdex:ScheduledTasks", "false")
            // The made-up catalogue stands in for the plugin that's on.
            .ConfigureServices(services => services.AddScoped(sp => new CatalogueGames(sp.GetRequiredService<RomdexDbContext>(),
                _ => Task.FromResult<IReadOnlyList<ICataloguePlugin>>(_gaps is null ? [_catalogue] : [_catalogue, _gaps]), NullLogger<CatalogueGames>.Instance))));
        _api = new RomdexClient(_factory.CreateSignedInClient());
    }

    public void Dispose()
    {
        _factory.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        _dats.Dispose();
    }

    private static CatalogueRelease R(string platform, string? region = null, string? date = null) => new(platform, region, date);

    private static CatalogueGame Game(string id, string name, params CatalogueRelease[] releases) => new(id, name, CatalogueGameKind.Game, releases);

    [Theory]
    [InlineData("Game Boy/Legend of Kites, The (USA).gb", "The Legend of Kites", "USA")]
    [InlineData("gb/Kite_Story_(Europe)_[!].gb", "Kite Story", "Europe")]
    [InlineData("PS2/Kite Story (Japan)/Track 01.bin", "Kite Story", "Japan")]
    [InlineData("PS2/Kite Story - Windy Day (USA) (Disc 1).chd", "Kite Story: Windy Day", "USA")]
    public void A_file_is_searched_for_by_its_name_without_its_tags(string path, string name, string region)
    {
        var (found, regions) = LibraryIdentifier.NameOf(path);
        Assert.Equal(name, found);
        Assert.Equal([region], regions);
    }

    [Fact]
    public async Task A_Virtual_Console_dump_is_its_game_on_the_platform_it_came_out_on()
    {
        const string ds = "Nintendo - Nintendo DS";
        var cart = _dats.Dump(ds, "Kite Racer DS (USA)", [".nds"]);
        var shop = _dats.Dump(ds, "Kite Racer DS (USA) (Wii U Virtual Console)", [".nds"]);
        _dats.WriteDats();
        _dats.Put("ds/Kite Racer DS (USA).nds", cart[0].Data);
        _dats.Put("ds/Kite Racer DS (USA) (Wii U Virtual Console).nds", shop[0].Data);
        _catalogue.Platforms.AddRange([new("20", "Nintendo DS", "DS"), new("41", "Wii U", "Wii U")]);
        _catalogue.Games = [Game("1", "Kite Racer DS", R("20", CatalogueRegions.NorthAmerica, "2005"), R("41", CatalogueRegions.NorthAmerica, "2015"))];
        await ScanAsync();
        await IdentifyAsync();

        // Each is the game on the platform it came out on, and its DAT says so.
        var onDs = await _api.GetFileGameAsync(await FileAsync("ds/Kite Racer DS (USA).nds"));
        Assert.Equal(("Kite Racer DS", "DS", "Confirmed"), (onDs!.Name, onDs.Platform, onDs.Check));
        var onWiiU = await _api.GetFileGameAsync(await FileAsync("ds/Kite Racer DS (USA) (Wii U Virtual Console).nds"));
        Assert.Equal(("Kite Racer DS", "Wii U", "Confirmed"), (onWiiU!.Name, onWiiU.Platform, onWiiU.Check));

        // And its page there lists it, with your copy; the DS's doesn't.
        var dsPage = await _api.GetCatalogueGamePageAsync("1", "DS");
        Assert.Equal(["Kite Racer DS (USA)"], dsPage!.Roms!.Where(r => r.Dump is not null).Select(r => r.Name));
        var wiiUPage = await _api.GetCatalogueGamePageAsync("1", "Wii U");
        var rom = Assert.Single(wiiUPage!.Roms!, r => r.Dump is not null);
        Assert.Equal(("Kite Racer DS (USA) (Wii U Virtual Console)", 1), (rom.Name, rom.Copies.Count));
        Assert.DoesNotContain(wiiUPage.Roms!, r => r.Name == "Kite Racer DS (USA)");
    }

    [Fact]
    public async Task A_game_s_update_and_DLC_files_are_its_add_ons_by_their_title_IDs_not_the_game()
    {
        _catalogue.Platforms.Add(new("130", "Nintendo Switch", "Switch"));
        _catalogue.Games = [Game("1", "Kite Story", R("130", CatalogueRegions.Worldwide, "2020"))];
        CatalogueGame Update(int version, string date) => new($"0100AAAA00000800:{version}", "Kite Story", CatalogueGameKind.Update,
            [new CatalogueRelease("130", Date: date, Serial: "0100AAAA00000800")], ParentId: "1", Version: $"v{version}");
        _catalogue.AddOns["1"] =
        [
            Update(65536, "2020-05-01"), Update(131072, "2021-02-03"),
            new("0100AAAA00001001", "Kite Story - Champions Pack", CatalogueGameKind.Dlc, [new CatalogueRelease("130", Serial: "0100AAAA00001001")], ParentId: "1",
                Files: [new CatalogueFile("0100AAAA00001001", 4096)]),
        ];
        _dats.Put("Switch/Kite Story (World) [0100AAAA00000000][v0].nsp", [1, 1, 1]);
        _dats.Put("Switch/Kite Story (World) [0100AAAA00000800][v65536].nsp", [2, 2, 2]);
        _dats.Put("Switch/Kite Story (World) [0100AAAA00001001][v0].nsp", [3, 3, 3]);
        await ScanAsync();

        await IdentifyAsync();

        var page = await _api.GetCatalogueGamePageAsync("1", "Switch");
        // The game's own file is the game; the others are its update and DLC.
        Assert.Equal(["Switch/Kite Story (World) [0100AAAA00000000][v0].nsp"], page!.Copies.Select(c => c.Path));
        var updates = page.AddOns!.Where(a => a.Kind == "Update").OrderBy(a => a.Version).ToList();
        Assert.Equal(["v131072", "v65536"], updates.Select(u => u.Version));
        Assert.Empty(updates[0].Copies);
        var update = Assert.Single(updates[1].Copies);
        Assert.Equal(("Switch/Kite Story (World) [0100AAAA00000800][v65536].nsp", "Id"), (update.Path, update.Method));
        Assert.Equal(("0100AAAA00000800", "2020-05-01"), (updates[1].TitleId, updates[1].Released));
        var dlc = Assert.Single(page.AddOns!, a => a.Kind == "Dlc");
        Assert.Equal(("Kite Story - Champions Pack", 4096L), (dlc.Name, dlc.Files.Single().Size!.Value));
        Assert.Single(dlc.Copies);
        // An update isn't a game of its own in the library. The DLC, which the core catalogue has an entry for, is, with a
        // page that says whose it is.
        Assert.Null(updates[1].PageId);
        Assert.Equal("0100AAAA00001001", dlc.PageId);
        Assert.Equal(["Kite Story", "Kite Story - Champions Pack"], (await _api.ListLibraryEditionsAsync(sort: "name")).Items.Select(e => e.Name));
        var dlcPage = await _api.GetCatalogueGamePageAsync("0100AAAA00001001", "Switch");
        Assert.Equal(("1", "Kite Story"), (dlcPage!.Parent!.CatalogueId, dlcPage.Parent.Name));
        Assert.Single(dlcPage.Copies);
        // Matching again leaves them as they are.
        await IdentifyAsync(everything: true);
        page = await _api.GetCatalogueGamePageAsync("1", "Switch");
        Assert.Equal(2, page!.AddOns!.Count(a => a.Copies.Count > 0));
        Assert.Single(page.Copies);
    }

    [Fact]
    public async Task A_game_kept_before_add_ons_gets_them_when_its_page_is_opened_and_one_not_kept_lists_them_live()
    {
        var kite = _dats.Dump(GameBoy, "Kite Story (USA)", [".gb"]);
        _dats.WriteDats();
        _dats.Put("Game Boy/Kite Story (USA).gb", kite[0].Data);
        _catalogue.Games = [Game("1", "Kite Story", R("33", CatalogueRegions.NorthAmerica, "1990")), Game("2", "Paper Plane", R("33", CatalogueRegions.Japan))];
        await ScanAsync();
        await IdentifyAsync();
        // As kept before Romdex listed add-ons: none, and no catalogue has filled it in.
        await using (var scope = Scope(out var db))
            await db.Games.Where(g => g.SourceId == "1").ExecuteUpdateAsync(u => u.SetProperty(g => g.FilledWith, (string?)null));
        // A DLC IGDB lists without its platforms.
        _catalogue.AddOns["1"] = [new("11", "Kite Story: Windy Day", CatalogueGameKind.Dlc, [], ParentId: "1")];
        _catalogue.AddOns["2"] = [new("21", "Paper Plane: Night Flight", CatalogueGameKind.Expansion, [R("33", CatalogueRegions.Japan, "1992")], ParentId: "2")];

        var page = await _api.GetCatalogueGamePageAsync("1", "GB");

        var dlc = Assert.Single(page!.AddOns!);
        Assert.Equal(("Kite Story: Windy Day", "11"), (dlc.Name, dlc.PageId));
        Assert.NotEqual(Guid.Empty, dlc.EditionId);
        // Not kept, it's asked live: nothing to get it by until it's kept.
        var live = Assert.Single((await _api.GetCatalogueGamePageAsync("2", "GB"))!.AddOns!);
        Assert.Equal(("Paper Plane: Night Flight", "Expansion", Guid.Empty, "1992"), (live.Name, live.Kind, live.EditionId, live.Released));
    }

    [Fact]
    public async Task A_game_not_kept_lists_the_updates_another_catalogue_has_for_it_live_and_mods_apart()
    {
        _catalogue.Games = [Game("1", "Kite Story", R("33", CatalogueRegions.NorthAmerica, "1990"))];
        _catalogue.AddOns["1"] =
        [
            new("11", "Kite Story: Windy Day", CatalogueGameKind.Dlc, [], ParentId: "1"),
            new("12", "Kite Story: Fan Colours", CatalogueGameKind.Mod, [], ParentId: "1"),
        ];
        // Another catalogue, as Xbox Unity, with the game under its own name and ID, and an update of it.
        _gaps = new FakeCatalogue { Scheme = "unity" };
        _gaps.Platforms.Clear();
        _gaps.Platforms.Add(new("gb", "Game Boy", "GB"));
        _gaps.Games = [Game("K1", "KITE STORY", R("gb", CatalogueRegions.NorthAmerica))];
        _gaps.AddOns["K1"] =
        [
            new("K1:v2", "KITE STORY", CatalogueGameKind.Update, [R("gb", CatalogueRegions.NorthAmerica, "1991")], ParentId: "K1", Version: "2",
                Files: [new CatalogueFile("TU 2", 4096, new Dictionary<string, string> { ["sha1"] = "ab12" })]),
            // One the first lists too, by its name without the game's in front, as NoPayStation names them: once, with its size.
            new("K1:dlc", "KITE STORY Windy Day", CatalogueGameKind.Dlc, [R("gb")], ParentId: "K1", Files: [new CatalogueFile("windy", 2048)]),
            // And again for another region, as NoPayStation lists each region's apart.
            new("K1:dlc-eu", "KITE STORY Windy Day", CatalogueGameKind.Dlc, [R("gb", CatalogueRegions.Europe)], ParentId: "K1", Files: [new CatalogueFile("windy-eu", 2048)]),
        ];

        var page = await _api.GetCatalogueGamePageAsync("1", "GB");

        Assert.Null(page!.EditionId);
        var addOns = page.AddOns!.OrderBy(a => a.Name).ThenBy(a => a.Kind).ToList();
        Assert.Equal([("KITE STORY", "Update", "2", "unity", (string?)null), ("Kite Story: Fan Colours", "Mod", null, "igdb", "12"),
                ("Kite Story: Windy Day", "Dlc", null, "igdb,unity", "11")],
            addOns.Select(a => (a.Name, a.Kind, a.Version, a.Source, a.PageId)));
        var update = addOns[0];
        Assert.Equal((Guid.Empty, "1991", 4096L, "K1:v2"), (update.EditionId, update.Released, update.Files.Single().Size, update.SourceId));
        Assert.All(page.Releases, r => Assert.Equal("igdb", r.Source));
        // Nothing of it is kept.
        await using (var scope = Scope(out var db))
            Assert.False(await db.Games.AnyAsync());

        // Getting the update keeps the game, fills it in, and asks for the update by Romdex's ID for it.
        await _api.GetCatalogueAddOnAsync("1", "GB", "unity", "K1:v2");

        await using (var scope = Scope(out var db))
        {
            var kept = await db.Games.SingleAsync(g => g.Kind == CatalogueGameKind.Game);
            var got = await db.Games.SingleAsync(g => g.Kind == CatalogueGameKind.Update);
            Assert.Equal(("unity", "K1:v2", kept.Id), (got.Scheme, got.SourceId, got.ParentGameId));
        }
        var keptPage = await _api.GetCatalogueGamePageAsync("1", "GB");
        Assert.NotEqual(Guid.Empty, keptPage!.AddOns!.Single(a => a.Kind == "Update").EditionId);
        Assert.Equal(2048L, addOns.Single(a => a.Kind == "Dlc").Files.Single().Size);
        // Kept, the DLC is one too, listed by both.
        var windy = keptPage.AddOns!.Single(a => a.Kind == "Dlc");
        Assert.Equal(("igdb,unity", 2048L), (windy.Source, windy.Files.Single().Size));
        // Made of IGDB's entry and each region's of the second, each of which Get can ask for; kept, IGDB's and the
        // first region's are one already.
        Assert.Equal([("igdb", false), ("unity", false), ("unity", true)], addOns.Single(a => a.Kind == "Dlc").Variants!
            .Select(v => (v.Source!, v.Regions.Contains(CatalogueRegions.Europe))).OrderBy(v => v.Item1).ThenBy(v => v.Item2));
        Assert.Equal([("igdb", false), ("unity", true)], windy.Variants!
            .Select(v => (v.Source!, v.Regions.Contains(CatalogueRegions.Europe))).OrderBy(v => v.Item1).ThenBy(v => v.Item2));
        Assert.All(windy.Variants!, v => Assert.NotEqual(Guid.Empty, v.EditionId));
        await Assert.ThrowsAsync<RomdexApiException>(() => _api.GetCatalogueAddOnAsync("1", "GB", "unity", "nothing"));
    }

    [Theory]
    [InlineData("Kite Racer DS (USA) (Wii U Virtual Console)", "DS", "Wii U")]
    [InlineData("Pixel Pond (USA, Europe) (3DS Virtual Console)", "GB", "3DS")]
    [InlineData("Pixel Pond (USA) (Virtual Console)", "GBC", "3DS")]
    [InlineData("Paper Plane (Japan) (Virtual Console)", "SNES", "Wii")]
    [InlineData("Paper Plane (USA) (Wii Virtual Console)", "N64", "Wii")]
    [InlineData("Paper Plane (Europe) (Switch Online)", "NES", "Switch")]
    [InlineData("Paper Plane (USA)", "NES", null)]
    [InlineData("Paper Plane (USA) (Virtual Console)", "GBA", "Wii U")]
    [InlineData("Paper Plane (USA) (Virtual Console, Switch Online)", "SNES", "Wii")]
    [InlineData("Paper Plane (USA) (Switch Online, Virtual Console)", "SNES", "Switch")]
    public void A_dump_s_tags_say_which_platform_it_came_out_on(string name, string platform, string? host) =>
        Assert.Equal(host, VirtualConsole.HostOf(name, platform));

    [Fact]
    public async Task A_verified_file_is_linked_by_its_name_and_confirmed_by_its_DAT()
    {
        var kite = _dats.Dump(GameBoy, "Kite Story (USA)", [".gb"]);
        _dats.WriteDats();
        _dats.Put("Game Boy/Kite Story (USA).gb", kite[0].Data);
        _catalogue.Games = [Game("1", "Kite Story", R("33", CatalogueRegions.NorthAmerica, "1990"))];
        await ScanAsync();

        var result = await IdentifyAsync();

        Assert.Equal((1, 1), (result.Files, result.Linked));
        var file = await FileAsync("Game Boy/Kite Story (USA).gb");
        var linked = await _api.GetFileGameAsync(file);
        Assert.Equal(("1", "Kite Story", "GB", "Name", "Confirmed"), (linked!.CatalogueId, linked.Name, linked.Platform, linked.Method, linked.Check));
        var summary = await _api.GetLibraryGamesAsync();
        Assert.Equal((1, 1, 0, 1), (summary.Files, summary.Linked, summary.Unknown, summary.Confirmed));
        // Only the games something points to are kept.
        await using var scope = Scope(out var db);
        Assert.Equal(1, await db.Games.CountAsync());
    }

    [Fact]
    public async Task A_file_no_DAT_knows_is_linked_on_the_platform_of_the_files_around_it_and_left_unchecked()
    {
        var kite = _dats.Dump(GameBoy, "Kite Story (USA)", [".gb"]);
        _dats.WriteDats();
        _dats.Put("handhelds/mono/Kite Story (USA).gb", kite[0].Data);
        // A translation: bytes no DAT has, in a folder whose name says nothing.
        _dats.Put("handhelds/mono/Paper Plane (Japan) [T-En].gb", [1, 2, 3, 4]);
        _catalogue.Games = [Game("1", "Kite Story", R("33")), Game("2", "Paper Plane", R("33", CatalogueRegions.Japan, "1991"))];
        await ScanAsync();

        await IdentifyAsync();

        var plane = await _api.GetFileGameAsync(await FileAsync("handhelds/mono/Paper Plane (Japan) [T-En].gb"));
        Assert.Equal(("Paper Plane", "GB", "Unchecked"), (plane!.Name, plane.Platform, plane.Check));
        Assert.Equal((2, 0, 1), ((await _api.GetLibraryGamesAsync()).Linked, (await _api.GetLibraryGamesAsync()).Unknown, (await _api.GetLibraryGamesAsync()).Unchecked));
    }

    [Fact]
    public async Task A_file_whose_hashes_say_it_s_another_game_is_still_linked_by_its_name_and_listed_in_Review()
    {
        var kite = _dats.Dump(GameBoy, "Kite Story (USA)", [".gb"]);
        _dats.WriteDats();
        _dats.Put("gb/Paper Plane (USA).gb", kite[0].Data);
        _catalogue.Games = [Game("1", "Kite Story", R("33")), Game("2", "Paper Plane", R("33"))];
        await ScanAsync();

        await IdentifyAsync();

        var file = await FileAsync("gb/Paper Plane (USA).gb");
        var linked = await _api.GetFileGameAsync(file);
        Assert.Equal(("Paper Plane", "Contradicted", "Kite Story (USA)"), (linked!.Name, linked.Check, linked.CheckedAs));
        // In Matching, saying why, with the game its hashes say as the suggestion, in their dump's region.
        var item = Assert.Single((await _api.GetGameReviewAsync()).Items);
        Assert.Equal(file, item.FileId);
        Assert.Equal("Matched as Paper Plane (USA), but its hashes say it's Kite Story (USA).", item.Reason);
        Assert.Equal(("1", "Kite Story"), (item.Suggestion!.CatalogueId, item.Suggestion.Name));
        Assert.Equal(["USA"], item.Regions);

        // Kept as it is by someone: they've decided, so it leaves Review.
        await _api.LinkFileGameAsync(file, new LinkFileRequest("2", "GB"));
        Assert.Empty((await _api.GetGameReviewAsync()).Items);
        Assert.Equal(0, (await _api.GetLibraryGamesAsync()).Contradicted);
    }

    [Fact]
    public async Task Of_two_games_with_one_name_the_regions_in_the_file_s_name_pick_one()
    {
        _dats.Put("ps2/Kingdom Kites (Japan).iso", [1, 2, 3]);
        _dats.Put("ps2/Kingdom Kites (USA).iso", [4, 5, 6]);
        _dats.Put("ps2/Kingdom Kites.iso", [7, 8, 9]);
        _catalogue.Games =
        [
            Game("10", "Kingdom Kites", R("8", CatalogueRegions.NorthAmerica, "2002"), R("8", CatalogueRegions.Europe, "2002")),
            Game("11", "Kingdom Kites", R("8", CatalogueRegions.Japan, "2002")),
        ];
        await ScanAsync();

        var result = await IdentifyAsync();

        Assert.Equal(1, result.Asked);
        Assert.Equal("11", (await _api.GetFileGameAsync(await FileAsync("ps2/Kingdom Kites (Japan).iso")))!.CatalogueId);
        Assert.Equal("10", (await _api.GetFileGameAsync(await FileAsync("ps2/Kingdom Kites (USA).iso")))!.CatalogueId);
        // No region to go by: either game may be it, so the one suggested is less than sure.
        var unknown = Assert.Single((await _api.GetGameReviewAsync()).Items);
        Assert.Equal("ps2/Kingdom Kites.iso", unknown.Path);
        Assert.Empty(unknown.Regions);
        var suggested = unknown.Suggestion!;
        Assert.Contains(suggested.CatalogueId, new[] { "10", "11" });
        Assert.True(suggested.Exact);
        Assert.Equal(0.85, suggested.Confidence);
        Assert.Equal($"api/v1/catalogue/games/{suggested.CatalogueId}/cover", suggested.Cover);
    }

    [Fact]
    public async Task A_name_like_none_is_only_suggested_and_a_person_s_link_is_never_changed()
    {
        _dats.Put("gb/Kite Stry (USA).gb", [1, 2, 3]);
        _catalogue.Games = [Game("1", "Kite Story", R("33")), Game("2", "Kite Story 2", R("33"))];
        _catalogue.Loose = true;
        await ScanAsync();

        await IdentifyAsync();

        var item = Assert.Single((await _api.GetGameReviewAsync()).Items);
        Assert.Equal(("GB", "Kite Stry"), (item.Platform, item.Name));
        // The nearest name is the one suggested, by how alike they are.
        Assert.Equal(["USA"], item.Regions);
        var suggestion = item.Suggestion!;
        Assert.Equal(("1", false), (suggestion.CatalogueId, suggestion.Exact));
        Assert.InRange(suggestion.Confidence, 0.6, 0.85);

        var linked = await _api.LinkFileGameAsync(item.FileId, new LinkFileRequest("2", "GB"));
        Assert.Equal(("Kite Story 2", "Person", "Unchecked"), (linked.Name, linked.Method, linked.Check));
        await IdentifyAsync();
        Assert.Equal("2", (await _api.GetFileGameAsync(item.FileId))!.CatalogueId);
        Assert.Empty((await _api.GetGameReviewAsync()).Items);
    }

    [Fact]
    public async Task Names_match_in_any_word_order_by_their_main_title_and_the_widest_release_of_several()
    {
        _dats.Put("gba/Super Kite Advance 2 - Super Kite World (Europe).gba", [1]);
        _dats.Put("gba/Dr Kite's Brain Training - How Old Is Your Kite (Europe).gba", [2]);
        _dats.Put("gba/Super Kite Advance 4 - Super Kite Bros. 3 (USA).gba", [3]);
        _catalogue.Games =
        [
            Game("1", "Super Kite World: Super Kite Advance 2", R("24", CatalogueRegions.Europe)),
            // Known by another name, with the file's as one of its other names; searching the whole finds nothing.
            new("2", "Kite Age: Train Your Kite", CatalogueGameKind.Game, [R("24", CatalogueRegions.Europe)],
                [new CatalogueName("Dr Kite's Brain Training: How Old Is Your Kite?")]),
            // The main entry, and two that came out in one region only.
            Game("3", "Super Kite Advance 4: Super Kite Bros. 3", R("24", CatalogueRegions.NorthAmerica), R("24", CatalogueRegions.Japan),
                R("24", CatalogueRegions.Europe), R("24", CatalogueRegions.Australia)),
            Game("4", "Super Kite Advance 4: Super Kite Bros. 3", R("24", CatalogueRegions.NorthAmerica)),
            Game("5", "Super Kite Advance 4: Super Kite Bros. 3", R("24", CatalogueRegions.NorthAmerica)),
        ];
        _catalogue.ByWholeName = true;
        await ScanAsync();

        await IdentifyAsync();

        Assert.Equal("1", (await _api.GetFileGameAsync(await FileAsync("gba/Super Kite Advance 2 - Super Kite World (Europe).gba")))!.CatalogueId);
        Assert.Equal("2", (await _api.GetFileGameAsync(await FileAsync("gba/Dr Kite's Brain Training - How Old Is Your Kite (Europe).gba")))!.CatalogueId);
        Assert.Equal("3", (await _api.GetFileGameAsync(await FileAsync("gba/Super Kite Advance 4 - Super Kite Bros. 3 (USA).gba")))!.CatalogueId);
    }

    [Fact]
    public async Task Identifying_when_asked_asks_again_about_names_that_found_nothing()
    {
        _dats.Put("gb/Paper Plane (USA).gb", [1, 2, 3]);
        await ScanAsync();
        await IdentifyAsync();
        _catalogue.Games = [Game("2", "Paper Plane", R("33"))];

        // After a scan, it isn't asked again for a while; when someone asks, it is.
        Assert.Equal(0, (await IdentifyAsync()).Asked);
        Assert.Equal(1, (await IdentifyAsync(retry: true)).Linked);
    }

    [Fact]
    public async Task A_game_s_page_lists_the_DATs_dumps_of_it_or_else_the_catalogue_s_releases()
    {
        var usa = _dats.Dump(GameBoy, "Super Kite Advance 2 - Super Kite World (USA)", [".gb"]);
        _dats.Dump(GameBoy, "Super Kite Advance 2 - Super Kite World (Japan)", [".gb"], cloneOf: "Super Kite Advance 2 - Super Kite World (USA)");
        _dats.Dump(GameBoy, "Paper Plane (USA)", [".gb"]);
        _dats.WriteDats();
        _dats.Put("gb/Super Kite Advance 2 - Super Kite World (USA).gb", usa[0].Data);
        _dats.Put("gb/Tumbleweed (Europe).gb", [1, 2, 3]);
        _catalogue.Games =
        [
            // Its words in another order than the DAT's.
            Game("1", "Super Kite World: Super Kite Advance 2", R("33", CatalogueRegions.NorthAmerica, "1990"), R("33", CatalogueRegions.Japan, "1991")),
            Game("2", "Tumbleweed", R("33", CatalogueRegions.Europe, "1992")),
        ];
        await ScanAsync();
        await IdentifyAsync();

        var kite = (await _api.GetFileGameAsync(await FileAsync("gb/Super Kite Advance 2 - Super Kite World (USA).gb")))!;
        var dumps = (await _api.GetEditionDumpsAsync(kite.EditionId))!;
        Assert.Equal("GB", dumps.Platform);
        Assert.Equal(["Super Kite Advance 2 - Super Kite World (Japan)", "Super Kite Advance 2 - Super Kite World (USA)"], dumps.Dumps.Select(d => d.Name).Order());
        Assert.Equal(DumpStatus.Good, dumps.Dumps.Single(d => d.Name.Contains("USA")).Status);
        Assert.NotEqual(DumpStatus.Good, dumps.Dumps.Single(d => d.Name.Contains("Japan")).Status);

        // No DAT has it: the catalogue's releases stand instead.
        var tumbleweed = (await _api.GetFileGameAsync(await FileAsync("gb/Tumbleweed (Europe).gb")))!;
        var none = (await _api.GetEditionDumpsAsync(tumbleweed.EditionId))!;
        Assert.Empty(none.Dumps);
        Assert.Equal((CatalogueRegions.Europe, "1992"), (none.Releases.Single().Region, none.Releases.Single().Date));
        Assert.Null(await _api.GetEditionDumpsAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task A_file_whose_name_has_no_region_takes_its_DAT_s()
    {
        var kite = _dats.Dump(GameBoy, "Kite Story (Europe)", [".gb"]);
        _dats.WriteDats();
        _dats.Put("gb/Kite Story.gb", kite[0].Data);
        _catalogue.Games = [Game("1", "Kite Story", R("33", CatalogueRegions.NorthAmerica), R("33", CatalogueRegions.Europe))];
        await ScanAsync();

        Assert.Equal(1, (await IdentifyAsync()).Linked);

        var linked = (await _api.GetFileGameAsync(await FileAsync("gb/Kite Story.gb")))!;
        Assert.Equal(("Name", "Confirmed"), (linked.Method, linked.Check));
        Assert.Equal([CatalogueRegions.Europe], linked.Regions);
        Assert.Equal(["Europe"], linked.DatRegions);
    }

    [Fact]
    public async Task A_file_whose_region_nothing_says_waits_for_a_person_who_may_not_know_it_either()
    {
        _dats.Put("gb/Kite Story.gb", [1, 2, 3]);
        // It came out in two regions: which is it?
        _catalogue.Games = [Game("1", "Kite Story", R("33", CatalogueRegions.Europe), R("33", CatalogueRegions.NorthAmerica))];
        await ScanAsync();

        Assert.Equal(0, (await IdentifyAsync()).Linked);
        var item = Assert.Single((await _api.GetGameReviewAsync()).Items);
        Assert.Equal(("1", 1.0), (item.Suggestion!.CatalogueId, item.Suggestion.Confidence));

        // A DAT's region falls under the catalogue's.
        var france = await _api.LinkFileGameAsync(item.FileId, new LinkFileRequest("1", "GB", "France"));
        Assert.Equal(("Person", CatalogueRegions.Europe, "France"), (france.Method, Assert.Single(france.Regions), Assert.Single(france.DatRegions)));
        var unknown = await _api.LinkFileGameAsync(item.FileId, new LinkFileRequest("1", "GB"));
        Assert.Equal(("Kite Story", 0, 0), (unknown.Name, unknown.Regions.Count, unknown.DatRegions.Count));
        await IdentifyAsync();
        Assert.Empty((await _api.GetFileGameAsync(item.FileId))!.Regions);
        Assert.Empty((await _api.GetGameReviewAsync()).Items);
        await Assert.ThrowsAsync<RomdexApiException>(() => _api.LinkFileGameAsync(item.FileId, new LinkFileRequest("1", "GB", "Atlantis")));
    }

    [Fact]
    public async Task Only_where_its_name_finds_nothing_does_its_DAT_say_what_a_file_is()
    {
        var kite = _dats.Dump(GameBoy, "Kite Story (USA)", [".gb"]);
        _dats.WriteDats();
        _dats.Put("gb/ks_final_v2.gb", kite[0].Data);
        _catalogue.Games = [Game("1", "Kite Story", R("33", CatalogueRegions.NorthAmerica))];
        await ScanAsync();

        Assert.Equal(1, (await IdentifyAsync()).Linked);

        var linked = (await _api.GetFileGameAsync(await FileAsync("gb/ks_final_v2.gb")))!;
        Assert.Equal(("Kite Story", "Dat", "Confirmed"), (linked.Name, linked.Method, linked.Check));
        Assert.Equal([CatalogueRegions.NorthAmerica], linked.Regions);
        await using var scope = Scope(out var db);
        Assert.Equal(1, await db.DatLinks.CountAsync());
    }

    [Fact]
    public async Task A_file_whose_hashes_say_it_s_another_region_keeps_its_name_s_and_is_flagged()
    {
        var kite = _dats.Dump(GameBoy, "Kite Story (USA)", [".gb"]);
        _dats.WriteDats();
        _dats.Put("gb/Kite Story (Europe).gb", kite[0].Data);
        _catalogue.Games = [Game("1", "Kite Story", R("33", CatalogueRegions.NorthAmerica), R("33", CatalogueRegions.Europe))];
        await ScanAsync();

        await IdentifyAsync();

        var linked = (await _api.GetFileGameAsync(await FileAsync("gb/Kite Story (Europe).gb")))!;
        Assert.Equal(("Name", "Contradicted", "Kite Story (USA)"), (linked.Method, linked.Check, linked.CheckedAs));
        Assert.Equal([CatalogueRegions.Europe], linked.Regions);
        // The game its hashes say is the same one, in their region.
        var item = Assert.Single((await _api.GetGameReviewAsync()).Items);
        Assert.Equal("Matched as Kite Story (Europe), but its hashes say it's Kite Story (USA).", item.Reason);
        Assert.Equal(("1", 0.95), (item.Suggestion!.CatalogueId, item.Suggestion.Confidence));
        Assert.Equal(["USA"], item.Regions);
    }

    [Fact]
    public async Task A_game_s_regions_are_the_catalogue_s_and_its_DATs_combined()
    {
        var usa = _dats.Dump(GameBoy, "Kite Story (USA)", [".gb"]);
        _dats.Dump(GameBoy, "Kite Story (Japan)", [".gb"], cloneOf: "Kite Story (USA)");
        _dats.WriteDats();
        _dats.Put("gb/Kite Story (USA).gb", usa[0].Data);
        // The catalogue has Europe, which no DAT has; a DAT has Japan, which the catalogue doesn't.
        _catalogue.Games = [Game("1", "Kite Story", R("33", CatalogueRegions.NorthAmerica), R("33", CatalogueRegions.Europe))];
        await ScanAsync();
        await IdentifyAsync();

        var linked = (await _api.GetFileGameAsync(await FileAsync("gb/Kite Story (USA).gb")))!;
        var regions = (await _api.GetEditionDumpsAsync(linked.EditionId))!.Regions;
        Assert.Equal([CatalogueRegions.NorthAmerica, CatalogueRegions.Europe, CatalogueRegions.Japan], regions.Select(r => r.Region));
        Assert.Equal(["USA"], regions[0].DatRegions);
        Assert.Equal((0, true), (regions[1].DatRegions.Count, regions[1].InCatalogue));
        Assert.Equal(["Japan"], regions[2].DatRegions);
        Assert.False(regions[2].InCatalogue);
    }

    [Fact]
    public async Task With_a_catalogue_Review_counts_files_with_no_game_and_not_those_deferred()
    {
        _dats.Put("gb/Kite Story.gb", [1, 2, 3]);
        _dats.Put("gb/Paper Plane.gb", [4, 5, 6]);
        _catalogue.Games = [Game("1", "Kite Story", R("33", CatalogueRegions.Europe), R("33", CatalogueRegions.Japan))];
        await ScanAsync();
        await IdentifyAsync();
        Assert.Equal(2, (await _api.GetLibraryStatusAsync()).ToReview);

        await _api.DeferFileAsync(await FileAsync("gb/Paper Plane.gb"));

        Assert.Equal(1, (await _api.GetLibraryGamesAsync()).Unknown);
        Assert.Equal(1, (await _api.GetLibraryStatusAsync()).ToReview);
        Assert.Equal("gb/Kite Story.gb", Assert.Single((await _api.GetGameReviewAsync()).Items).Path);
    }

    [Fact]
    public async Task The_library_lists_the_games_you_have_on_each_platform_as_the_catalogue_sees_them()
    {
        var kite = _dats.Dump(GameBoy, "Kite Story (USA)", [".gb"]);
        _dats.WriteDats();
        _dats.Put("gb/Kite Story (USA).gb", kite[0].Data);
        _dats.Put("gb/Kite Story (Europe) [T-Fr].gb", [9, 9, 9]);
        _dats.Put("gb/Paper Plane (Japan).gb", [1, 2, 3]);
        _dats.Put("gba/Tumbleweed (Europe).gba", [4, 5, 6]);
        _catalogue.Games =
        [
            new("1", "Kite Story", CatalogueGameKind.Game, [R("33", CatalogueRegions.NorthAmerica), R("33", CatalogueRegions.Europe)],
                [new CatalogueName("Kaito Sutori")], Cover: "https://images.example/kite.jpg"),
            new("2", "Paper Plane", CatalogueGameKind.Game, [R("33", CatalogueRegions.Japan)], Cover: "file:///etc/passwd"),
            Game("3", "Tumbleweed", R("24", CatalogueRegions.Europe)),
        ];
        await ScanAsync();
        await IdentifyAsync();

        var platforms = await _api.ListLibraryPlatformsAsync();
        Assert.Equal([("GB", 2, 1, 3), ("GBA", 1, 0, 1)], platforms.Select(p => (p.Key, p.Games, p.Verified, p.Files)));

        var games = (await _api.ListLibraryEditionsAsync()).Items;
        Assert.Equal(["Kite Story", "Paper Plane", "Tumbleweed"], games.Select(g => g.Name));
        var story = games[0];
        Assert.Equal((2, 1), (story.Files, story.Verified));
        Assert.Equal([CatalogueRegions.NorthAmerica, CatalogueRegions.Europe], story.Regions);
        // The catalogue's cover, where it gave one Romdex may fetch; only an https one.
        Assert.Equal($"api/v1/editions/{story.EditionId}/cover", story.Cover);
        Assert.Null(games[1].Cover);
        await using (var scope = Scope(out var db))
            Assert.Equal(["https://images.example/kite.jpg"], await db.Games.Where(g => g.CoverUrl != null).Select(g => g.CoverUrl).ToListAsync());

        // By another of its names, on a platform, and sorted.
        Assert.Equal("Kite Story", Assert.Single((await _api.ListLibraryEditionsAsync(q: "sutori")).Items).Name);
        Assert.Equal(["Tumbleweed"], (await _api.ListLibraryEditionsAsync(platform: "gba")).Items.Select(g => g.Name));
        Assert.Equal("Tumbleweed", (await _api.ListLibraryEditionsAsync(sort: "platform", descending: true)).Items[0].Name);
        var page = await _api.GetEditionDumpsAsync(story.EditionId);
        Assert.Equal(("Kite Story", story.Cover), (page!.Name, page.Cover));
    }

    [Fact]
    public async Task A_game_has_a_page_on_each_platform_whether_or_not_you_have_it()
    {
        var kite = _dats.Dump(GameBoy, "Kite Story (USA)", [".gb"]);
        _dats.Dump(GameBoy, "Cloud Garden (Japan)", [".gb"]);
        _dats.WriteDats();
        _dats.Put("gb/Kite Story (USA).gb", kite[0].Data);
        _dats.Put("gb/Kite Story (Europe) [T-Fr].gb", [9, 9, 9]);
        _catalogue.Games =
        [
            new("1", "Kite Story", CatalogueGameKind.Game, [R("33", CatalogueRegions.NorthAmerica, "1994-05"), R("33", CatalogueRegions.Europe), R("24")],
                Cover: "https://images.example/kite.jpg"),
            new("4", "Cloud Garden", CatalogueGameKind.Dlc, [R("33", CatalogueRegions.Japan, "1995")], [new CatalogueName("Kumo no Niwa")]),
        ];
        await ScanAsync();
        await IdentifyAsync();

        // One you have: your copies, and the verifiers' dumps of it, the one you have marked.
        var story = (await _api.GetCatalogueGamePageAsync("1", "GB"))!;
        Assert.Equal(("Kite Story", "GB", "Game Boy"), (story.Name, story.Platform, story.PlatformName));
        Assert.Equal(["GB", "GBA"], story.Platforms);
        Assert.NotNull(story.EditionId);
        Assert.Equal($"api/v1/editions/{story.EditionId}/cover", story.Cover);
        Assert.Equal(["gb/Kite Story (Europe) [T-Fr].gb", "gb/Kite Story (USA).gb"], story.Copies.Select(c => c.Path));
        Assert.Equal(["Unchecked", "Confirmed"], story.Copies.Select(c => c.Check));
        var dump = Assert.Single(story.Dumps);
        Assert.Equal("Kite Story (USA)", dump.Name);
        Assert.NotEmpty(dump.Files[0].Library);
        Assert.True(story.DumpTitles.ContainsKey(dump.Id));
        // The dump's DAT title is linked to the game on the platform.
        await using (var scope = Scope(out var db))
            Assert.Equal(new LinkedEdition(story.EditionId!.Value, "Kite Story"),
                (await DatLinked.EditionsAsync(db, [story.DumpTitles[dump.Id]], default)).GetValueOrDefault(story.DumpTitles[dump.Id]));
        Assert.Equal(story, (await _api.GetEditionPageAsync(story.EditionId!.Value))!, new PageComparer());

        // One you don't: looked up live, its dumps found by name, and nothing kept.
        var garden = (await _api.GetCatalogueGamePageAsync("4", "gb"))!;
        Assert.Equal(("Cloud Garden", "Dlc", "GB"), (garden.Name, garden.Kind, garden.Platform));
        Assert.Equal(["Kumo no Niwa"], garden.OtherNames);
        Assert.Null(garden.EditionId);
        Assert.Empty(garden.Copies);
        Assert.Null(garden.Cover);
        var japan = Assert.Single(garden.Regions);
        Assert.Equal((CatalogueRegions.Japan, "Japan"), (japan.Region, Assert.Single(japan.DatRegions)));
        var gardenDump = Assert.Single(garden.Dumps);
        Assert.Equal("Cloud Garden (Japan)", gardenDump.Name);
        Assert.Empty(gardenDump.Files[0].Library);
        Assert.True(garden.DumpTitles.ContainsKey(gardenDump.Id));
        await using (var scope = Scope(out var db))
        {
            Assert.False(await db.DatLinks.AnyAsync(l => l.TitleId == garden.DumpTitles[gardenDump.Id]));
            Assert.False(await db.Games.AnyAsync(g => g.SourceId == "4"));
        }

        // Not on the platform, or no such game.
        Assert.Null(await _api.GetCatalogueGamePageAsync("4", "GBA"));
        Assert.Null(await _api.GetCatalogueGamePageAsync("99", "GB"));

        // Search says where you have each, with the catalogue's cover where it has one.
        var found = await _api.SearchCatalogueOfGamesAsync("kite");
        Assert.Equal(["GB"], Assert.Single(found).Have!);
        Assert.Equal("api/v1/catalogue/games/1/cover", found[0].Cover);
        Assert.Empty(Assert.Single(await _api.SearchCatalogueOfGamesAsync("cloud")).Have!);
        Assert.Null((await _api.SearchCatalogueOfGamesAsync("cloud"))[0].Cover);
        Assert.Equal(["GB", "GBA", "PS2"], (await _api.ListCataloguePlatformsAsync()).Select(p => p.Key).Order());
    }

    [Fact]
    public async Task A_game_is_starred_rated_wished_for_and_ignored_on_its_page_keeping_it()
    {
        _catalogue.Games =
        [
            new("1", "Kite Story", CatalogueGameKind.Game, [R("33", CatalogueRegions.NorthAmerica), R("33", CatalogueRegions.Europe), R("24", CatalogueRegions.Europe)]),
        ];

        // Starring a game Romdex doesn't keep keeps it; the star is the game's, on every platform.
        Assert.Equal(new EditionMark(true, 4), await _api.MarkCatalogueGameAsync("1", "GB", new SetMark(true, 4)));
        var gb = (await _api.GetCatalogueGamePageAsync("1", "GB"))!;
        Assert.NotNull(gb.EditionId);
        Assert.Equal((true, 4), (gb.Starred, gb.Rating));
        Assert.Equal((true, 4), ((await _api.GetCatalogueGamePageAsync("1", "GBA"))!.Starred, (await _api.GetCatalogueGamePageAsync("1", "GBA"))!.Rating));

        // Rated each platform separately: each starts with the game's, and changes alone.
        await _api.SetMarkSettingsAsync(new MarkSettings(true));
        Assert.Equal(new EditionMark(false, 4), await _api.MarkCatalogueGameAsync("1", "GBA", new SetMark(Starred: false)));
        Assert.True((await _api.GetCatalogueGamePageAsync("1", "GB"))!.Starred);
        Assert.False((await _api.GetCatalogueGamePageAsync("1", "GBA"))!.Starred);
        // Turned off, the game's are shown again.
        await _api.SetMarkSettingsAsync(new MarkSettings(false));
        Assert.True((await _api.GetCatalogueGamePageAsync("1", "GBA"))!.Starred);

        // Wished for in a region: on the wishlist with it, and the page says so.
        await _api.AddToWishlistAsync(new AddToWishlist(CatalogueId: "1", Platform: "GB", Region: CatalogueRegions.Europe));
        var item = Assert.Single((await _api.GetWishlistAsync()).Items);
        Assert.Equal(("Kite Story", "GB", CatalogueRegions.Europe, gb.EditionId), (item.Name, item.Platform, item.Region, item.EditionId));
        gb = (await _api.GetCatalogueGamePageAsync("1", "GB"))!;
        Assert.Equal((true, CatalogueRegions.Europe), (gb.Wished, gb.WishedRegion));
        await _api.RemoveFromWishlistAsync(gb.EditionId!.Value);
        Assert.Empty((await _api.GetWishlistAsync()).Items);

        await _api.IgnoreCatalogueGameAsync("1", "GB", true);
        Assert.True((await _api.GetCatalogueGamePageAsync("1", "GB"))!.Ignored);
        await _api.IgnoreCatalogueGameAsync("1", "GB", false);
        Assert.False((await _api.GetCatalogueGamePageAsync("1", "GB"))!.Ignored);

        Assert.Equal(HttpStatusCode.NotFound,
            (await Assert.ThrowsAsync<RomdexApiException>(() => _api.MarkCatalogueGameAsync("1", "PS2", new SetMark(true)))).Status);
    }

    [Fact]
    public async Task A_wish_leaves_the_wishlist_once_the_library_has_it_in_the_region_wished_for()
    {
        _catalogue.Games = [new("1", "Kite Story", CatalogueGameKind.Game, [R("33", CatalogueRegions.NorthAmerica), R("33", CatalogueRegions.Europe)])];
        await _api.AddToWishlistAsync(new AddToWishlist(CatalogueId: "1", Platform: "GB", Region: CatalogueRegions.Europe));
        _dats.Put("gb/Kite Story (USA).gb", [1, 2, 3]);
        await ScanAsync();
        await IdentifyAsync();
        Assert.Single((await _api.GetWishlistAsync()).Items);

        _dats.Put("gb/Kite Story (Europe).gb", [4, 5, 6]);
        await ScanAsync();
        await IdentifyAsync();
        Assert.Empty((await _api.GetWishlistAsync()).Items);
    }

    [Fact]
    public async Task Preferences_and_filing_are_kept_by_platform_for_all_its_DATs()
    {
        _dats.Dump(GameBoy, "Kite Story (USA)", [".gb"]);
        _dats.WriteDats();
        await ScanAsync();
        Assert.Contains(await _factory.SystemsAsync(), s => s.Summary.Name == GameBoy);

        // Set on the platform, it's the DAT's system's.
        await _api.SetPlatformFilingAsync("gb", new FilingSettings(LibraryLayout.Custom, StorageFormat.Zip, Folder: "Game Boy"));
        await using (var scope = _factory.Services.CreateAsyncScope())
            Assert.Equal(new FilingSettings(LibraryLayout.Custom, StorageFormat.Zip, Folder: "Game Boy"),
                await scope.ServiceProvider.GetRequiredService<Filing>().GetAsync(GameBoy, default));
        Assert.Equal((LibraryLayout.Custom, "Game Boy"), ((await _api.GetPlatformFilingAsync("GB")).Layout, (await _api.GetPlatformFilingAsync("GB")).Folder));
        Assert.DoesNotContain(StorageFormat.Chd, await _api.ListPlatformStorageFormatsAsync("GB"));
        Assert.Equal(HttpStatusCode.BadRequest,
            (await Assert.ThrowsAsync<RomdexApiException>(() => _api.SetPlatformFilingAsync("GB", new FilingSettings(Storage: StorageFormat.Chd)))).Status);

        // Set on the DAT's system, as Romdex still does inside, it's the platform's.
        await using (var scope = _factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<Filing>().SaveAsync(GameBoy, new FilingSettings(LibraryLayout.DatName), default);
        Assert.Equal(LibraryLayout.DatName, (await _api.GetPlatformFilingAsync("GB")).Layout);
        await using (var scope = Scope(out var db))
            Assert.False(await db.Settings.AnyAsync(s => s.Key == $"filing:{GameBoy}"));
    }

    [Fact]
    public async Task What_was_kept_by_DAT_title_moves_onto_the_catalogues_games_once()
    {
        var kite = _dats.Dump(GameBoy, "Kite Story (USA)", [".gb"]);
        _dats.Dump(GameBoy, "Kite Story (Europe)", [".gb"], cloneOf: "Kite Story (USA)");
        _dats.Dump(GameBoy, "Cloud Garden (Japan)", [".gb"]);
        _dats.Dump(GameBoy, "Lost Lagoon (USA)", [".gb"]);
        _dats.WriteDats();
        _dats.Put("Game Boy/Kite Story (USA).gb", kite[0].Data);
        _catalogue.Games =
        [
            Game("1", "Kite Story", R("33", CatalogueRegions.NorthAmerica), R("33", CatalogueRegions.Europe)),
            Game("4", "Cloud Garden", R("33", CatalogueRegions.Japan)),
        ];
        // As on upgrading: the DATs' titles, with what was kept by them, and then the library identified.
        await RunAsync(await _api.UpdateVerifiersAsync());

        Guid user, kiteTitle, gardenTitle, lagoonTitle, europe;
        await using (var scope = Scope(out var db))
        {
            user = (await db.Users.FirstAsync()).Id;
            var titles = await db.Titles.ToDictionaryAsync(t => t.Name, t => t.Id);
            (kiteTitle, gardenTitle, lagoonTitle) = (titles["Kite Story"], titles["Cloud Garden"], titles["Lost Lagoon"]);
            europe = await db.Dumps.Where(d => d.Name == "Kite Story (Europe)").Select(d => d.Id).FirstAsync();
            db.WishlistEntries.AddRange(
                new WishlistEntry { UserId = user, TitleId = kiteTitle, DumpId = europe },
                new WishlistEntry { UserId = user, TitleId = gardenTitle },
                new WishlistEntry { UserId = user, TitleId = lagoonTitle });
            db.Marks.AddRange(
                new Mark { UserId = user, Kind = MarkKind.Game, ItemId = kiteTitle, StarredAt = DateTime.UtcNow, Rating = 4 },
                new Mark { UserId = user, Kind = MarkKind.Game, ItemId = gardenTitle, Rating = 2 });
            (await db.Titles.FindAsync(gardenTitle))!.IgnoredAt = DateTime.UtcNow;
            db.Settings.Add(new Setting { Key = $"preferences:{GameBoy}", ValueJson = JsonSerializer.Serialize(
                new SystemPreferences(["Europe"], ["USA"], [], ["En"], []), RomdexJson.Options) });
            db.GameAbout.Add(new GameAbout { TitleId = kiteTitle, LookedUpAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        await using (var scope = _factory.Services.CreateAsyncScope())
            Assert.True(await scope.ServiceProvider.GetRequiredService<CatalogueMigration>().DueAsync(default));
        // The scan is followed by identifying, and that, once, by the migration. (The made-up catalogue isn't a plugin
        // Romdex keeps, so the scan doesn't queue identifying itself.)
        await RunAsync(await _api.ScanLibraryAsync());
        await using (var scope = _factory.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetServices<Romdex.Core.Tasks.ITaskHandler>().OfType<LibraryIdentifyTask>().Single()
                .RunAsync(new BackgroundTask { Kind = LibraryIdentifyTask.TaskKind }, new Progress<string>(), default);
        var summary = await WaitForMigrationAsync();
        await using (var scope = _factory.Services.CreateAsyncScope())
            Assert.False(await scope.ServiceProvider.GetRequiredService<CatalogueMigration>().DueAsync(default));
        Assert.Contains(summary.Notes, n => n.Contains("Lost Lagoon (GB)"));

        // The wishes are the games on the Game Boy, in the region of the dump wished for; the one the catalogue doesn't
        // have stays as it was, by its DAT title, which the wishlist doesn't show.
        var wishes = (await _api.GetWishlistAsync()).Items;
        Assert.Equal(["Cloud Garden", "Kite Story"], wishes.Select(w => w.Name).Order());
        Assert.Equal(("1", "GB", CatalogueRegions.Europe), wishes.Where(w => w.Name == "Kite Story").Select(w => (w.CatalogueId, w.Platform, w.Region)).Single());
        await using (var scope = Scope(out var db))
            Assert.True(await db.WishlistEntries.AnyAsync(w => w.TitleId == lagoonTitle && w.EditionId == null));

        var kitePage = (await _api.GetCatalogueGamePageAsync("1", "GB"))!;
        Assert.Equal((true, 4), (kitePage.Starred, kitePage.Rating));
        var gardenPage = (await _api.GetCatalogueGamePageAsync("4", "GB"))!;
        Assert.Equal((false, 2, true), (gardenPage.Starred, gardenPage.Rating, gardenPage.Ignored));
        Assert.Equal(["Europe"], (await _api.GetPlatformPreferencesAsync("GB")).Preferences.Wanted);
        await using (var scope = Scope(out var db))
        {
            Assert.False(await db.Marks.AnyAsync(m => m.Kind == MarkKind.Game));
            Assert.False(await db.Settings.AnyAsync(s => s.Key == $"preferences:{GameBoy}"));
            Assert.False(await db.GameAbout.AnyAsync(a => a.TitleId == kiteTitle));
        }
    }

    // Two pages of a game are alike when what they show is; their lists compare by what's in them.
    private sealed class PageComparer : IEqualityComparer<CatalogueGamePage>
    {
        public bool Equals(CatalogueGamePage? x, CatalogueGamePage? y) =>
            x is not null && y is not null && x.CatalogueId == y.CatalogueId && x.Platform == y.Platform && x.EditionId == y.EditionId
            && x.Copies.SequenceEqual(y.Copies, new CopyComparer()) && x.Dumps.Select(d => d.Id).SequenceEqual(y.Dumps.Select(d => d.Id));

        public int GetHashCode(CatalogueGamePage obj) => obj.CatalogueId.GetHashCode();
    }

    private sealed class CopyComparer : IEqualityComparer<GameCopy>
    {
        public bool Equals(GameCopy? x, GameCopy? y) => x?.FileId == y?.FileId && x?.Check == y?.Check;
        public int GetHashCode(GameCopy obj) => obj.FileId.GetHashCode();
    }

    [Fact]
    public async Task Matching_everything_again_starts_afresh_but_for_what_people_matched()
    {
        _dats.Put("gb/Kite Story (USA).gb", [1, 2, 3]);
        _dats.Put("gb/Cloud Garden (Europe).gb", [4, 5, 6]);
        _catalogue.Games = [Game("1", "Kite Story", R("33", CatalogueRegions.NorthAmerica)), Game("2", "Cloud Garden", R("33", CatalogueRegions.Europe)),
            Game("3", "Cloud Garden Deluxe", R("33", CatalogueRegions.Europe))];
        await ScanAsync();
        Assert.Equal(2, (await IdentifyAsync()).Linked);
        var garden = await FileAsync("gb/Cloud Garden (Europe).gb");
        await _api.LinkFileGameAsync(garden, new LinkFileRequest("3", "GB", "Europe"));

        // A plain pass asks nothing again; matching unmatched files asks only about names that found nothing.
        Assert.Equal((0, 0), ((await IdentifyAsync()).Asked, (await IdentifyAsync(retry: true)).Asked));
        // A catalogue that can't answer leaves every match as it was.
        _catalogue.Busy = true;
        Assert.NotNull((await IdentifyAsync(everything: true)).Error);
        Assert.Equal("1", (await _api.GetFileGameAsync(await FileAsync("gb/Kite Story (USA).gb")))!.CatalogueId);
        _catalogue.Busy = false;
        // Everything again: the name is asked about afresh and matched again; what someone said stays.
        var again = await IdentifyAsync(everything: true);
        Assert.Equal((1, 1), (again.Asked, again.Linked));
        var kite = (await _api.GetFileGameAsync(await FileAsync("gb/Kite Story (USA).gb")))!;
        Assert.Equal(("1", "Name"), (kite.CatalogueId, kite.Method));
        var kept = (await _api.GetFileGameAsync(garden))!;
        Assert.Equal(("3", "Person"), (kept.CatalogueId, kept.Method));
    }

    [Fact]
    public async Task A_scan_can_match_unmatched_files_or_everything_again()
    {
        Assert.Equal("Library scan", (await _api.ScanLibraryAsync()).Title);
        Assert.Equal("Library scan · matching unmatched files again", (await _api.ScanLibraryAsync(Rematch.Unmatched)).Title);
        Assert.Equal("Library scan · matching everything again", (await _api.ScanLibraryAsync(Rematch.All)).Title);
    }

    [Fact]
    public async Task Nothing_kept_by_DAT_game_means_nothing_to_move()
    {
        _dats.Put("gb/Kite Story (USA).gb", [1, 2, 3]);
        _catalogue.Games = [Game("1", "Kite Story", R("33", CatalogueRegions.NorthAmerica))];
        await ScanAsync();
        await IdentifyAsync();

        // A library from before the catalogue has things to move; a fresh one has none, so the task never runs.
        await using var scope = _factory.Services.CreateAsyncScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<CatalogueMigration>().DueAsync(default));
    }

    [Fact]
    public async Task A_busy_catalogue_stops_identifying_and_the_rest_wait()
    {
        _dats.Put("gb/Kite Story (USA).gb", [1, 2, 3]);
        _catalogue.Games = [Game("1", "Kite Story", R("33"))];
        _catalogue.Busy = true;
        await ScanAsync();

        var result = await IdentifyAsync();

        Assert.NotNull(result.Error);
        Assert.Equal(0, result.Linked);
        _catalogue.Busy = false;
        Assert.Equal(1, (await IdentifyAsync()).Linked);
    }

    [Fact]
    public async Task Each_file_in_Matching_says_why_it_wasn_t_matched()
    {
        _dats.Put("gb/Kite Story.gb", [1]);
        _dats.Put("gb/Paper Plane (USA).gb", [2]);
        _dats.Put("ps2/Kingdom Kites.iso", [3]);
        _catalogue.Games =
        [
            Game("1", "Kite Story", R("33", CatalogueRegions.NorthAmerica), R("33", CatalogueRegions.Europe)),
            Game("10", "Kingdom Kites", R("8", CatalogueRegions.NorthAmerica)),
            Game("11", "Kingdom Kites", R("8", CatalogueRegions.Japan)),
        ];
        await ScanAsync();

        await IdentifyAsync();

        var reasons = (await _api.GetGameReviewAsync()).Items.ToDictionary(f => f.Path, f => f.Reason);
        Assert.Equal("Its name doesn't say its region, and no verifier knows it.", reasons["gb/Kite Story.gb"]);
        // With the other ways it was searched for.
        Assert.Equal("Nothing was found for \u201cPaper Plane\u201d, nor as \u201cPaperplane\u201d.", reasons["gb/Paper Plane (USA).gb"]);
        Assert.Equal("2 games are named \u201cKingdom Kites\u201d, and its name doesn't say its region.", reasons["ps2/Kingdom Kites.iso"]);
    }

    [Fact]
    public async Task A_name_the_catalogue_writes_otherwise_is_found_as_it_writes_it_but_only_suggested()
    {
        _dats.Put("gb/Club House Games (USA).gb", [1]);
        _dats.Put("gb/Kite Colours (Europe).gb", [2]);
        _catalogue.Games = [Game("1", "Clubhouse Games", R("33", CatalogueRegions.NorthAmerica)), Game("2", "Kite Colors", R("33", CatalogueRegions.Europe))];
        _catalogue.WholeWords = true;
        await ScanAsync();

        Assert.Equal(0, (await IdentifyAsync()).Linked);

        var items = (await _api.GetGameReviewAsync()).Items.ToDictionary(f => f.Name);
        var club = items["Club House Games"];
        Assert.Equal(("1", false, 0.9), (club.Suggestion!.CatalogueId, club.Suggestion.Exact, club.Suggestion.Confidence));
        Assert.Equal("No game is named \u201cClub House Games\u201d, only some like it.", club.Reason);
        var kite = items["Kite Colours"];
        Assert.Equal(("2", false), (kite.Suggestion!.CatalogueId, kite.Suggestion.Exact));
        Assert.InRange(kite.Suggestion.Confidence, 0.75, 0.89);
    }

    [Fact]
    public async Task A_name_that_found_nothing_before_is_respelled_when_matched_again()
    {
        _dats.Put("gb/Kite Colours.gb", [2]);
        _catalogue.Games = [Game("2", "Kite Colors", R("33", CatalogueRegions.Europe))];
        _catalogue.WholeWords = true;
        await ScanAsync();
        // As an older Romdex left it: nothing found, a day ago.
        await using (var scope = Scope(out var db))
        {
            db.NameLookups.Add(new NameLookup { Platform = "GB", Key = Games.Key("Kite Colours"), Name = "Kite Colours", Scheme = "igdb",
                Result = NameLookupResult.Nothing, CandidatesJson = "[]", LookedUpAt = DateTime.UtcNow.AddDays(-1) });
            await db.SaveChangesAsync();
        }

        await IdentifyAsync(retry: true);

        var item = Assert.Single((await _api.GetGameReviewAsync()).Items);
        Assert.Equal("2", item.Suggestion?.CatalogueId);
    }

    [Fact]
    public async Task A_game_whose_name_differs_only_by_its_spaces_is_suggested_not_matched()
    {
        // The catalogue's search finds it as it's written, as IGDB's does: a game named so by its letters, not its words.
        _dats.Put("gb/Club House Games (USA).gb", [1]);
        _catalogue.Games = [Game("1", "Clubhouse Games", R("33", CatalogueRegions.NorthAmerica))];
        await ScanAsync();

        Assert.Equal(0, (await IdentifyAsync()).Linked);

        var item = Assert.Single((await _api.GetGameReviewAsync()).Items);
        Assert.Equal(("1", false, 0.9), (item.Suggestion!.CatalogueId, item.Suggestion.Exact, item.Suggestion.Confidence));
    }

    [Fact]
    public void Names_are_respelled_as_a_catalogue_may_write_them()
    {
        // The other English spelling, either way; numbers the other way; and each two words side by side as one.
        Assert.Equal(["Sonic Colors", "Soniccolours"], LibraryIdentifier.Respellings("Sonic Colours"));
        Assert.Equal(["Sonic Colours", "Soniccolors"], LibraryIdentifier.Respellings("Sonic Colors"));
        Assert.Equal(["Clubhouse Games", "Club Housegames"], LibraryIdentifier.Respellings("Club House Games"));
        Assert.Equal("Realize the Harbor", LibraryIdentifier.Respellings("Realise the Harbour").First());
        Assert.Equal("Theater of Defense", LibraryIdentifier.Respellings("Theatre of Defence").First());
        Assert.Equal("Theatre of Defence", LibraryIdentifier.Respellings("Theater of Defense").First());
        Assert.Contains("Final Fantasy VII", LibraryIdentifier.Respellings("Final Fantasy 7"));
        Assert.Contains("Kite Story 2: Windy Day", LibraryIdentifier.Respellings("Kite Story II: Windy Day"));
        Assert.Contains("Final Fantasy 5", LibraryIdentifier.Respellings("Final Fantasy V"));
        // Words that only end as the other spelling does stay as they are, and a letter alone isn't a number but last.
        Assert.DoesNotContain(LibraryIdentifier.Respellings("Four Hours of Promise"), n => n.Contains("Promize") || n.Contains("Hors") || n.Contains("For "));
        Assert.DoesNotContain(LibraryIdentifier.Respellings("Doctor Actor Size"), n => n.Contains("Doctour") || n.Contains("Actour") || n.Contains("Sise"));
        Assert.DoesNotContain(LibraryIdentifier.Respellings("I Am Kite"), n => n.StartsWith('1'));
    }

    [Fact]
    public async Task A_copy_marked_as_verified_counts_as_verified_until_that_s_undone()
    {
        _dats.Put("gb/Kite Story (USA).gb", [1, 2, 3]);
        _catalogue.Games = [Game("1", "Kite Story", R("33", CatalogueRegions.NorthAmerica))];
        await ScanAsync();
        await IdentifyAsync();
        var file = await FileAsync("gb/Kite Story (USA).gb");

        // Its game is known; no verifier knows its copy, and none has a dump of it to fetch instead.
        Assert.Equal("Unchecked", (await _api.GetFileGameAsync(file))!.Check);
        var item = Assert.Single((await _api.ListUnverifiedAsync()).Items);
        Assert.Equal((file, "Kite Story", null), (item.FileId, item.Game.Name, item.Replacement));
        Assert.Equal(1, (await _api.GetReviewSummaryAsync()).Unverified);

        await _api.VerifyFileAsync(file);

        var linked = (await _api.GetFileGameAsync(file))!;
        Assert.Equal(("Confirmed", "Person"), (linked.Check, linked.Method));
        Assert.False(string.IsNullOrEmpty(linked.VerifiedBy));
        var page = await _api.ListUnverifiedAsync();
        Assert.Empty(page.Items);
        var copy = Assert.Single(page.Verified);
        Assert.Equal(["gb/Kite Story (USA).gb"], copy.Paths);
        Assert.Equal(["USA"], copy.Regions);
        Assert.Equal(("Kite Story", "GB", linked.VerifiedBy!), (copy.Game, copy.Platform, copy.VerifiedBy));
        Assert.Equal((1, 0), ((await _api.GetLibraryGamesAsync()).Confirmed, (await _api.GetReviewSummaryAsync()).Unverified));
        // Matching everything again leaves it as it is, and it can't be vouched for twice.
        await IdentifyAsync(everything: true);
        Assert.Equal("Confirmed", (await _api.GetFileGameAsync(file))!.Check);
        Assert.Contains("verified already", (await Assert.ThrowsAsync<RomdexApiException>(() => _api.VerifyFileAsync(file))).Message);

        await _api.UnverifyAsync(copy.Sha1);
        Assert.Equal("Unchecked", (await _api.GetFileGameAsync(file))!.Check);
        Assert.Single((await _api.ListUnverifiedAsync()).Items);
        await Assert.ThrowsAsync<RomdexApiException>(() => _api.UnverifyAsync(copy.Sha1));
    }

    [Fact]
    public async Task A_file_whose_name_says_no_region_is_linked_in_the_only_one_its_game_came_out_in()
    {
        _dats.Put("gb/Kite Story.gb", [1, 2, 3]);
        // Out in Europe twice, and cancelled in Japan: Europe is all it can be.
        _catalogue.Games = [Game("1", "Kite Story", R("33", CatalogueRegions.Europe, "1991"), R("33", CatalogueRegions.Europe, "1992"),
            new CatalogueRelease("33", CatalogueRegions.Japan, Status: CatalogueReleaseStatus.Cancelled))];
        await ScanAsync();

        Assert.Equal(1, (await IdentifyAsync()).Linked);

        var linked = (await _api.GetFileGameAsync(await FileAsync("gb/Kite Story.gb")))!;
        Assert.Equal(("Kite Story", "Name", CatalogueRegions.Europe), (linked.Name, linked.Method, Assert.Single(linked.Regions)));
        Assert.Empty(linked.DatRegions);
        Assert.Empty((await _api.GetGameReviewAsync()).Items);
    }

    [Fact]
    public async Task A_file_s_extension_says_its_platform_where_only_one_has_it_and_a_BIOS_is_no_game()
    {
        // In folders whose names say nothing, with no DAT.
        _dats.Put("stuff/Kite Story (USA).gba", [1]);
        _dats.Put("stuff/Paper Plane (USA).bin", [2]);
        _dats.Put("stuff/gba_bios.bin", [3]);
        _catalogue.Games = [Game("1", "Kite Story", R("24", CatalogueRegions.NorthAmerica))];
        await ScanAsync();

        Assert.Equal(1, (await IdentifyAsync()).Linked);

        Assert.Equal("GBA", (await _api.GetFileGameAsync(await FileAsync("stuff/Kite Story (USA).gba")))!.Platform);
        // .bin is many platforms': it takes the folder's, which most of the files the extensions know say.
        Assert.Equal("GBA", Assert.Single((await _api.GetGameReviewAsync()).Items, i => i.Path == "stuff/Paper Plane (USA).bin").Platform);
        Assert.DoesNotContain((await _api.GetGameReviewAsync()).Items, i => i.Path == "stuff/gba_bios.bin");
    }

    [Fact]
    public async Task Without_a_verifier_nothing_is_said_to_be_verified_or_not()
    {
        _dats.Put("gb/Kite Story (USA).gb", [1, 2, 3]);
        _catalogue.Games = [Game("1", "Kite Story", R("33", CatalogueRegions.NorthAmerica))];
        await ScanAsync();
        await IdentifyAsync();
        Assert.Equal(1, (await _api.GetReviewSummaryAsync()).Unverified);

        await using (var scope = Scope(out var db))
            await db.PluginInstances.Where(p => p.Type == Romdex.Contracts.Plugins.PluginType.Index).ExecuteUpdateAsync(s => s.SetProperty(p => p.Enabled, false));

        var summary = await _api.GetReviewSummaryAsync();
        Assert.Equal((0, false), (summary.Unverified, summary.Verifiers));
        Assert.Empty((await _api.ListUnverifiedAsync()).Items);
        Assert.Equal(0, (await _api.GetLibraryStatusAsync()).ToReview);
        // Still linked, and still its game's: only whether it's a good dump isn't said.
        Assert.Equal("Kite Story", (await _api.GetFileGameAsync(await FileAsync("gb/Kite Story (USA).gb")))!.Name);
        var games = await _api.ListLibraryEditionsAsync();
        Assert.False(games.Verifiers);
        Assert.Single(games.Items);
        Assert.False((await _api.GetEditionPageAsync(games.Items[0].EditionId))!.Verifiers);
    }

    private async Task<LibraryIdentifier.Result> IdentifyAsync(bool retry = false, bool everything = false)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<LibraryIdentifier>().IdentifyAsync(null, default, retry, everything);
    }

    private async Task<Guid> FileAsync(string path)
    {
        await using var scope = Scope(out var db);
        return await db.LibraryFiles.Where(f => f.Path == path).Select(f => f.Id).SingleAsync();
    }

    private async Task ScanAsync()
    {
        if (Directory.EnumerateFiles(_dats.Dats).Any())
            await RunAsync(await _api.UpdateVerifiersAsync());
        await RunAsync(await _api.ScanLibraryAsync());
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

    // The migration's summary, once the task the identifying queued has done it.
    private async Task<CatalogueMigrationSummary> WaitForMigrationAsync()
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < deadline)
        {
            await using (var scope = Scope(out var db))
            {
                var task = await db.BackgroundTasks.AsNoTracking().Where(t => t.Kind == CatalogueMigrationTask.TaskKind)
                    .OrderByDescending(t => t.CreatedAt).FirstOrDefaultAsync();
                Assert.False(task?.Status is BackgroundTaskStatus.Failed or BackgroundTaskStatus.Cancelled, task?.Error);
                if (task?.Status == BackgroundTaskStatus.Succeeded)
                    return (await _api.GetCatalogueMigrationAsync())!;
            }
            await Task.Delay(100);
        }
        await using (var scope = Scope(out var db))
            throw new TimeoutException("The migration didn't run: " + string.Join("; ",
                (await db.BackgroundTasks.AsNoTracking().ToListAsync()).Select(t => $"{t.Kind} {t.Status} {t.Progress} {t.Error}")));
    }

    private AsyncServiceScope Scope(out RomdexDbContext db)
    {
        var scope = _factory.Services.CreateAsyncScope();
        db = scope.ServiceProvider.GetRequiredService<RomdexDbContext>();
        return scope;
    }

    /// <summary>A catalogue with the games it's given, searched as IGDB searches: by words, on the platforms asked for.</summary>
    private sealed class FakeCatalogue : ICataloguePlugin, ICatalogueAddOns
    {
        /// <summary>Each game's updates and DLC, by its ID.</summary>
        public Dictionary<string, List<CatalogueGame>> AddOns { get; } = [];

        public Task<IReadOnlyList<CatalogueGame>> ListAddOnsAsync(string gameId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<CatalogueGame>>(AddOns.GetValueOrDefault(gameId) ?? []);

        /// <summary>Its platforms: the Game Boy, the Game Boy Advance and the PlayStation 2, unless a test adds others.</summary>
        public List<CataloguePlatform> Platforms { get; } = [new("33", "Game Boy", "GB"), new("24", "Game Boy Advance", "GBA"), new("8", "PlayStation 2", "PS2")];

        public List<CatalogueGame> Games { get; set; } = [];
        public bool Busy { get; set; }

        /// <summary>Whether a search finds games sharing any word, as well as those with every word.</summary>
        public bool Loose { get; set; }

        /// <summary>
        /// Whether a search finds a game by its other names too, as IGDB does for a short query but missed for a long
        /// subtitled one on a real library: only for four words or fewer.
        /// </summary>
        public bool ByWholeName { get; set; }

        /// <summary>Whether a search's words must be whole words of the name, as IGDB's are: club doesn't find Clubhouse.</summary>
        public bool WholeWords { get; set; }

        public string Scheme { get; init; } = "igdb";

        public Task<HealthReport> CheckHealthAsync(CancellationToken cancellationToken) => Task.FromResult(HealthReport.Healthy());

        public Task<IReadOnlyList<CataloguePlatform>> ListPlatformsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<CataloguePlatform>>(Platforms);

        public Task<CataloguePage> ListGamesAsync(string platformId, DateTimeOffset? changedSince, string? cursor, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Romdex asks live: it never lists a platform's games.");

        public Task<CatalogueGame?> GetGameAsync(string gameId, CancellationToken cancellationToken)
        {
            if (Busy)
                throw new CatalogueUnavailableException("IGDB is busy (429).");
            return Task.FromResult(Games.FirstOrDefault(g => g.Id == gameId));
        }

        public Task<IReadOnlyList<CatalogueGame>> SearchAsync(string text, IReadOnlyList<string>? platformIds, int limit, CancellationToken cancellationToken)
        {
            if (Busy)
                throw new CatalogueUnavailableException("IGDB is busy (429).");
            var words = text.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return Task.FromResult<IReadOnlyList<CatalogueGame>>(Games
                .Where(g => new[] { g.Name }.Concat(ByWholeName && words.Length <= 4 ? (g.OtherNames ?? []).Select(n => n.Name) : []).Any(name =>
                    Loose ? words.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase))
                    : WholeWords ? words.All(w => name.ToLowerInvariant().Split(' ', ':').Contains(w))
                    : words.All(w => name.Contains(w, StringComparison.OrdinalIgnoreCase))))
                .Where(g => platformIds is null || g.Releases.Any(r => platformIds.Contains(r.PlatformId)))
                .Take(limit).ToList());
        }
    }
}
