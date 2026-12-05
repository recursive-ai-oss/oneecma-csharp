using System.Text;

namespace RecursiveAI.OneEcma.Intl;

/// <summary>
/// The numbering systems that map the digits 0-9 one to one (ECMA-402 table "Numbering systems with simple digit mappings"),
/// from CLDR. Other symbols and all patterns come from the Latin set, except where CLDR gives a system symbols of its own.
/// </summary>
internal static class NumberingSystems
{
    private static readonly Dictionary<string, string[]> DigitsByName = BuildDigits();

    private static readonly Dictionary<string, string[]> SymbolsByName = NumberingSystemData.Symbols.ToDictionary(s => s.Name, s => s.Symbols, StringComparer.Ordinal);

    /// <summary>Every supported numbering system identifier, in ascending code unit order.</summary>
    internal static readonly string[] Names = [.. NumberingSystemData.Systems.Select(s => s.Name)];

    /// <summary>The identifiers with the default, <c>latn</c>, first: the order a locale resolver takes the default from.</summary>
    internal static readonly string[] ResolveOrder = ["latn", .. Names.Where(n => n != "latn")];

    private static Dictionary<string, string[]> BuildDigits()
    {
        var map = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach ((string name, string digits) in NumberingSystemData.Systems)
        {
            var list = new string[10];
            int at = 0;
            for (int i = 0; i < 10; i++)
            {
                int len = char.IsHighSurrogate(digits[at]) ? 2 : 1;
                list[i] = digits.Substring(at, len);
                at += len;
            }

            map[name] = list;
        }

        return map;
    }

    /// <summary>True when <paramref name="name"/> is a supported numbering system.</summary>
    internal static bool IsSupported(string name) => DigitsByName.ContainsKey(name);

    /// <summary>Rewrites the ASCII digits of <paramref name="text"/> in the digits of <paramref name="system"/>.</summary>
    internal static string MapDigits(string text, string system)
    {
        if (system == "latn" || !DigitsByName.TryGetValue(system, out string[]? digits))
        {
            return text;
        }

        StringBuilder? sb = null;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c is >= '0' and <= '9')
            {
                sb ??= new StringBuilder(text.Length + 4).Append(text, 0, i);
                sb.Append(digits[c - '0']);
            }
            else
            {
                sb?.Append(c);
            }
        }

        return sb?.ToString() ?? text;
    }

    /// <summary>
    /// The symbols CLDR defines for <paramref name="system"/> when they differ from the Latin ones, in the order decimal, group,
    /// percent sign, plus sign, minus sign, approximately sign, exponent separator, per mille, infinity, NaN; otherwise null.
    /// </summary>
    internal static string[]? SymbolsOf(string system) => SymbolsByName.GetValueOrDefault(system);
}
