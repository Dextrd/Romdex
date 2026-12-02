using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Romdex.Client;
using Romdex.Contracts.Plugins.Catalogue;
using Romdex.Core.Data;
using Romdex.Core.Plugins;
using Romdex.Core.Tasks;

namespace Romdex.Core.Catalogue;

/// <summary>
/// Which of a catalogue's platforms are which of Romdex's (<see cref="KnownSystems"/>), by their names: the
/// catalogue's name, short name and other names against the system's short name, DAT names and other names, compared
/// as <see cref="Games.Key"/> compares game names. Several of a catalogue's platforms can be one of Romdex's, as IGDB's
/// NES and Family Computer both are the NES; one that's as like two of Romdex's as each other is neither.
/// </summary>
public static class PlatformMatcher
{
    public static IReadOnlyDictionary<string, KnownSystem> Map(IEnumerable<CataloguePlatform> platforms)
    {
        var keys = KnownSystems.All.ToDictionary(s => s, Keys);
        var mapped = new Dictionary<string, KnownSystem>(StringComparer.Ordinal);
        foreach (var platform in platforms)
        {
            var names = Names(platform).Select(Games.Key).Where(k => k.Length > 0).ToHashSet(StringComparer.Ordinal);
            var scored = keys.Select(k => (System: k.Key, Score: k.Value.Count(names.Contains), Named: k.Value.Contains(Games.Key(platform.Name))))
                .Where(s => s.Score > 0)
                // A system the platform's own name is one of wins over one it only shares a short name with.
                .OrderByDescending(s => s.Named).ThenByDescending(s => s.Score).ToList();
            if (scored.Count == 0 || scored.Count > 1 && scored[1].Named == scored[0].Named && scored[1].Score == scored[0].Score)
                continue;
            mapped[platform.Id] = scored[0].System;
        }
        return mapped;
    }

    private static IEnumerable<string> Names(CataloguePlatform platform)
    {
        IEnumerable<string> all = [platform.Name, .. platform.Abbreviation is { } a ? new[] { a } : [], .. platform.AlsoKnownAs ?? []];
        // IGDB writes some as two names at once, such as Sega Mega Drive/Genesis.
        return all.SelectMany(n => n.Contains('/') ? [n, .. n.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)] : new[] { n });
    }

    private static HashSet<string> Keys(KnownSystem system)
    {
        IEnumerable<string> all =
        [
            system.Short, system.Name, .. system.Also ?? [],
            // A DAT's name with its maker, such as Sega - Mega Drive - Genesis, and without, such as Mega Drive - Genesis.
            .. system.Dats, .. system.Dats.Select(d => d.Contains(" - ", StringComparison.Ordinal) ? d[(d.IndexOf(" - ", StringComparison.Ordinal) + 3)..] : d),
        ];
        return all.Select(Games.Key).Where(k => k.Length > 0).ToHashSet(StringComparer.Ordinal);
    }
}

/// <summary>
/// Brings the catalogue of games up to date from a catalogue plugin: its platforms are matched to Romdex's, then the
/// games of each platform the DATs have are read, all of them the first time and every 30 days, and only what changed
/// in between. Games are updated in place by the catalogue's IDs, so Romdex's IDs for them never change.
/// </summary>
public sealed class CatalogueSync(RomdexDbContext db, ILogger<CatalogueSync> logger)
{
    /// <summary>How often every game of a platform is read again, for what a read of only what changed can miss.</summary>
    public static readonly TimeSpan FullEvery = TimeSpan.FromDays(30);

    // What changed is asked for from a little before the last sync, so a change made while it ran isn't missed.
    private static readonly TimeSpan Overlap = TimeSpan.FromDays(1);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>How one of a catalogue's platforms went.</summary>
    /// <param name="Platform">Romdex's short name for it.</param>
    /// <param name="Source">The catalogue's name for it.</param>
    /// <param name="Games">Games read.</param>
    /// <param name="Full">Whether every game was read, rather than what changed.</param>
    /// <param name="Error">Why it couldn't be synced; null when it was.</param>
    /// <param name="Unavailable">The catalogue couldn't answer for now, rather than refusing: worth trying again later.</param>
    public sealed record PlatformResult(string Platform, string Source, int Games, bool Full, string? Error = null, bool Unavailable = false);

