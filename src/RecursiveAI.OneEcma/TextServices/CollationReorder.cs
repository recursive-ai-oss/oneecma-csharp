using RecursiveAI.OneEcma.Intl.Data;
using RecursiveAI.OneEcma.RegExp;

namespace RecursiveAI.OneEcma.TextServices;

/// <summary>
/// Script reordering (UTS #35 collation, <c>[reorder ...]</c>): moves whole groups of primary weights (space, punctuation, symbols,
/// currency, digits, and one group per script) so that the listed groups sort in the given order. Groups are found in the root table
/// by classifying each entry's code point by general category and script, each group spanning from its lowest primary to just before
/// the next group's, so primaries a tailoring inserts into a group travel with it.
/// </summary>
internal sealed class CollationReorder
{
    private static readonly string[] Specials = ["space", "punct", "symbol", "currency", "digit"];
    private const int MinRun = 12;
    private static readonly object Gate = new();
    private static (string Code, uint Lo)[]? _rootGroups;

    private readonly uint[] _oldLo;
    private readonly uint[] _newLo;

    private CollationReorder(uint[] oldLo, uint[] newLo)
    {
        _oldLo = oldLo;
        _newLo = newLo;
    }

    /// <summary>The group codes of the root order and the first primary (working scale) of each.</summary>
    internal static (string Code, uint Lo)[] RootGroups(CollationData root)
    {
        lock (Gate)
        {
            return _rootGroups ??= FindGroups(root);
        }
    }

    /// <summary>Builds the primary remapping for a reorder list, or null when it changes nothing.</summary>
    internal static CollationReorder? Create(CollationData root, IReadOnlyList<string> reorder)
    {
        if (reorder.Count == 0 || (reorder.Count == 1 && reorder[0] is "Zzzz" or "others"))
        {
            return null;
        }

        (string Code, uint Lo)[] groups = RootGroups(root);
        var known = new HashSet<string>(groups.Select(g => g.Code), StringComparer.Ordinal);
        var listed = new List<string>();
        bool others = false;
        foreach (string raw in reorder)
        {
            string t = raw is "Hira" or "Hrkt" ? "Kana" : raw;
            if (t is "others" or "Zzzz")
            {
                if (!others)
                {
                    others = true;
                    listed.Add("others");
                }
            }
            else if (known.Contains(t) && !listed.Contains(t))
            {
                listed.Add(t);
            }
        }

        var listedSet = new HashSet<string>(listed, StringComparer.Ordinal);
        var specialsLeft = groups.Select(g => g.Code).Where(c => Array.IndexOf(Specials, c) >= 0 && !listedSet.Contains(c)).ToList();
        var rest = groups.Select(g => g.Code).Where(c => Array.IndexOf(Specials, c) < 0 && !listedSet.Contains(c)).ToList();
        var order = new List<string>();
        if (others)
        {
            foreach (string t in listed)
            {
                if (t == "others")
                {
                    order.AddRange(specialsLeft);
                    order.AddRange(rest);
                }
                else
                {
                    order.Add(t);
                }
            }
        }
        else
        {
            if (listed.Count > 0 && Array.IndexOf(Specials, listed[0]) < 0)
            {
                order.AddRange(specialsLeft);
                order.AddRange(listed);
            }
            else
            {
                order.AddRange(listed);
                order.AddRange(specialsLeft);
            }

            order.AddRange(rest);
        }

        var byCode = new Dictionary<string, (uint Lo, uint Width)>(StringComparer.Ordinal);
        for (int i = 0; i < groups.Length; i++)
        {
            uint width = i + 1 < groups.Length ? groups[i + 1].Lo - groups[i].Lo : 0x100000u;
            byCode[groups[i].Code] = (groups[i].Lo, width);
        }

        var oldLo = new uint[groups.Length];
        var newLo = new uint[groups.Length];
        uint at = groups[0].Lo;
        var newOf = new Dictionary<string, uint>(StringComparer.Ordinal);
        foreach (string code in order)
        {
            newOf[code] = at;
            at += byCode[code].Width;
        }

        bool changes = false;
        for (int i = 0; i < groups.Length; i++)
        {
            oldLo[i] = groups[i].Lo;
            newLo[i] = newOf[groups[i].Code];
            changes |= oldLo[i] != newLo[i];
        }

        return changes ? new CollationReorder(oldLo, newLo) : null;
    }

