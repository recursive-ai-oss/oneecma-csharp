using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;
using RecursiveAI.OneEcma.LocaleDataGen;

// Usage: oneecma-localedata-gen --cldr <dir with json/ and common/> --ucd <dir> --tzdata <dir with zone.tab> --out <dir>
// Writes the embedded locale-data blobs. Output is a pure function of the pinned inputs.
string? cldr = null;
string? ucd = null;
string? output = null;
string? tzdata = null;
string? icu = null;
for (int i = 0; i + 1 < args.Length; i += 2)
{
    switch (args[i])
    {
        case "--cldr": cldr = args[i + 1]; break;
        case "--ucd": ucd = args[i + 1]; break;
        case "--tzdata": tzdata = args[i + 1]; break;
        case "--out": output = args[i + 1]; break;
        case "--icu": icu = args[i + 1]; break;
        default: Console.Error.WriteLine($"unknown option {args[i]}"); return 2;
    }
}

if (cldr is null || ucd is null || output is null || tzdata is null || icu is null)
{
    Console.Error.WriteLine("usage: --cldr <dir> --ucd <dir> --tzdata <dir> --icu <dir with the brkitr dictionary word lists> --out <dir>");
    return 2;
}

Directory.CreateDirectory(output);
var gen = new Generator(Path.Combine(cldr, "json"), Path.Combine(cldr, "common", "common"), ucd, tzdata, output, icu);
gen.Run();
return 0;

/// <summary>Builds every blob. The locale list here is the only place a locale is added.</summary>
internal sealed class Generator(string json, string common, string ucd, string tzdata, string output, string icu)
{
    // Stored locales. A region locale needs its CLDR parent chain stored too (en-GB -> en-001 -> en -> und),
    // since each blob holds only what differs from its parent. en-US and pt-BR are CLDR default content
    // of en and pt, so they resolve to those blobs.
    private readonly string[] Locales = StoredLocales(json);

    // Every locale CLDR gives at least basic coverage (cldr-core/coverageLevels.json) that has locale data, plus the
    // intermediate parents their inheritance chains need. Sorted, so the output is deterministic.
    private static string[] StoredLocales(string json)
    {
        Node cov = TreeOps.FromJson(TreeOps.Load(Path.Combine(json, "cldr-core", "coverageLevels.json")));
        var levels = ((Obj)TreeOps.Dig(cov, "effectiveCoverageLevels")!).Members;
        var available = new HashSet<string>(Directory.GetDirectories(Path.Combine(json, "cldr-numbers-full", "main")).Select(d => Path.GetFileName(d)!), StringComparer.Ordinal);
        Node pl = TreeOps.FromJson(TreeOps.Load(Path.Combine(json, "cldr-core", "supplemental", "parentLocales.json")));
        var explicitParents = ((Obj)TreeOps.Dig(pl, "supplemental", "parentLocales", "parentLocale")!).Members;
        Node dcn = TreeOps.FromJson(TreeOps.Load(Path.Combine(json, "cldr-core", "defaultContent.json")));
        var defaults = ((Arr)TreeOps.Dig(dcn, "defaultContent")!).Items.Select(n => ((Str)n).Value).ToHashSet(StringComparer.Ordinal);
        var set = new SortedSet<string>(StringComparer.Ordinal) { "und" };
        foreach (string loc in available.Where(l => !defaults.Contains(l)).Order(StringComparer.Ordinal))
        {
            for (string? l = loc; l is not null && l != "und"; l = ParentOf(l, explicitParents))
            {
                if (!defaults.Contains(l))
                {
                    set.Add(l);
                }
            }
        }

        return [.. set];
    }

    // CLDR parentLocales override truncation (UTS #35 Locale Inheritance); otherwise drop the last subtag. Null at the root.
    internal static string? ParentOf(string loc, IReadOnlyDictionary<string, Node> explicitParents)
    {
        if (explicitParents.TryGetValue(loc, out Node? p))
        {
            string v = ((Str)p).Value;
            return v == "root" ? "und" : v;
        }

        int dash = loc.LastIndexOf('-');
        return dash < 0 ? "und" : loc[..dash];
    }

