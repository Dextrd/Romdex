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
    /// An add-on's name as two catalogues' are compared: its <see cref="Games.Key"/>, without its game's name in front,
    /// as one calls a DLC "Kite Story: Champions Pack" and another "Champions Pack".
    /// </summary>
    internal static string AddOnKey(string name, string game)
    {
        var key = Games.Key(name);
        var of = Games.Key(game);
        return of.Length > 0 && key.Length > of.Length && key.StartsWith(of, StringComparison.Ordinal) ? key[of.Length..] : key;
    }

    /// <summary>Whether two catalogues' add-ons of one game are the same: of one family, by their names and versions.</summary>
    internal static bool SameAddOn(CatalogueGameKind kind, string name, string? version, CatalogueGameKind otherKind, string otherName, string? otherVersion,
        string game) =>
        SameFamily(kind, otherKind) && AddOnKey(name, game) == AddOnKey(otherName, game) && (version is null || otherVersion is null || version == otherVersion);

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
        var filled = new List<string>();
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
                    IReadOnlyList<string> gameIds;
                    if (isCore)
                        gameIds = [kept.SourceId];
                    else
                    {
                        if (await RowAsync(kept.Id, ct) is not { } row || await FindInAsync(plugin, row, ct) is not { Count: > 0 } games)
                            continue;
                        await MergeAsync(plugin.Scheme, row, games, ct);
                        gameIds = games.Select(g => g.Id).ToList();
                    }
                    if (plugin is ICatalogueAddOns addOns)
                    {
                        var listed = new List<CatalogueGame>();
                        foreach (var gameId in gameIds)
                            listed.AddRange(await addOns.ListAddOnsAsync(gameId, ct));
                        await AddOnsAsync(plugin.Scheme, kept.Id, await OnPlatformsAsync(plugin.Scheme, kept.Id, listed, ct), ct);
                    }
                }
                filled.Add(plugin.Scheme);
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogWarning(e, "Couldn't fill games in from {Scheme}: left until they're next looked up", plugin.Scheme);
                db.ChangeTracker.Clear();
            }
        }
        var rowIds = rows.Select(r => r.Id).ToList();
        var with = string.Join(',', filled);
        await db.Games.Where(g => rowIds.Contains(g.Id)).ExecuteUpdateAsync(u => u.SetProperty(g => g.FilledWith, with), ct);
    }

    /// <summary>
    /// Fills a kept game in from each catalogue that's on and hasn't yet, as when it was kept before Romdex listed
    /// add-ons, or a catalogue was added since: what its page calls before it's shown. A catalogue that can't answer is
    /// left until next time.
    /// </summary>
    /// <returns>Whether it was filled in now.</returns>
    public async Task<bool> FillIfDueAsync(Guid gameId, CancellationToken ct)
    {
        var plugins = await all(ct);
        if (plugins.Count == 0)
            return false;
        var core = plugins[0];
        var game = await db.Games.AsNoTracking().Where(g => g.Id == gameId && g.Scheme == core.Scheme && !g.Local)
            .Select(g => new { g.SourceId, g.Kind, g.FilledWith }).FirstOrDefaultAsync(ct);
        if (game is null || IsAddOn(game.Kind))
            return false;
        var done = (game.FilledWith ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        var wanted = plugins.Select((p, i) => (p, i)).Where(x => x.i > 0 || x.p is ICatalogueAddOns).Select(x => x.p.Scheme).ToList();
        if (wanted.All(done.Contains))
            return false;
        await FillAsync(core, [game.SourceId], ct);
        await LinkParentsAsync(ct);
        return true;
    }

    /// <summary>
    /// A game's add-ons on one of Romdex's platforms as the catalogues after the core one list them, asked live for a game
    /// Romdex doesn't keep: found in each as a kept game is, by its serials or its names on the platform. Nothing is kept.
    /// A catalogue that can't answer is passed over.
    /// </summary>
    /// <param name="platform">The platform's short name, such as <c>PS3</c>.</param>
    /// <param name="serials">Serials known for it there, such as those the verifiers' DATs give its discs.</param>
    /// <returns>Each add-on with the scheme of the catalogue that listed it.</returns>
    public async Task<IReadOnlyList<(string Scheme, CatalogueGame AddOn)>> LiveAddOnsAsync(CatalogueGame game, string platform, IEnumerable<string> serials,
        CancellationToken ct)
    {
        var plugins = await all(ct);
        var found = new List<(string, CatalogueGame)>();
        if (plugins.Count < 2)
            return found;
        var platformId = await db.Platforms.AsNoTracking().Where(p => p.Key == platform).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct);
        if (platformId is not { } id)
            return found;
        var edition = new Edition { PlatformId = id };
        foreach (var serial in serials.SelectMany(SplitSerials).Select(NormalSerial).Where(s => s.Length > 0).Distinct(StringComparer.Ordinal))
            edition.Serials.Add(new EditionSerial { Serial = serial, Scheme = DatScheme });
        var row = new Game { Scheme = "", SourceId = game.Id, Name = game.Name, OtherNamesJson = JsonSerializer.Serialize(game.OtherNames ?? [], Json), Editions = [edition] };
        foreach (var plugin in plugins.Skip(1).Where(p => p.Scheme != plugins[0].Scheme))
        {
            if (plugin is not ICatalogueAddOns addOns)
                continue;
            try
            {
                await PairPlatformsAsync(plugin, ct);
                var sources = await db.PlatformSources.AsNoTracking().Where(s => s.Scheme == plugin.Scheme && s.PlatformId == id)
                    .Select(s => s.SourceId).ToListAsync(ct);
                foreach (var their in await FindInAsync(plugin, row, ct))
                    foreach (var addOn in await addOns.ListAddOnsAsync(their.Id, ct))
                        if (addOn.Releases.Count == 0 || addOn.Releases.Any(r => sources.Contains(r.PlatformId)))
                            found.Add((plugin.Scheme, addOn));
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogWarning(e, "Couldn't list {Name}'s add-ons in {Scheme}", game.Name, plugin.Scheme);
            }
        }
        return found;
    }

    // A catalogue's add-ons with the platforms their game is on where one says none, as a DLC IGDB lists without them:
    // each is on all of them.
    private async Task<IReadOnlyList<CatalogueGame>> OnPlatformsAsync(string scheme, Guid parentId, IReadOnlyList<CatalogueGame> addOns, CancellationToken ct)
    {
        if (addOns.All(a => a.Releases.Count > 0))
            return addOns;
        var platforms = await db.Editions.AsNoTracking().Where(e => e.GameId == parentId)
            .Join(db.PlatformSources.AsNoTracking().Where(s => s.Scheme == scheme), e => e.PlatformId, s => s.PlatformId, (e, s) => s.SourceId)
            .Distinct().ToListAsync(ct);
        return addOns.Select(a => a.Releases.Count > 0 ? a : a with { Releases = platforms.Select(p => new CatalogueRelease(p)).ToList() }).ToList();
    }

    /// <summary>The scheme the serials the verifiers' DATs give an edition's dumps are kept under.</summary>
    public const string DatScheme = "dat";

    /// <summary>
    /// Keeps the serials the verifiers' DATs give the dumps of each kept edition, such as a PS3 disc's title ID, and fills
    /// in again the games whose serials changed: a serial is what finds a disc's updates and DLC in another catalogue.
    /// </summary>
    /// <param name="only">The editions to, such as the one whose page is opened; null for every one.</param>
    /// <returns>How many games were filled in again.</returns>
    public async Task<int> FillFromDatsAsync(CancellationToken ct, List<Guid>? only = null)
    {
        if (await PluginAsync(ct) is not { } core)
            return 0;
        var dumps = await db.DatLinks.AsNoTracking().Where(l => only == null || only.Contains(l.EditionId))
            .Join(db.Dumps.Where(d => d.Serial != null), l => l.TitleId, d => d.TitleId, (l, d) => new { l.EditionId, d.Serial })
            .ToListAsync(ct);
        var now = dumps.GroupBy(d => d.EditionId)
            .ToDictionary(g => g.Key, g => g.SelectMany(d => SplitSerials(d.Serial!)).Select(NormalSerial)
                .Where(s => s.Length > 0).ToHashSet(StringComparer.Ordinal));
        var kept = (await db.EditionSerials.AsNoTracking().Where(s => s.Scheme == DatScheme && (only == null || only.Contains(s.EditionId))).ToListAsync(ct))
            .GroupBy(s => s.EditionId).ToDictionary(g => g.Key, g => g.Select(s => s.Serial).ToHashSet(StringComparer.Ordinal));
        var changed = now.Keys.Concat(kept.Keys).Distinct()
            .Where(e => !(now.GetValueOrDefault(e) ?? []).SetEquals(kept.GetValueOrDefault(e) ?? [])).ToList();
        if (changed.Count == 0)
            return 0;
        var editions = await db.Editions.AsNoTracking().Where(e => changed.Contains(e.Id)).Select(e => e.Id).ToListAsync(ct);
        await db.EditionSerials.Where(s => s.Scheme == DatScheme && changed.Contains(s.EditionId)).ExecuteDeleteAsync(ct);
        foreach (var edition in editions)
            foreach (var serial in now.GetValueOrDefault(edition) ?? [])
                db.EditionSerials.Add(new EditionSerial { EditionId = edition, Serial = serial, Scheme = DatScheme });
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();

        var ids = await db.Editions.AsNoTracking().Where(e => editions.Contains(e.Id) && e.Game!.Scheme == core.Scheme)
            .Select(e => e.Game!.SourceId).Distinct().ToListAsync(ct);
        if (ids.Count > 0)
        {
            await FillAsync(core, ids, ct);
            await LinkParentsAsync(ct);
        }
        return ids.Count;
    }

    // A DAT's serial field can hold several, as a disc released under more than one.
    private static string[] SplitSerials(string serial) => serial.Split([',', ';', '/'], StringSplitOptions.RemoveEmptyEntries);

    private Task<Game?> RowAsync(Guid id, CancellationToken ct) => Rows().FirstOrDefaultAsync(g => g.Id == id, ct);

    private IQueryable<Game> Rows() => db.Games
        .Include(g => g.Editions).ThenInclude(e => e.Releases).Include(g => g.Editions).ThenInclude(e => e.Serials).Include(g => g.ExternalIds)
        .AsSplitQuery();

    // The core's game as this catalogue has it: by its ID there, its serials, or its names on its platforms. It can be
    // several of this catalogue's, as PlayStation gives each region of a game a title ID of its own.
    private async Task<List<CatalogueGame>> FindInAsync(ICataloguePlugin plugin, Game row, CancellationToken ct)
    {
        var platformIds = row.Editions.Select(e => e.PlatformId).ToList();
        var sources = await db.PlatformSources.AsNoTracking().Where(s => s.Scheme == plugin.Scheme && platformIds.Contains(s.PlatformId))
            .Select(s => s.SourceId).ToListAsync(ct);
        if (sources.Count == 0)
            return [];
        var serials = row.Editions.SelectMany(e => e.Serials).Where(s => s.Scheme != plugin.Scheme).Select(s => s.Serial).ToHashSet(StringComparer.Ordinal);
        // Its serials this catalogue gave before find it again, with every region it found then.
        var ownSerials = row.Editions.SelectMany(e => e.Serials).Where(s => s.Scheme == plugin.Scheme).Select(s => s.Serial);
        bool On(CatalogueGame game) => !IsAddOn(game.Kind) && game.Releases.Any(r => sources.Contains(r.PlatformId));
        // Both knowing serials for it, and none the same, says they're two games of one name.
        bool Agrees(CatalogueGame game)
        {
            var theirs = SerialsOf(game.Releases.Where(r => sources.Contains(r.PlatformId))).Select(s => s.Serial).ToList();
            return serials.Count == 0 || theirs.Count == 0 || theirs.Any(serials.Contains);
        }

        var found = new List<CatalogueGame>();
        void Add(CatalogueGame game)
        {
            if (On(game) && found.All(g => g.Id != game.Id))
                found.Add(game);
        }
        if (row.ExternalIds.FirstOrDefault(x => x.Scheme == plugin.Scheme) is { } known && await plugin.GetGameAsync(known.Value, ct) is { } same)
            Add(same);
        if (plugin is ICatalogueSerials bySerial)
            foreach (var serial in serials.Concat(ownSerials).Distinct().Order(StringComparer.Ordinal))
                foreach (var pinned in await bySerial.FindBySerialAsync(serial, ct))
                    Add(pinned);
        if (found.Count > 0)
            return found;
        var otherNames = JsonSerializer.Deserialize<List<CatalogueName>>(row.OtherNamesJson, Json) ?? [];
        var names = new[] { row.Name }.Concat(otherNames.Select(n => n.Name)).DistinctBy(Games.Key).Where(n => Games.Key(n).Length > 0).Take(3).ToList();
        foreach (var name in names)
        {
            var results = (await plugin.SearchAsync(name, sources, TileSearchLimit, ct)).Where(g => On(g) && Agrees(g)).ToList();
            foreach (var ours in names)
                if (Named(ours, results) is { } named)
                {
                    // Each region of it, where the catalogue lists them apart under one name.
                    foreach (var game in results.Where(g => g.Id == named.Id || Games.Key(g.Name) == Games.Key(named.Name) && g.Kind == named.Kind))
                        Add(game);
                    return found;
                }
        }
        return found;
    }

    // Adds what another catalogue knows of a game, as one or more of its games, to Romdex's game: its ID there (the
    // first's) and the IDs it knows elsewhere that the game has none in yet, an update's version and files where the
    // game's own catalogue doesn't say, and on each of the game's platforms their serials and the regions its own
    // catalogue has no release in.
    private async Task MergeAsync(string scheme, Game row, IReadOnlyList<CatalogueGame> games, CancellationToken ct)
    {
        var game = games[0];
        SetId(row, scheme, game.Id);
        foreach (var (idScheme, value) in games.SelectMany(g => g.Ids ?? new Dictionary<string, string>()))
            if (value.Length > 0 && !row.ExternalIds.Any(x => x.Scheme == idScheme.ToLowerInvariant()))
                SetId(row, idScheme.ToLowerInvariant(), value);
        row.Version ??= game.Version;
        if (row.FilesJson is null && game.Files is { } files)
            row.FilesJson = JsonSerializer.Serialize(files, Json);

        var platformsBySource = await db.PlatformSources.AsNoTracking().Where(s => s.Scheme == scheme)
            .ToDictionaryAsync(s => s.SourceId, s => s.PlatformId, StringComparer.Ordinal, ct);
        var byPlatform = games.SelectMany(g => g.Releases).Where(r => platformsBySource.ContainsKey(r.PlatformId))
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
        var game = await db.Games.AsNoTracking().Where(g => g.Id == parentId).Select(g => g.Name).FirstOrDefaultAsync(ct) ?? "";
        var fresh = new List<CatalogueGame>();
        foreach (var addOn in addOns.DistinctBy(a => a.Id))
        {
            var match = own.Contains(addOn.Id) ? null
                : others.FirstOrDefault(g => g.ExternalIds.Any(x => x.Scheme == scheme && x.Value == addOn.Id))
                  ?? others.FirstOrDefault(g => SameAddOn(g.Kind, g.Name, g.Version, addOn.Kind, addOn.Name, addOn.Version, game)
                                                && !g.ExternalIds.Any(x => x.Scheme == scheme));
            if (match is null)
                fresh.Add(addOn);
            else
                await MergeAsync(scheme, match, [addOn], ct);
        }
        if (fresh.Count > 0)
        {
            await SaveAsync(scheme, fresh, ct);
            // Pointed at the game here, as their parent can be one of several of this catalogue's games it is.
            var freshIds = fresh.Select(a => a.Id).ToList();
            await db.Games.Where(g => g.Scheme == scheme && freshIds.Contains(g.SourceId))
                .ExecuteUpdateAsync(u => u.SetProperty(g => g.ParentGameId, parentId), ct);
        }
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

    /// <summary>
    /// A serial as Romdex keeps and compares it: its letters and digits, upper-cased, as sources write them differently,
    /// such as Redump's <c>BLUS-30001</c> and PlayStation's <c>BLUS30001</c>.
    /// </summary>
    internal static string NormalSerial(string serial) => string.Concat(serial.Where(char.IsAsciiLetterOrDigit)).ToUpperInvariant();

    private static IEnumerable<(string Serial, string? Region)> SerialsOf(IEnumerable<CatalogueRelease> releases) =>
        releases.Where(r => !string.IsNullOrWhiteSpace(r.Serial)).Select(r => (Serial: NormalSerial(r.Serial!), r.Region))
            .Where(r => r.Serial.Length > 0).DistinctBy(r => r.Serial);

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
