using System.Text;
using RecursiveAI.OneEcma.Intl.Data;

namespace RecursiveAI.OneEcma.Intl;

/// <summary>
/// The numbering systems of CLDR (supplemental numberingSystems) and the per-locale defaults. Only numeric
/// systems (a fixed ten-digit run, ECMA-402 8.2.4 "numeric") are supported; algorithmic ones such as
/// <c>roman</c> have no digit string and are left out, as ECMA-402 lets an implementation do.
/// </summary>
internal static class NumberingSystems
{
    private static string[]? s_numeric;

    /// <summary>The supported numbering systems, ascending by code unit.</summary>
    internal static string[] Supported
    {
        get
        {
            if (s_numeric is not null)
            {
                return s_numeric;
            }

            DataTree sup = CldrData.Supplemental;
            var list = new List<string>();
            foreach (string id in sup.GetKeys("numberingSystems"))
            {
                if (sup.GetString("numberingSystems", id, "_type") == "numeric" && sup.GetString("numberingSystems", id, "_digits") is { Length: > 0 })
                {
                    list.Add(id);
                }
            }

            list.Sort(StringComparer.Ordinal);
            return s_numeric = [.. list];
        }
    }

    /// <summary>The ten digits of a numeric numbering system as code points, or null when the system is unknown or algorithmic.</summary>
    internal static int[]? DigitsOf(string nu)
    {
        string? digits = CldrData.Supplemental.GetString("numberingSystems", nu, "_digits");
        if (digits is null || CldrData.Supplemental.GetString("numberingSystems", nu, "_type") != "numeric")
        {
            return null;
        }

        var result = new List<int>(10);
        foreach (Rune r in digits.EnumerateRunes())
        {
            result.Add(r.Value);
        }

        return result.Count == 10 ? [.. result] : null;
    }

    /// <summary>The numbering system a locale uses unless asked otherwise (<c>numbers.defaultNumberingSystem</c>), <c>latn</c> when the data has none.</summary>
    internal static string DefaultFor(DataTree data)
    {
        string? def = data.GetString("numbers", "defaultNumberingSystem");
        return def is not null && DigitsOf(def) is not null ? def : "latn";
    }

    /// <summary>ECMA-402 [[LocaleData]].[[nu]]: the locale's default first, then every other supported system.</summary>
    internal static string[] KeyValues(string dataLocale)
    {
        string def = DefaultFor(CldrData.GetLocale(dataLocale));
        var list = new List<string>(Supported.Length) { def };
        list.AddRange(Supported.Where(s => s != def));
        return [.. list];
    }

    /// <summary>
    /// The suffix of the CLDR number data keys (<c>-numberSystem-arab</c>) to read for one section (<c>symbols</c>,
    /// <c>decimalFormats</c>, ...) and numbering system: the system's own when the locale or one of its parents has that section
    /// for it, otherwise <c>latn</c>'s. So a locale without data for a system formats with its own Latin patterns and the root's
    /// symbols for the system (UTS #35 Numbering Systems), only the digits change.
    /// </summary>
    internal static string DataSuffix(DataTree data, string section, string nu) =>
        data.KindOf("numbers", section + "-numberSystem-" + nu) == TreeKind.Object ? "-numberSystem-" + nu : "-numberSystem-latn";

    /// <summary>Replaces the ASCII digits of <paramref name="text"/> with the digits of <paramref name="nu"/>; other characters stay.</summary>
    internal static string Map(string text, string nu)
    {
        if (nu == "latn")
        {
            return text;
        }

        int[]? digits = DigitsOf(nu);
        if (digits is null)
        {
            return text;
        }

        var sb = new System.Text.StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (c is >= '0' and <= '9')
            {
                sb.Append(char.ConvertFromUtf32(digits[c - '0']));
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }
}
