using System.Buffers;
using System.Text;

namespace RecursiveAI.OneEcma.RegExp;

/// <summary>
/// The code units a piece of a program can start with, used to skip positions and branches that cannot match. It is
/// exact for ASCII or a superset of it, and all non-ASCII units share one answer. A program part that may match
/// without consuming, or that the analysis does not follow, has no first set (null).
/// </summary>
internal sealed class FirstSet
{
    private readonly ulong _lo;
    private readonly ulong _hi;
    private readonly bool _nonAscii;
    private SearchValues<char>? _search;

    private FirstSet(ulong lo, ulong hi, bool nonAscii)
    {
        _lo = lo;
        _hi = hi;
        _nonAscii = nonAscii;
    }

    internal bool Test(char c) => c < 64 ? ((_lo >> c) & 1) != 0 : c < 128 ? ((_hi >> (c - 64)) & 1) != 0 : _nonAscii;

    /// <summary>The first index at or after <paramref name="start"/> whose unit is in the set, or -1.</summary>
    internal int IndexIn(string s, int start)
    {
        // SearchValues lists units, so a set holding all non-ASCII units is searched through its ASCII complement.
        SearchValues<char> values = _search ??= BuildSearch();
        ReadOnlySpan<char> rest = s.AsSpan(start);
        int i = _nonAscii ? rest.IndexOfAnyExcept(values) : rest.IndexOfAny(values);
        return i < 0 ? -1 : start + i;
    }

    private SearchValues<char> BuildSearch()
    {
        Span<char> chars = stackalloc char[128];
        int n = 0;
        for (int c = 0; c < 128; c++)
        {
            if (Test((char)c) != _nonAscii)
            {
                chars[n++] = (char)c;
            }
        }

        return SearchValues.Create(chars[..n]);
    }

    private static FirstSet? Make(ulong lo, ulong hi, bool nonAscii) =>
        nonAscii && lo == ulong.MaxValue && hi == ulong.MaxValue ? null : new FirstSet(lo, hi, nonAscii);

    private static FirstSet? Union(FirstSet? a, FirstSet? b) =>
        a is null || b is null ? null
        : a.Covers(b) ? a
        : b.Covers(a) ? b
        : Make(a._lo | b._lo, a._hi | b._hi, a._nonAscii || b._nonAscii);

    private bool Covers(FirstSet other) => (other._lo & ~_lo) == 0 && (other._hi & ~_hi) == 0 && (_nonAscii || !other._nonAscii);

    private static FirstSet? OfChar(int cp, int fl, bool unicode)
    {
        if (cp >= 128)
        {
            // Canonicalize never maps a non-ASCII unit to ASCII without u or v; with them U+017F and U+212A fold to s and k.
            if ((fl & Op.FlagIgnoreCase) != 0 && unicode)
            {
                return null;
            }

            return s_nonAscii;
        }

        // Most pattern characters are plain ASCII matched with its case, and the set for one is the same in every pattern.
        bool ic = (fl & Op.FlagIgnoreCase) != 0;
        if (!ic && s_single[cp] is { } known)
        {
            return known;
        }

        ulong lo = 0;
        ulong hi = 0;
        for (int c = 0; c < 128; c++)
        {
            if ((ic ? RegExpUnicode.Canonicalize(c, unicode) : c) == cp)
            {
                Set(ref lo, ref hi, c);
            }
        }

        var set = new FirstSet(lo, hi, ic && unicode);
        if (!ic)
        {
            s_single[cp] = set;
        }

        return set;
    }

    private static readonly FirstSet s_nonAscii = new(0, 0, true);
    private static readonly FirstSet?[] s_single = new FirstSet?[128];

    private static void Set(ref ulong lo, ref ulong hi, int c)
    {
        if (c < 64)
        {
            lo |= 1UL << c;
        }
        else
        {
            hi |= 1UL << (c - 64);
        }
    }

