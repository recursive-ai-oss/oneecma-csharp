namespace RecursiveAI.OneEcma.Intl;

/// <summary>
/// Finds the next or previous UTC offset change of a zone by sampling a host's offset function. It is the default behind
/// <see cref="IJsHost.TryGetTimeZoneTransition"/>: coarse steps find an interval whose ends differ in offset, then bisection narrows it to the
/// millisecond. Hosts with the zone rules at hand answer directly instead.
/// </summary>
internal static class TimeZoneTransitions
{
    private const double Day = 86400000.0;
    private const double StepMs = 4 * Day;                          // shorter than any pair of transitions in current rules
    private static readonly double ForwardLimitMs = Date(2200);     // the sampled rules end here; zones with none until then have none
    private static readonly double BackwardLimitMs = Date(1800);

    private static double Date(int year) => Calendars.Iso.DaysFromCivil(year, 1, 1) * Day;

    /// <summary>The first transition strictly after (forward) or before (backward) <paramref name="epochMs"/>.</summary>
    internal static bool Find(IJsHost host, string zoneId, double epochMs, bool forward, out double transitionMs)
    {
        transitionMs = double.NaN;
        if (!host.TryGetTimeZoneOffset(zoneId, epochMs, out _, out _))
        {
            return false;
        }

        double from = Math.Floor(epochMs);
        if (forward)
        {
            double limit = Math.Max(ForwardLimitMs, from + 366 * Day);
            double a = from;
            while (a < limit)
            {
                double b = Math.Min(a + StepMs, limit);
                if (Offset(host, zoneId, b) != Offset(host, zoneId, a))
                {
                    transitionMs = Bisect(host, zoneId, a, b);
                    return true;
                }

                a = b;
            }
        }
        else
        {
            double to = Math.Ceiling(epochMs);
            double limit = Math.Min(BackwardLimitMs, to - 366 * Day);
            double b = to - 1; // offset at the last millisecond before the instant
            while (b > limit)
            {
                double a = Math.Max(b - StepMs, limit);
                if (Offset(host, zoneId, a) != Offset(host, zoneId, b))
                {
                    transitionMs = Bisect(host, zoneId, a, b);
                    return true;
                }

                b = a;
            }
        }

        return true;
    }

    private static int Offset(IJsHost host, string zoneId, double ms) =>
        host.TryGetTimeZoneOffset(zoneId, ms, out int offset, out _) ? offset : 0;

    // The offset at a differs from the offset at b; returns the first millisecond whose offset equals the offset at b.
    private static double Bisect(IJsHost host, string zoneId, double a, double b)
    {
        int atA = Offset(host, zoneId, a);
        double lo = a, hi = b;
        while (hi - lo > 1)
        {
            double mid = Math.Floor((lo + hi) / 2);
            if (Offset(host, zoneId, mid) == atA) lo = mid; else hi = mid;
        }

        return hi;
    }
}