    private Obj? _collationRules;
    private Obj _collationDefaults = new();

    // (package, file, path inside main.<locale>, destination key)
    private static readonly (string Pkg, string File, string[] Path, string Dest)[] LocaleSources =
    [
        ("cldr-numbers-full", "numbers", ["numbers"], "numbers"),
        ("cldr-numbers-full", "currencies", ["numbers", "currencies"], "currencies"),
        ("cldr-dates-full", "ca-gregorian", ["dates", "calendars", "gregorian"], "gregorian"),
        ("cldr-dates-full", "dateFields", ["dates", "fields"], "dateFields"),
        ("cldr-dates-full", "timeZoneNames", ["dates", "timeZoneNames"], "timeZoneNames"),
        ("cldr-localenames-full", "languages", ["localeDisplayNames", "languages"], "languages"),
        ("cldr-localenames-full", "scripts", ["localeDisplayNames", "scripts"], "scripts"),
        ("cldr-localenames-full", "territories", ["localeDisplayNames", "territories"], "territories"),
        ("cldr-localenames-full", "variants", ["localeDisplayNames", "variants"], "variants"),
        ("cldr-localenames-full", "localeDisplayNames", ["localeDisplayNames"], "displayNames"),
        ("cldr-misc-full", "listPatterns", ["listPatterns"], "listPatterns"),
        ("cldr-misc-full", "layout", ["layout"], "layout"),
        ("cldr-units-full", "units", ["units"], "units"),
    ];

    // (file under cldr-core/supplemental, path inside "supplemental", destination key)
    private static readonly (string File, string[] Path, string Dest)[] SupplementalSources =
    [
        ("likelySubtags", ["likelySubtags"], "likelySubtags"),
        ("aliases", ["metadata", "alias"], "aliases"),
        ("parentLocales", ["parentLocales", "parentLocale"], "parentLocales"),
        ("currencyData", ["currencyData"], "currencyData"),
        ("weekData", ["weekData"], "weekData"),
        ("timeData", ["timeData"], "timeData"),
        ("calendarPreferenceData", ["calendarPreferenceData"], "calendarPreferenceData"),
        ("numberingSystems", ["numberingSystems"], "numberingSystems"),
        ("metaZones", ["metaZones", "metazoneInfo", "timezone"], "metaZoneInfo"),
        ("primaryZones", ["primaryZones"], "primaryZones"),
        ("metaZones", ["metaZones", "metazones"], "metaZoneMap"),
        ("pluralRanges", ["plurals"], "pluralRanges"),
        ("dayPeriods", ["dayPeriodRuleSet"], "dayPeriodRules"),
        ("dayPeriods", ["dayPeriodRuleSet-type-selection"], "dayPeriodSelectionRules"),
        ("territoryContainment", ["territoryContainment"], "territoryContainment"),
    ];

    private static readonly string[] Bcp47Files = ["calendar", "collation", "currency", "measure", "number", "timezone"];

