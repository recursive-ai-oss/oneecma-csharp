namespace RecursiveAI.OneEcma.Intl;

internal static partial class SubMinuteOffsets
{
    private static Dictionary<string, (long FromMs, long ToMs, int OffsetMs)[]>? _byZone;

    /// <summary>The exact offset of a zone at an instant when tzdata gives it seconds; false when the offset is a whole number of minutes.</summary>
    internal static bool TryGet(string zoneId, double epochMs, out int offsetMs)
    {
        offsetMs = 0;
        Dictionary<string, (long FromMs, long ToMs, int OffsetMs)[]> map = _byZone ??= Build();
        if (!map.TryGetValue(zoneId, out var periods))
        {
            return false;
        }

        foreach (var p in periods)
        {
            if (epochMs >= p.FromMs && epochMs < p.ToMs)
            {
                offsetMs = p.OffsetMs;
                return true;
            }
        }

        return false;
    }

    private static Dictionary<string, (long FromMs, long ToMs, int OffsetMs)[]> Build()
    {
        var map = new Dictionary<string, (long FromMs, long ToMs, int OffsetMs)[]>(StringComparer.Ordinal);
        foreach (var g in Groups)
        {
            foreach (string name in g.Names)
            {
                map[name] = g.Periods;
            }
        }

        return map;
    }
}
