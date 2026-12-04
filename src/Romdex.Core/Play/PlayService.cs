using Microsoft.EntityFrameworkCore;
using Romdex.Client;
using Romdex.Contracts.Plugins;
using Romdex.Contracts.Plugins.Players;
using Romdex.Core.Apps;
using Romdex.Core.Catalogue;
using Romdex.Core.Data;
using Romdex.Core.Library;
using Romdex.Core.Plugins;

namespace Romdex.Core.Play;

/// <summary>What the player loads as the game: one library file as it is, or several sent together as one zip.</summary>
/// <param name="Name">The name the player gets it by. Players go by its extension.</param>
/// <param name="Files">Library-relative paths, by the DAT's names for them when they're zipped together.</param>
public sealed record GameSource(string Name, IReadOnlyList<(string Name, string Path)> Files, bool Zipped);

/// <summary>A BIOS for the player: a library file, or a file inside an archive in the library.</summary>
/// <param name="Name">The name the player looks for it by.</param>
public sealed record BiosSource(string Name, string Path, string? Entry);

/// <summary>A game that plays, a dump or a copy no DAT knows: the player plugin that plays it, and what it loads.</summary>
/// <param name="Name">What the player page calls it.</param>
/// <param name="Back">Its page, relative to the app's base, for the player's way back.</param>
public sealed record PlayPlan(string Name, PluginInstance Instance, IPlayer Player, PlayerSystem System, PlayerSupport Support, GameSource Game,
    BiosSource? Bios, string Back);

