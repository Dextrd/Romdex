using System.Text.RegularExpressions;
using Romdex.Contracts.Plugins.Index;

namespace Romdex.Plugins.DatFolder;

/// <summary>
/// Copier headers in DATs. Romdex reads past a ROM's header to match it, which takes a DAT's checksums of the game
/// without one: against a headered DAT, only a ROM with the very header the DAT gave it matches, and most ROMs' headers
/// aren't byte for byte No-Intro's. So where a DAT lists a game both ways, as libretro's do, the headerless entry is
/// taken, under the headered file's name; and a DAT of headered entries alone can be left out.
/// </summary>
public static partial class Headers
{
    /// <summary>The headers Romdex reads past, by the extension of the file that has one: how many bytes it adds.</summary>
    public static readonly IReadOnlyDictionary<string, int> Sizes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
    {
        [".nes"] = 16,
        [".a78"] = 128,
        [".lnx"] = 64,
    };

    /// <summary>What the version of a DAT whose headerless entries were taken ends with, so it's imported again once.</summary>
    public const string Mark = "(headerless)";

    /// <summary>What libretro names a headerless NES ROM, which No-Intro names <c>.nes</c>.</summary>
    private const string Unheadered = ".unh";

    /// <summary>
    /// Whether a DAT may have headered entries, by its name: the systems with headers Romdex reads past, and DATs No-Intro
    /// names headered. Only these are read through to look, so listing other systems stays quick.
    /// </summary>
    public static bool MayHave(string datName) => Systems().IsMatch(datName);

    [GeneratedRegex(@"Nintendo Entertainment System|Family Computer(?! Disk)|\b7800\b|\bLynx\b|\(Headered\)", RegexOptions.IgnoreCase)]
    private static partial Regex Systems();

    [GeneratedRegex(@"\(Headered\)", RegexOptions.IgnoreCase)]
    private static partial Regex NamedHeadered();

    /// <summary>A DAT's dumps with the headerless entries taken, whether any were, and whether it's headered still.</summary>
    public sealed record Result(IReadOnlyList<IndexDump> Dumps, bool Taken, bool Headered);

    /// <summary>
    /// Takes the headerless entry of each game listed both ways: one under the same name whose files have the same
    /// names but for their extension, each the header's size smaller than the headered one's. It takes the headered
    /// entry's place and its files' names, as emulators and Romdex's library know them. libretro's <c>.unh</c> files
    /// with no headered twin are named <c>.nes</c>, as No-Intro names headerless ROMs.
    /// </summary>
    public static Result Prefer(string datName, IReadOnlyList<IndexDump> dumps)
    {
        var byName = dumps.GroupBy(d => d.Name, StringComparer.Ordinal).Where(g => g.Count() > 1)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var twinOf = new Dictionary<IndexDump, IndexDump>(ReferenceEqualityComparer.Instance);
        var used = new HashSet<IndexDump>(ReferenceEqualityComparer.Instance);
        foreach (var dump in dumps.Where(d => byName.ContainsKey(d.Name) && d.Files.Count > 0 && d.Files.All(f => Sizes.ContainsKey(Path.GetExtension(f.Name)))))
            if (byName[dump.Name].FirstOrDefault(other => !used.Contains(other) && !ReferenceEquals(other, dump) && IsTwin(dump, other)) is { } bare)
            {
                twinOf[dump] = bare;
                used.Add(bare);
            }

        var result = new List<IndexDump>(dumps.Count);
        var renamed = false;
        foreach (var dump in dumps)
        {
            if (used.Contains(dump))
                continue;
            if (twinOf.TryGetValue(dump, out var bare))
                result.Add(bare with { Files = [.. Ordered(bare).Zip(Ordered(dump), (b, h) => b with { Name = h.Name })] });
            else if (dump.Files.Count > 0 && dump.Files.All(f => Path.GetExtension(f.Name).Equals(Unheadered, StringComparison.OrdinalIgnoreCase)))
            {
                result.Add(dump with { Files = [.. dump.Files.Select(f => f with { Name = Path.ChangeExtension(f.Name, ".nes") })] });
                renamed = true;
            }
            else
                result.Add(dump);
        }
        return new Result(result, twinOf.Count > 0 || renamed, NamedHeadered().IsMatch(datName) || MostlyHeadered(result));
    }

    // Files paired by their names without their extension.
    private static IEnumerable<IndexDumpFile> Ordered(IndexDump dump) =>
        dump.Files.OrderBy(f => Path.GetFileNameWithoutExtension(f.Name), StringComparer.Ordinal);

    private static bool IsTwin(IndexDump headered, IndexDump bare) =>
        bare.Files.Count == headered.Files.Count
        && bare.Files.All(f => !Sizes.ContainsKey(Path.GetExtension(f.Name)))
        && Ordered(headered).Zip(Ordered(bare)).All(p =>
            Path.GetFileNameWithoutExtension(p.First.Name) == Path.GetFileNameWithoutExtension(p.Second.Name)
            && p.First.Size == p.Second.Size + Sizes[Path.GetExtension(p.First.Name)]);

    // Most of its files that can have a header are a header's size over a whole kilobyte, as a headered ROM is.
    private static bool MostlyHeadered(IReadOnlyList<IndexDump> dumps)
    {
        var (can, have) = (0, 0);
        foreach (var file in dumps.SelectMany(d => d.Files))
            if (Sizes.TryGetValue(Path.GetExtension(file.Name), out var header))
            {
                can++;
                if (file.Size % 1024 == header)
                    have++;
            }
        return can > 0 && have * 2 > can;
    }
}
