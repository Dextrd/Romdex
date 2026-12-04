using System.Globalization;
using System.Text;

namespace Romdex.Core.Catalogue;

/// <summary>Names of games compared: two are the same game's when their keys are.</summary>
public static class Games
{
    /// <summary>
    /// The key names are the same on: lowercased, without accents or anything but letters and digits, with a leading
    /// "The" dropped and "&amp;" read as "and", so <c>Sonic &amp; Knuckles</c> is <c>Sonic and Knuckles</c>.
    /// </summary>
    public static string Key(string name)
    {
        var key = new StringBuilder(name.Length);
        foreach (var c in name.Replace("&", " and ").Normalize(NormalizationForm.FormD))
            if (char.IsLetterOrDigit(c))
                key.Append(char.ToLowerInvariant(c));
            else if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                key.Append(' ');
        var words = key.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Concat(words.Length > 1 && words[0] == "the" ? words[1..] : words);
    }
}
