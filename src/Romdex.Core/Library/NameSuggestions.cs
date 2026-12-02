using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Romdex.Client;
using Romdex.Core.Data;

namespace Romdex.Core.Library;

/// <summary>
/// What a file that matches nothing likely is, by its name, as Melodex suggests a song for a file it can't match: the
/// catalogue's dump named most like it, word for word, so punctuation, the order of tags and a revision's letter for
/// its number (Rev A for Rev 1) don't count against it. A dump whose files have the file's extension, such as .nes,
/// comes before one of another system's. The words of every dump's name are kept, and read again when the catalogue
/// changes.
/// </summary>
public sealed partial class NameSuggestions
{
    /// <summary>How alike a name must be to be suggested at all, from 0 to 1.</summary>
    public const double Least = 0.45;

    // A dump of another system's kind of file counts for this much less.
    private const double OtherKind = 0.85;

    // Words that don't say which game it is, so candidates are found by the others.
    private static readonly HashSet<string> Tags = new(StringComparer.Ordinal)
    {
        "usa", "europe", "japan", "world", "asia", "korea", "china", "brazil", "australia", "france", "germany", "spain", "italy", "uk",
        "en", "fr", "de", "es", "it", "ja", "nl", "pt", "sv", "rev", "v1", "beta", "proto", "demo", "the", "a", "of", "and", "disc", "track",
    };

    private sealed record Entry(Guid Id, string Name, string Regions, Guid TitleId, HashSet<string> Words, HashSet<string> Kinds);

    private sealed record Index(string Stamp, List<Entry> Entries, Dictionary<string, List<int>> ByWord);

    private Index? _index;
    private readonly SemaphoreSlim _building = new(1, 1);

    /// <summary>The dump each file name is most likely, with how alike from 0 to 1; names nothing is alike enough to aren't in it.</summary>
    public async Task<IReadOnlyDictionary<string, (DumpRef Dump, double Score)>> SuggestAsync(RomdexDbContext db, IEnumerable<string> fileNames,
        CancellationToken ct)
    {
        var names = fileNames.Distinct(StringComparer.Ordinal).ToList();
        var found = new Dictionary<string, (DumpRef, double)>(StringComparer.Ordinal);
        if (names.Count == 0)
            return found;
        var index = await IndexAsync(db, ct);
        foreach (var name in names)
            if (Best(index, name) is { } best)
                found[name] = best;
        return found;
    }

    private static (DumpRef, double)? Best(Index index, string fileName)
    {
        var words = Words(Path.GetFileNameWithoutExtension(fileName));
        if (words.Count == 0)
            return null;
        var kind = Path.GetExtension(fileName).ToLowerInvariant();
        // Candidates share the file's rarest words that name the game.
        var keys = words.Where(w => !Tags.Contains(w)).ToList() is { Count: > 0 } named ? named : [.. words];
        var lists = keys.Select(k => index.ByWord.GetValueOrDefault(k)).OfType<List<int>>().OrderBy(l => l.Count).Take(2).ToList();
        if (lists.Count == 0)
            return null;
        Entry? best = null;
        var bestScore = 0.0;
        foreach (var at in lists.SelectMany(l => l).Distinct())
        {
            var entry = index.Entries[at];
            var score = (double)words.Intersect(entry.Words).Count() / words.Union(entry.Words).Count();
            if (kind.Length > 0 && entry.Kinds.Count > 0 && !entry.Kinds.Contains(kind))
                score *= OtherKind;
            if (score > bestScore || score == bestScore && best is not null && string.CompareOrdinal(entry.Name, best.Name) < 0)
                (best, bestScore) = (entry, score);
        }
        return best is null || bestScore < Least
            ? null
            : (new DumpRef(best.Id, best.Name, best.Regions.Length == 0 ? [] : best.Regions.Split(','), best.TitleId), Math.Round(bestScore, 3));
    }

    // The words of every dump's name, built again when a catalogue update has changed the dumps.
    private async Task<Index> IndexAsync(RomdexDbContext db, CancellationToken ct)
    {
        var stamp = $"{await db.Dumps.CountAsync(ct)}:{await db.Systems.MaxAsync(s => (DateTime?)s.ImportedAt, ct)}";
        if (_index is { } current && current.Stamp == stamp)
            return current;
        await _building.WaitAsync(ct);
        try
        {
            if (_index is { } built && built.Stamp == stamp)
                return built;
            var dumps = await db.Dumps.AsNoTracking().Select(d => new { d.Id, d.Name, d.Regions, d.TitleId }).ToListAsync(ct);
            var kinds = (await db.DumpFiles.AsNoTracking().Select(f => new { f.DumpId, f.Name }).ToListAsync(ct))
                .GroupBy(f => f.DumpId)
                .ToDictionary(g => g.Key, g => g.Select(f => Path.GetExtension(f.Name).ToLowerInvariant()).Where(e => e.Length > 0).ToHashSet(StringComparer.Ordinal));
            var entries = dumps.Select(d => new Entry(d.Id, d.Name, d.Regions, d.TitleId, Words(d.Name), kinds.GetValueOrDefault(d.Id) ?? [])).ToList();
            var byWord = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            for (var i = 0; i < entries.Count; i++)
                foreach (var word in entries[i].Words)
                {
                    if (!byWord.TryGetValue(word, out var list))
                        byWord[word] = list = [];
                    list.Add(i);
                }
            return _index = new Index(stamp, entries, byWord);
        }
        finally
        {
            _building.Release();
        }
    }

    /// <summary>A name's words, in lower case, with a revision's letter as its number: Rev A is Rev 1.</summary>
    public static HashSet<string> Words(string name) =>
        [.. Word().Matches(Revision().Replace(name.ToLowerInvariant(), m => $"rev {m.Groups[1].Value[0] - 'a' + 1}")).Select(m => m.Value)];

    [GeneratedRegex(@"[a-z0-9]+")]
    private static partial Regex Word();

    [GeneratedRegex(@"\brev[\s_-]*([a-z])\b")]
    private static partial Regex Revision();
}