    /// <summary>Maps a primary weight (working scale) to its place in the reordered sequence.</summary>
    internal uint Map(uint primary)
    {
        int lo = 0;
        int hi = _oldLo.Length - 1;
        int found = -1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            if (_oldLo[mid] <= primary)
            {
                found = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return found < 0 ? primary : primary - _oldLo[found] + _newLo[found];
    }

    /// <summary>Applies the remapping to the elements added since <paramref name="from"/>; continuation elements (no secondary or tertiary weight) keep their value.</summary>
    internal void Apply(CeBuffer buffer, int from)
    {
        Span<Ce> all = buffer.MutableSpan;
        for (int i = from; i < all.Length; i++)
        {
            Ce ce = all[i];
            if (ce.Primary != 0 && (ce.Secondary != 0 || ce.Tertiary != 0))
            {
                all[i] = ce with { Primary = Map(ce.Primary) };
            }
        }
    }

    private static (string Code, uint Lo)[] FindGroups(CollationData root)
    {
        // Script of every code point that has a table entry.
        var scriptSets = new List<(string Code, RangeSet Set)>();
        var seen = new HashSet<int>();
        foreach (var (name, idx) in RegExpUnicode.ScriptNames.OrderBy(p => p.Key.Length == 4 ? 0 : 1).ThenBy(p => p.Key.Length).ThenBy(p => p.Key, StringComparer.Ordinal))
        {
            if (!seen.Add(idx) || name is "Zyyy" or "Zinh" or "Qaai" or "Zzzz" or "Common" or "Inherited" or "Unknown")
            {
                continue;
            }

            if (RegExpUnicode.TryResolveProperty("sc", name, false, out PropertyRef p))
            {
                scriptSets.Add((name is "Hira" or "Hrkt" ? "Kana" : name, RegExpUnicode.GetSet(p)));
            }
        }

        RangeSet Gc(string v)
        {
            return RegExpUnicode.TryResolveProperty("gc", v, false, out PropertyRef p) ? RegExpUnicode.GetSet(p) : RangeSet.Empty;
        }

        RangeSet nd = Gc("Nd");
        RangeSet space = RangeSet.Union(Gc("Z"), Gc("Cc"));
        RangeSet punct = Gc("P");
        RangeSet currency = Gc("Sc");
        RangeSet symbol = Gc("S");
        RangeSet number = Gc("N");
        RangeSet han = RegExpUnicode.TryResolveProperty("sc", "Hani", false, out PropertyRef hp) ? RegExpUnicode.GetSet(hp) : RangeSet.Empty;
        RangeSet letters = RangeSet.Union(Gc("L"), RangeSet.Union(Gc("M"), Gc("Nl")));

        // (primary, group) of every entry. A few characters sort away from their script (modifier letters and lookalikes sit beside the
        // letters they resemble), so a group is a run of at least MinRun entries and shorter runs join the run before them. Symbols,
        // digits and punctuation that belong to a script (circled letters, parenthesized Hangul) sort with its letters, so the
        // special groups are only looked for below the first script.
        var letterEntries = new List<(uint Primary, string Code)>();
        var otherEntries = new List<(uint Primary, string Code)>();
        foreach (var (cp, ces) in root.Singles)
        {
            uint primary = 0;
            foreach (CollationElement e in ces)
            {
                if (e.Primary != 0)
                {
                    primary = (uint)e.Primary << Ce.PrimaryScale;
                    break;
                }
            }

            if (primary == 0)
            {
                continue;
            }

            string? code = null;
            if (nd.Contains(cp))
            {
                code = "digit";
            }
            else if (letters.Contains(cp) || han.Contains(cp))
            {
                foreach (var (c, set) in scriptSets)
                {
                    if (set.Contains(cp))
                    {
                        letterEntries.Add((primary, c));
                        break;
                    }
                }

                continue;
            }

            code ??= space.Contains(cp) ? "space"
                : punct.Contains(cp) ? "punct"
                : currency.Contains(cp) ? "currency"
                : symbol.Contains(cp) ? "symbol"
                : number.Contains(cp) ? "digit"
                : null;
            if (code is not null)
            {
                otherEntries.Add((primary, code));
            }
        }

        var lows = new Dictionary<string, uint>(StringComparer.Ordinal);
        foreach (var (code, lo) in Smooth(letterEntries))
        {
            lows[code] = lo;
        }

        uint firstScript = lows.Count == 0 ? uint.MaxValue : lows.Values.Min();
        otherEntries.RemoveAll(e => e.Primary >= firstScript);
        foreach (var (code, lo) in Smooth(otherEntries))
        {
            lows[code] = lo;
        }

        // Han characters have implicit weights, which follow every explicit one; a tailoring that lists Han characters puts them
        // just above [last regular]. The Han group therefore starts there and runs up to the unassigned code points, taking the
        // Tangut, Nushu and Khitan weights that lie in between.
        lows["Hani"] = ((uint)root.LastRegularPrimary << Ce.PrimaryScale) + 1;
        lows.Remove("Tang");
        lows.Remove("Nshu");
        lows.Remove("Kits");
        lows["Zzzz"] = (uint)root.ImplicitElements(0x50000)[0].Primary << Ce.PrimaryScale;
        return [.. lows.OrderBy(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal).Select(p => (p.Key, p.Value))];
    }

    // Runs of entries of one group in primary order; short runs are outliers and join the run before them. A group that still has
    // several runs is placed where its longest run is. Returns each group's first primary.
    private static List<(string Code, uint Lo)> Smooth(List<(uint Primary, string Code)> entries)
    {
        entries.Sort((a, b) => a.Primary.CompareTo(b.Primary));
        var runs = new List<(string Code, uint Lo, int Count)>();
        foreach (var (primary, code) in entries)
        {
            if (runs.Count > 0 && runs[^1].Code == code)
            {
                runs[^1] = (code, runs[^1].Lo, runs[^1].Count + 1);
            }
            else
            {
                runs.Add((code, primary, 1));
            }
        }

        for (bool changed = true; changed;)
        {
            changed = false;
            var kept = new List<(string Code, uint Lo, int Count)>();
            foreach (var run in runs)
            {
                if (kept.Count > 0 && kept[^1].Code == run.Code)
                {
                    kept[^1] = (run.Code, kept[^1].Lo, kept[^1].Count + run.Count);
                    changed = true;
                }
                else if (run.Count < MinRun && kept.Count > 0)
                {
                    kept[^1] = (kept[^1].Code, kept[^1].Lo, kept[^1].Count + run.Count);
                    changed = true;
                }
                else
                {
                    kept.Add(run);
                }
            }

            runs = kept;
        }

        var lows = new Dictionary<string, (uint Lo, int Count)>(StringComparer.Ordinal);
        foreach (var (code, lo, count) in runs)
        {
            if (!lows.TryGetValue(code, out var cur) || count > cur.Count)
            {
                lows[code] = (lo, count);
            }
        }

        return [.. lows.Select(p => (p.Key, p.Value.Lo))];
    }
}