    /// <summary>The platforms the catalogue has that Romdex knows, matched and saved; nothing about their games yet.</summary>
    public async Task<IReadOnlyList<PlatformSource>> MapPlatformsAsync(ICataloguePlugin plugin, CancellationToken ct)
    {
        var listed = await plugin.ListPlatformsAsync(ct);
        var mapped = PlatformMatcher.Map(listed);
        var platforms = await db.Platforms.ToDictionaryAsync(p => p.Key, StringComparer.OrdinalIgnoreCase, ct);
        var sources = await db.PlatformSources.Where(s => s.Scheme == plugin.Scheme).ToDictionaryAsync(s => s.SourceId, StringComparer.Ordinal, ct);
        foreach (var platform in listed)
        {
            if (!mapped.TryGetValue(platform.Id, out var system))
                continue;
            if (!platforms.TryGetValue(system.Short, out var row))
            {
                row = new Platform { Key = system.Short, Name = system.Name };
                platforms[system.Short] = row;
                db.Platforms.Add(row);
            }
            if (!sources.TryGetValue(platform.Id, out var source))
            {
                source = new PlatformSource { Scheme = plugin.Scheme, SourceId = platform.Id, Name = platform.Name, PlatformId = row.Id };
                sources[platform.Id] = source;
                db.PlatformSources.Add(source);
            }
            source.Name = platform.Name;
            source.PlatformId = row.Id;
        }
        // One the catalogue no longer has, or that's no longer taken for any of Romdex's.
        db.PlatformSources.RemoveRange(sources.Values.Where(s => !mapped.ContainsKey(s.SourceId)));
        await db.SaveChangesAsync(ct);
        foreach (var platform in listed.Where(p => !mapped.ContainsKey(p.Id)))
            logger.LogDebug("{Scheme} platform {Platform} ({Id}) isn't one Romdex knows", plugin.Scheme, platform.Name, platform.Id);
        return sources.Values.Where(s => mapped.ContainsKey(s.SourceId)).ToList();
    }

