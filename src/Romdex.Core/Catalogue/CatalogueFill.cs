using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Romdex.Contracts.Plugins.Catalogue;
using Romdex.Core.Data;

namespace Romdex.Core.Catalogue;

// The catalogues after the core one, filling in what it lacks, as Melodex's do for MusicBrainz. Each kept game of the
// core's is looked for in each of them: by its ID there, once known; else by a serial its releases share; else by its
// name, or one of its other names, word for word, on its platforms, where their serials don't say otherwise. What one
// knows is added to the game rather than making another: its ID there, the serials and the dates of regions the core
// doesn't have, and the game's add-ons, such as its updates. An add-on two catalogues know, by its name and version
// under the one game, is one add-on too.
public sealed partial class CatalogueGames
{
    /// <summary>Whether a kind of game is part of another rather than a game of its own, such as a DLC or an update.</summary>
    internal static bool IsAddOn(CatalogueGameKind kind) => kind is CatalogueGameKind.Dlc or CatalogueGameKind.Expansion
        or CatalogueGameKind.Pack or CatalogueGameKind.Episode or CatalogueGameKind.Season or CatalogueGameKind.Update or CatalogueGameKind.Mod;

    // An update is only ever the same as an update; the other add-ons can be any of each other, as catalogues differ in
    // what they call a DLC, a pack or an expansion.
    private static bool SameFamily(CatalogueGameKind a, CatalogueGameKind b) => a == CatalogueGameKind.Update == (b == CatalogueGameKind.Update);

    /// <summary>
    /// Fills in what the other catalogues that are on know of the core catalogue's games, by its IDs, and adds each
    /// game's add-ons from every catalogue that lists them, the core's included. A catalogue that can't answer is left
    /// until the game is next looked up; the others still are.
    /// </summary>
    internal async Task FillAsync(ICataloguePlugin core, IReadOnlyList<string> ids, CancellationToken ct)
    {
        var plugins = await all(ct);
        if (plugins.Count < 2 && core is not ICatalogueAddOns)
            return;
        var rows = await db.Games.AsNoTracking().Where(g => g.Scheme == core.Scheme && ids.Contains(g.SourceId))
            .Select(g => new { g.Id, g.SourceId, g.Kind }).ToListAsync(ct);
        rows = rows.Where(r => !IsAddOn(r.Kind)).ToList();
        if (rows.Count == 0)
            return;
        foreach (var (plugin, i) in plugins.Select((p, i) => (p, i)))
        {
            var isCore = i == 0 || plugin.Scheme == core.Scheme;
            if (isCore && plugin is not ICatalogueAddOns)
                continue;
            try
            {
                if (!isCore)
                    await PairPlatformsAsync(plugin, ct);
                foreach (var kept in rows)
                {
                    string gameId;
                    if (isCore)
                        gameId = kept.SourceId;
                    else
                    {
                        if (await RowAsync(kept.Id, ct) is not { } row || await FindInAsync(plugin, row, ct) is not { } game)
                            continue;
                        await MergeAsync(plugin.Scheme, row, game, ct);
                        gameId = game.Id;
                    }
                    if (plugin is ICatalogueAddOns addOns)
                        await AddOnsAsync(plugin.Scheme, kept.Id, await addOns.ListAddOnsAsync(gameId, ct), ct);
                }
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogInformation(e, "Couldn't fill games in from {Scheme}: left until they're next looked up", plugin.Scheme);
                db.ChangeTracker.Clear();
            }
        }
    }

    private Task<Game?> RowAsync(Guid id, CancellationToken ct) => Rows().FirstOrDefaultAsync(g => g.Id == id, ct);

    private IQueryable<Game> Rows() => db.Games
        .Include(g => g.Editions).ThenInclude(e => e.Releases).Include(g => g.Editions).ThenInclude(e => e.Serials).Include(g => g.ExternalIds)
        .AsSplitQuery();

