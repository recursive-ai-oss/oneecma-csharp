namespace RecursiveAI.OneEcma;

/// <summary>
/// Which area creates which global property and which named intrinsic, and the order the global properties are listed in.
/// Immutable and built once per process, so every realm on every thread shares it. A test creates the areas one by one in the
/// original order and compares what each added with this data.
/// </summary>
internal static partial class AreaTables
{
    // The indexes live in their own class so they are built after the generated lists, whatever order the files initialise in.
    private static class Index
    {
        // Values are integers, and the dictionaries ordinary ones: the framework has that code precompiled, while a frozen
        // dictionary or an enum value is compiled by the runtime in every process.
        internal static readonly Dictionary<string, int> GlobalRanks = BuildRanks();
        internal static readonly Dictionary<string, int> Intrinsics = BuildIntrinsics();
    }

    /// <summary>The area that defines the global property <paramref name="name"/>.</summary>
    internal static bool GlobalArea(string name, out Area area)
    {
        if (Index.GlobalRanks.TryGetValue(name, out int rank))
        {
            area = GlobalList[rank].Area;
            return true;
        }

        area = default;
        return false;
    }

    /// <summary>The position of a built-in global property in the order they were once all created in, or -1.</summary>
    internal static int GlobalRank(string name) => Index.GlobalRanks.TryGetValue(name, out int rank) ? rank : -1;

    /// <summary>The area that creates the intrinsic named <paramref name="name"/> (such as <c>%Map.prototype%</c>).</summary>
    internal static bool IntrinsicArea(string name, out Area area)
    {
        bool found = Index.Intrinsics.TryGetValue(name, out int value);
        area = (Area)value;
        return found;
    }

    internal static IReadOnlyList<(string Name, Area Area)> GlobalOrder => GlobalList;

    internal static IEnumerable<KeyValuePair<string, Area>> IntrinsicAreas =>
        Index.Intrinsics.Select(p => KeyValuePair.Create(p.Key, (Area)p.Value));

    private static Dictionary<string, int> BuildRanks()
    {
        var d = new Dictionary<string, int>(GlobalList.Length, StringComparer.Ordinal);
        for (int i = 0; i < GlobalList.Length; i++)
        {
            d[GlobalList[i].Name] = i;
        }

        return d;
    }

    private static Dictionary<string, int> BuildIntrinsics()
    {
        var d = new Dictionary<string, int>(IntrinsicList.Length, StringComparer.Ordinal);
        foreach ((string name, Area area) in IntrinsicList)
        {
            d[name] = (int)area;
        }

        return d;
    }
}