    public void Run()
    {
        Console.WriteLine($"{"blob",-24} {"bytes",9}");
        Obj supplemental = BuildSupplemental();
        Emit("supplemental.bin", TreeWriter.Write(supplemental));
        Breakdown(supplemental);
        var resolved = new Dictionary<string, Obj>(StringComparer.Ordinal);
        foreach (string loc in Locales)
        {
            resolved[loc] = LoadLocale(loc);
        }

        var parents = ParentMap();
        foreach (string loc in Locales.OrderBy(l => Depth(l, parents)).ThenBy(l => l, StringComparer.Ordinal))
        {
            if (!resolved[loc].Members.ContainsKey("numbers"))
            {
                resolved[loc].Members["numbers"] = new Obj();
            }

            AddXmlNumberSystems(loc, resolved[loc], loc == "und" ? null : resolved[parents[loc]]);
        }

        foreach (string loc in Locales)
        {
            Obj delta = loc == "und" ? resolved[loc] : (Obj)(TreeOps.Delta(resolved[loc], resolved[parents[loc]]) ?? new Obj());
            delta.Members["@parent"] = new Str(loc == "und" ? "" : parents[loc]);
            Emit($"locale-{loc}.bin", TreeWriter.Write(delta));
            if (loc is "en" or "und")
            {
                Breakdown(delta);
            }
        }

        string core = Path.Combine(json, "cldr-core", "supplemental");
        Emit("collation-rules.bin", TreeWriter.Write(_collationRules!));
        Emit("plurals.bin", Plurals.Write(Path.Combine(core, "plurals.json"), Path.Combine(core, "ordinals.json")));
        Emit("collation.bin", Collation.Write(Path.Combine(common, "uca", "allkeys_CLDR.txt"), ucd));
        Emit("breaks.bin", Breaks.Write(ucd));
        Emit("normalization.bin", Normalization.Write(ucd));
        foreach (var (file, name, costs) in Dictionaries.Lists)
        {
            Emit(name, Dictionaries.Write(Path.Combine(icu, file), costs));
        }
    }

    // Informational: what each top-level section costs when stored on its own (shared strings counted in full).
    private static void Breakdown(Obj tree)
    {
        foreach (var (key, value) in tree.Members.Where(m => m.Value is Obj))
        {
            var single = new Obj();
            single.Members[key] = value;
            Console.WriteLine($"    {key,-28} {TreeWriter.Write(single).Length,9}");
        }
    }

    private static int Depth(string loc, Dictionary<string, string> parents)
    {
        int d = 0;
        for (string l = loc; l != "und"; l = parents[l])
        {
            d++;
        }

        return d;
    }

    private void Emit(string name, byte[] bytes)
    {
        // Stored Brotli-compressed behind a 8-byte header ("OEDZ", uncompressed length); the engine inflates a blob when it opens it.
        var packed = new byte[BrotliEncoder.GetMaxCompressedLength(bytes.Length) + 8];
        if (!BrotliEncoder.TryCompress(bytes, packed.AsSpan(8), out int written, 11, 22))
        {
            throw new InvalidOperationException("compression failed");
        }

        "OEDZ"u8.CopyTo(packed);
        BitConverter.TryWriteBytes(packed.AsSpan(4, 4), bytes.Length);
        File.WriteAllBytes(Path.Combine(output, name), packed.AsSpan(0, written + 8).ToArray());
        Console.WriteLine($"{name,-24} {bytes.Length,9} {written + 8,9}");
    }

    // CLDR parentLocales override truncation (UTS #35 Locale Inheritance); otherwise drop the last subtag.
    private Dictionary<string, string> ParentMap()
    {
        Node explicitParents = TreeOps.FromJson(TreeOps.Load(Path.Combine(json, "cldr-core", "supplemental", "parentLocales.json")));
        var map = ((Obj)TreeOps.Dig(explicitParents, "supplemental", "parentLocales", "parentLocale")!).Members;
        var stored = new HashSet<string>(Locales, StringComparer.Ordinal);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string loc in Locales.Where(l => l != "und"))
        {
            // Nearest stored ancestor: a default-content locale in between has the data of its own parent.
            string parent = ParentOf(loc, map)!;
            while (!stored.Contains(parent))
            {
                parent = ParentOf(parent, map) ?? "und";
            }

            result[loc] = parent;
        }

