namespace Romdex.Web;

/// <summary>The catalogue's regions, such as <c>north-america</c>, as people write them.</summary>
public static class Regions
{
    private static readonly Dictionary<string, (string Name, string Short)> Known = new(StringComparer.Ordinal)
    {
        ["worldwide"] = ("Worldwide", "World"),
        ["north-america"] = ("North America", "NA"),
        ["europe"] = ("Europe", "EU"),
        ["japan"] = ("Japan", "JP"),
        ["asia"] = ("Asia", "Asia"),
        ["australia"] = ("Australia", "AU"),
        ["new-zealand"] = ("New Zealand", "NZ"),
        ["korea"] = ("Korea", "KR"),
        ["china"] = ("China", "CN"),
        ["brazil"] = ("Brazil", "BR"),
    };

    /// <summary>A region's name, such as North America; a DAT's region, such as France, as it is.</summary>
    public static string Name(string region) =>
        Known.TryGetValue(region, out var known) ? known.Name : region.Length == 0 ? region : char.ToUpperInvariant(region[0]) + region[1..];

    /// <summary>Regions by name, such as <c>North America, Europe</c>.</summary>
    public static string Long(IEnumerable<string> regions) => string.Join(", ", regions.Select(Name));

    /// <summary>Regions for short, as a tile has room for, such as <c>NA, EU</c>.</summary>
    public static string Short(IEnumerable<string> regions) =>
        string.Join(", ", regions.Select(r => Known.TryGetValue(r, out var known) ? known.Short : Name(r)));
}