/// <summary>
/// Playing games in the browser: whether a dump plays, in which player plugin, and the signed links its page loads the
/// game and its BIOS by. Players such as EmulatorJS only say what they play and write the page; the library is the
/// core's.
/// </summary>
public sealed class PlayService(RomdexDbContext db, LibraryViewBuilder views, StreamSigner signer, AppLinks apps, PlayerPlugins players,
    LibraryIdentifier identifier)
{
    /// <summary>What a signature covers: everything the player of one dump loads.</summary>
    public static string SignedPath(Guid dumpId) => $"play/{dumpId}";

    /// <summary>Where the player page is, relative to the app's base like other API links.</summary>
    public static string PlayerPath(Guid dumpId) => $"api/v1/play/{dumpId}/player";

    /// <summary>How to play a dump, or, by a library file's ID, a copy of a game no DAT knows; null for neither.</summary>
    public async Task<PlayInfo?> GetAsync(Guid id, CancellationToken ct)
    {
        var app = await apps.LaunchingAppAsync(ct);
        if (await db.Dumps.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct) is { } dump)
        {
            var (plan, unplayable) = await ResolveAsync(dump, ct);
            var url = plan is null ? null : $"{PlayerPath(id)}?{Query(id)}";
            var edition = await db.DatLinks.AsNoTracking().Where(l => l.TitleId == dump.TitleId).Select(l => (Guid?)l.EditionId).FirstOrDefaultAsync(ct);
            return new PlayInfo(dump.Id, edition, dump.Name, url, unplayable, plan?.Bios?.Name, app);
        }
        if (await db.LibraryFiles.AsNoTracking().FirstOrDefaultAsync(f => f.Id == id, ct) is { } file)
        {
            var (plan, unplayable) = await ResolveFileAsync(file, ct);
            var url = plan is null ? null : $"{PlayerPath(id)}?{Query(id)}";
            var edition = await db.CopyLinks.AsNoTracking().Where(l => l.Sha1 == db.LibraryContents.Where(c => c.LibraryFileId == file.Id).Select(c => c.Sha1).FirstOrDefault())
                .Select(l => (Guid?)l.EditionId).FirstOrDefaultAsync(ct);
            return new PlayInfo(file.Id, edition, plan?.Name ?? Path.GetFileNameWithoutExtension(file.Path), url, unplayable, plan?.Bios?.Name, app);
        }
        return null;
    }

    /// <summary>What plays, by a dump's ID or a library file's.</summary>
    public async Task<PlayPlan?> PlanAsync(Guid id, CancellationToken ct)
    {
        if (await db.Dumps.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct) is { } dump)
            return (await ResolveAsync(dump, ct)).Plan;
        return await db.LibraryFiles.AsNoTracking().FirstOrDefaultAsync(f => f.Id == id, ct) is { } file ? (await ResolveFileAsync(file, ct)).Plan : null;
    }

    /// <summary>
    /// A copy no DAT knows, such as one a retriever brought in by its name: played on its game's platform, as the file it
    /// is, or with the other files of the same game beside it, such as a disc's tracks, as one zip.
    /// </summary>
    public async Task<(PlayPlan? Plan, string? Unplayable)> ResolveFileAsync(LibraryFile file, CancellationToken ct)
    {
        if (await identifier.KeyAsync(file.Id, ct) is not { } key
            || await db.CopyLinks.AsNoTracking().Where(l => l.Sha1 == key).Select(l => new { l.EditionId, l.Edition!.Game!.Name, Platform = l.Edition.Platform!.Key })
                .FirstOrDefaultAsync(ct) is not { } link)
            return (null, "It isn't linked to a game, so its platform isn't known.");
        var known = KnownSystems.All.FirstOrDefault(s => s.Short == link.Platform);
        var datName = known?.Dats.FirstOrDefault() ?? link.Platform;
        var playerSystem = new PlayerSystem(datName, link.Platform);
        if (await players.ForAsync(playerSystem, ct) is not { } found)
            return (null, await players.GetAllAsync(ct) is { Count: > 0 }
                ? $"No player plays {link.Platform} games."
                : "No player is set up: add one, such as EmulatorJS, under Settings → Plugins.");
        if (found.Health.Status == HealthStatus.Unhealthy)
            return (null, $"{found.Instance.Name} isn't working: {found.Health.Message ?? "it says it's unhealthy."}");
        if (file.Container == Container.Rvz)
            return (null, $"{found.Instance.Name} can't read the way it's stored.");

        // The game's other files in the same folder, such as a cue sheet's tracks, go with it.
        var folder = Path.GetDirectoryName(file.Path)?.Replace('\\', '/') ?? "";
        var beside = await db.LibraryFiles.AsNoTracking()
            .Where(f => f.Id != file.Id && f.HiddenAt == null && f.Path.StartsWith(folder + "/") && f.Container == Container.Raw)
            .Select(f => new { f.Id, f.Path }).ToListAsync(ct);
        var together = new List<string> { file.Path };
        foreach (var other in beside.Where(f => Path.GetDirectoryName(f.Path)?.Replace('\\', '/') == folder))
            if (await identifier.KeyAsync(other.Id, ct) is { } otherKey && await db.CopyLinks.AnyAsync(l => l.Sha1 == otherKey && l.EditionId == link.EditionId, ct))
                together.Add(other.Path);
        GameSource game;
        if (together.Count == 1)
            game = new GameSource(Path.GetFileName(file.Path), [("", file.Path)], false);
        else if (file.Container != Container.Raw)
            return (null, $"{found.Instance.Name} can't read the way it's stored.");
        else
            game = new GameSource($"{Path.GetFileName(folder)}.zip", together.Order(StringComparer.Ordinal).Select(p => (Path.GetFileName(p), p)).ToList(), true);

        BiosSource? bios = null;
        if (found.Support.Bios is { Count: > 0 } need)
        {
            var systemId = await db.Systems.AsNoTracking().Where(s => s.BiosForId == null && s.Name == datName).Select(s => (Guid?)s.Id).FirstOrDefaultAsync(ct);
            if (systemId is { } id && await views.GetAsync(id, ct) is { } view)
                bios = await BiosAsync(view, need, Catalogue.DumpNames.Parse(Path.GetFileNameWithoutExtension(file.Path)).Regions, ct);
            if (bios is null && found.Support.BiosRequired)
                return (null, $"It needs a BIOS, which the library doesn't have: {string.Join(" or ", need.Values.Distinct())}.");
        }
        return (new PlayPlan(link.Name, found.Instance, found.Player, playerSystem, found.Support, game, bios, $"editions/{link.EditionId}"), null);
    }

    /// <summary>The signature's query string, for the links the player page uses.</summary>
    public string Query(Guid dumpId)
    {
        var path = SignedPath(dumpId);
        return signer.Sign(path)[(path.Length + 1)..];
    }

    public bool Verify(Guid dumpId, long? exp, string? sig) => signer.Verify(SignedPath(dumpId), exp ?? 0, sig);

    /// <summary>The game and BIOS to load, or why it can't play.</summary>
    public async Task<(PlayPlan? Plan, string? Unplayable)> ResolveAsync(Dump dump, CancellationToken ct)
    {
        var system = await db.Systems.AsNoTracking().FirstAsync(s => s.Id == dump.SystemId, ct);
        if ((dump.Kinds & DumpKinds.Bios) != 0 || system.BiosForId is not null)
            return (null, "It's a BIOS, which games use rather than play.");
        var playerSystem = SystemOf(system.Name);
        if (await players.ForAsync(playerSystem, ct) is not { } found)
            return (null, await players.GetAllAsync(ct) is { Count: > 0 }
                ? $"No player plays {system.Name} games."
                : "No player is set up: add one, such as EmulatorJS, under Settings → Plugins.");
        if (await views.GetAsync(system.Id, ct) is not { } view
            || view.Titles.SelectMany(t => t.Dumps).FirstOrDefault(d => d.Id == dump.Id) is not { Status: DumpStatus.Good })
            return (null, "The library doesn't have all of it.");
        if (found.Health.Status == HealthStatus.Unhealthy)
            return (null, $"{found.Instance.Name} isn't working: {found.Health.Message ?? "it says it's unhealthy."}");

        var game = await GameAsync(dump, ct);
        if (game is null)
            return (null, $"{found.Instance.Name} can't read the way it's stored.");

        BiosSource? bios = null;
        if (found.Support.Bios is { Count: > 0 } need)
        {
            bios = await BiosAsync(view, need, Split(dump.Regions), ct);
            if (bios is null && found.Support.BiosRequired)
                return (null, $"It needs a BIOS, which the library doesn't have: {string.Join(" or ", need.Values.Distinct())}.");
        }
        return (new PlayPlan(dump.Name, found.Instance, found.Player, playerSystem, found.Support, game, bios,
            await db.DatLinks.AsNoTracking().Where(l => l.TitleId == dump.TitleId).Select(l => (Guid?)l.EditionId).FirstOrDefaultAsync(ct) is { } edition ? $"editions/{edition}" : ""), null);
    }

    /// <summary>What a system's player needs, for its page: the BIOS it looks for, and whether the library has one.</summary>
    public async Task<BiosNeed?> BiosNeedAsync(SystemView view, CancellationToken ct)
    {
        if (await players.ForAsync(SystemOf(view.Summary.Name), ct) is not { Support: { Bios: { Count: > 0 } need } support })
            return null;
        var ready = await BiosAsync(view, need, [], ct) is not null;
        return new BiosNeed(support.BiosRequired, need.Values.Distinct().ToList(), ready);
    }

    /// <summary>A system as players know it: by its DAT's name, and Romdex's short name for it where it knows it.</summary>
    public static PlayerSystem SystemOf(string datName) => new(datName, KnownSystems.Find(datName)?.Short);

    private async Task<GameSource?> GameAsync(Dump dump, CancellationToken ct)
    {
        var places = await db.LibraryMatches.AsNoTracking().Where(m => m.DumpFile!.DumpId == dump.Id)
            .Select(m => new { m.DumpFile!.Name, m.Content!.File!.Path, m.Content.File.Container })
            .ToListAsync(ct);
        var names = places.Select(p => p.Name).Distinct(StringComparer.Ordinal).Count();
        if (names == 0)
            return null;

        // One file holding the whole dump, such as a zip or a CHD, goes as it is.
        var whole = places.GroupBy(p => p.Path)
            .Where(g => g.Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() == names && (names == 1 || g.First().Container != Container.Raw))
            .OrderBy(g => g.First().Container == Container.Raw ? 0 : 1).FirstOrDefault();
        if (whole is not null)
            return whole.First().Container == Container.Rvz ? null : new GameSource(Path.GetFileName(whole.Key), [("", whole.Key)], false);

        // A disc in several files, such as a cue sheet and its tracks, goes as one zip, by the DAT's names, which the
        // sheet refers to them by.
        var files = places.GroupBy(p => p.Name, StringComparer.Ordinal)
            .Select(g => g.OrderBy(p => p.Container).First())
            .ToList();
        if (files.Any(f => f.Container != Container.Raw))
            return null;
        return new GameSource($"{dump.Name}.zip", files.Select(f => (f.Name, f.Path)).ToList(), true);
    }

    // The library's BIOS for the player: one it knows by its MD5, of one of the game's regions if there is.
    private async Task<BiosSource?> BiosAsync(SystemView view, IReadOnlyDictionary<string, string> need, IReadOnlyList<string> regions, CancellationToken ct)
    {
        var owned = view.Bios.Where(b => b.Status == DumpStatus.Good).Select(b => b.Id).ToList();
        var known = need.Keys.Select(k => k.ToLowerInvariant()).ToList();
        var places = await db.LibraryMatches.AsNoTracking()
            .Where(m => owned.Contains(m.DumpFile!.DumpId) && known.Contains(m.DumpFile.Md5!))
            .Select(m => new { m.DumpFile!.DumpId, m.DumpFile.Md5, m.Content!.File!.Path, m.Content.Entry, m.Content.File.Container })
            .ToListAsync(ct);
        var regionsOf = view.Bios.ToDictionary(b => b.Id, b => b.Regions);
        var best = places.Where(p => p.Container is Container.Raw or Container.Zip or Container.SevenZip)
            .OrderBy(p => regionsOf[p.DumpId].Any(regions.Contains) ? 0 : 1)
            .ThenBy(p => known.IndexOf(p.Md5!))
            .FirstOrDefault();
        return best is null ? null : new BiosSource(need.First(n => n.Key.Equals(best.Md5, StringComparison.OrdinalIgnoreCase)).Value, best.Path, best.Entry);
    }

    private static IReadOnlyList<string> Split(string list) => list.Length == 0 ? [] : list.Split(',');
}
