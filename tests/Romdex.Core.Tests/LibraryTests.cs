using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Romdex.Client;
using Romdex.Contracts.Plugins.Catalogue;
using Romdex.Core.Catalogue;
using Romdex.Core.Data;
using Romdex.Core.Tests.Support;

namespace Romdex.Core.Tests;

/// <summary>
/// The verifiers and the library together: DATs imported, files hashed and matched, and each DAT's titles owned,
/// partial, bad and missing, with 1G1R picking the release preferred by the platform's regions. The titles are
/// Romdex's own workings now, so they're read inside; the rest is through the API. Every dump is made up.
/// </summary>
public sealed class LibraryTests : IDisposable
{
    private const string Handheld = "Test - Handheld";
    private const string Console = "Test - Console";
    private const string Disc = "Test - Disc";
    // A system Romdex knows the platform of, for what's kept by platform: region preferences and editions.
    private const string GameBoy = "Nintendo - Game Boy";

    private readonly MadeUpDats _dats = new();
    private readonly StandInCatalogue _catalogue = new();
    private readonly WebApplicationFactory<Program> _factory;
    private readonly RomdexClient _api;

    public LibraryTests()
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
    public async Task Owning_any_region_owns_the_title_and_1G1R_points_at_the_preferred_one()
    {
        _dats.Dump(GameBoy, "Hopper Quest (USA)", [".gb"]);
        _dats.Dump(GameBoy, "Hopper Quest (Europe)", [".gb"], cloneOf: "Hopper Quest (USA)");
        var japan = _dats.Dump(GameBoy, "Hopper Quest (Japan) (Rev 1)", [".gb"], cloneOf: "Hopper Quest (USA)");
        _dats.Dump(GameBoy, "Sky Puzzle (World)", [".gb"]);
        _dats.Dump(GameBoy, "Sky Puzzle (World) (Demo)", [".gb"]);
        _dats.Dump(GameBoy, "Tilt Demo Disk (USA) (Demo)", [".gb"]);
        _dats.WriteDats();
        _dats.Put("Handheld/hopper.gb", japan[0].Data);
        await RefreshAndScanAsync();

        var system = Assert.Single(await _factory.SystemsAsync());
        Assert.Equal(GameBoy, system.Summary.Name);
        Assert.Equal("20261101-000000", await DatVersionAsync(GameBoy));
        // The demo-only title is left out by default.
        Assert.Equal(2, system.Titles.Count(t => t.Shown));
        Assert.Equal(1, system.Owned());
        Assert.Equal(1, system.Titles.Count(t => t.Shown && t.Status == TitleStatus.Missing));

        var hopper = await _factory.TitleAsync("Hopper Quest");
        Assert.Equal(TitleStatus.Owned, hopper.Status);
        Assert.Equal("Hopper Quest (Europe)", hopper.Preferred.Name);
        Assert.Equal("Hopper Quest (Japan) (Rev 1)", hopper.Have!.Name);
        Assert.Equal(TitleStatus.Missing, (await _factory.TitleAsync("Sky Puzzle")).Status);
        // Of its three dumps, the one the library has is good, and the others missing.
        Assert.Equal(3, hopper.Dumps.Count);
        Assert.Equal(DumpStatus.Good, hopper.Dumps.Single(d => d.Name.Contains("Japan")).Status);
        Assert.All(hopper.Dumps.Where(d => !d.Name.Contains("Japan")), d => Assert.Equal(DumpStatus.Missing, d.Status));

        // Japan first, and the Japanese release is both preferred and owned.
        await _api.SetPlatformPreferencesAsync("GB", SystemPreferences.Default with { Wanted = ["Japan"], Fallback = ["USA"] });
        hopper = await _factory.TitleAsync("Hopper Quest");
        Assert.Equal("Hopper Quest (Japan) (Rev 1)", hopper.Preferred.Name);
        Assert.Equal(hopper.Preferred.Id, hopper.Have!.Id);

        // What the library has, of all the titles.
        Assert.Equal("Hopper Quest", Assert.Single(await _factory.TitlesAsync(), t => t.Status != TitleStatus.Missing).Name);
    }

