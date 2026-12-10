using System.Globalization;
using System.Text.RegularExpressions;
using Romdex.Contracts.Plugins.Catalogue;

namespace Romdex.Core.Catalogue;

/// <summary>
/// What a file's name says of the update or DLC it is: the title IDs in it, such as a Switch title's
/// <c>[01007EF00011E800]</c> or a PlayStation content ID, and the versions, such as <c>[v786432]</c>, <c>(v1.02)</c>
/// or a PlayStation package's <c>A0111</c>. Those, with a catalogue's title IDs and versions for each add-on, tell
/// which one a file is, as its name alone can't: an update is named as its game is.
/// </summary>
public static partial class AddOnNames
{
    /// <summary>The kinds of game that are part of another rather than a game of their own, such as an update or a DLC.</summary>
    public static readonly CatalogueGameKind[] Kinds =
    [
        CatalogueGameKind.Dlc, CatalogueGameKind.Expansion, CatalogueGameKind.Pack, CatalogueGameKind.Episode, CatalogueGameKind.Season,
        CatalogueGameKind.Update, CatalogueGameKind.Mod,
    ];

    /// <summary>A title ID as Romdex compares them: its letters and digits, upper-cased.</summary>
    public static string Normal(string id) => CatalogueGames.NormalSerial(id);

    /// <summary>
    /// The title IDs a name has, normalized: 16 hex digits (Switch, 3DS, Wii U), a PlayStation content ID, and a
    /// PlayStation title ID, such as <c>BLUS30443</c> or <c>PCSE00001</c>.
    /// </summary>
    public static IReadOnlySet<string> IdsIn(string name)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in ContentId().Matches(name))
        {
            ids.Add(Normal(m.Value));
            ids.Add(m.Groups[1].Value.ToUpperInvariant());
        }
        foreach (Match m in HexId().Matches(name))
            ids.Add(m.Value.ToUpperInvariant());
        foreach (Match m in PlayStationId().Matches(name))
            ids.Add(Normal(m.Value));
        return ids;
    }

    /// <summary>The versions a name has, each as its numbers: <c>[v786432]</c> is 786432, <c>(v1.02)</c> and <c>A0102</c> are 1.2.</summary>
    public static IReadOnlyList<int[]> VersionsIn(string name)
    {
        var versions = new List<int[]>();
        foreach (Match m in VersionTag().Matches(name))
            if (Parse(m.Groups[1].Value) is { } v)
                versions.Add(v);
        // A PlayStation package's app version, as in BLUS30443-A0111-V0100.
        foreach (Match m in AppVersion().Matches(name))
            versions.Add([int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)]);
        return versions;
    }

    /// <summary>A catalogue's version, such as <c>v786432</c> or <c>01.11</c>, as its numbers; null when it has none.</summary>
    public static int[]? Parse(string? version)
    {
        if (version is null)
            return null;
        var text = version.Trim().TrimStart('v', 'V');
        var parts = text.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return null;
        var numbers = new int[parts.Length];
        for (var i = 0; i < parts.Length; i++)
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i]))
                return null;
        return numbers;
    }

    /// <summary>Whether two versions are one: 1.2 is 1.02 is 1.2.0.</summary>
    public static bool Same(int[] a, int[] b)
    {
        var length = Math.Max(a.Length, b.Length);
        for (var i = 0; i < length; i++)
            if ((i < a.Length ? a[i] : 0) != (i < b.Length ? b[i] : 0))
                return false;
        return true;
    }

    /// <summary>Which of two versions is later; versions that can't be read come before those that can.</summary>
    public static int Compare(string? a, string? b)
    {
        var (x, y) = (Parse(a), Parse(b));
        if (x is null || y is null)
            return (x is null ? 0 : 1) - (y is null ? 0 : 1);
        for (var i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            var c = (i < x.Length ? x[i] : 0).CompareTo(i < y.Length ? y[i] : 0);
            if (c != 0)
                return c;
        }
        return 0;
    }

    /// <summary>Whether a name says it's this version.</summary>
    public static bool Says(string name, string? version) => Parse(version) is { } v && VersionsIn(name).Any(n => Same(n, v));

    [GeneratedRegex(@"(?<![0-9A-Fa-f])[0-9A-Fa-f]{16}(?![0-9A-Fa-f])")]
    private static partial Regex HexId();

    [GeneratedRegex(@"(?<![A-Za-z0-9])[A-Z]{2}[0-9]{4}-([A-Z]{4}[0-9]{5})_[0-9]{2}-[A-Z0-9]{16}", RegexOptions.IgnoreCase)]
    private static partial Regex ContentId();

    [GeneratedRegex(@"(?<![A-Za-z0-9])[A-Z]{4}-?[0-9]{5}(?![0-9])", RegexOptions.IgnoreCase)]
    private static partial Regex PlayStationId();

    [GeneratedRegex(@"(?<![A-Za-z0-9])(?:v|ver\.?\s?|version\s|update\s)([0-9]+(?:\.[0-9]+)*)(?![0-9])", RegexOptions.IgnoreCase)]
    private static partial Regex VersionTag();

    [GeneratedRegex(@"(?<![A-Za-z0-9])A([0-9]{2})([0-9]{2})(?![0-9])")]
    private static partial Regex AppVersion();
}
