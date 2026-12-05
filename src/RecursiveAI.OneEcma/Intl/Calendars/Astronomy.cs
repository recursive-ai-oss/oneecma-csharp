namespace RecursiveAI.OneEcma.Intl.Calendars;

/// <summary>
/// Positions of the Sun and the Moon, used to place new moons and solar terms for the lunisolar calendars.
/// The series are the low-order periodic terms of the standard astronomical algorithms (apparent solar
/// longitude to about 0.01 degree; new moon times to a few seconds), with the Espenak and Meeus polynomials
/// for the difference between dynamical and universal time. Times are in days since 1970-01-01T00:00 UT.
/// </summary>
internal static class Astronomy
{
    private const double JdEpoch1970 = 2440587.5;
    private const double Deg = Math.PI / 180.0;

    /// <summary>ΔT = TT − UT in seconds for a decimal year.</summary>
    internal static double DeltaT(double y)
    {
        double t, u;
        if (y < -500) { u = (y - 1820) / 100; return -20 + 32 * u * u; }
        if (y < 500) { u = y / 100; return 10583.6 - 1014.41 * u + 33.78311 * u * u - 5.952053 * u * u * u - 0.1798452 * Math.Pow(u, 4) + 0.022174192 * Math.Pow(u, 5) + 0.0090316521 * Math.Pow(u, 6); }
        if (y < 1600) { u = (y - 1000) / 100; return 1574.2 - 556.01 * u + 71.23472 * u * u + 0.319781 * u * u * u - 0.8503463 * Math.Pow(u, 4) - 0.005050998 * Math.Pow(u, 5) + 0.0083572073 * Math.Pow(u, 6); }
        if (y < 1700) { t = y - 1600; return 120 - 0.9808 * t - 0.01532 * t * t + t * t * t / 7129; }
        if (y < 1800) { t = y - 1700; return 8.83 + 0.1603 * t - 0.0059285 * t * t + 0.00013336 * t * t * t - Math.Pow(t, 4) / 1174000; }
        if (y < 1860) { t = y - 1800; return 13.72 - 0.332447 * t + 0.0068612 * t * t + 0.0041116 * Math.Pow(t, 3) - 0.00037436 * Math.Pow(t, 4) + 0.0000121272 * Math.Pow(t, 5) - 0.0000001699 * Math.Pow(t, 6) + 0.000000000875 * Math.Pow(t, 7); }
        if (y < 1900) { t = y - 1860; return 7.62 + 0.5737 * t - 0.251754 * t * t + 0.01680668 * Math.Pow(t, 3) - 0.0004473624 * Math.Pow(t, 4) + Math.Pow(t, 5) / 233174; }
        if (y < 1920) { t = y - 1900; return -2.79 + 1.494119 * t - 0.0598939 * t * t + 0.0061966 * Math.Pow(t, 3) - 0.000197 * Math.Pow(t, 4); }
        if (y < 1941) { t = y - 1920; return 21.20 + 0.84493 * t - 0.076100 * t * t + 0.0020936 * Math.Pow(t, 3); }
        if (y < 1961) { t = y - 1950; return 29.07 + 0.407 * t - t * t / 233 + Math.Pow(t, 3) / 2547; }
        if (y < 1986) { t = y - 1975; return 45.45 + 1.067 * t - t * t / 260 - Math.Pow(t, 3) / 718; }
        if (y < 2005) { t = y - 2000; return 63.86 + 0.3345 * t - 0.060374 * t * t + 0.0017275 * Math.Pow(t, 3) + 0.000651814 * Math.Pow(t, 4) + 0.00002373599 * Math.Pow(t, 5); }
        if (y < 2050) { t = y - 2000; return 62.92 + 0.32217 * t + 0.005589 * t * t; }
        if (y < 2150) return -20 + 32 * ((y - 1820) / 100) * ((y - 1820) / 100) - 0.5628 * (2150 - y);
        u = (y - 1820) / 100;
        return -20 + 32 * u * u;
    }

    private static double DecimalYear(double utDays) => 1970 + utDays / 365.2425;

    /// <summary>The dynamical-time offset in days for a UT moment.</summary>
    private static double DeltaDays(double utDays) => DeltaT(DecimalYear(utDays)) / 86400.0;

    /// <summary>Apparent geocentric solar longitude in degrees [0, 360) at a UT moment.</summary>
    internal static double SolarLongitude(double utDays)
    {
        double jde = utDays + JdEpoch1970 + DeltaDays(utDays);
        double t = (jde - 2451545.0) / 36525.0;
        double l0 = 280.46646 + 36000.76983 * t + 0.0003032 * t * t;
        double m = (357.52911 + 35999.05029 * t - 0.0001537 * t * t) * Deg;
        double c = (1.914602 - 0.004817 * t - 0.000014 * t * t) * Math.Sin(m)
                 + (0.019993 - 0.000101 * t) * Math.Sin(2 * m)
                 + 0.000289 * Math.Sin(3 * m);
        double omega = (125.04 - 1934.136 * t) * Deg;
        double lon = l0 + c - 0.00569 - 0.00478 * Math.Sin(omega);
        lon %= 360.0;
        return lon < 0 ? lon + 360.0 : lon;
    }

