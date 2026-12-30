using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;

namespace RecursiveAI.OneEcma;

/// <summary>Number-to-string and string-to-number conversions of ECMA-262 (6.1.6.1.20 Number::toString and 7.1.4.1.1 StringToNumber).</summary>
internal static class NumberConv
{
    private static readonly NumberFormatInfo Inv = NumberFormatInfo.InvariantInfo;

    /// <summary>Number::toString(x, 10): shortest round-trip digits, then the spec's exponent rules.</summary>
    internal static string ToString(double m)
    {
        if (double.IsNaN(m))
        {
            return "NaN";
        }

        if (m == 0)
        {
            return "0";
        }

        if (double.IsInfinity(m))
        {
            return m > 0 ? "Infinity" : "-Infinity";
        }

        if (m == Math.Floor(m) && Math.Abs(m) < 1e15)
        {
            return ((long)m).ToString(Inv);
        }

        bool neg = m < 0;
        string r = Math.Abs(m).ToString("R", Inv);
        DigitsAndExponent(r, out string digits, out int n);
        int k = digits.Length;
        var sb = new StringBuilder();
        if (neg)
        {
            sb.Append('-');
        }

        if (k <= n && n <= 21)
        {
            sb.Append(digits).Append('0', n - k);
        }
        else if (0 < n && n <= 21)
        {
            sb.Append(digits, 0, n).Append('.').Append(digits, n, k - n);
        }
        else if (-6 < n && n <= 0)
        {
            sb.Append("0.").Append('0', -n).Append(digits);
        }
        else
        {
            int e = n - 1;
            sb.Append(digits[0]);
            if (k > 1)
            {
                sb.Append('.').Append(digits, 1, k - 1);
            }

            sb.Append('e').Append(e < 0 ? '-' : '+').Append(Math.Abs(e).ToString(Inv));
        }

        return sb.ToString();
    }

    /// <summary>Splits .NET's round-trip text into significant digits and the exponent n such that value = 0.digits × 10^n.</summary>
    internal static void DigitsAndExponent(string r, out string digits, out int n)
    {
        int exp = 0;
        int ePos = r.IndexOfAny(['E', 'e']);
        string mant = r;
        if (ePos >= 0)
        {
            exp = int.Parse(r.AsSpan(ePos + 1), NumberStyles.AllowLeadingSign, Inv);
            mant = r[..ePos];
        }

        int dot = mant.IndexOf('.');
        string intPart = dot >= 0 ? mant[..dot] : mant;
        string frac = dot >= 0 ? mant[(dot + 1)..] : "";
        string all = intPart + frac;
        int pointPos = intPart.Length + exp;
        int lead = 0;
        while (lead < all.Length - 1 && all[lead] == '0')
        {
            lead++;
        }

        all = all[lead..];
        pointPos -= lead;
        all = all.TrimEnd('0');
        if (all.Length == 0)
        {
            all = "0";
        }

        digits = all;
        n = pointPos;
    }

    internal static bool IsJsWhitespace(char c) =>
        c is ' ' or '\t' or '\n' or '\r' or '\v' or '\f' or '\u00A0' or '\uFEFF' or '\u2028' or '\u2029' || (c > 127 && char.GetUnicodeCategory(c) == UnicodeCategory.SpaceSeparator);

    internal static string TrimJs(string s)
    {
        int a = 0;
        int b = s.Length;
        while (a < b && IsJsWhitespace(s[a]))
        {
            a++;
        }

        while (b > a && IsJsWhitespace(s[b - 1]))
        {
            b--;
        }

        return a == 0 && b == s.Length ? s : s[a..b];
    }

    /// <summary>StringToNumber (7.1.4.1.1).</summary>
    internal static double StringToNumber(string str)
    {
        // It reads all of the text, and an operator such as unary plus gets here without a built-in call: a long one costs fuel by length.
        if (str.Length >= Agent.LongTextChars)
        {
            Agent.ChargeText(str.Length >> 4);
        }

        string s = TrimJs(str);
        if (s.Length == 0)
        {
            return 0;
        }

        if (s.Length > 2 && s[0] == '0')
        {
            int radix = s[1] switch { 'x' or 'X' => 16, 'o' or 'O' => 8, 'b' or 'B' => 2, _ => 0 };
            if (radix != 0)
            {
                for (int i = 2; i < s.Length; i++)
                {
                    int d = DigitValue(s[i]);
                    if (d < 0 || d >= radix)
                    {
                        return double.NaN;
                    }
                }

                return FromPowerOfTwoDigits(s.AsSpan(2), BitOperations.Log2((uint)radix));
            }
        }

        int p = 0;
        bool neg = false;
        if (s[0] is '+' or '-')
        {
            neg = s[0] == '-';
            p = 1;
        }

        if (string.CompareOrdinal(s, p, "Infinity", 0, 8) == 0 && s.Length == p + 8)
        {
            return neg ? double.NegativeInfinity : double.PositiveInfinity;
        }

        int start = p;
        int digits = 0;
        while (p < s.Length && s[p] is >= '0' and <= '9')
        {
            p++;
            digits++;
        }

        if (p < s.Length && s[p] == '.')
        {
            p++;
            while (p < s.Length && s[p] is >= '0' and <= '9')
            {
                p++;
                digits++;
            }
        }

        if (digits == 0)
        {
            return double.NaN;
        }

        if (p < s.Length && s[p] is 'e' or 'E')
        {
            p++;
            if (p < s.Length && s[p] is '+' or '-')
            {
                p++;
            }

            int ed = 0;
            while (p < s.Length && s[p] is >= '0' and <= '9')
            {
                p++;
                ed++;
            }

            if (ed == 0)
            {
                return double.NaN;
            }
        }

        if (p != s.Length)
        {
            return double.NaN;
        }

        double result = double.Parse(s.AsSpan(start), NumberStyles.Float, Inv);
        return neg ? -result : result;
    }

