using RecursiveAI.OneEcma.Intl.Calendars;
using RecursiveAI.OneEcma.Intl.Data;

namespace RecursiveAI.OneEcma.Intl;

/// <summary>
/// The CLDR date data of one calendar for one locale: the calendar's own sections (<c>cal-buddhist</c> and so on) first, then its base
/// calendar's, then Gregorian, which every calendar falls back to for weekday names, day periods and time patterns. Lookups walk that chain
/// leaf by leaf (UTS #35, Calendar Data).
/// </summary>
internal sealed class CalendarData
{
    private readonly DataTree _data;
    private readonly string[] _chain;

    private CalendarData(DataTree data, string calendarId)
    {
        _data = data;
        CalendarId = calendarId;
        _chain = calendarId switch
        {
            "gregory" => ["gregorian"],
            "iso8601" => ["cal-iso8601", "gregorian"],
            "ethioaa" => ["cal-ethiopic-amete-alem", "cal-ethiopic", "gregorian"],
            "islamic-civil" or "islamic-tbla" or "islamic-umalqura" => ["cal-" + calendarId, "cal-islamic", "gregorian"],
            _ => ["cal-" + calendarId, "gregorian"],
        };
    }

    /// <summary>The canonical BCP 47 calendar type.</summary>
    internal string CalendarId { get; }

    /// <summary>True for the Gregorian calendar, whose data needs no chain.</summary>
    internal bool IsGregorian => CalendarId == "gregory";

    internal static CalendarData For(DataTree data, string calendarId) => new(data, calendarId);

    /// <summary>The string at a path inside the calendar section, or null when none of the chain has it.</summary>
    internal string? GetString(params ReadOnlySpan<string> path)
    {
        string[] full = new string[path.Length + 1];
        path.CopyTo(full.AsSpan(1));
        foreach (string key in _chain)
        {
            full[0] = key;
            if (_data.GetString(full) is { } s)
            {
                return s;
            }
        }

        return null;
    }

    /// <summary>The union of the keys of the object at a path across the chain, sorted.</summary>
    internal string[] GetKeys(params ReadOnlySpan<string> path)
    {
        string[] full = new string[path.Length + 1];
        path.CopyTo(full.AsSpan(1));
        var keys = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string key in _chain)
        {
            full[0] = key;
            foreach (string k in _data.GetKeys(full))
            {
                keys.Add(k);
            }
        }

        return [.. keys];
    }

    /// <summary>The keys of the object at a path in the first calendar of the chain that has any, so a calendar with its own list of
    /// patterns is not mixed with the Gregorian ones (UTS #35: a calendar's available formats stand alone).</summary>
    internal string[] GetOwnKeys(params ReadOnlySpan<string> path)
    {
        string[] full = new string[path.Length + 1];
        path.CopyTo(full.AsSpan(1));
        foreach (string key in _chain)
        {
            full[0] = key;
            string[] keys = _data.GetKeys(full);
            if (keys.Length > 0)
            {
                return keys;
            }
        }

        return [];
    }

    /// <summary>The same path in the Gregorian section (names that every calendar shares).</summary>
    internal string? GetGregorianString(params ReadOnlySpan<string> path)
    {
        string[] full = new string[path.Length + 1];
        path.CopyTo(full.AsSpan(1));
        full[0] = "gregorian";
        return _data.GetString(full);
    }
}

/// <summary>The default calendar of a locale: the first of CLDR's regional preference list that the engine supports.</summary>
internal static class CalendarPreference
{
    /// <summary>The canonical calendar type to use when neither the tag nor the options name one.</summary>
    internal static string DefaultFor(string locale)
    {
        string? region = null;
        if (LocaleId.Parse(locale) is { } id)
        {
            region = id.Region ?? id.Clone().Maximize().Region;
        }

        DataTree sup = CldrData.Supplemental;
        foreach (string key in new[] { region ?? "001", "001" })
        {
            string[]? list = sup.GetStringArray("calendarPreferenceData", key);
            if (list is null)
            {
                continue;
            }

            foreach (string name in list)
            {
                string bcp = name == "gregorian" ? "gregory" : name;
                if (CalendarSystem.Find(bcp) is { } c)
                {
                    return c.Id;
                }
            }
        }

        return "gregory";
    }

    /// <summary>All supported calendar types with the locale's default first (ECMA-402 ResolveLocale takes the first as the default).</summary>
    internal static string[] ValuesFor(string locale)
    {
        string def = DefaultFor(locale);
        var all = new List<string> { def };
        all.AddRange(CalendarSystem.Ids.Where(c => c != def));
        return [.. all];
    }
}