    /// <summary>The UT moment at which the solar longitude first reaches <paramref name="target"/> after <paramref name="from"/> (within 40 days).</summary>
    internal static double SolarTermAfter(double from, double target)
    {
        double lo = from, hi = from + 40;
        for (int i = 0; i < 50; i++)
        {
            double mid = (lo + hi) / 2;
            double diff = ((SolarLongitude(mid) - target + 540.0) % 360.0) - 180.0; // negative before the term
            if (diff < 0) lo = mid; else hi = mid;
        }
        return (lo + hi) / 2;
    }

    /// <summary>The UT moment of the mean-corrected new moon number <paramref name="k"/> (k = 0 is 2000-01-06).</summary>
    internal static double NewMoon(long k)
    {
        double kk = k;
        double t = kk / 1236.85;
        double jde = 2451550.09766 + 29.530588861 * kk + 0.00015437 * t * t - 0.000000150 * t * t * t + 0.00000000073 * t * t * t * t;
        double e = 1 - 0.002516 * t - 0.0000074 * t * t;
        double m = (2.5534 + 29.10535670 * kk - 0.0000014 * t * t - 0.00000011 * t * t * t) * Deg;
        double mp = (201.5643 + 385.81693528 * kk + 0.0107582 * t * t + 0.00001238 * t * t * t - 0.000000058 * t * t * t * t) * Deg;
        double f = (160.7108 + 390.67050284 * kk - 0.0016118 * t * t - 0.00000227 * t * t * t + 0.000000011 * t * t * t * t) * Deg;
        double om = (124.7746 - 1.56375588 * kk + 0.0020672 * t * t + 0.00000215 * t * t * t) * Deg;
        double e2 = e * e;
        double corr =
            -0.40720 * Math.Sin(mp)
            + 0.17241 * e * Math.Sin(m)
            + 0.01608 * Math.Sin(2 * mp)
            + 0.01039 * Math.Sin(2 * f)
            + 0.00739 * e * Math.Sin(mp - m)
            - 0.00514 * e * Math.Sin(mp + m)
            + 0.00208 * e2 * Math.Sin(2 * m)
            - 0.00111 * Math.Sin(mp - 2 * f)
            - 0.00057 * Math.Sin(mp + 2 * f)
            + 0.00056 * e * Math.Sin(2 * mp + m)
            - 0.00042 * Math.Sin(3 * mp)
            + 0.00042 * e * Math.Sin(m + 2 * f)
            + 0.00038 * e * Math.Sin(m - 2 * f)
            - 0.00024 * e * Math.Sin(2 * mp - m)
            - 0.00017 * Math.Sin(om)
            - 0.00007 * Math.Sin(mp + 2 * m)
            + 0.00004 * Math.Sin(2 * mp - 2 * f)
            + 0.00004 * Math.Sin(3 * m)
            + 0.00003 * Math.Sin(mp + m - 2 * f)
            + 0.00003 * Math.Sin(2 * mp + 2 * f)
            - 0.00003 * Math.Sin(mp + m + 2 * f)
            + 0.00003 * Math.Sin(mp - m + 2 * f)
            - 0.00002 * Math.Sin(mp - m - 2 * f)
            - 0.00002 * Math.Sin(3 * mp + m)
            + 0.00002 * Math.Sin(4 * mp);
        double a1 = (299.77 + 0.107408 * kk - 0.009173 * t * t) * Deg;
        double add =
            0.000325 * Math.Sin(a1)
            + 0.000165 * Math.Sin((251.88 + 0.016321 * kk) * Deg)
            + 0.000164 * Math.Sin((251.83 + 26.651886 * kk) * Deg)
            + 0.000126 * Math.Sin((349.42 + 36.412478 * kk) * Deg)
            + 0.000110 * Math.Sin((84.66 + 18.206239 * kk) * Deg)
            + 0.000062 * Math.Sin((141.74 + 53.303771 * kk) * Deg)
            + 0.000060 * Math.Sin((207.14 + 2.453732 * kk) * Deg)
            + 0.000056 * Math.Sin((154.84 + 7.306860 * kk) * Deg)
            + 0.000047 * Math.Sin((34.52 + 27.261239 * kk) * Deg)
            + 0.000042 * Math.Sin((207.19 + 0.121824 * kk) * Deg)
            + 0.000040 * Math.Sin((291.34 + 1.844379 * kk) * Deg)
            + 0.000037 * Math.Sin((161.72 + 24.198154 * kk) * Deg)
            + 0.000035 * Math.Sin((239.56 + 25.513099 * kk) * Deg)
            + 0.000023 * Math.Sin((331.55 + 3.592518 * kk) * Deg);
        double jdTt = jde + corr + add;
        double approxUt = jdTt - JdEpoch1970;
        return approxUt - DeltaDays(approxUt);
    }

    /// <summary>The index k of the new moon nearest to a UT moment.</summary>
    internal static long NewMoonIndexNear(double utDays) => (long)Math.Round((utDays - 10957.5 - 5.5) / 29.530588861);
}
