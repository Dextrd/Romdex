using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Romdex.Client;
using Romdex.Contracts.Plugins.Catalogue;
using Romdex.Core.Data;
using Romdex.Core.Downloads;
using Romdex.Core.Library;
using Romdex.Core.Tasks;

namespace Romdex.Core.Catalogue;

/// <summary>
/// Moves what was kept by DAT title onto the catalogue's games, once: wishlist entries, ignores and marks go to the game
/// on its platform, found by the DAT title linked to it or else by its name in the catalogue; each DAT system's region
/// preferences and filing become its platform's; files matched to a dump by hand become links to the dump's game; and
/// what metadata plugins said of titles is dropped, to be looked up for the games. What couldn't be moved, and where two
/// things became one, is told to the owner. A catalogue that can't answer stops it, to be tried again after the next
/// matching of games.
/// </summary>
public sealed class CatalogueMigration(RomdexDbContext db, CatalogueGames games, Preferences preferences, Filing filing, LibraryViews views)
{
    private const string Key = "migration:catalogue";

    /// <summary>When it was done and what the owner should know; null when it hasn't been.</summary>
    public async Task<CatalogueMigrationSummary?> SummaryAsync(CancellationToken ct) =>
        await db.Settings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == Key, ct) is { } setting
            ? JsonSerializer.Deserialize<CatalogueMigrationSummary>(setting.ValueJson, RomdexJson.Options)
            : null;

    /// <summary>
    /// Whether there's anything kept by DAT title, from before the catalogue, that the catalogue's games should have: a
    /// fresh install has nothing, so it never runs there.
    /// </summary>
    public async Task<bool> DueAsync(CancellationToken ct) =>
        await SummaryAsync(ct) is null && await games.PluginAsync(ct) is not null && await AnythingToMoveAsync(ct);

    private async Task<bool> AnythingToMoveAsync(CancellationToken ct) =>
        await db.WishlistEntries.AnyAsync(w => w.EditionId == null && w.TitleId != null, ct)
        || await db.Titles.AnyAsync(t => t.IgnoredAt != null, ct)
        || await db.Marks.AnyAsync(m => m.Kind == MarkKind.Game, ct)
        || await db.ManualMatches.AnyAsync(ct)
        || await db.Settings.AnyAsync(s => (s.Key.StartsWith("preferences:") && !s.Key.StartsWith("preferences:platform:"))
                                           || (s.Key.StartsWith("filing:") && !s.Key.StartsWith("filing:platform:")), ct);

    /// <summary>Does it, and says what the owner should know. Nothing is marked done when the catalogue can't answer.</summary>
    public async Task<CatalogueMigrationSummary> RunAsync(IProgress<string>? progress, CancellationToken ct)
    {
        var notes = new List<string>();
        var resolver = new Resolver(db, games);
        try
        {
            progress?.Report("Moving wishlists to the catalogue's games");
            await WishlistsAsync(resolver, notes, ct);
            progress?.Report("Moving ignored games");
            await IgnoresAsync(resolver, notes, ct);
            progress?.Report("Moving stars and ratings");
            await MarksAsync(resolver, notes, ct);
            progress?.Report("Moving files matched by hand");
            await MatchesAsync(resolver, notes, ct);
        }
        catch (CatalogueUnavailableException e)
        {
            throw new InvalidOperationException($"The catalogue can't answer for now ({e.Message}); this is tried again the next time games are matched.", e);
        }
        progress?.Report("Moving region preferences and filing to platforms");
        await SettingsAsync(notes, ct);
        // What metadata plugins said of DAT titles: the games' pages look theirs up.
        var titleIds = db.Titles.Select(t => t.Id);
        await db.GameAbout.Where(a => titleIds.Contains(a.TitleId)).ExecuteDeleteAsync(ct);
        if (resolver.Unfound.Count > 0)
            notes.Add($"{Format(resolver.Unfound.Count, "game", "games")} the catalogue couldn't find, kept as they were: "
                      + string.Join(", ", resolver.Unfound.Order(StringComparer.CurrentCultureIgnoreCase).Take(10))
                      + (resolver.Unfound.Count > 10 ? ", …" : "") + ".");

        var summary = new CatalogueMigrationSummary(DateTime.UtcNow, notes);
        db.Settings.Add(new Setting { Key = Key, ValueJson = JsonSerializer.Serialize(summary, RomdexJson.Options) });
        await db.SaveChangesAsync(ct);
        views.Invalidate();
        return summary;
    }

    private async Task WishlistsAsync(Resolver resolver, List<string> notes, CancellationToken ct)
    {
        await resolver.ResolveAsync(db.WishlistEntries.Where(w => w.EditionId == null && w.TitleId != null).Select(w => w.TitleId!.Value), ct);
        var entries = await db.WishlistEntries.Where(w => w.EditionId == null && w.TitleId != null).ToListAsync(ct);
        var merged = 0;
        foreach (var entry in entries)
        {
            if (await resolver.EditionAsync(entry.TitleId!.Value, ct) is not { } edition)
                continue;
            var region = entry.DumpId is { } dumpId
                ? (await db.Dumps.Where(d => d.Id == dumpId).Select(d => d.Regions).FirstOrDefaultAsync(ct) ?? "")
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(LibraryIdentifier.CatalogueRegion).FirstOrDefault(r => r is not null)
                : null;
            if (await db.WishlistEntries.AnyAsync(w => w.UserId == entry.UserId && w.EditionId == edition, ct)
                || db.WishlistEntries.Local.Any(w => w != entry && w.UserId == entry.UserId && w.EditionId == edition))
            {
                db.WishlistEntries.Remove(entry);
                merged++;
                continue;
            }
            entry.EditionId = edition;
            entry.Region = region;
            entry.DumpId = null;
        }
        await db.SaveChangesAsync(ct);
        if (merged > 0)
            notes.Add($"{Format(merged, "wishlist entry was", "wishlist entries were")} the same game on a platform as another, so became one.");
    }

    private async Task IgnoresAsync(Resolver resolver, List<string> notes, CancellationToken ct)
    {
        var ignored = await db.Titles.AsNoTracking().Where(t => t.IgnoredAt != null).Select(t => new { t.Id, t.IgnoredAt }).ToListAsync(ct);
        await resolver.ResolveAsync(ignored.Select(t => t.Id), ct);
        foreach (var title in ignored)
            if (await resolver.EditionAsync(title.Id, ct) is { } editionId && await db.Editions.FindAsync([editionId], ct) is { } edition)
                edition.IgnoredAt ??= title.IgnoredAt;
        await db.SaveChangesAsync(ct);
    }

    // A title's star and rating go to the game, for all its platforms, and to the game on the title's platform, for
    // whoever rates each platform separately. Where two titles were the same game, a star from either stays and the
    // higher rating is kept.
    private async Task MarksAsync(Resolver resolver, List<string> notes, CancellationToken ct)
    {
        await resolver.ResolveAsync(db.Marks.Where(m => m.Kind == MarkKind.Game).Select(m => m.ItemId), ct);
        var marks = await db.Marks.Where(m => m.Kind == MarkKind.Game).ToListAsync(ct);
        var merged = 0;
        foreach (var mark in marks)
        {
            if (await resolver.EditionAsync(mark.ItemId, ct) is not { } editionId)
                continue;
            var gameId = await db.Editions.Where(e => e.Id == editionId).Select(e => e.GameId).FirstAsync(ct);
            merged += Merge(mark, MarkKind.CatalogueGame, gameId) ? 1 : 0;
            Merge(mark, MarkKind.Edition, editionId);
            db.Marks.Remove(mark);
        }
        await db.SaveChangesAsync(ct);
        if (merged > 0)
            notes.Add($"{Format(merged, "star or rating was", "stars or ratings were")} of a game marked on another platform too: a star stays, and the higher rating is kept.");

        bool Merge(Mark from, MarkKind kind, Guid id)
        {
            var existing = db.Marks.Local.FirstOrDefault(m => m.UserId == from.UserId && m.Kind == kind && m.ItemId == id)
                           ?? db.Marks.FirstOrDefault(m => m.UserId == from.UserId && m.Kind == kind && m.ItemId == id);
            if (existing is null)
            {
                db.Marks.Add(new Mark { UserId = from.UserId, Kind = kind, ItemId = id, StarredAt = from.StarredAt, Rating = from.Rating, ChangedAt = from.ChangedAt });
                return false;
            }
            existing.StarredAt ??= from.StarredAt;
            existing.Rating = existing.Rating is { } rating && from.Rating is { } other ? Math.Max(rating, other) : existing.Rating ?? from.Rating;
            return true;
        }
    }

    // Bytes matched to a dump by hand are the dump's game, in the dump's regions; to a game's unlisted version, the game.
    private async Task MatchesAsync(Resolver resolver, List<string> notes, CancellationToken ct)
    {
        var matches = await db.ManualMatches.AsNoTracking()
            .Select(m => new { m.Sha1, TitleId = m.DumpFile != null ? m.DumpFile.Dump!.TitleId : m.TitleId, Regions = m.DumpFile != null ? m.DumpFile.Dump!.Regions : "" })
            .ToListAsync(ct);
        await resolver.ResolveAsync(matches.Select(m => m.TitleId).OfType<Guid>(), ct);
        foreach (var match in matches)
        {
            if (match.TitleId is not { } titleId || await resolver.EditionAsync(titleId, ct) is not { } edition)
                continue;
            var fine = match.Regions.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var link = await db.CopyLinks.FindAsync([match.Sha1], ct);
            if (link is { Method: LinkMethod.Person })
                continue;
            if (link is null)
                db.CopyLinks.Add(link = new CopyLink { Sha1 = match.Sha1, EditionId = edition });
            link.EditionId = edition;
            link.Regions = string.Join(',', fine.Select(LibraryIdentifier.CatalogueRegion).OfType<string>().Distinct());
            link.DatRegions = string.Join(',', fine);
            link.Method = LinkMethod.Person;
            link.Check = LinkCheck.Confirmed;
            link.CheckedAs = null;
            link.LinkedAt = DateTime.UtcNow;
        }
        await db.SaveChangesAsync(ct);
    }

    // Each DAT system's own preferences and filing become its platform's. Where two DATs of a platform had their own and
    // they differ, the one with the most games wins.
    private async Task SettingsAsync(List<string> notes, CancellationToken ct)
    {
        var systems = await db.Systems.AsNoTracking().Where(s => s.BiosForId == null)
            .Select(s => new { s.Name, Titles = s.Titles.Count }).ToListAsync(ct);
        foreach (var platform in systems.Where(s => Preferences.PlatformOf(s.Name) is not null).GroupBy(s => Preferences.PlatformOf(s.Name)!))
        {
            var ordered = platform.OrderByDescending(s => s.Titles).ToList();
            var regions = new List<(string System, SystemPreferences Value)>();
            var filed = new List<(string System, FilingSettings Value)>();
            foreach (var system in ordered)
            {
                if (await preferences.ReadLegacyAsync(system.Name, ct) is { } own)
                    regions.Add((system.Name, own));
                if (await filing.ReadLegacyAsync(system.Name, ct) is { } way)
                    filed.Add((system.Name, way));
            }
            if (regions.Count > 0)
            {
                if ((await preferences.GetPlatformAsync(platform.Key, ct)).Own is false)
                    await preferences.SavePlatformAsync(platform.Key, regions[0].Value, ct);
                if (regions.Skip(1).Any(r => !Same(r.Value, regions[0].Value)))
                    notes.Add($"The {platform.Key}'s DATs had different region preferences: {regions[0].System}'s, which has the most games, are the platform's now.");
                foreach (var (system, _) in regions)
                    await preferences.SaveLegacyAsync(system, null, ct);
            }
            if (filed.Count > 0)
            {
                if (await db.Settings.AnyAsync(s => s.Key == $"filing:platform:{platform.Key}", ct) is false)
                    await filing.SavePlatformAsync(platform.Key, filed[0].Value, ct);
                if (filed.Skip(1).Any(f => f.Value != filed[0].Value))
                    notes.Add($"The {platform.Key}'s DATs were filed differently: as {filed[0].System} was, which has the most games, is the platform's way now.");
                foreach (var (system, _) in filed)
                    await filing.RemoveAsync(Filing.LegacyKeyOf(system), ct);
            }
        }
    }

    private static bool Same(SystemPreferences a, SystemPreferences b) =>
        JsonSerializer.Serialize(a, RomdexJson.Options) == JsonSerializer.Serialize(b, RomdexJson.Options);

    private static string Format(int count, string one, string many) => $"{count:N0} {(count == 1 ? one : many)}";

    /// <summary>
    /// The game on its platform a DAT title is: the one it's linked to, else the one the catalogue has of its name on the
    /// platform, kept. Each title is asked about once. Keeping a game saves and clears what the context tracks, so each
    /// step resolves its titles with <see cref="ResolveAsync(IQueryable{Guid}, CancellationToken)"/> before it loads what it changes.
    /// </summary>
    private sealed class Resolver(RomdexDbContext db, CatalogueGames games)
    {
        private readonly Dictionary<Guid, Guid?> _found = [];

        /// <summary>The titles the catalogue couldn't find, by name and platform.</summary>
        public HashSet<string> Unfound { get; } = [];

        /// <summary>Finds the games of the titles, for <see cref="EditionAsync"/> to answer from what's found.</summary>
        public async Task ResolveAsync(IQueryable<Guid> titleIds, CancellationToken ct) =>
            await ResolveAsync(await titleIds.Distinct().ToListAsync(ct), ct);

        /// <inheritdoc cref="ResolveAsync(IQueryable{Guid}, CancellationToken)"/>
        public async Task ResolveAsync(IEnumerable<Guid> titleIds, CancellationToken ct)
        {
            foreach (var titleId in titleIds.Distinct().ToList())
                await EditionAsync(titleId, ct);
        }

        public async Task<Guid?> EditionAsync(Guid titleId, CancellationToken ct)
        {
            if (_found.TryGetValue(titleId, out var known))
                return known;
            var found = await FindAsync(titleId, ct);
            _found[titleId] = found;
            return found;
        }

        private async Task<Guid?> FindAsync(Guid titleId, CancellationToken ct)
        {
            if (await db.DatLinks.AsNoTracking().Where(l => l.TitleId == titleId).Select(l => (Guid?)l.EditionId).FirstOrDefaultAsync(ct) is { } linked)
                return linked;
            var title = await db.Titles.AsNoTracking().Where(t => t.Id == titleId)
                .Select(t => new { t.Name, Owner = t.System!.BiosForId ?? t.SystemId }).FirstOrDefaultAsync(ct);
            if (title is null)
                return null;
            var system = await db.Systems.Where(s => s.Id == title.Owner).Select(s => s.Name).FirstAsync(ct);
            if (Preferences.PlatformOf(system) is not { } platform)
            {
                Unfound.Add($"{title.Name} ({system})");
                return null;
            }
            var key = Games.Key(title.Name);
            var found = await games.SearchAsync(title.Name, platform, 10, ct) ?? [];
            var game = found.FirstOrDefault(f => Games.Key(f.Game.Name) == key || (f.Game.OtherNames ?? []).Any(n => Games.Key(n.Name) == key));
            if (game is null || await games.EditionAsync(game.Game.Id, platform, ct) is not { } edition)
            {
                Unfound.Add($"{title.Name} ({platform})");
                return null;
            }
            return edition;
        }
    }
}

/// <summary>Moves what was kept by DAT title onto the catalogue's games, once, after games are matched, on a library from before the catalogue.</summary>
public sealed class CatalogueMigrationTask(CatalogueMigration migration) : ITaskHandler
{
    public const string TaskKind = "catalogue-migration";

    public string Kind => TaskKind;

    public string Title(string? payload) => "Moving what was kept by DAT game to the catalogue's games";

    public async Task RunAsync(BackgroundTask task, IProgress<string> progress, CancellationToken ct)
    {
        if (!await migration.DueAsync(ct))
        {
            progress.Report("Done already");
            return;
        }
        var summary = await migration.RunAsync(progress, ct);
        progress.Report(summary.Notes.Count == 0 ? "Everything moved to the catalogue's games" : string.Join(" ", summary.Notes));
    }
}