    // The core's game as this catalogue has it: by its ID there, a serial, or its names on its platforms.
    private async Task<CatalogueGame?> FindInAsync(ICataloguePlugin plugin, Game row, CancellationToken ct)
    {
        var platformIds = row.Editions.Select(e => e.PlatformId).ToList();
        var sources = await db.PlatformSources.AsNoTracking().Where(s => s.Scheme == plugin.Scheme && platformIds.Contains(s.PlatformId))
            .Select(s => s.SourceId).ToListAsync(ct);
        if (sources.Count == 0)
            return null;
        var serials = row.Editions.SelectMany(e => e.Serials).Where(s => s.Scheme != plugin.Scheme).Select(s => s.Serial).ToHashSet(StringComparer.Ordinal);
        bool On(CatalogueGame game) => !IsAddOn(game.Kind) && game.Releases.Any(r => sources.Contains(r.PlatformId));
        // Both knowing serials for it, and none the same, says they're two games of one name.
        bool Agrees(CatalogueGame game)
        {
            var theirs = SerialsOf(game.Releases.Where(r => sources.Contains(r.PlatformId))).Select(s => s.Serial).ToList();
            return serials.Count == 0 || theirs.Count == 0 || theirs.Any(serials.Contains);
        }

        if (row.ExternalIds.FirstOrDefault(x => x.Scheme == plugin.Scheme) is { } known && await plugin.GetGameAsync(known.Value, ct) is { } same && On(same))
            return same;
        if (plugin is ICatalogueSerials bySerial)
            foreach (var serial in serials.Order(StringComparer.Ordinal))
                if ((await bySerial.FindBySerialAsync(serial, ct)).FirstOrDefault(On) is { } pinned)
                    return pinned;
        var otherNames = JsonSerializer.Deserialize<List<CatalogueName>>(row.OtherNamesJson, Json) ?? [];
        var names = new[] { row.Name }.Concat(otherNames.Select(n => n.Name)).DistinctBy(Games.Key).Where(n => Games.Key(n).Length > 0).Take(3).ToList();
        foreach (var name in names)
        {
            var found = (await plugin.SearchAsync(name, sources, TileSearchLimit, ct)).Where(g => On(g) && Agrees(g)).ToList();
            foreach (var ours in names)
                if (Named(ours, found) is { } named)
                    return named;
        }
        return null;
    }