    /// <summary>The platforms whose games are synced: those the DATs have a system of.</summary>
    public async Task<IReadOnlySet<string>> WantedAsync(CancellationToken ct)
    {
        var names = await db.Systems.AsNoTracking().Select(s => s.Name).ToListAsync(ct);
        return names.Select(KnownSystems.Find).OfType<KnownSystem>().Select(s => s.Short).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Reads one of the catalogue's platforms' games, all of them or what changed, and saves them.</summary>
    public async Task<PlatformResult> SyncPlatformAsync(ICataloguePlugin plugin, PlatformSource source, IProgress<int>? progress, CancellationToken ct)
    {
        var started = DateTime.UtcNow;
        var platform = await db.Platforms.AsNoTracking().FirstAsync(p => p.Id == source.PlatformId, ct);
        var full = source.FullSyncAt is not { } fullAt || started - fullAt > FullEvery || source.SyncedAt is null;
        DateTimeOffset? since = full ? null : new DateTimeOffset(DateTime.SpecifyKind(source.SyncedAt!.Value, DateTimeKind.Utc) - Overlap);
        var platformsBySource = await db.PlatformSources.AsNoTracking().Where(s => s.Scheme == plugin.Scheme)
            .ToDictionaryAsync(s => s.SourceId, s => s.PlatformId, StringComparer.Ordinal, ct);

        var read = 0;
        string? cursor = null;
        try
        {
            do
            {
                var page = await plugin.ListGamesAsync(source.SourceId, since, cursor, ct);
                await SaveAsync(plugin.Scheme, page.Games, platformsBySource, ct);
                read += page.Games.Count;
                progress?.Report(read);
                cursor = page.Next;
            } while (cursor is not null);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(e, "Couldn't sync {Platform} from {Scheme} platform {Source}", platform.Key, plugin.Scheme, source.Name);
            db.ChangeTracker.Clear();
            return new PlatformResult(platform.Key, source.Name, read, full, e.Message, e is CatalogueUnavailableException);
        }

        var row = await db.PlatformSources.FirstAsync(s => s.Scheme == source.Scheme && s.SourceId == source.SourceId, ct);
        row.SyncedAt = started;
        if (full)
            row.FullSyncAt = started;
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        logger.LogInformation("Synced {Platform} from {Scheme} platform {Source}: {Games} games, {Kind}", platform.Key, plugin.Scheme, source.Name, read,
            full ? "all of them" : "what changed");
        return new PlatformResult(platform.Key, source.Name, read, full);
    }

    /// <summary>Romdex's short name for a platform, such as <c>PS2</c>.</summary>
    public Task<string?> KeyOfAsync(Guid platformId, CancellationToken ct) =>
        db.Platforms.AsNoTracking().Where(p => p.Id == platformId).Select(p => p.Key).FirstOrDefaultAsync(ct);

    /// <summary>Points each game at the game it belongs to or is a version of, where Romdex has that game.</summary>
    public async Task LinkParentsAsync(CancellationToken ct)
    {
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE Games SET
                ParentGameId = (SELECT p.Id FROM Games p WHERE p.Scheme = Games.Scheme AND p.SourceId = Games.ParentSourceId),
                VersionOfGameId = (SELECT v.Id FROM Games v WHERE v.Scheme = Games.Scheme AND v.SourceId = Games.VersionOfSourceId);
            """, ct);
    }

    /// <summary>
    /// Saves a page of games: each with its other names and IDs, and an edition on each platform of Romdex's it came out
    /// on, holding its releases there. A platform the catalogue no longer lists it on loses its edition.
    /// </summary>
    internal async Task SaveAsync(string scheme, IReadOnlyList<CatalogueGame> games, IReadOnlyDictionary<string, Guid> platformsBySource, CancellationToken ct)
    {
        var ids = games.Select(g => g.Id).Distinct().ToList();
        var existing = await db.Games.Where(g => g.Scheme == scheme && ids.Contains(g.SourceId))
            .Include(g => g.Editions).ThenInclude(e => e.Releases).Include(g => g.ExternalIds)
            .AsSplitQuery().ToDictionaryAsync(g => g.SourceId, StringComparer.Ordinal, ct);
        var now = DateTime.UtcNow;
        foreach (var game in games.DistinctBy(g => g.Id))
        {
            if (!existing.TryGetValue(game.Id, out var row))
            {
                row = new Game { Scheme = scheme, SourceId = game.Id, Name = game.Name };
                existing[game.Id] = row;
                db.Games.Add(row);
            }
            row.Name = game.Name;
            row.Kind = game.Kind;
            row.ParentSourceId = game.ParentId;
            row.VersionOfSourceId = game.VersionOfId;
            row.OtherNamesJson = JsonSerializer.Serialize(game.OtherNames ?? [], Json);
            row.ChangedAt = game.Changed?.UtcDateTime;
            row.SyncedAt = now;

            var externalIds = (game.Ids ?? new Dictionary<string, string>()).Where(i => i.Value.Length > 0)
                .ToDictionary(i => i.Key.ToLowerInvariant(), i => i.Value, StringComparer.Ordinal);
            externalIds[scheme] = game.Id;
            foreach (var gone in row.ExternalIds.Where(i => !externalIds.ContainsKey(i.Scheme)).ToList())
            {
                row.ExternalIds.Remove(gone);
                db.GameExternalIds.Remove(gone);
            }
            foreach (var (idScheme, value) in externalIds)
                if (row.ExternalIds.FirstOrDefault(i => i.Scheme == idScheme) is { } id)
                    id.Value = value;
                else
                {
                    // Added to the context, not only the list: a row whose key is already set would be taken for one to update.
                    var added = new GameExternalId { GameId = row.Id, Scheme = idScheme, Value = value };
                    row.ExternalIds.Add(added);
                    db.GameExternalIds.Add(added);
                }

            var byPlatform = game.Releases
                .Where(r => platformsBySource.ContainsKey(r.PlatformId))
                .GroupBy(r => platformsBySource[r.PlatformId]).ToDictionary(g => g.Key, g => g.ToList());
            foreach (var gone in row.Editions.Where(e => !byPlatform.ContainsKey(e.PlatformId)).ToList())
            {
                row.Editions.Remove(gone);
                db.Editions.Remove(gone);
            }
            foreach (var (platformId, releases) in byPlatform)
            {
                if (row.Editions.FirstOrDefault(e => e.PlatformId == platformId) is not { } edition)
                {
                    edition = new Edition { GameId = row.Id, PlatformId = platformId };
                    row.Editions.Add(edition);
                    db.Editions.Add(edition);
                }
                db.EditionReleases.RemoveRange(edition.Releases);
                edition.Releases.Clear();
                // A dateless, regionless release only says it's on the platform: kept only when there's nothing more.
                var known = releases.Where(r => r.Region is not null || r.Date is not null).ToList();
                foreach (var release in (known.Count > 0 ? known : releases.Take(1))
                         .DistinctBy(r => (r.Region, r.Date, r.Status)))
                {
                    var added = new EditionRelease { EditionId = edition.Id, Region = release.Region, Date = release.Date, Status = release.Status };
                    edition.Releases.Add(added);
                    db.EditionReleases.Add(added);
                }
            }
        }
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
    }
}

/// <summary>
/// Syncs the catalogue of games from the first catalogue plugin that's on, platform by platform, each a row on Activity.
/// A platform that fails keeps what it had, and is tried again next time; a busy catalogue stops the rest until then.
/// </summary>
public sealed class CatalogueSyncTask(CataloguePlugins plugins, CatalogueSync sync, TaskFeed feed, ILogger<CatalogueSyncTask> logger) : ITaskHandler
{
    public const string TaskKind = "catalogue-sync";

    public string Kind => TaskKind;

    public string Title(string? payload) => "Catalogue sync";

    public async Task RunAsync(BackgroundTask task, IProgress<string> progress, CancellationToken ct)
    {
        if (await plugins.GetActiveAsync(ct) is not { } active)
        {
            progress.Report("No catalogue plugin is on");
            return;
        }
        var (instance, plugin) = active;
        progress.Report($"Listing {instance.Name}'s platforms");
        var sources = await sync.MapPlatformsAsync(plugin, ct);
        var wanted = await sync.WantedAsync(ct);
        var rows = feed.Start(task);
        var toSync = new List<(PlatformSource Source, string Key)>();
        foreach (var source in sources)
        {
            var key = await sync.KeyOfAsync(source.PlatformId, ct);
            if (key is null || !wanted.Contains(key))
                continue;
            toSync.Add((source, key));
            rows.Put(Row(source), TaskRowState.Waiting, key, source.Name);
        }

        int synced = 0, games = 0;
        string? busy = null;
        foreach (var (source, key) in toSync.OrderBy(s => s.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (busy is not null)
            {
                rows.Put(Row(source), TaskRowState.Skipped, key, source.Name, $"Not tried: {busy}");
                continue;
            }
            rows.Put(Row(source), TaskRowState.Working, key, source.Name, "Reading games");
            progress.Report($"Syncing {key} ({source.Name})");
            var result = await sync.SyncPlatformAsync(plugin, source,
                new Progress<int>(n => rows.Put(Row(source), TaskRowState.Working, key, source.Name, $"{n:N0} games read")), ct);
            games += result.Games;
            if (result.Error is { } error)
            {
                rows.Put(Row(source), TaskRowState.Failed, key, source.Name, error);
                // A catalogue that's busy or down is let be for the rest of this sync.
                if (result.Unavailable)
                    busy = error;
                continue;
            }
            synced++;
            rows.Put(Row(source), TaskRowState.Done, key, source.Name, $"{result.Games:N0} games, {(result.Full ? "all of them" : "what changed")}");
        }

        await sync.LinkParentsAsync(ct);
        logger.LogInformation("Catalogue sync from {Plugin}: {Synced} of {Platforms} platforms, {Games} games read", instance.Name, synced, toSync.Count, games);
        progress.Report($"{synced} of {toSync.Count} platforms synced, {games:N0} games read" + (busy is not null ? $"; stopped: {busy}" : ""));
    }

    private static string Row(PlatformSource source) => $"{source.Scheme}:{source.SourceId}";
}
