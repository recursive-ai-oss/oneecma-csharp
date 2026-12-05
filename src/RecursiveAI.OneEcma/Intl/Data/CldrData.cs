using System.IO.Compression;
using System.Reflection;

namespace RecursiveAI.OneEcma.Intl.Data;

/// <summary>
/// Entry point to the embedded locale data: CLDR 48.0 (locale and supplemental data, plural rules, root
/// collation) and Unicode 17.0.0 break properties. Everything loads on first use and is cached; the data
/// is immutable, so all members are thread-safe.
/// </summary>
internal static class CldrData
{
    /// <summary>The CLDR release the data was generated from; equals the reference Node's <c>process.versions.cldr</c>.</summary>
    internal const string CldrVersion = "48.0";

    /// <summary>The Unicode Character Database version of the break and collation tables.</summary>
    internal const string UnicodeVersion = "17.0.0";

    private static readonly object Gate = new();
    private static readonly Dictionary<string, string> Resolved = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, DataTree> Trees = new(StringComparer.Ordinal);
    private static PluralData? s_plurals;
    private static CollationData? s_collation;
    private static BreakData? s_breaks;
    private static NormalizationData? s_normalization;

    /// <summary>Supplemental data: likely subtags, aliases, parent locales, currency, week and time data, and more.</summary>
    internal static DataTree Supplemental => GetTree("supplemental", "supplemental.bin", null);

    /// <summary>The collation tailoring rule text of every locale: locale id, then collation type, then the UTS #35 rules.</summary>
    internal static DataTree CollationRuleText => GetTree("collation-rules", "collation-rules.bin", null);

    /// <summary>Cardinal and ordinal plural rules for every language CLDR has rules for.</summary>
    internal static PluralData Plurals
    {
        get
        {
            lock (Gate)
            {
                return s_plurals ??= PluralData.Open(Load("plurals.bin"));
            }
        }
    }

    /// <summary>The root collation table and implicit-weight rules.</summary>
    internal static CollationData Collation
    {
        get
        {
            lock (Gate)
            {
                return s_collation ??= CollationData.Open(Load("collation.bin"));
            }
        }
    }

    /// <summary>The UAX #15 normalization tables (combining classes, decompositions, composites).</summary>
    internal static NormalizationData Normalization
    {
        get
        {
            lock (Gate)
            {
                return s_normalization ??= NormalizationData.Open(Load("normalization.bin"));
            }
        }
    }

    /// <summary>The UAX #29 break property tables.</summary>
    internal static BreakData Breaks
    {
        get
        {
            lock (Gate)
            {
                return s_breaks ??= BreakData.Open(Load("breaks.bin"));
            }
        }
    }

    private static readonly Dictionary<string, WordDictionary> Dictionaries = new(StringComparer.Ordinal);

    /// <summary>The word list used for dictionary word segmentation: <c>thai</c>, <c>lao</c>, <c>khmer</c>, <c>myanmar</c> or <c>cj</c>.</summary>
    internal static WordDictionary Dictionary(string name)
    {
        lock (Gate)
        {
            if (!Dictionaries.TryGetValue(name, out WordDictionary? d))
            {
                d = WordDictionary.Open(Load("dict-" + name + ".bin"));
                Dictionaries[name] = d;
            }

            return d;
        }
    }

    /// <summary>
    /// Maps a canonical locale tag to the stored locale whose data serves it. Candidates are the tag and its
    /// likely-subtags expansion (<c>zh-TW</c> is <c>zh-Hant-TW</c>), each cut back one subtag at a time (ECMA-402
    /// BestAvailableLocale); a stored locale only serves the tag when it has the tag's script, so <c>zh-TW</c>
    /// reaches <c>zh-Hant</c> and never <c>zh</c> (UTS #35 Locale Inheritance, Likely Subtags).
    /// </summary>
    /// <param name="tag">A canonical-case tag without extensions, such as <c>pt-BR</c> or <c>zh-Hant-TW</c>.</param>
    /// <param name="id">The stored locale id when the result is true.</param>
    /// <returns>False when no stored locale other than the root matches the language.</returns>
    internal static bool TryResolveLocale(string tag, out string id)
    {
        ArgumentNullException.ThrowIfNull(tag);
        lock (Gate)
        {
            if (Resolved.TryGetValue(tag, out string? hit))
            {
                id = hit;
                return hit.Length > 0;
            }
        }

        id = ResolveUncached(tag);
        lock (Gate)
        {
            Resolved[tag] = id;
        }

        return id.Length > 0;
    }