    // Adds what another catalogue knows of a game to Romdex's game: its ID there and the IDs it knows elsewhere that the
    // game has none in yet, an update's version and files where the game's own catalogue doesn't say, and on each of the
    // game's platforms its serials and the regions its own catalogue has no release in.
    private async Task MergeAsync(string scheme, Game row, CatalogueGame game, CancellationToken ct)
    {
        SetId(row, scheme, game.Id);
        foreach (var (idScheme, value) in game.Ids ?? new Dictionary<string, string>())
            if (value.Length > 0 && !row.ExternalIds.Any(x => x.Scheme == idScheme.ToLowerInvariant()))
                SetId(row, idScheme.ToLowerInvariant(), value);
        row.Version ??= game.Version;
        if (row.FilesJson is null && game.Files is { } files)
            row.FilesJson = JsonSerializer.Serialize(files, Json);

        var platformsBySource = await db.PlatformSources.AsNoTracking().Where(s => s.Scheme == scheme)
            .ToDictionaryAsync(s => s.SourceId, s => s.PlatformId, StringComparer.Ordinal, ct);
        var byPlatform = game.Releases.Where(r => platformsBySource.ContainsKey(r.PlatformId))
            .GroupBy(r => platformsBySource[r.PlatformId]).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var edition in row.Editions)
        {
            var releases = byPlatform.GetValueOrDefault(edition.PlatformId) ?? [];
            SetSerials(edition, scheme, releases);
            foreach (var gone in edition.Releases.Where(r => r.Source == scheme).ToList())
            {
                edition.Releases.Remove(gone);
                db.EditionReleases.Remove(gone);
            }
            var have = edition.Releases.Select(r => r.Region).ToHashSet();
            foreach (var release in releases.Where(r => r.Region is not null && !have.Contains(r.Region)).OrderBy(r => r.Date ?? "9999", StringComparer.Ordinal)
                         .DistinctBy(r => r.Region))
            {
                var added = new EditionRelease { EditionId = edition.Id, Region = release.Region, Date = release.Date, Status = release.Status, Source = scheme };
                edition.Releases.Add(added);
                db.EditionReleases.Add(added);
            }
        }
        await db.SaveChangesAsync(ct);
    }

    // A game's add-ons as one catalogue lists them: each added to the add-on another catalogue already gave the game,
    // where there's one of the same name and version, else kept as one of this catalogue's own.
    private async Task AddOnsAsync(string scheme, Guid parentId, IReadOnlyList<CatalogueGame> addOns, CancellationToken ct)
    {
        if (addOns.Count == 0)
            return;
        // The add-ons the catalogues before it gave, pointed at the game first.
        await LinkParentsAsync(ct);
        var ids = addOns.Select(a => a.Id).ToList();
        var own = await db.Games.AsNoTracking().Where(g => g.Scheme == scheme && ids.Contains(g.SourceId)).Select(g => g.SourceId)
            .ToHashSetAsync(StringComparer.Ordinal, ct);
        var others = await Rows().Where(g => g.ParentGameId == parentId && g.Scheme != scheme).ToListAsync(ct);
        var fresh = new List<CatalogueGame>();
        foreach (var addOn in addOns.DistinctBy(a => a.Id))
        {
            var match = own.Contains(addOn.Id) ? null
                : others.FirstOrDefault(g => g.ExternalIds.Any(x => x.Scheme == scheme && x.Value == addOn.Id))
                  ?? others.FirstOrDefault(g => SameFamily(g.Kind, addOn.Kind) && Games.Key(g.Name) == Games.Key(addOn.Name)
                                                && (g.Version is null || addOn.Version is null || g.Version == addOn.Version)
                                                && !g.ExternalIds.Any(x => x.Scheme == scheme));
            if (match is null)
                fresh.Add(addOn);
            else
                await MergeAsync(scheme, match, addOn, ct);
        }
        if (fresh.Count > 0)
            await SaveAsync(scheme, fresh, ct);
        db.ChangeTracker.Clear();
    }

    private void SetId(Game row, string scheme, string value)
    {
        if (row.ExternalIds.FirstOrDefault(x => x.Scheme == scheme) is { } id)
            id.Value = value;
        else
        {
            var added = new GameExternalId { GameId = row.Id, Scheme = scheme, Value = value };
            row.ExternalIds.Add(added);
            db.GameExternalIds.Add(added);
        }
    }

    // A serial as Romdex keeps it: trimmed and upper-cased, as platforms differ in how they write the letters.
    private static IEnumerable<(string Serial, string? Region)> SerialsOf(IEnumerable<CatalogueRelease> releases) =>
        releases.Where(r => !string.IsNullOrWhiteSpace(r.Serial)).Select(r => (Serial: r.Serial!.Trim().ToUpperInvariant(), r.Region))
            .DistinctBy(r => r.Serial);

    // Replaces the serials a catalogue gave an edition with those it gives now.
    private void SetSerials(Edition edition, string scheme, IEnumerable<CatalogueRelease> releases)
    {
        var now = SerialsOf(releases).ToDictionary(s => s.Serial, s => s.Region, StringComparer.Ordinal);
        foreach (var gone in edition.Serials.Where(s => s.Scheme == scheme && !now.ContainsKey(s.Serial)).ToList())
        {
            edition.Serials.Remove(gone);
            db.EditionSerials.Remove(gone);
        }
        foreach (var (serial, region) in now)
            if (edition.Serials.FirstOrDefault(s => s.Scheme == scheme && s.Serial == serial) is { } kept)
                kept.Region = region;
            else
            {
                var added = new EditionSerial { EditionId = edition.Id, Serial = serial, Region = region, Scheme = scheme };
                edition.Serials.Add(added);
                db.EditionSerials.Add(added);
            }
    }
}
