using System.Xml.Linq;

namespace RecursiveAI.OneEcma.LocaleDataGen;

/// <summary>
/// Calendar data for the non-Gregorian calendars of ECMA-402. Each locale keeps, per calendar, only the sections date formatting reads
/// (month and era names, cyclic year names, date patterns and skeleton patterns). Weekday names, day periods and time patterns are
/// the Gregorian ones in every calendar, so those sections are left out. The locale blobs store each calendar as a delta from the
/// parent locale like all other data.
/// </summary>
internal static class Calendars
{
    /// <summary>(package, file, CLDR calendar name, the calendar its names fall back to when a leaf is missing).</summary>
    internal static readonly (string Pkg, string File, string Name, string[] Parents)[] Sources =
    [
        ("cldr-cal-buddhist-full", "ca-buddhist", "buddhist", []),
        ("cldr-cal-chinese-full", "ca-chinese", "chinese", []),
        ("cldr-cal-coptic-full", "ca-coptic", "coptic", []),
        ("cldr-cal-dangi-full", "ca-dangi", "dangi", []),
        ("cldr-cal-ethiopic-full", "ca-ethiopic", "ethiopic", []),
        ("cldr-cal-ethiopic-full", "ca-ethiopic-amete-alem", "ethiopic-amete-alem", ["ethiopic"]),
        ("cldr-cal-hebrew-full", "ca-hebrew", "hebrew", []),
        ("cldr-cal-indian-full", "ca-indian", "indian", []),
        ("cldr-cal-islamic-full", "ca-islamic", "islamic", []),
        ("cldr-cal-islamic-full", "ca-islamic-civil", "islamic-civil", ["islamic"]),
        ("cldr-cal-islamic-full", "ca-islamic-tbla", "islamic-tbla", ["islamic"]),
        ("cldr-cal-islamic-full", "ca-islamic-umalqura", "islamic-umalqura", ["islamic"]),
        ("cldr-cal-japanese-full", "ca-japanese", "japanese", []),
        ("cldr-cal-persian-full", "ca-persian", "persian", []),
        ("cldr-cal-roc-full", "ca-roc", "roc", []),
    ];

    private static readonly string[] KeptSections = ["months", "monthPatterns", "eras", "cyclicNameSets", "dateFormats", "dateTimeFormats"];

    /// <summary>Loads the calendars a locale has and stores them pruned under <c>cal-&lt;name&gt;</c> next to its Gregorian data.</summary>
    internal static void Add(string json, string loc, Obj result)
    {
        var full = new Dictionary<string, Obj>(StringComparer.Ordinal);
        if (result.Members.TryGetValue("gregorian", out Node? g) && g is Obj go)
        {
            full["gregorian"] = go;
        }

        foreach (var (pkg, file, name, _) in Sources)
        {
            string p = Path.Combine(json, pkg, "main", loc, file + ".json");
            if (!File.Exists(p))
            {
                continue;
            }

            Node root = TreeOps.FromJson(TreeOps.Load(p));
            Node main = ((Obj)TreeOps.Dig(root, "main")!).Members.Values.Single();
            if (TreeOps.Dig(main, "dates", "calendars", name) is Obj cal)
            {
                full[name] = cal;
            }
        }

        foreach (var (_, _, name, _) in Sources)
        {
            if (!full.TryGetValue(name, out Obj? cal))
            {
                continue;
            }

            var kept = new Obj();
            foreach (string section in KeptSections)
            {
                if (cal.Members.TryGetValue(section, out Node? n))
                {
                    kept.Members[section] = Clone(n);
                }
            }

            if (kept.Members.Count > 0)
            {
                result.Members["cal-" + name] = kept;
            }
        }
    }

    /// <summary>The ISO 8601 calendar of the root locale (CLDR keeps its patterns in root.xml only).</summary>
    internal static Obj? Iso8601(string common)
    {
        XElement? cal = XDocument.Load(Path.Combine(common, "main", "root.xml")).Descendants("calendar").FirstOrDefault(c => (string?)c.Attribute("type") == "iso8601");
        if (cal is null)
        {
            return null;
        }

        var o = new Obj();
        Obj Sub(string key)
        {
            if (!o.Members.TryGetValue(key, out Node? n))
            {
                o.Members[key] = n = new Obj();
            }

            return (Obj)n;
        }

        foreach (var (section, lengthName, formatName) in new[] { ("dateFormats", "dateFormatLength", "dateFormat"), ("timeFormats", "timeFormatLength", "timeFormat") })
        {
            foreach (XElement len in cal.Element(section)?.Elements(lengthName) ?? [])
            {
                if (len.Element(formatName)?.Element("pattern")?.Value is { } pattern)
                {
                    Sub(section).Members[(string)len.Attribute("type")!] = new Str(pattern);
                }
            }
        }

        XElement? dtf = cal.Element("dateTimeFormats");
        foreach (XElement len in dtf?.Elements("dateTimeFormatLength") ?? [])
        {
            XElement? std = len.Elements("dateTimeFormat").FirstOrDefault(f => f.Attribute("type") is null);
            if (std?.Element("pattern")?.Value is { } pattern)
            {
                Sub("dateTimeFormats").Members[(string)len.Attribute("type")!] = new Str(pattern);
            }
        }

        foreach (XElement item in dtf?.Element("availableFormats")?.Elements("dateFormatItem") ?? [])
        {
            if (item.Attribute("alt") is null && item.Attribute("count") is null)
            {
                Obj dt = Sub("dateTimeFormats");
                if (!dt.Members.TryGetValue("availableFormats", out Node? af))
                {
                    dt.Members["availableFormats"] = af = new Obj();
                }

                ((Obj)af).Members[(string)item.Attribute("id")!] = new Str(item.Value);
            }
        }

        return o.Members.Count > 0 ? o : null;
    }

    private static Node Clone(Node n) => n switch
    {
        Obj o when o.Members.TryGetValue("_value", out Node? value) => value,   // a pattern with a numbering-system override keeps its pattern text
        Obj o => CloneObj(o),
        Arr a => new Arr([.. a.Items.Select(Clone)]),
        _ => n,
    };

    private static Obj CloneObj(Obj o)
    {
        var c = new Obj();
        foreach (var (k, v) in o.Members)
        {
            c.Members[k] = Clone(v);
        }

        return c;
    }
}