    private static string ResolveUncached(string tag)
    {
        DataTree sup = Supplemental;
        LocaleId? parsed = LocaleId.Parse(tag);
        if (parsed is null || parsed.Language == "und")
        {
            return "";
        }

        string? wanted = parsed.Clone().Maximize().Script;
        string max = parsed.Clone().Maximize().ToString();
        foreach (string start in new[] { tag, max })
        {
            for (string candidate = start; candidate.Length > 0;)
            {
                if (candidate != "und" && sup.KindOf("locales", candidate) == TreeKind.String
                    && (wanted is null || LocaleId.Parse(candidate)!.Maximize().Script == wanted))
                {
                    return candidate;
                }

                int dash = candidate.LastIndexOf('-');
                candidate = dash < 0 ? "" : candidate[..dash];
            }
        }

        return "";
    }

    /// <summary>
    /// Whether a locale is one of CLDR's: stored with data of its own, or default content of a stored locale.
    /// </summary>
    internal static bool IsKnownLocale(string tag)
    {
        DataTree sup = Supplemental;
        return tag != "und" && (sup.KindOf("locales", tag) == TreeKind.String || sup.KindOf("defaultContent", tag) == TreeKind.String);
    }

    /// <summary>
    /// The data of a locale with its inheritance chain applied. Accepts any tag <see cref="TryResolveLocale"/>
    /// resolves, and <c>und</c> / <c>root</c> for the root locale.
    /// </summary>
    /// <exception cref="ArgumentException">No stored locale serves the tag.</exception>
    internal static DataTree GetLocale(string tag)
    {
        ArgumentNullException.ThrowIfNull(tag);
        string id = tag is "und" or "root" ? "und" : TryResolveLocale(tag, out string r) ? r : throw new ArgumentException($"No locale data for '{tag}'.", nameof(tag));
        return GetTree(id, null, id);
    }

    private static DataTree GetTree(string key, string? resource, string? localeId)
    {
        lock (Gate)
        {
            if (Trees.TryGetValue(key, out DataTree? cached))
            {
                return cached;
            }

            var chain = new List<TreeBlob>();
            if (localeId is null)
            {
                chain.Add(TreeBlob.Open(Load(resource!)));
            }
            else
            {
                string? id = localeId;
                while (!string.IsNullOrEmpty(id))
                {
                    TreeBlob blob = TreeBlob.Open(Load($"locale-{id}.bin"));
                    chain.Add(blob);
                    id = blob.TryGetChild(blob.Root, "@parent", out int p) ? blob.StringOf(p) : null;
                }
            }

            var tree = new DataTree(key, [.. chain]);
            Trees[key] = tree;
            return tree;
        }
    }

    private static byte[] Load(string name)
    {
        Assembly asm = typeof(CldrData).Assembly;
        using Stream s = asm.GetManifestResourceStream("oneecma-data/" + name)
            ?? throw new InvalidDataException($"Embedded locale data '{name}' is missing.");
        var bytes = new byte[(int)s.Length];
        s.ReadExactly(bytes);
        if (bytes.Length >= 8 && bytes[0] == (byte)'O' && bytes[1] == (byte)'E' && bytes[2] == (byte)'D' && bytes[3] == (byte)'Z')
        {
            // Compressed container written by the data generator: "OEDZ", u32 length, Brotli stream.
            var plain = new byte[BitConverter.ToInt32(bytes, 4)];
            if (!BrotliDecoder.TryDecompress(bytes.AsSpan(8), plain, out int n) || n != plain.Length)
            {
                throw new InvalidDataException($"Embedded locale data '{name}' is corrupt.");
            }

            return plain;
        }

        return bytes;
    }
}
