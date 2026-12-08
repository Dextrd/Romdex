using Romdex.Client;
using Romdex.Contracts.Plugins.Catalogue;
using Romdex.Core.Library;

namespace Romdex.Core.Catalogue;

/// <summary>
/// A game's ROMs on a platform, as its page lists them. Each region the catalogue says it came out in is a ROM, until a
/// verifier's dump of that region takes its place, such as <c>(USA)</c> for North America; a dump of several regions,
/// or of the World, takes the place of each. A dump of a region the catalogue doesn't list is a ROM of its own. Of a
/// dump's revisions, only the latest is listed at first, the others with demos, betas, prototypes and the like shown
/// only when asked for. Your copies are listed under the dump their hashes are, else the catalogue's region they're of,
/// else on their own; and what you have comes first.
/// </summary>
public static class GameRoms
{
    /// <param name="name">The game's name, which a region no dump takes the place of is called by, with the region.</param>
    /// <param name="releases">Where and when it came out on the platform, as the catalogue says.</param>
    /// <param name="dumps">The verifiers' dumps of it, the ones the platform's tiers want first: its updates and DLC aren't listed.</param>
    /// <param name="copies">Your files of it.</param>
    /// <param name="prefs">The platform's region preferences, to put the regions you want first.</param>
    public static IReadOnlyList<GameRom> Of(string name, IReadOnlyList<CatalogueGameRelease> releases, IReadOnlyList<DumpInfo> dumps,
        IReadOnlyList<GameCopy> copies, SystemPreferences? prefs)
    {
        var games = dumps.Where(d => !d.Kinds.Contains(DumpKind.Update) && !d.Kinds.Contains(DumpKind.Dlc)).ToList();
        // The newest of each dump's revisions, of the game itself rather than a demo or prototype of it, is listed at first.
        var latest = games
            .Where(d => !d.Kinds.Any(Aside.Contains))
            .GroupBy(d => (Release: Without(d), Regions: string.Join(',', d.Regions), Languages: string.Join(',', d.Languages), d.Disc))
            .Select(g => g.OrderByDescending(d => DumpNames.Parse(d.Name).Revision, StringComparer.Ordinal).First().Id)
            .ToHashSet();

        var rows = new List<Row>();
        foreach (var dump in games)
            rows.Add(new Row(dump.Name, Coarse(dump.Regions), dump.Regions, dump, !latest.Contains(dump.Id)));

        // Each region the catalogue has that no dump listed at first is of, by the game's name.
        var covered = rows.Where(r => !r.Earlier).SelectMany(r => r.Regions).ToHashSet(StringComparer.Ordinal);
        var everywhere = covered.Contains(CatalogueRegions.Worldwide);
        var regions = releases.Select(r => r.Region).OfType<string>().Distinct(StringComparer.Ordinal).OrderBy(Place).ThenBy(r => r, StringComparer.Ordinal);
        foreach (var region in regions)
        {
            if (everywhere || covered.Contains(region) || region == CatalogueRegions.Worldwide && covered.Count > 0)
                continue;
            var dat = LibraryEditions.DatRegion(region);
            rows.Add(new Row($"{name} ({dat})", [region], [dat], null, false) { Catalogue = true });
        }

        // Your copies under the dump their hashes are, else the region they're of where no dump is, else on their own.
        foreach (var copy in copies)
        {
            var row = rows.FirstOrDefault(r => r.Dump?.Files.Any(f => f.Library.Any(p => p.FileId == copy.FileId)) == true)
                ?? (copy.Check == "Contradicted" ? null : rows.FirstOrDefault(r => r.Catalogue && copy.Regions.Count > 0
                    && copy.Regions.All(r.Regions.Contains)));
            if (row is null)
                rows.Add(row = new Row(FileName(copy.Path), copy.Regions, copy.DatRegions.Count > 0 ? copy.DatRegions : copy.Regions.Select(LibraryEditions.DatRegion).ToList(),
                    null, false));
            row.Copies.Add(copy);
        }

        var dates = releases.Where(r => r.Region is not null && r.Date is not null).ToList();
        string? Released(IReadOnlyList<string> of) =>
            dates.Where(d => of.Contains(d.Region!) || of.Contains(CatalogueRegions.Worldwide)).Select(d => d.Date!).Order(StringComparer.Ordinal).FirstOrDefault();
        var order = games.Select(d => d.Id).ToList();
        return rows
            .Select(r => (Row: r, Owned: r.Copies.Count > 0 || r.Dump is { Status: DumpStatus.Good }))
            .OrderByDescending(r => r.Owned)
            .ThenBy(r => r.Row.Earlier && !r.Owned)
            .ThenBy(r => prefs?.RankOf(r.Row.DatRegions) ?? 0)
            .ThenBy(r => r.Row.Dump is { } d ? order.IndexOf(d.Id) : int.MaxValue)
            .ThenBy(r => r.Row.Regions.Select(Place).DefaultIfEmpty(int.MaxValue).Min())
            .ThenBy(r => r.Row.Name, StringComparer.OrdinalIgnoreCase)
            .Select(r => new GameRom(r.Row.Name, r.Row.Regions, r.Row.DatRegions, Released(r.Row.Regions), r.Row.Dump, r.Row.Copies, r.Owned, r.Row.Earlier && !r.Owned,
                r.Row.Dump is not null ? GameRomKind.Dump : r.Row.Catalogue ? GameRomKind.Region : GameRomKind.Copy))
            .ToList();
    }

    // Where a catalogue region comes among the others, the commonest first.
    private static int Place(string region) => CatalogueRegions.All.ToList().IndexOf(region) is var i and >= 0 ? i : CatalogueRegions.All.Count;

    // What a dump is beside the game itself: shown only when asked for. Unlicensed, aftermarket and homebrew games are
    // games all the same.
    private static readonly HashSet<DumpKind> Aside =
        [DumpKind.Demo, DumpKind.Beta, DumpKind.Proto, DumpKind.Pirate, DumpKind.Program, DumpKind.Debug, DumpKind.Bad, DumpKind.Alternate];

    // A dump's name without its revision, so each revision of one release shares it.
    private static string Without(DumpInfo dump)
    {
        var parsed = DumpNames.Parse(dump.Name);
        return $"{parsed.Title}|{parsed.Disc}";
    }

    private static List<string> Coarse(IReadOnlyList<string> datRegions) =>
        datRegions.Select(LibraryIdentifier.CatalogueRegion).OfType<string>().Distinct(StringComparer.Ordinal).ToList();

    private static string FileName(string path)
    {
        var name = path.Replace('\\', '/').Split('/')[^1];
        return name.LastIndexOf('.') is var dot and > 0 ? name[..dot] : name;
    }

    private sealed record Row(string Name, IReadOnlyList<string> Regions, IReadOnlyList<string> DatRegions, DumpInfo? Dump, bool Earlier)
    {
        public List<GameCopy> Copies { get; } = [];

        /// <summary>One of the catalogue's regions no dump took the place of.</summary>
        public bool Catalogue { get; init; }
    }
}
