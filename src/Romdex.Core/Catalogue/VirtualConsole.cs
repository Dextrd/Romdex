using System.Text.RegularExpressions;

namespace Romdex.Core.Catalogue;

/// <summary>
/// Dumps of a game as another platform sells it, such as Mario Kart DS on the Wii U's Virtual Console: a DAT lists them
/// with the platform they were made for, tagged with the one they came out on, such as <c>(Wii U Virtual Console)</c>.
/// They're that platform's release of the game, so they're listed and linked there.
/// </summary>
public static partial class VirtualConsole
{
    // The tags that name where a dump came out, and the platform each is.
    private static readonly (Regex Tag, string Host)[] Tags =
    [
        (new Regex(@"^Wii U Virtual Console$", RegexOptions.IgnoreCase), "Wii U"),
        (new Regex(@"^Wii Virtual Console$", RegexOptions.IgnoreCase), "Wii"),
        (new Regex(@"^(New )?3DS Virtual Console$", RegexOptions.IgnoreCase), "3DS"),
        (new Regex(@"^(Nintendo )?Switch Online$", RegexOptions.IgnoreCase), "Switch"),
    ];

    // A plain (Virtual Console), on the platforms whose games were sold so on only one: the Wii's for the home
    // consoles, the 3DS's for the older handhelds, and the Wii U's for the Game Boy Advance's and the DS's, which only it sold.
    private static readonly Dictionary<string, string> Plain = new(StringComparer.Ordinal)
    {
        ["NES"] = "Wii", ["SNES"] = "Wii", ["N64"] = "Wii", ["MD"] = "Wii", ["SMS"] = "Wii", ["PCE"] = "Wii", ["PCECD"] = "Wii",
        ["GB"] = "3DS", ["GBC"] = "3DS", ["GG"] = "3DS",
        ["GBA"] = "Wii U", ["DS"] = "Wii U",
    };

    /// <summary>
    /// The platform a dump came out on, by its name's tags, when it's another than the one it was made for, such as
    /// <c>Wii U</c> for <c>Mario Kart DS (USA) (Wii U Virtual Console)</c> on the DS. Null for a dump of its own platform.
    /// </summary>
    public static string? HostOf(string dumpName, string? platform)
    {
        // A tag may be one of a list, such as (Virtual Console, Switch Online).
        foreach (var text in Bracket().Matches(dumpName).SelectMany(m => m.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries)))
        {
            foreach (var (pattern, host) in Tags)
                if (pattern.IsMatch(text))
                    return host == platform ? null : host;
            if (text.Equals("Virtual Console", StringComparison.OrdinalIgnoreCase) && platform is not null && Plain.TryGetValue(platform, out var plain))
                return plain;
        }
        return null;
    }

    /// <summary>Whether a platform sold other platforms' games, so its pages list those dumps.</summary>
    public static bool IsHost(string platform) => platform is "Wii" or "Wii U" or "3DS" or "Switch";

    [GeneratedRegex(@"\(([^()]*)\)")]
    private static partial Regex Bracket();
}