    [Fact]
    public async Task Zips_and_headered_files_are_matched_by_what_they_hold()
    {
        var zipped = _dats.Dump(Handheld, "Zip Racer (Europe)", [".gb"]);
        var nes = _dats.Dump(Console, "Header Hero (USA)", [".nes"], size: 16384);
        _dats.WriteDats();
        _dats.Zip("Handheld/Zip Racer (Europe).zip", zipped[0]);
        // An iNES header in front of what the DAT lists.
        var header = new byte[16];
        "NES\x1A"u8.CopyTo(header);
        _dats.Put("Console/Header Hero (USA).nes", [.. header, .. nes[0].Data]);
        await RefreshAndScanAsync();

        var systems = await _factory.SystemsAsync();
        Assert.Equal(2, systems.Count);
        foreach (var system in systems)
            Assert.Equal(1, system.Owned());

        // Every system's games together: one on each.
        var owned = (await _factory.TitlesAsync()).Where(t => t.Status == TitleStatus.Owned).Select(t => t.Name).Order();
        Assert.Equal(["Header Hero", "Zip Racer"], owned);
    }

    [Fact]
    public async Task A_disc_is_owned_only_with_every_track_and_a_release_only_with_every_disc()
    {
        var whole = _dats.Dump(Disc, "Track Star (USA)", [".cue", ".bin", ".bin"]);
        var broken = _dats.Dump(Disc, "Half Track (Europe)", [".cue", ".bin", ".bin"]);
        var first = _dats.Dump(Disc, "Two Discs (USA) (Disc 1)", [".cue", ".bin"]);
        _dats.Dump(Disc, "Two Discs (USA) (Disc 2)", [".cue", ".bin"]);
        _dats.WriteDats();
        foreach (var (name, data) in whole)
            _dats.Put($"Disc/Track Star (USA)/{name}", data);
        // Track 2 is missing.
        _dats.Put($"Disc/Half Track (Europe)/{broken[0].Name}", broken[0].Data);
        _dats.Put($"Disc/Half Track (Europe)/{broken[1].Name}", broken[1].Data);
        foreach (var (name, data) in first)
            _dats.Put($"Disc/Two Discs (USA)/{name}", data);
        await RefreshAndScanAsync();

        var system = Assert.Single(await _factory.SystemsAsync());
        var titles = system.Titles.ToDictionary(t => t.Name, t => t.Status);
        Assert.Equal(TitleStatus.Owned, titles["Track Star"]);
        Assert.Equal(TitleStatus.Bad, titles["Half Track"]);
        Assert.Equal(TitleStatus.Partial, titles["Two Discs"]);
        Assert.Equal((1, 1, 1), (system.Owned(), titles.Values.Count(s => s == TitleStatus.Bad), titles.Values.Count(s => s == TitleStatus.Partial)));

        // One dump a disc: the first disc is had, the second isn't, and a disc short of a track is incomplete.
        var dumps = system.Titles.SelectMany(t => t.Dumps).ToDictionary(d => d.Name, d => d.Status);
        Assert.Equal(DumpStatus.Good, dumps["Track Star (USA)"]);
        Assert.Equal(DumpStatus.Incomplete, dumps["Half Track (Europe)"]);
        Assert.Equal(DumpStatus.Good, dumps["Two Discs (USA) (Disc 1)"]);
        Assert.Equal(DumpStatus.Missing, dumps["Two Discs (USA) (Disc 2)"]);
    }