    private static FirstSet? OfAtom(int kind, int arg, int fl, CharClass[] classes, bool unicode)
    {
        switch (kind)
        {
            case Op.KindChar:
                return OfChar(arg, fl, unicode);
            case Op.KindSet:
                CharClass cls = classes[arg];
                return Make(cls.AsciiLow, cls.AsciiHigh, cls.MayMatchNonAscii(unicode));
            default:
                return null;
        }
    }

    /// <summary>
    /// The first set of the program from each instruction on. All jumps but the one back to a counted loop head go
    /// forward, so one pass from the last instruction to the first is enough; a path that reaches that jump, the end
    /// of a lookaround or the end of the program consumed nothing and so has no first set.
    /// </summary>
    internal static FirstSet?[] Analyze(int[] code, CharClass[] classes, string[] texts, bool unicode)
    {
        var starts = new List<int>();
        for (int pc = 0; pc < code.Length; pc += Op.Length(code[pc]))
        {
            starts.Add(pc);
        }

        var first = new FirstSet?[code.Length];
        for (int i = starts.Count - 1; i >= 0; i--)
        {
            int pc = starts[i];
            switch (code[pc])
            {
                case Op.Char:
                    first[pc] = (code[pc + 2] & Op.FlagBack) != 0 ? null : OfChar(code[pc + 1], code[pc + 2], unicode);
                    break;
                case Op.Text:
                    first[pc] = OfChar(texts[code[pc + 1]][0], 0, unicode);
                    break;
                case Op.Set:
                    first[pc] = (code[pc + 2] & Op.FlagBack) != 0 ? null : OfAtom(Op.KindSet, code[pc + 1], code[pc + 2], classes, unicode);
                    break;
                case Op.Bol:
                case Op.Eol:
                case Op.Mark:
                case Op.EmptyCheck:
                    first[pc] = first[pc + 2];
                    break;
                case Op.WordBoundary:
                case Op.Clear:
                case Op.SetReg:
                    first[pc] = first[pc + 3];
                    break;
                case Op.EndGroup:
                    first[pc] = first[pc + 4];
                    break;
                case Op.LookStart:
                    // A lookaround is zero width, so what starts after it is a superset of what starts the whole.
                    first[pc] = first[code[pc + 2]];
                    break;
                case Op.Jmp:
                    first[pc] = code[pc + 1] > pc ? first[code[pc + 1]] : null;
                    break;
                case Op.Split:
                    first[pc] = Union(first[pc + 2], first[code[pc + 1]]);
                    break;
                case Op.LoopSplit:
                    first[pc] = code[pc + 2] > 0 ? first[pc + 6] : Union(first[pc + 6], first[code[pc + 5]]);
                    break;
                case Op.Repeat:
                {
                    FirstSet? atom = (code[pc + 3] & Op.FlagBack) != 0 ? null : OfAtom(code[pc + 1], code[pc + 2], code[pc + 3], classes, unicode);
                    bool backwards = (code[pc + 3] & Op.FlagBack) != 0;
                    first[pc] = backwards ? null : code[pc + 4] > 0 ? atom : code[pc + 5] == 0 ? first[pc + 7] : Union(atom, first[pc + 7]);
                    break;
                }

                default:
                    first[pc] = null;
                    break;
            }
        }

        return first;
    }

    /// <summary>The literal text every match of the program starts with, or an empty string.</summary>
    internal static string Prefix(int[] code, string[] texts)
    {
        var sb = new StringBuilder();
        for (int pc = 0; pc < code.Length;)
        {
            switch (code[pc])
            {
                case Op.Mark:
                case Op.WordBoundary:
                case Op.EndGroup:
                    break;
                case Op.Text:
                    sb.Append(texts[code[pc + 1]]);
                    break;
                case Op.Char when code[pc + 2] == 0 && code[pc + 1] <= 0xFFFF && !char.IsSurrogate((char)code[pc + 1]):
                    sb.Append((char)code[pc + 1]);
                    break;
                default:
                    return sb.ToString();
            }

            pc += Op.Length(code[pc]);
        }

        return sb.ToString();
    }
}
