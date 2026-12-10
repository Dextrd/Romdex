using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Romdex.Contracts.Plugins.Catalogue;
using Romdex.Core.Data;

namespace Romdex.Core.Catalogue;

/// <summary>
/// The kept games' updates and DLC, and which of them a file is: one whose hashes a catalogue lists as an add-on's;
/// else one whose name has an add-on's title ID, and for an update, its version too. A title ID its game has too, as
/// a PlayStation game's updates have, pins only an update, by its version: the game's own file has it as well.
/// </summary>
public sealed class AddOnFiles
{
    /// <summary>One add-on on one platform, as matching sees it.</summary>
    /// <param name="Ids">Its own title IDs, normalized: not those its game has too.</param>
    /// <param name="Shared">Title IDs it shares with its game, such as a PlayStation update's.</param>
    public sealed record AddOn(Guid EditionId, Guid GameId, Guid ParentId, string Platform, CatalogueGameKind Kind, string? Version,
        IReadOnlySet<string> Ids, IReadOnlySet<string> Shared, IReadOnlySet<string> Sha1s, IReadOnlyList<string> Regions);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly Dictionary<string, List<AddOn>> _byId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AddOn> _bySha1 = new(StringComparer.Ordinal);

    public IReadOnlyList<AddOn> All { get; }

    public AddOnFiles(IReadOnlyList<AddOn> addOns)
    {
        All = addOns;
        foreach (var addOn in addOns)
        {
            foreach (var id in addOn.Ids.Concat(addOn.Shared))
                (_byId.TryGetValue(id, out var list) ? list : _byId[id] = []).Add(addOn);
            foreach (var sha1 in addOn.Sha1s)
                _bySha1.TryAdd(sha1, addOn);
        }
    }

    /// <summary>The add-ons of the kept games, or of those given.</summary>
    public static async Task<AddOnFiles> LoadAsync(RomdexDbContext db, CancellationToken ct, IReadOnlyCollection<Guid>? parents = null)
    {
        var kinds = AddOnNames.Kinds;
        var rows = await db.Editions.AsNoTracking()
            .Where(e => e.Game!.ParentGameId != null && kinds.Contains(e.Game.Kind) && (parents == null || parents.Contains(e.Game.ParentGameId!.Value)))
            .Select(e => new
            {
                e.Id, e.GameId, ParentId = e.Game!.ParentGameId!.Value, Platform = e.Platform!.Key, e.PlatformId, e.Game.Kind, e.Game.Version, e.Game.SourceId, e.Game.FilesJson,
                Serials = e.Serials.Select(s => s.Serial).ToList(),
                Ids = e.Game.ExternalIds.Select(x => x.Value).ToList(),
                Regions = e.Releases.Where(r => r.Region != null).Select(r => r.Region!).ToList(),
            })
            .ToListAsync(ct);
        var parentIds = rows.Select(r => r.ParentId).Distinct().ToList();
        // The title IDs each game has itself, on each platform, which its add-ons can share.
        var gameIds = (await db.Editions.AsNoTracking().Where(e => parentIds.Contains(e.GameId))
                .Select(e => new { e.GameId, e.PlatformId, Serials = e.Serials.Select(s => s.Serial).ToList(), e.Game!.SourceId, Ids = e.Game.ExternalIds.Select(x => x.Value).ToList() })
                .ToListAsync(ct))
            .ToLookup(e => (e.GameId, e.PlatformId), e => e.Serials.Concat(e.Ids).Append(e.SourceId).Select(AddOnNames.Normal));
        var addOns = rows.Select(r =>
        {
            var own = gameIds[(r.ParentId, r.PlatformId)].SelectMany(x => x).ToHashSet(StringComparer.Ordinal);
            var ids = r.Serials.Concat(r.Ids).Append(r.SourceId.Split(':')[0]).Select(AddOnNames.Normal).Where(i => i.Length >= 8).ToHashSet(StringComparer.Ordinal);
            var files = r.FilesJson is null ? [] : JsonSerializer.Deserialize<List<CatalogueFile>>(r.FilesJson, Json) ?? [];
            var sha1s = files.Select(f => f.Hashes?.GetValueOrDefault("sha1")).OfType<string>().Select(s => s.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
            return new AddOn(r.Id, r.GameId, r.ParentId, r.Platform, r.Kind, r.Version, ids.Where(i => !own.Contains(i)).ToHashSet(StringComparer.Ordinal),
                ids.Where(own.Contains).ToHashSet(StringComparer.Ordinal), sha1s, r.Regions.Distinct().ToList());
        }).ToList();
        return new AddOnFiles(addOns);
    }

    /// <summary>
    /// The add-on a file is, by its largest content's SHA-1 and its name, on its platform if known; null when it's none.
    /// An update is only ever pinned with its version, as every version of it has one title ID.
    /// </summary>
    public AddOn? Match(string? sha1, string name, string? platform)
    {
        if (sha1 is not null && _bySha1.TryGetValue(sha1.ToLowerInvariant(), out var hashed) && (platform is null || hashed.Platform == platform))
            return hashed;
        var ids = AddOnNames.IdsIn(name);
        if (ids.Count == 0)
            return null;
        var versions = AddOnNames.VersionsIn(name);
        var found = ids.SelectMany(id => _byId.GetValueOrDefault(id) ?? []).Distinct().Where(a => platform is null || a.Platform == platform).ToList();
        // An update by its version; another add-on by an ID that's its own.
        return found.FirstOrDefault(a => a.Kind == CatalogueGameKind.Update && AddOnNames.Parse(a.Version) is { } v && versions.Any(n => AddOnNames.Same(n, v)))
               ?? found.FirstOrDefault(a => a.Kind != CatalogueGameKind.Update && a.Ids.Overlaps(ids));
    }
}