    [Fact]
    public async Task Files_that_match_nothing_are_listed_and_one_with_a_dumps_name_is_a_bad_dump()
    {
        var real = _dats.Dump(Handheld, "Name Only (USA)", [".gb"]);
        _dats.WriteDats();
        _dats.Put("Handheld/Name Only (USA).gb", [.. real[0].Data[..^1], 0]);
        _dats.Put("Handheld/homebrew.gb", [1, 2, 3]);
        _dats.Zip("Handheld/broken.zip");
        File.WriteAllBytes(Path.Combine(_dats.Roms, "Handheld", "damaged.zip"), [80, 75, 3, 4, 1, 2]);
        await RefreshAndScanAsync();

        Assert.Equal(TitleStatus.Bad, (await _factory.TitleAsync("Name Only")).Status);

        var status = await _api.GetLibraryStatusAsync();
        Assert.Equal(4, status.Files);
        Assert.Equal(1, status.Unreadable);

        // On the scan's list, what matches nothing waits under Review, and what couldn't be read says why.
        var scan = (await _api.ListTasksAsync()).First(t => t.Kind == "library-scan");
        var rows = (await _api.GetTaskRowsAsync(scan.Id))!.Rows.ToDictionary(r => r.Key);
        Assert.Equal((TaskRowState.Review, "review", (string?)null), (rows["Handheld/homebrew.gb"].State, rows["Handheld/homebrew.gb"].Href, rows["Handheld/homebrew.gb"].CoverUrl));
        Assert.Equal(TaskRowState.Review, rows["Handheld/Name Only (USA).gb"].State);
        Assert.Equal(TaskRowState.Failed, rows["Handheld/damaged.zip"].State);
    }