        return result;
    }

    private Obj LoadLocale(string loc)
    {
        var result = new Obj();
        foreach (var (pkg, file, path, dest) in LocaleSources)
        {
            string p = Path.Combine(json, pkg, "main", loc, file + ".json");
            if (!File.Exists(p))
            {
                continue;
            }

            Node root = TreeOps.FromJson(TreeOps.Load(p));
            Node main = ((Obj)TreeOps.Dig(root, "main")!).Members.Values.Single();
            Node? sub = TreeOps.Dig(main, path);
            if (sub is null)
            {
                continue;
            }

            // All numbering systems of the locale are kept.
            if (dest == "displayNames")
            {
                // Subdivision names are not part of ECMA-402; languages etc. are stored separately.
                var o = (Obj)sub;
                o.Members.Remove("subdivisions");
                o.Members.Remove("languages");
                o.Members.Remove("scripts");
                o.Members.Remove("territories");
                o.Members.Remove("variants");
            }

            result.Members[dest] = sub;
        }

        Calendars.Add(json, loc, result);
        if (loc == "und" && Calendars.Iso8601(common) is { } iso)
        {
            result.Members["cal-iso8601"] = iso;
        }

        return result;
    }

    // The CLDR JSON packages only carry the numbering systems a locale lists as its default or native one, but a locale's XML may
    // override single symbols or patterns of any other system (nb: a minus sign for arab; az: a decimal pattern for arab), and the
    // root defines the symbols of every system. Those are read from common/main/<locale>.xml, as the entries a locale has of its own,
    // merged over what its parent resolves to so child-over-parent deltas stay correct. Parents must be processed first.
    private void AddXmlNumberSystems(string loc, Obj data, Obj? parentResolved)
    {
        var numbers = (Obj)data.Members["numbers"];
        string file = Path.Combine(common, "main", (loc == "und" ? "root" : loc.Replace('-', '_')) + ".xml");
        var sections = new Dictionary<string, Obj>(StringComparer.Ordinal);
        if (File.Exists(file))
        {
            var doc = XDocument.Load(file, LoadOptions.None);
            foreach (XElement el in doc.Root!.Elements("numbers").Elements())
            {
                string kind = el.Name.LocalName;
                string? system = (string?)el.Attribute("numberSystem");
                if (system is null || system == "latn" || el.Element("alias") is not null)
                {
                    continue;
                }

                string key = kind + "-numberSystem-" + system;
                if (numbers.Members.ContainsKey(key))
                {
                    continue; // the JSON package has this system's data already (resolved)
                }

                Obj? o = kind switch
                {
                    "symbols" => XmlSymbols(el),
                    "decimalFormats" => XmlPatterns(el, "decimalFormatLength", "decimalFormat", false),
                    "percentFormats" => XmlPatterns(el, "percentFormatLength", "percentFormat", false),
                    "scientificFormats" => XmlPatterns(el, "scientificFormatLength", "scientificFormat", false),
                    "currencyFormats" => XmlPatterns(el, "currencyFormatLength", "currencyFormat", true),
                    _ => null,
                };
                if (o is not null && o.Members.Count > 0)
                {
                    sections[key] = o;
                }
            }
        }

        // Inherit: what the parent resolves for a system this locale does not carry stays reachable through the chain, but a
        // locale that overrides some keys must hold the merge so the delta against the parent is exact.
        var parentNumbers = parentResolved is null ? null : (Obj)parentResolved.Members["numbers"];
        foreach (var (key, own) in sections)
        {
            Obj merged = new();
            if (parentNumbers is not null && parentNumbers.Members.TryGetValue(key, out Node? inherited) && inherited is Obj po)
            {
                foreach (var (k, v) in po.Members)
                {
                    merged.Members[k] = v;
                }
            }

            foreach (var (k, v) in own.Members)
            {
                merged.Members[k] = v;
            }

            numbers.Members[key] = merged;
        }

        // Systems the parent has from XML and this locale does not override come along unchanged.
        if (parentNumbers is not null)
        {
            foreach (var (key, v) in parentNumbers.Members)
            {
                if (key.Contains("-numberSystem-", StringComparison.Ordinal) && !numbers.Members.ContainsKey(key))
                {
                    numbers.Members[key] = v;
                }
            }
        }
    }

    private static bool Usable(XElement e) => (string?)e.Attribute("draft") is not ("unconfirmed" or "provisional") && e.Attribute("alt") is null;

    private static Obj XmlSymbols(XElement symbols)
    {
        var o = new Obj();
        foreach (XElement e in symbols.Elements().Where(Usable))
        {
            o.Members[e.Name.LocalName] = new Str(e.Value);
        }

        return o;
    }

    // Standard patterns only (no compact or plural variants): decimal/percent/scientific give "standard", currency "standard" and "accounting".
    private static Obj XmlPatterns(XElement formats, string lengthName, string formatName, bool currency)
    {
        var o = new Obj();
        foreach (XElement len in formats.Elements(lengthName).Where(l => l.Attribute("type") is null))
        {
            foreach (XElement f in len.Elements(formatName))
            {
                string type = (string?)f.Attribute("type") ?? "standard";
                if (type is not ("standard" or "accounting") || (type == "accounting" && !currency))
                {
                    continue;
                }

                XElement? p = f.Elements("pattern").FirstOrDefault(x => x.Attribute("type") is null && x.Attribute("count") is null && Usable(x));
                if (p is not null)
                {
                    o.Members[type] = new Str(p.Value);
                }
            }
        }

        return o;
    }

    private Obj BuildSupplemental()
    {
        var sup = new Obj();
        string core = Path.Combine(json, "cldr-core", "supplemental");
        foreach (var (file, path, dest) in SupplementalSources)
        {
            Node root = TreeOps.FromJson(TreeOps.Load(Path.Combine(core, file + ".json")));
            Node? sub = TreeOps.Dig(root, ["supplemental", .. path]);
            if (sub is null)
            {
                throw new InvalidOperationException($"{file}: missing {string.Join('.', path)}");
            }

            if (dest is "dayPeriodRules" or "dayPeriodSelectionRules")
            {
                sub = KeepLanguages(sub);
            }

            sup.Members[dest] = sub;
        }

        // Locales that have a blob, and CLDR's default-content list as a set (value is unused).
        var stored = new Obj();
        foreach (string loc in Locales)
        {
            stored.Members[loc] = new Str("");
        }

        sup.Members["locales"] = stored;
        Node dc = TreeOps.FromJson(TreeOps.Load(Path.Combine(json, "cldr-core", "defaultContent.json")));
        var dcSet = new Obj();
        foreach (Node n in ((Arr)TreeOps.Dig(dc, "defaultContent")!).Items)
        {
            dcSet.Members[((Str)n).Value] = new Str("");
        }

        sup.Members["defaultContent"] = dcSet;

        // Scripts written right to left and left to right (Intl.Locale text info); CLDR says neither for some.
        Node sm = TreeOps.FromJson(TreeOps.Load(Path.Combine(json, "cldr-core", "scriptMetadata.json")));
        var rtl = new Obj();
        var ltr = new Obj();
        foreach (var (script, info) in ((Obj)TreeOps.Dig(sm, "scriptMetadata")!).Members)
        {
            if (TreeOps.Dig(info, "rtl") is Str { Value: "YES" })
            {
                rtl.Members[script] = new Str("");
            }
            else if (TreeOps.Dig(info, "rtl") is Str { Value: "NO" })
            {
                ltr.Members[script] = new Str("");
            }
        }

        sup.Members["rtlScripts"] = rtl;
        sup.Members["ltrScripts"] = ltr;

        var bcp = new Obj();
        foreach (string f in Bcp47Files)
        {
            Node n = TreeOps.FromJson(TreeOps.Load(Path.Combine(json, "cldr-bcp47", "bcp47", f + ".json")));
            bcp.Members[f] = TreeOps.Dig(n, "keyword", "u")!;
        }

        sup.Members["bcp47"] = bcp;
        sup.Members["zoneRegions"] = ZoneRegions(bcp);
        sup.Members["windowsZones"] = WindowsZones(json);
        (Obj index, Obj rules) = Tailorings();
        sup.Members["collationTailoring"] = index;
        sup.Members["collationDefault"] = _collationDefaults;
        _collationRules = rules;
        return sup;
    }

    // IANA zone id -> Windows zone id, from CLDR's windowsZones (every id of every mapZone's type list). A Windows host without ICU
    // knows time zones only by the Windows ids, so the engine looks a zone up through this table when the IANA id is not found.
    private static Obj WindowsZones(string json)
    {
        Node ws = TreeOps.FromJson(TreeOps.Load(Path.Combine(json, "cldr-core", "supplemental", "windowsZones.json")));
        var result = new Obj();
        foreach (Node item in ((Arr)TreeOps.Dig(ws, "supplemental", "windowsZones", "mapTimezones")!).Items)
        {
            Node? zone = TreeOps.Dig(item, "mapZone");
            if (zone is null || TreeOps.Dig(zone, "_other") is not Str other || TreeOps.Dig(zone, "_type") is not Str type)
            {
                continue;
            }

            foreach (string id in type.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                result.Members.TryAdd(id, new Str(other.Value));
            }
        }

        return result;
    }

    // Country of each CLDR canonical time zone id, from the IANA zone.tab (the first alias present in the table decides). Time zone
    // display names use it to tell a country's only or primary zone from its other zones.
    private Obj ZoneRegions(Obj bcp)
    {
        var tab = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string line in File.ReadAllLines(Path.Combine(tzdata, "zone.tab")))
        {
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            string[] cols = line.Split('	');
            tab[cols[2]] = cols[0];
        }

        var result = new Obj();
        Obj tz = (Obj)((Obj)bcp.Members["timezone"]).Members["tz"];
        foreach (var (key, value) in tz.Members)
        {
            if (key.StartsWith('_') || value is not Obj entry || !entry.Members.TryGetValue("_alias", out Node? aliasNode) || aliasNode is not Str alias)
            {
                continue;
            }

            string[] ids = alias.Value.Split(' ');
            foreach (string id in ids)
            {
                if (tab.TryGetValue(id, out string? region))
                {
                    result.Members[ids[0]] = new Str(region);
                    break;
                }
            }
        }

        return result;
    }

    // Day period rules are keyed by language; keep the languages we have locale data for.
    private Obj KeepLanguages(Node n)
    {
        var keep = new HashSet<string>(Locales.Where(l => !l.Contains('-')).Append("root"), StringComparer.Ordinal);
        var o = new Obj();
        foreach (var (k, v) in ((Obj)n).Members)
        {
            if (keep.Contains(k))
            {
                o.Members[k] = v;
            }
        }

        return o;
    }

    // Rule text of every <collation> of every CLDR collation file (common/collation/*.xml), keyed by locale id ("zh-Hant", root as "root")
    // and type ("standard", "phonebook", "pinyin", ...). Alternates (alt="short", "proposed") are left out. The text is stored in its own
    // blob, loaded when a collator needs a tailoring; the supplemental data only lists which types each locale has.
    private (Obj Index, Obj Rules) Tailorings()
    {
        _collationDefaults = new Obj();
        var index = new Obj();
        var rules = new Obj();
        foreach (string path in Directory.GetFiles(Path.Combine(common, "collation"), "*.xml").Order(StringComparer.Ordinal))
        {
            string id = Path.GetFileNameWithoutExtension(path).Replace('_', '-');
            var perType = new Obj();
            var perTypeIndex = new Obj();
            var doc = XDocument.Load(path, LoadOptions.None);
            if (doc.Descendants("defaultCollation").FirstOrDefault()?.Value is { Length: > 0 } def)
            {
                _collationDefaults.Members[id] = new Str(def);
            }

            foreach (XElement c in doc.Descendants("collation"))
            {
                if (c.Attribute("alt") is not null)
                {
                    continue;
                }

                string type = (string?)c.Attribute("type") ?? "standard";
                string? text = c.Element("cr")?.Value;
                if (text is null)
                {
                    continue;
                }

                var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && l[0] != '#');
                perType.Members[type] = new Str(string.Join('\n', lines));
                if (!type.StartsWith("private-", StringComparison.Ordinal))
                {
                    perTypeIndex.Members[type] = new Str("");
                }
            }

            if (perType.Members.Count > 0)
            {
                rules.Members[id] = perType;
            }

            // A collation file without rules (Indonesian, Italian) still makes the locale one with collation data of its own.
            index.Members[id] = perTypeIndex;
        }

        return (index, rules);
    }
}
