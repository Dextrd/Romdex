using Microsoft.EntityFrameworkCore;
using Romdex.Client;
using Romdex.Core.Data;
using Romdex.Core.Library;

namespace Romdex.Core.Catalogue;

/// <summary>
/// A game's page on one platform, whether or not you have it. A game Romdex keeps is read from what's kept, with the
/// DAT titles linked to it; one it doesn't is looked up in the catalogue live, and its DAT titles found as linking would
/// find them, without keeping anything.
/// </summary>
public sealed class GamePages(RomdexDbContext db, CatalogueGames games, EditionDumps dumps, LibraryIdentifier identifier, Preferences preferences)
{
    /// <summary>The game on the platform, by the catalogue's ID for it. Null when there's no such game, or it isn't on the platform.</summary>
    /// <exception cref="Contracts.Plugins.Catalogue.CatalogueUnavailableException">The catalogue can't answer for now, for a game Romdex doesn't keep.</exception>
    public async Task<CatalogueGamePage?> GetAsync(string catalogueId, string platform, CancellationToken ct)
    {
        var scheme = (await games.PluginAsync(ct))?.Scheme;
        var editionId = await db.Editions.AsNoTracking()
            .Where(e => e.Game!.SourceId == catalogueId && (scheme == null || e.Game.Scheme == scheme) && e.Platform!.Key == platform)
            .Select(e => (Guid?)e.Id).FirstOrDefaultAsync(ct)
            // An add-on another catalogue gave, that the core catalogue has an entry for too, such as a DLC.
            ?? (scheme is null ? null : await db.Editions.AsNoTracking()
                .Where(e => e.Game!.ExternalIds.Any(x => x.Scheme == scheme && x.Value == catalogueId) && e.Platform!.Key == platform)
                .Select(e => (Guid?)e.Id).FirstOrDefaultAsync(ct));
        if (editionId is { } id)
            return await GetAsync(id, ct);
        if (await games.LookUpAsync(catalogueId, ct) is not { } found
            || found.Platforms.FirstOrDefault(p => p.Equals(platform, StringComparison.OrdinalIgnoreCase)) is not { } key)
            return null;
        var game = found.Game;
        var releases = game.Releases.Where(r => found.PlatformOf?.GetValueOrDefault(r.PlatformId) == key)
            .Select(r => new { r.Region, r.Date, r.Status }).Distinct().OrderBy(r => r.Date ?? "9999", StringComparer.Ordinal)
            .Select(r => new CatalogueGameRelease("", r.Region, r.Date, r.Status.ToString(), key, scheme)).ToList();
        var otherNames = System.Text.Json.JsonSerializer.Serialize(game.OtherNames ?? [], new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        var igdb = game.Ids?.GetValueOrDefault("igdb") ?? (scheme == "igdb" ? game.Id : null);
        var titleIds = await dumps.FindTitlesAsync(key, game.Name, otherNames, igdb, ct);
        // Its dumps on other platforms that came out on this one, such as on the Wii U's Virtual Console.
        var guests = await dumps.GuestTitlesAsync(key, found.Platforms, null, game.Name, otherNames, igdb, ct);
        var (list, titles, datRegions) = await dumps.DumpsAsync(titleIds, ct, key, guests);
        return new CatalogueGamePage(game.Id, game.Name, game.Kind.ToString(), (game.OtherNames ?? []).Select(n => n.Name).ToList(), key,
            await PlatformNameAsync(key, ct), found.Platforms, SafeCoverPath(game.Id, game.Cover), releases,
            EditionDumps.Regions(releases.Select(r => r.Region).OfType<string>(), datRegions), list, titles, [], found.KeptId,
            Roms: GameRoms.Of(game.Name, releases, list, [], (await preferences.GetPlatformAsync(key, ct)).Preferences), Have: [],
            Verifiers: await Plugins.IndexPlugins.AnyOnAsync(db, ct), AddOns: await LiveAddOnsAsync(found, key, list.Select(d => d.Serial).OfType<string>(), ct));
    }

    // A kept game, before its page is shown or one of its add-ons is got: linked to the DAT titles that are it, with
    // their serials, which find a disc's updates in another catalogue; then filled in from each catalogue that hasn't
    // given its updates and DLC yet, as for a game kept before there were any.
    private async Task FillAsync(Guid editionId, CancellationToken ct)
    {
        if (await db.Editions.AsNoTracking().Where(e => e.Id == editionId).Select(e => (Guid?)e.GameId).FirstOrDefaultAsync(ct) is not { } gameId)
            return;
        if (!await db.DatLinks.AnyAsync(l => l.EditionId == editionId, ct))
            await dumps.LinkAsync(ct, [editionId]);
        await games.FillFromDatsAsync(ct, [editionId]);
        await games.FillIfDueAsync(gameId, ct);
    }

    /// <summary>
    /// Romdex's ID for one of a game's updates or DLC on a platform, by the ID the catalogue that lists it has for it,
    /// keeping the game and filling it in when it isn't kept yet: what getting one from a game's page needs. Null when
    /// there's no such game, or none of its add-ons there is that one.
    /// </summary>
    /// <param name="catalogueId">The core catalogue's ID for the game.</param>
    /// <param name="source">The scheme of the catalogue that lists the add-on, such as <c>xboxunity</c>.</param>
    /// <param name="sourceId">That catalogue's ID for it.</param>
    /// <exception cref="Contracts.Plugins.Catalogue.CatalogueUnavailableException">The catalogue can't answer for now.</exception>
    public async Task<Guid?> AddOnEditionAsync(string catalogueId, string platform, string source, string sourceId, CancellationToken ct)
    {
        if (await games.EditionAsync(catalogueId, platform, ct) is not { } editionId)
            return null;
        await FillAsync(editionId, ct);
        var gameId = await db.Editions.AsNoTracking().Where(e => e.Id == editionId).Select(e => e.GameId).FirstAsync(ct);
        return await db.Editions.AsNoTracking()
            .Where(e => e.Platform!.Key == platform && e.Game!.ParentGameId == gameId
                        && (e.Game.Scheme == source && e.Game.SourceId == sourceId || e.Game.ExternalIds.Any(x => x.Scheme == source && x.Value == sourceId)))
            .Select(e => (Guid?)e.Id).FirstOrDefaultAsync(ct);
    }

    /// <summary>A game Romdex keeps, on a platform, by Romdex's ID for it there. Null when there's no such edition.</summary>
    public async Task<CatalogueGamePage?> GetAsync(Guid editionId, CancellationToken ct)
    {
        await FillAsync(editionId, ct);
        var edition = await db.Editions.AsNoTracking().Where(e => e.Id == editionId)
            .Select(e => new
            {
                e.Id, e.GameId, e.Game!.SourceId, e.Game.Scheme, e.Game.Name, e.Game.Kind, e.Game.OtherNamesJson, e.Platform!.Key, PlatformName = e.Platform.Name,
                e.Game.ParentGameId, Ids = e.Game.ExternalIds.Select(x => new { x.Scheme, x.Value }).ToList(),
                Platforms = e.Game.Editions.Select(o => o.Platform!.Key).ToList(),
                Releases = e.Releases.Select(r => new { r.Region, r.Date, r.Status, r.Source }).ToList(),
            })
            .FirstOrDefaultAsync(ct);
        if (edition is null)
            return null;
        var titleIds = await db.DatLinks.AsNoTracking().Where(l => l.EditionId == editionId).Select(l => l.TitleId).ToListAsync(ct);
        // One kept without a file of it, such as one starred, is linked to the DAT titles that are it now.
        if (titleIds.Count == 0 && await dumps.LinkAsync(ct, [editionId]) > 0)
            titleIds = await db.DatLinks.AsNoTracking().Where(l => l.EditionId == editionId).Select(l => l.TitleId).ToListAsync(ct);
        var (list, titles, datRegions) = await dumps.DumpsAsync(titleIds, ct, edition.Key, await dumps.GuestsAsync(editionId, ct));
        var releases = edition.Releases.OrderBy(r => r.Date ?? "9999", StringComparer.Ordinal)
            .Select(r => new CatalogueGameRelease("", r.Region, r.Date, r.Status.ToString(), edition.Key, r.Source ?? edition.Scheme)).ToList();
        var files = (await identifier.FactsAsync(ct)).GroupBy(f => f.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var vouched = await db.VerifiedCopies.AsNoTracking().Where(v => v.EditionId == editionId).ToDictionaryAsync(v => v.Sha1, v => v.VerifiedBy, ct);
        var copies = (await db.CopyLinks.AsNoTracking().Where(l => l.EditionId == editionId).ToListAsync(ct))
            .SelectMany(l => files.GetValueOrDefault(l.Sha1) is { } held
                ? held.Select(f => new GameCopy(f.Id, f.Path, Split(l.Regions), Split(l.DatRegions), l.Method.ToString(), l.Check.ToString(), l.CheckedAs,
                    vouched.GetValueOrDefault(l.Sha1)))
                : [])
            .OrderBy(c => c.Path, StringComparer.OrdinalIgnoreCase).ToList();
        // The platforms you have the game on: each with a copy in the library.
        var have = (await db.CopyLinks.AsNoTracking().Where(l => l.Edition!.GameId == edition.GameId).Select(l => new { l.Edition!.Platform!.Key, l.Sha1 }).ToListAsync(ct))
            .Where(l => files.ContainsKey(l.Sha1)).Select(l => l.Key).Distinct().Order(StringComparer.Ordinal).ToList();
        var core = (await games.PluginAsync(ct))?.Scheme;
        var addOns = await AddOnsAsync(edition.GameId, edition.Name, edition.Key, list, files, core, ct);
        // An add-on's page names it by the core catalogue's ID, where it's another catalogue's, and links to its game.
        var catalogueId = edition.Scheme == core || core is null ? edition.SourceId : edition.Ids.FirstOrDefault(i => i.Scheme == core)?.Value ?? edition.SourceId;
        GameParent? parent = null;
        if (edition.ParentGameId is { } parentId
            && await db.Games.AsNoTracking().Where(g => g.Id == parentId)
                .Select(g => new { g.Scheme, g.SourceId, g.Name, Core = g.ExternalIds.Where(x => x.Scheme == core).Select(x => x.Value).FirstOrDefault() })
                .FirstOrDefaultAsync(ct) is { } of)
            parent = new GameParent(of.Scheme == core ? of.SourceId : of.Core ?? of.SourceId, of.Name);
        return new CatalogueGamePage(catalogueId, edition.Name, edition.Kind.ToString(), GameNames.OtherNames(edition.OtherNamesJson), edition.Key,
            edition.PlatformName, edition.Platforms.Distinct().Order(StringComparer.Ordinal).ToList(), Api.LibraryEndpoints.EditionCoverPath(edition.Id), releases,
            EditionDumps.Regions(releases.Select(r => r.Region).OfType<string>(), datRegions), list, titles, copies, edition.GameId, edition.Id,
            Roms: GameRoms.Of(edition.Name, releases, list, copies, (await preferences.GetPlatformAsync(edition.Key, ct)).Preferences), Have: have,
            Verifiers: await Plugins.IndexPlugins.AnyOnAsync(db, ct), AddOns: addOns, Parent: parent);
    }

    /// <summary>
    /// What to look the game on the platform up by, to say what it is: the catalogue's IDs for it and the DAT titles that
    /// are it. Keyed by Romdex's ID for the edition, or for a game it doesn't keep, one made from the catalogue's IDs.
    /// Null when there's no such game, or it isn't on the platform.
    /// </summary>
    /// <exception cref="Contracts.Plugins.Catalogue.CatalogueUnavailableException">The catalogue can't answer for now, for a game Romdex doesn't keep.</exception>
    public async Task<GameDetailsCache.EditionAbout?> AboutAsync(string catalogueId, string platform, CancellationToken ct)
    {
        var scheme = (await games.PluginAsync(ct))?.Scheme;
        var kept = await db.Editions.AsNoTracking()
            .Where(e => e.Game!.SourceId == catalogueId && (scheme == null || e.Game.Scheme == scheme) && e.Platform!.Key == platform)
            .Select(e => new { e.Id, e.GameId, Key = e.Platform!.Key, Ids = e.Game!.ExternalIds.Select(i => new { i.Scheme, i.Value }).ToList() })
            .FirstOrDefaultAsync(ct);
        if (kept is not null)
        {
            var links = await db.DatLinks.AsNoTracking().Where(l => l.Edition!.GameId == kept.GameId).Select(l => new { l.EditionId, l.TitleId }).ToListAsync(ct);
            var keptIds = kept.Ids.ToDictionary(i => i.Scheme, i => i.Value);
            if (scheme is not null)
                keptIds.TryAdd(scheme, catalogueId);
            return new GameDetailsCache.EditionAbout(kept.Id, kept.Key, keptIds,
                links.Where(l => l.EditionId == kept.Id).Select(l => l.TitleId).ToList(), links.Where(l => l.EditionId != kept.Id).Select(l => l.TitleId).ToList(),
                CatalogueId: catalogueId);
        }
        if (await games.LookUpAsync(catalogueId, ct) is not { } found
            || found.Platforms.FirstOrDefault(p => p.Equals(platform, StringComparison.OrdinalIgnoreCase)) is not { } key)
            return null;
        var ids = (found.Game.Ids ?? new Dictionary<string, string>()).Where(i => i.Value.Length > 0).ToDictionary(i => i.Key.ToLowerInvariant(), i => i.Value);
        if (scheme is not null)
            ids[scheme] = found.Game.Id;
        var otherNames = System.Text.Json.JsonSerializer.Serialize(found.Game.OtherNames ?? [], new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        var titles = await dumps.FindTitlesAsync(key, found.Game.Name, otherNames, ids.GetValueOrDefault("igdb"), ct);
        var made = new Guid(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes($"{scheme}:{catalogueId}:{key}")));
        var platformId = found.PlatformOf?.FirstOrDefault(p => p.Value == key).Key;
        return new GameDetailsCache.EditionAbout(made, key, ids, titles, Name: found.Game.Name, CatalogueId: catalogueId,
            Regions: found.Game.Releases.Where(r => r.PlatformId == platformId && r.Region is not null).Select(r => r.Region!).Distinct().ToList());
    }

    /// <summary>The page as one person sees it: their star and rating, and whether it's on their wishlist.</summary>
    public async Task<CatalogueGamePage> ForAsync(CatalogueGamePage page, Guid? user, Marks.MarkService marks, CancellationToken ct)
    {
        if (page.EditionId is not { } editionId || page.GameId is not { } gameId)
            return page;
        var ignored = await db.Editions.AsNoTracking().Where(e => e.Id == editionId).Select(e => e.IgnoredAt != null).FirstOrDefaultAsync(ct);
        if (user is not { } id)
            return page with { Ignored = ignored };
        var (starred, rating) = await marks.OfEditionAsync(id, editionId, gameId, ct);
        var wish = await db.WishlistEntries.AsNoTracking().Where(w => w.UserId == id && w.EditionId == editionId).Select(w => new { w.Region }).FirstOrDefaultAsync(ct);
        return page with { Starred = starred, Rating = rating, Ignored = ignored, Wished = wish is not null, WishedRegion = wish?.Region };
    }

    // A game Romdex doesn't keep: its add-ons on the platform as the core catalogue lists them, live, without keeping
    // anything. The catalogues after it are asked once it's kept. None when the catalogue can't say now.
    // A game Romdex doesn't keep: its add-ons as the core catalogue lists them, then those the others list that it
    // doesn't, by their kind, name and version, asked live.
    private async Task<List<GameAddOn>> LiveAddOnsAsync(FoundGame found, string platform, IEnumerable<string> serials, CancellationToken ct)
    {
        var listed = new List<(string Scheme, Contracts.Plugins.Catalogue.CatalogueGame AddOn, HashSet<string> On)>();
        var plugin = await games.PluginAsync(ct);
        var coreScheme = plugin?.Scheme;
        if (plugin is Contracts.Plugins.Catalogue.ICatalogueAddOns core)
        {
            var on = found.PlatformOf?.Where(p => p.Value == platform).Select(p => p.Key).ToHashSet(StringComparer.Ordinal) ?? [];
            try
            {
                foreach (var addOn in await core.ListAddOnsAsync(found.Game.Id, ct))
                    if (addOn.Releases.Count == 0 || addOn.Releases.Any(r => on.Contains(r.PlatformId)))
                        listed.Add((coreScheme!, addOn, on));
            }
            catch (Contracts.Plugins.Catalogue.CatalogueUnavailableException)
            {
            }
        }
        var gaps = await games.LiveAddOnsAsync(found.Game, platform, serials, ct);
        var sources = gaps.Select(g => g.Scheme).Distinct().ToList();
        var onBy = await db.PlatformSources.AsNoTracking().Where(s => sources.Contains(s.Scheme) && s.Platform!.Key == platform)
            .Select(s => new { s.Scheme, s.SourceId }).ToListAsync(ct);
        foreach (var (scheme, addOn) in gaps)
            listed.Add((scheme, addOn, onBy.Where(s => s.Scheme == scheme).Select(s => s.SourceId).ToHashSet(StringComparer.Ordinal)));
        return OneEach(listed.DistinctBy(l => (l.Scheme, l.AddOn.Id))
            .Select(l => new GameAddOn(Guid.Empty, l.AddOn.Name, l.AddOn.Kind.ToString(), l.AddOn.Version,
                l.AddOn.Releases.Where(r => l.On.Contains(r.PlatformId)).Select(r => r.Region).OfType<string>().Distinct().ToList(),
                l.AddOn.Releases.Where(r => l.On.Contains(r.PlatformId)).Select(r => r.Date).OfType<string>().Order(StringComparer.Ordinal).FirstOrDefault(),
                l.AddOn.Releases.Select(r => r.Serial).OfType<string>().FirstOrDefault(),
                (l.AddOn.Files ?? []).Select(f => new AddOnFile(f.Name, f.Size, f.Hashes)).ToList(), [],
                Source: l.Scheme,
                // Only the core catalogue's have pages of their own; an update never does.
                PageId: l.AddOn.Kind == Contracts.Plugins.Catalogue.CatalogueGameKind.Update || l.Scheme != coreScheme ? null : l.AddOn.Id, SourceId: l.AddOn.Id))
            .ToList(), found.Game.Name, coreScheme);
    }

    /// <summary>
    /// A game's add-ons with those two catalogues both list as one, by their kind, their names without the game's in
    /// front and their versions: the one you have, else the core catalogue's, else the first, listed by both, with the
    /// other's files, regions and the like where it has none. A catalogue's DLC listed once for each region, as
    /// NoPayStation's, is one too; its updates for two regions stay two.
    /// </summary>
    internal static List<GameAddOn> OneEach(IReadOnlyList<GameAddOn> addOns, string game, string? core)
    {
        static IReadOnlyList<string> Sources(GameAddOn a) => (a.Source ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
        static Contracts.Plugins.Catalogue.CatalogueGameKind KindOf(string kind) =>
            Enum.TryParse<Contracts.Plugins.Catalogue.CatalogueGameKind>(kind, out var k) ? k : Contracts.Plugins.Catalogue.CatalogueGameKind.Dlc;
        var one = new List<GameAddOn>();
        foreach (var addOn in addOns)
        {
            // Two regions' updates of one catalogue stay two, as the newest of each region shows; two regions' DLC are one.
            var i = one.FindIndex(o => (addOn.Kind != "Update" || !Sources(o).Intersect(Sources(addOn)).Any())
                                       && CatalogueGames.SameAddOn(KindOf(o.Kind), o.Name, o.Version, KindOf(addOn.Kind), addOn.Name, addOn.Version, game));
            if (i < 0)
            {
                one.Add(addOn);
                continue;
            }
            static IReadOnlyList<AddOnVariant> Variants(GameAddOn a) => a.Variants ??
            [
                new AddOnVariant(a.EditionId, a.Regions, a.Source?.Split(',')[0], a.SourceId,
                    a.Files.Any(f => f.Size is not null) ? a.Files.Sum(f => f.Size ?? 0) : null, a.Copies.Count > 0),
            ];
            var variants = Variants(one[i]).Concat(Variants(addOn)).ToList();
            var (kept, other) = one[i].Copies.Count > 0 || addOn.Copies.Count == 0 && Sources(one[i]).Contains(core) ? (one[i], addOn) : (addOn, one[i]);
            one[i] = kept with
            {
                Source = string.Join(',', Sources(kept).Concat(Sources(other)).Distinct()),
                Version = kept.Version ?? other.Version,
                Regions = kept.Regions.Count > 0 ? kept.Regions : other.Regions,
                Released = new[] { kept.Released, other.Released }.OfType<string>().Order(StringComparer.Ordinal).FirstOrDefault(),
                TitleId = kept.TitleId ?? other.TitleId,
                Files = kept.Files.Count > 0 ? kept.Files : other.Files,
                Copies = [.. kept.Copies, .. other.Copies],
                Dump = kept.Dump ?? other.Dump,
                PageId = kept.PageId ?? other.PageId,
                Variants = variants,
            };
        }
        return one;
    }

    // The game's updates and DLC on the platform, as the catalogues list them, each with your files of it, and the
    // verifiers' dump of it where a DAT lists one: by its hashes, else by its serial and, for an update, its version.
    private async Task<List<GameAddOn>> AddOnsAsync(Guid gameId, string game, string platform, IReadOnlyList<DumpInfo> dumps,
        Dictionary<string, List<LibraryIdentifier.FileFacts>> files, string? core, CancellationToken ct)
    {
        var kinds = AddOnNames.Kinds;
        var rows = await db.Editions.AsNoTracking()
            .Where(e => e.Game!.ParentGameId == gameId && kinds.Contains(e.Game.Kind) && e.Platform!.Key == platform)
            .Select(e => new
            {
                e.Id, e.Game!.Name, e.Game.Kind, e.Game.Version, e.Game.FilesJson, e.Game.Scheme, e.Game.SourceId,
                Core = e.Game.ExternalIds.Where(x => x.Scheme == core).Select(x => x.Value).FirstOrDefault(),
                Also = e.Game.ExternalIds.Select(x => x.Scheme).ToList(),
                Serial = e.Serials.OrderBy(s => s.Scheme).Select(s => s.Serial).FirstOrDefault(),
                Releases = e.Releases.Select(r => new { r.Region, r.Date }).ToList(),
            })
            .ToListAsync(ct);
        if (rows.Count == 0)
            return [];
        var ids = rows.Select(r => r.Id).ToList();
        var links = await db.CopyLinks.AsNoTracking().Where(l => ids.Contains(l.EditionId)).ToListAsync(ct);
        var vouched = await db.VerifiedCopies.AsNoTracking().Where(v => ids.Contains(v.EditionId)).ToDictionaryAsync(v => v.Sha1, v => v.VerifiedBy, ct);
        var matcher = await AddOnFiles.LoadAsync(db, ct, [gameId]);
        var dumpOf = new Dictionary<Guid, DumpInfo>();
        foreach (var dump in dumps.Where(d => d.Kinds.Contains(DumpKind.Update) || d.Kinds.Contains(DumpKind.Dlc)))
            if (matcher.Match(dump.Files.FirstOrDefault()?.Sha1, dump.Serial is { } serial ? $"{dump.Name} [{serial}]" : dump.Name, platform) is { } addOn)
                dumpOf.TryAdd(addOn.EditionId, dump);
        var json = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
        var schemes = await games.SchemesAsync(ct);
        return OneEach(rows.Select(r =>
        {
            var listed = r.FilesJson is null ? [] : System.Text.Json.JsonSerializer.Deserialize<List<Contracts.Plugins.Catalogue.CatalogueFile>>(r.FilesJson, json) ?? [];
            var copies = links.Where(l => l.EditionId == r.Id)
                .SelectMany(l => files.GetValueOrDefault(l.Sha1) is { } held
                    ? held.Select(f => new GameCopy(f.Id, f.Path, Split(l.Regions), Split(l.DatRegions), l.Method.ToString(), l.Check.ToString(), l.CheckedAs,
                        vouched.GetValueOrDefault(l.Sha1)))
                    : [])
                .OrderBy(c => c.Path, StringComparer.OrdinalIgnoreCase).ToList();
            return new GameAddOn(r.Id, r.Name, r.Kind.ToString(), r.Version, r.Releases.Select(x => x.Region).OfType<string>().Distinct().ToList(),
                r.Releases.Select(x => x.Date).OfType<string>().Order(StringComparer.Ordinal).FirstOrDefault(), r.Serial,
                listed.Select(f => new AddOnFile(f.Name, f.Size, f.Hashes)).ToList(), copies, dumpOf.GetValueOrDefault(r.Id),
                // Its catalogue, and each other one that gave it too.
                string.Join(',', new[] { r.Scheme }.Concat(r.Also.Where(schemes.Contains)).Distinct()),
                // One the core catalogue has an entry for has a page of its own; an update never does.
                r.Kind == Contracts.Plugins.Catalogue.CatalogueGameKind.Update ? null : r.Scheme == core ? r.SourceId : r.Core, r.SourceId);
        }).ToList(), game, core);
    }

    private static List<string> Split(string list) => list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    private async Task<string> PlatformNameAsync(string key, CancellationToken ct) =>
        await db.Platforms.AsNoTracking().Where(p => p.Key == key).Select(p => p.Name).FirstOrDefaultAsync(ct)
        ?? KnownSystems.All.FirstOrDefault(s => s.Short == key)?.Name ?? key;

    private static string? SafeCoverPath(string id, string? cover) => CatalogueGames.SafeCover(cover) is null ? null : Api.CatalogueEndpoints.CatalogueCoverPath(id);
}