    [Fact]
    public async Task A_rescan_hashes_only_what_changed_and_a_new_DAT_keeps_its_IDs()
    {
        var files = _dats.Dump(GameBoy, "Cache Runner (USA)", [".gb"]);
        _dats.Dump(GameBoy, "Left Out (USA)", [".gb"]);
        _dats.WriteDats();
        _dats.Put("Handheld/cache.gb", files[0].Data);
        await RunAsync(await _api.UpdateVerifiersAsync());
        // The game is kept on the platform, and the DAT's title linked to it as identifying would, before the scan, so the
        // scan has its edition to point at.
        var edition = await _api.EditionAsync("Cache Runner", "GB");
        using (var scope = _factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<EditionDumps>().LinkAsync(CancellationToken.None);
        await RunAsync(await _api.ScanLibraryAsync());
        var ids = (await _factory.TitlesAsync()).Select(t => t.Id).Order().ToList();

        // The scan's list on Activity: the file, then the game it matched; kept once it's done.
        var first = (await _api.ListTasksAsync()).First(t => t.Kind == "library-scan");
        var row = Assert.Single((await _api.GetTaskRowsAsync(first.Id))!.Rows);
        Assert.Equal((TaskRowState.Done, "Cache Runner (USA)", "Handheld/cache.gb"), (row.State, row.Title, row.Subtitle));
        Assert.Equal($"editions/{edition}", row.Href);
        // With the game's cover, as Melodex's has the album's.
        Assert.Equal($"api/v1/editions/{edition}/cover", row.CoverUrl);
        var verifiers = (await _api.ListTasksAsync()).First(t => t.Kind == "catalogue-refresh");
        Assert.Equal("Updating the verifiers", verifiers.Title);
        Assert.Equal(TaskRowState.Done, Assert.Single((await _api.GetTaskRowsAsync(verifiers.Id))!.Rows).State);

        var again = await RunAsync(await _api.ScanLibraryAsync());
        Assert.Contains("0 hashed", again.Progress);
        // Covers come from metadata plugins: without one, there's nothing to look them up with.
        var noCovers = await Assert.ThrowsAsync<RomdexApiException>(() => _api.LookUpCoversAsync());
        Assert.Equal(System.Net.HttpStatusCode.Conflict, noCovers.Status);

        // Nothing changed, so nothing to list; and a task that never was has no list.
        Assert.Empty((await _api.GetTaskRowsAsync(again.Id))!.Rows);
        Assert.Null(await _api.GetTaskRowsAsync(Guid.NewGuid()));

        // A new version of the DAT: same entries, so the same IDs, and the library still has the one.
        _dats.WriteDats("20261108-000000");
        await RunAsync(await _api.UpdateVerifiersAsync());
        Assert.Equal("20261108-000000", await DatVersionAsync(GameBoy));
        var system = await _factory.SystemAsync(GameBoy);
        Assert.Equal(ids, system.Titles.Select(t => t.Id).Order());
        Assert.Equal(1, system.Owned());
    }

    [Fact]
    public async Task Updates_and_DLC_join_their_game_and_dont_make_it_owned()
    {
        _dats.Dump(Handheld, "Hopper Quest (USA)", [".gb"]);
        _dats.Dump(Handheld, "Hopper Quest (Japan)", [".gb"]);
        var update = _dats.Dump(Handheld, "Hopper Quest (USA) (Update)", [".gb"]);
        var expansion = _dats.Dump(Handheld, "Hopper Quest - Sky Levels (USA) (DLC)", [".gb"]);
        _dats.Dump(Handheld, "Hopper Quest (Japan) (Theme)", [".gb"]);
        // DLC for a game the DAT doesn't have is a title of its own.
        _dats.Dump(Handheld, "Kite Story - Wind Pack (USA) (DLC)", [".gb"]);
        _dats.WriteDats();
        _dats.Put("Handheld/update.gb", update[0].Data);
        _dats.Put("Handheld/expansion.gb", expansion[0].Data);
        await RefreshAndScanAsync();

        var titles = Assert.Single(await _factory.SystemsAsync()).Titles;
        Assert.Equal(["Hopper Quest", "Kite Story: Wind Pack"], titles.Select(t => t.Name));
        var hopper = titles[0];
        // Its update and DLC are in the library, but the game isn't.
        Assert.Equal(TitleStatus.Missing, hopper.Status);
        Assert.Equal("Hopper Quest (USA)", hopper.Preferred.Name);
        Assert.Equal(5, hopper.Dumps.Count);
        Assert.Equal(["Hopper Quest (USA) (Update)"], hopper.Dumps.Where(d => d.Kinds.HasFlag(DumpKinds.Update)).Select(d => d.Name));
        Assert.Equal(["Hopper Quest (Japan) (Theme)", "Hopper Quest - Sky Levels (USA) (DLC)"],
            hopper.Dumps.Where(d => d.Kinds.HasFlag(DumpKinds.Dlc)).Select(d => d.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Where_catalogues_list_one_system_the_newest_DAT_wins_it()
    {
        _dats.Dump(Console, "Header Hero (USA)", [".nes"]);
        _dats.WriteDats("20261101-000000");
        // A second catalogue, later in order, with the same system made on the 14th, as libretro writes it.
        var more = Path.Combine(_dats.Root, "more");
        Directory.CreateDirectory(more);
        void Libretro(string version) => File.WriteAllText(Path.Combine(more, "console.dat"), $$"""
            clrmamepro (
            	name "{{Console}}"
            	version "{{version}}"
            )
            game (
            	name "Newer Game (USA)"
            	rom ( name "Newer Game (USA).nes" size 1 crc 00000001 )
            )
            """);
        Libretro("2026.11.14");
        await _api.AddPluginAsync(new AddPlugin("romdex.index.dat-folder", Name: "More DATs", Settings: JsonSerializer.SerializeToElement(new { folder = more })));

        await RunAsync(await _api.UpdateVerifiersAsync());
        var system = Assert.Single(await _factory.SystemsAsync());
        Assert.Equal("2026.11.14", await DatVersionAsync(Console));
        Assert.Equal(["Newer Game"], system.Titles.Select(t => t.Name));

        // A newer one dropped in wins it back; on the same day, the catalogue first in order does.
        _dats.WriteDats("20261120-000000");
        Libretro("2026.11.20");
        await RunAsync(await _api.UpdateVerifiersAsync());
        system = Assert.Single(await _factory.SystemsAsync());
        Assert.Equal("20261120-000000", await DatVersionAsync(Console));
        Assert.Equal(["Header Hero"], system.Titles.Select(t => t.Name));
    }

    [Fact]
    public async Task Every_dump_a_DAT_lists_under_one_name_is_kept_and_matched()
    {
        // Three dumps under one game's name, as libretro's DATs list a pirate cartridge's releases and a Famicom Disk
        // System game's .fds and .qd images.
        byte[] Rom(int seed) => [.. Enumerable.Range(0, 2048).Select(i => (byte)(i * seed + seed))];
        var (first, second, third) = (Rom(3), Rom(5), Rom(7));
        string Entry(string file, byte[] data) =>
            $"rom ( name \"{file}\" size {data.Length} crc {System.IO.Hashing.Crc32.HashToUInt32(data):X8} sha1 {Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(data))} )";
        File.WriteAllText(Path.Combine(_dats.Dats, "console.dat"), $$"""
            clrmamepro (
            	name "{{Console}}"
            	version "2026.11.14"
            )
            game ( name "Pirate Cart (Asia)" {{Entry("Pirate Cart (Asia).nes", first)}} )
            game ( name "Pirate Cart (Asia)" {{Entry("Pirate Cart (Asia) (1996).nes", second)}} )
            game ( name "Pirate Cart (Asia)" {{Entry("Pirate Cart (Asia).qd", third)}} )
            """);
        _dats.Put("Console/a.nes", first);
        _dats.Put("Console/b.nes", second);
        _dats.Put("Console/c.qd", third);
        await RefreshAndScanAsync();

        var title = Assert.Single(Assert.Single(await _factory.SystemsAsync()).Titles);
        Assert.Equal("Pirate Cart", title.Name);
        Assert.Equal(["Pirate Cart (Asia)", "Pirate Cart (Asia) (1996)", "Pirate Cart (Asia) [qd]"], title.Dumps.Select(d => d.Name).Order(StringComparer.Ordinal));
        Assert.All(title.Dumps, d => Assert.Equal(DumpStatus.Good, d.Status));

        // The same DAT again changes nothing, and every dump keeps its ID.
        await RunAsync(await _api.UpdateVerifiersAsync());
        Assert.Equal(title.Dumps.Select(d => d.Id).Order(), (await _factory.TitleAsync("Pirate Cart")).Dumps.Select(d => d.Id).Order());
    }

    [Fact]
    public async Task Catalogues_systems_are_ticked_from_their_lists()
    {
        var libretro = await _api.AddPluginAsync(new AddPlugin("romdex.index.libretro-dats",
            Settings: JsonSerializer.SerializeToElement(new { systems = new[] { "Sega - Game Gear", "Atari - Lynx" } })));
        Assert.Equal(["Sega - Game Gear", "Atari - Lynx"], libretro.Settings.GetProperty("systems").EnumerateArray().Select(s => s.GetString()));
        await _api.AddPluginAsync(new AddPlugin("romdex.index.redump", Settings: JsonSerializer.SerializeToElement(new { systems = new[] { "PS2", "WIIU" } })));

        // Only what's on the list, each once, as a list.
        foreach (var systems in new object[] { new[] { "Nintendo - Nothing" }, new[] { "Atari - Lynx", "Atari - Lynx" }, "Atari - Lynx" })
        {
            var error = await Assert.ThrowsAsync<RomdexApiException>(() => _api.AddPluginAsync(new AddPlugin("romdex.index.libretro-dats",
                Settings: JsonSerializer.SerializeToElement(new { systems }))));
            Assert.Equal(System.Net.HttpStatusCode.BadRequest, error.Status);
        }
    }

    [Fact]
    public async Task Region_tiers_rank_releases_and_a_game_only_in_never_regions_isnt_missing()
    {
        _dats.Dump(GameBoy, "Tide Bell (Europe)", [".gb"]);
        _dats.Dump(GameBoy, "Tide Bell (USA)", [".gb"], cloneOf: "Tide Bell (Europe)");
        _dats.Dump(GameBoy, "Tide Bell (World)", [".gb"], cloneOf: "Tide Bell (Europe)");
        _dats.Dump(GameBoy, "Paper Lantern (Japan)", [".gb"]);
        var owned = _dats.Dump(GameBoy, "Koi Pond (Japan)", [".gb"]);
        _dats.WriteDats();
        _dats.Put("Handheld/koi.gb", owned[0].Data);
        await RefreshAndScanAsync();

        // World is as good as the first wanted region; a wanted region beats a fallback.
        await _api.SetPlatformPreferencesAsync("GB", SystemPreferences.Default with { Wanted = ["USA"], Fallback = ["Europe"], Never = ["Japan"] });
        var titles = (await _factory.SystemAsync(GameBoy)).Titles.Where(t => t.Shown).ToList();
        var tide = Assert.Single(titles, t => t.Name == "Tide Bell");
        Assert.Contains(tide.Preferred.Name, new[] { "Tide Bell (USA)", "Tide Bell (World)" });
        // Only in a region never to be fetched: not missing. Owned, it's still listed.
        Assert.DoesNotContain(titles, t => t.Name == "Paper Lantern");
        Assert.Equal(TitleStatus.Owned, Assert.Single(titles, t => t.Name == "Koi Pond").Status);
        // Owned only in a never region: a red dot, which the list can be filtered by; each dump says its tier.
        var koi = Assert.Single(titles, t => t.Name == "Koi Pond");
        Assert.Equal(RegionFit.Never, koi.Fit);
        Assert.Equal(koi.Id, Assert.Single(titles, t => t.Fit == RegionFit.Never).Id);
        Assert.Null(tide.Fit);
        Assert.Equal(RegionTier.Wanted, tide.Dumps.Single(d => d.Name == "Tide Bell (USA)").Tier);
        Assert.Equal(RegionTier.Fallback, tide.Dumps.Single(d => d.Name == "Tide Bell (Europe)").Tier);

        await _api.SetPlatformPreferencesAsync("GB", SystemPreferences.Default with { Wanted = ["Europe"], Fallback = ["USA"], Never = ["World"] });
        Assert.Equal("Tide Bell (Europe)", (await _factory.TitleAsync("Tide Bell")).Preferred.Name);

        // A region goes in one tier, and something has to be wanted.
        var twice = await Assert.ThrowsAsync<RomdexApiException>(() => _api.SetPlatformPreferencesAsync("GB",
            SystemPreferences.Default with { Wanted = ["USA"], Fallback = ["USA"] }));
        Assert.Contains("one tier only", twice.Message);
        await Assert.ThrowsAsync<RomdexApiException>(() => _api.SetPlatformPreferencesAsync("GB", SystemPreferences.Default with { Wanted = [] }));
    }

    [Fact]
    public async Task Preferences_saved_as_a_region_list_are_read_as_tiers()
    {
        _dats.Dump(GameBoy, "Anything (USA)", [".gb"]);
        _dats.WriteDats();
        await RefreshAndScanAsync();
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<RomdexDbContext>();
            db.Settings.Add(new Setting { Key = "preferences", ValueJson = """{"regions":["USA","Europe","Japan"],"languages":["En"],"onlyListedRegions":false,"hidden":["demo"]}""" });
            db.Settings.Add(new Setting { Key = "preferences:platform:GB", ValueJson = """{"regions":["Japan","USA"],"languages":["Ja"],"onlyListedRegions":true,"hidden":[]}""" });
            await db.SaveChangesAsync();
        }

        var everyone = await _api.GetDefaultPreferencesAsync();
        Assert.Equal(["USA"], everyone.Wanted);
        Assert.Equal(["Europe", "Japan"], everyone.Fallback);
        Assert.Empty(everyone.Never);
        var own = (await _api.GetPlatformPreferencesAsync("GB")).Preferences;
        Assert.Equal(["Japan"], own.Wanted);
        Assert.Equal(["USA"], own.Fallback);
        // Kept to its list: every other region is never.
        Assert.Contains("Europe", own.Never);
        Assert.DoesNotContain("USA", own.Never);
        Assert.Equal(["Ja"], own.Languages);
    }

    private async Task RefreshAndScanAsync()
    {
        await RunAsync(await _api.UpdateVerifiersAsync());
        await RunAsync(await _api.ScanLibraryAsync());
    }

    /// <summary>The version of the DAT that has a system now, which nothing outside shows any more.</summary>
    private async Task<string> DatVersionAsync(string system)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<RomdexDbContext>();
        return await db.Systems.Where(s => s.Name == system).Select(s => s.DatVersion).SingleAsync();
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
