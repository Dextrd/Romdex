using System.Text.Json;
using System.Text.RegularExpressions;
using Romdex.Contracts.Plugins.Catalogue;

namespace Romdex.Core.Catalogue;

/// <summary>
/// A game's names, its own and its others, and whether a name is one of them: the same but for case, accents and
/// punctuation (as <see cref="Games.Key"/> compares), or the same words in another order, as IGDB's <c>Super Mario
/// World: Super Mario Advance 2</c> is a file's <c>Super Mario Advance 2 - Super Mario World</c>. What a file's name is
/// matched by, and what a DAT's title is laid beside a game by.
/// </summary>
public sealed partial class GameNames
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly HashSet<string> _keys = new(StringComparer.Ordinal);
    private readonly HashSet<string> _words = new(StringComparer.Ordinal);

    public GameNames(string name, IEnumerable<string>? others = null)
    {
        foreach (var each in new[] { name }.Concat(others ?? []))
        {
            if (Games.Key(each) is { Length: > 0 } key)
                _keys.Add(key);
            if (Words(each) is { Length: > 0 } words)
                _words.Add(words);
        }
    }

    public static GameNames Of(CatalogueGame game) => new(game.Name, game.OtherNames?.Select(n => n.Name));

    /// <summary>From a kept game's name and its other names, as JSON: a list of the contract's <c>CatalogueName</c>.</summary>
    public static GameNames Of(string name, string otherNamesJson)
    {
        try
        {
            return new GameNames(name, JsonSerializer.Deserialize<List<CatalogueName>>(otherNamesJson, Json)?.Select(n => n.Name));
        }
        catch (JsonException)
        {
            return new GameNames(name);
        }
    }

    /// <summary>A kept game's other names, from their JSON, as they're written.</summary>
    public static IReadOnlyList<string> OtherNames(string otherNamesJson)
    {
        try
        {
            return JsonSerializer.Deserialize<List<CatalogueName>>(otherNamesJson, Json)?.Select(n => n.Name).ToList() ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>Its names as <see cref="Games.Key"/> has them.</summary>
    public IReadOnlySet<string> Keys => _keys;

    /// <summary>Its names as <see cref="Words"/> has them.</summary>
    public IReadOnlySet<string> WordSets => _words;

    /// <summary>Whether the name is one of the game's by its words, whatever their order or punctuation, but not their spaces: Club House isn't Clubhouse.</summary>
    public bool MatchesWords(string name) => _words.Contains(Words(name));

    /// <summary>Whether the name is one of the game's.</summary>
    public bool Matches(string name) => _keys.Contains(Games.Key(name)) || _words.Contains(Words(name));

    /// <summary>A name's words, sorted, each as <see cref="Games.Key"/> has it; a leading "The" dropped.</summary>
    public static string Words(string name)
    {
        var words = WordSplit().Split(name.Replace("&", " and ")).Select(Games.Key).Where(w => w.Length > 0).ToList();
        if (words.Count > 1 && words[0] == "the")
            words.RemoveAt(0);
        return string.Join(' ', words.Order(StringComparer.Ordinal));
    }

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex WordSplit();
}