    // The nearest double (ties to even) to digits of radix 2, 8 or 16, infinity beyond the range (6.1.6.1: the mathematical value,
    // then one rounding). The first 61 bits or more are kept, and of the rest only how many there are and whether any is set.
    private static double FromPowerOfTwoDigits(ReadOnlySpan<char> digits, int bitsPerDigit)
    {
        ulong top = 0;
        int dropped = 0;
        bool sticky = false;
        foreach (char c in digits)
        {
            uint d = (uint)DigitValue(c);
            if (top >> (64 - bitsPerDigit) == 0)
            {
                top = (top << bitsPerDigit) | d;
            }
            else
            {
                dropped += bitsPerDigit;
                sticky |= d != 0;
            }
        }

        // Bits were dropped only once top held at least 61, so the lowest one stands for them below the rounding position.
        if (sticky)
        {
            top |= 1;
        }

        return Math.ScaleB((double)top, dropped);
    }

    internal static int DigitValue(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'z' => c - 'a' + 10,
        >= 'A' and <= 'Z' => c - 'A' + 10,
        _ => -1,
    };

    /// <summary>StringToBigInt (7.1.14); returns false when the text is not a StringIntegerLiteral.</summary>
    internal static bool TryStringToBigInt(string str, out BigInteger result)
    {
        string s = TrimJs(str);
        result = BigInteger.Zero;
        if (s.Length == 0)
        {
            return true;
        }

        int radix = 10;
        int p = 0;
        bool neg = false;
        if (s.Length > 2 && s[0] == '0' && s[1] is 'x' or 'X' or 'o' or 'O' or 'b' or 'B')
        {
            radix = s[1] is 'x' or 'X' ? 16 : s[1] is 'o' or 'O' ? 8 : 2;
            p = 2;
        }
        else if (s[0] is '+' or '-')
        {
            neg = s[0] == '-';
            p = 1;
        }

        if (p >= s.Length)
        {
            return false;
        }

        for (int q = p; q < s.Length; q++)
        {
            int d = DigitValue(s[q]);
            if (d < 0 || d >= radix)
            {
                return false;
            }
        }

        BigInteger v = BigMath.ParseDigits(s.AsSpan(p), radix, DigitValue);

        result = neg ? -v : v;
        return true;
    }

    private const string Digits36 = "0123456789abcdefghijklmnopqrstuvwxyz";

    // A sign and the 64 binary digits an integer part below 2^64 can have.
    private const int IntegerRoom = 65;

    /// <summary>Number::toString for an arbitrary radix (used by Number.prototype.toString and BigInt).</summary>
    internal static string ToRadixString(double value, int radix)
    {
        if (double.IsNaN(value) || double.IsInfinity(value) || value == 0)
        {
            return ToString(value);
        }

        double v = Math.Abs(value);
        double ip = Math.Floor(v);
        if (ip >= 18446744073709551616.0)
        {
            // A double this large is an integer, so there is no fraction.
            return LargeToRadixString(value < 0, new BigInteger(ip), radix);
        }

        if (v != ip)
        {
            return FractionToRadixString(value < 0, v, ip, radix);
        }

        Span<char> text = stackalloc char[IntegerRoom];
        return new string(text[WriteInteger(text, value < 0, (ulong)ip, radix)..]);
    }

    // Writes the sign and digits so that they end where the span ends; returns where they start.
    private static int WriteInteger(Span<char> text, bool neg, ulong n, int radix)
    {
        int start = text.Length;
        do
        {
            text[--start] = Digits36[(int)(n % (uint)radix)];
            n /= (uint)radix;
        }
        while (n != 0);

        if (neg)
        {
            text[--start] = '-';
        }

        return start;
    }

    // Apart from ToRadixString, so that integers do not pay for clearing this buffer.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string FractionToRadixString(bool neg, double v, double ip, int radix)
    {
        // The integer part, the point and at most 1100 fraction digits.
        Span<char> text = stackalloc char[IntegerRoom + 1 + 1100];
        int start = WriteInteger(text[..IntegerRoom], neg, (ulong)ip, radix);
        int end = IntegerRoom;
        text[end++] = '.';
        double fp = v - ip;
        double delta = Math.Max(0.5 * (BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(v) + 1) - v), double.Epsilon);
        int count = 0;
        do
        {
            fp *= radix;
            delta *= radix;
            int d = (int)fp;
            text[end++] = Digits36[d];
            fp -= d;
            if (fp > 0.5 || (fp == 0.5 && (d & 1) == 1))
            {
                if (fp + delta > 1)
                {
                    // Round up and propagate the carry.
                    int i = end - 1;
                    while (true)
                    {
                        if (text[i] == '.')
                        {
                            break;
                        }

                        int dv = DigitValue(text[i]) + 1;
                        if (dv < radix)
                        {
                            text[i] = Digits36[dv];
                            break;
                        }

                        end = i;
                        i--;
                    }

                    break;
                }
            }
        }
        while (fp >= delta && ++count < 1100);

        return new string(text[start..end]);
    }

    private static string LargeToRadixString(bool neg, BigInteger n, int radix)
    {
        // At most 1024 binary digits and a sign.
        Span<char> text = stackalloc char[1025];
        int start = text.Length;
        while (n > 0)
        {
            text[--start] = Digits36[(int)(n % radix)];
            n /= radix;
        }

        if (neg)
        {
            text[--start] = '-';
        }

        return new string(text[start..]);
    }
}
