namespace RecursiveAI.OneEcma.RegExp;

/// <summary>Opcodes of the backtracking matcher. Operand layouts are in docs/regexp.md.</summary>
internal static class Op
{
    internal const int Char = 1;
    internal const int Any = 2;
    internal const int Set = 3;
    internal const int Bol = 4;
    internal const int Eol = 5;
    internal const int WordBoundary = 6;
    internal const int Split = 7;
    internal const int Jmp = 8;
    internal const int Mark = 9;
    internal const int EndGroup = 10;
    internal const int Clear = 11;
    internal const int Backref = 12;
    internal const int LookStart = 13;
    internal const int LookEnd = 14;
    internal const int SetReg = 15;
    internal const int LoopSplit = 16;
    internal const int LoopEnd = 17;
    internal const int EmptyCheck = 18;
    internal const int Repeat = 19;
    internal const int Strings = 20;
    internal const int Match = 21;
    internal const int Text = 22;

    // Flag bits of the 'fl' operand of the character-consuming opcodes.
    internal const int FlagBack = 1;
    internal const int FlagIgnoreCase = 2;
    internal const int FlagDotAll = 4;

    // Kinds of single-character matcher used by Repeat.
    internal const int KindChar = 0;
    internal const int KindAny = 1;
    internal const int KindSet = 2;

    /// <summary>Ints an instruction occupies, opcode included.</summary>
    internal static int Length(int op) => op switch
    {
        Match => 1,
        Any or Bol or Eol or Split or Jmp or Mark or LookEnd or EmptyCheck or Text => 2,
        Char or Set or WordBoundary or Clear or Backref or LookStart or SetReg or Strings => 3,
        EndGroup => 4,
        LoopEnd => 5,
        LoopSplit => 6,
        Repeat => 7,
        _ => throw new InvalidOperationException("Corrupt RegExp program."),
    };
}

/// <summary>A compiled character set with the flags that decide how a character is tested against it.</summary>
internal sealed class CharClass
{
    internal CharClass(RangeSet set, bool invert, bool ignoreCase, bool unicode = false)
    {
        Set = set;
        Invert = invert;
        IgnoreCase = ignoreCase;
        ulong lo = 0;
        ulong hi = 0;
        for (int c = 0; c < 128; c++)
        {
            if (set.Contains(ignoreCase ? RegExpUnicode.Canonicalize(c, unicode) : c) != invert)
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
        }

        AsciiLow = lo;
        AsciiHigh = hi;
    }

    internal RangeSet Set { get; }

    internal bool Invert { get; }

    internal bool IgnoreCase { get; }

    /// <summary>Which of the units 0 to 63 match, with canonicalization and invert already applied.</summary>
    internal ulong AsciiLow { get; }

    /// <summary>The same for units 64 to 127.</summary>
    internal ulong AsciiHigh { get; }

    /// <summary>False only when no unit or code point from 128 up can match.</summary>
    internal bool MayMatchNonAscii(bool unicode) =>
        Invert || (IgnoreCase && unicode) || (!Set.IsEmpty && Set.Last(Set.RangeCount - 1) >= 128);

    /// <summary>CharacterSetMatcher steps k-n (22.2.2.7.1): canonicalize, look up, apply invert.</summary>
    internal bool Matches(int c, char[]? canon, bool unicode)
    {
        if (c < 64)
        {
            return ((AsciiLow >> c) & 1) != 0;
        }

        if (c < 128)
        {
            return ((AsciiHigh >> (c - 64)) & 1) != 0;
        }

        if (IgnoreCase)
        {
            c = c <= 0xFFFF ? canon![c] : (unicode ? RegExpUnicode.Canonicalize(c, true) : c);
        }

        return Set.Contains(c) != Invert;
    }
}

/// <summary>
/// A set of multi-character strings (a v-mode class with \q{..} or a property of strings), as a trie over
/// canonicalized code points so the matcher can find the longest string that fits at a position.
/// </summary>
internal sealed class StringTrie
{
    private readonly List<int[]> _keys = [];
    private readonly List<int[]> _next = [];
    private readonly List<bool> _terminal = [];

    private StringTrie()
    {
    }

    internal int NodeCount => _keys.Count;

    internal bool IsTerminal(int node) => _terminal[node];

    /// <summary>The child of <paramref name="node"/> under <paramref name="cp"/>, or -1.</summary>
    internal int Child(int node, int cp)
    {
        int[] k = _keys[node];
        int i = Array.BinarySearch(k, cp);
        return i >= 0 ? _next[node][i] : -1;
    }

    internal static StringTrie Build(string[] strings, bool ignoreCase, bool back)
    {
        var children = new List<SortedDictionary<int, int>> { new() };
        var terminal = new List<bool> { false };
        foreach (string s in strings)
        {
            var cps = new List<int>();
            for (int i = 0; i < s.Length; i++)
            {
                int cp = s[i];
                if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                {
                    cp = char.ConvertToUtf32(s[i], s[i + 1]);
                    i++;
                }

                cps.Add(ignoreCase ? RegExpUnicode.Canonicalize(cp, true) : cp);
            }

            if (back)
            {
                cps.Reverse();
            }

            int node = 0;
            foreach (int cp in cps)
            {
                if (!children[node].TryGetValue(cp, out int next))
                {
                    next = children.Count;
                    children[node][cp] = next;
                    children.Add([]);
                    terminal.Add(false);
                }

                node = next;
            }

            terminal[node] = true;
        }

        var t = new StringTrie();
        for (int n = 0; n < children.Count; n++)
        {
            t._keys.Add([.. children[n].Keys]);
            t._next.Add([.. children[n].Values]);
            t._terminal.Add(terminal[n]);
        }

        return t;
    }
}

/// <summary>The immutable result of compilation: bytecode plus the tables it refers to.</summary>
internal sealed class CompiledProgram
{
    internal CompiledProgram(int[] code, string[] texts, CharClass[] classes, StringTrie[] tries, int[][] backrefs, int regCount, int groupCount, bool unicode, bool usesIgnoreCase)
    {
        Code = code;
        Texts = texts;
        First = FirstSet.Analyze(code, classes, texts, unicode);
        Prefix = FirstSet.Prefix(code, texts);
        Classes = classes;
        Tries = tries;
        Backrefs = backrefs;
        RegCount = regCount;
        GroupCount = groupCount;
        Unicode = unicode;
        UsesIgnoreCase = usesIgnoreCase;
    }

    internal int[] Code { get; }

    /// <summary>The literal runs the Text instructions compare.</summary>
    internal string[] Texts { get; }

    /// <summary>For the instruction at each index, what a match from there on can start with; null when unknown.</summary>
    internal FirstSet?[] First { get; }

    /// <summary>Literal text every match starts with; may be empty.</summary>
    internal string Prefix { get; }

    internal CharClass[] Classes { get; }

    internal StringTrie[] Tries { get; }

    internal int[][] Backrefs { get; }

    /// <summary>Registers: two per capture group (including group 0), then group-start temporaries and loop counters.</summary>
    internal int RegCount { get; }

    internal int GroupCount { get; }

    /// <summary>True for u and v patterns: the matcher reads code points.</summary>
    internal bool Unicode { get; }

    internal bool UsesIgnoreCase { get; }

    /// <summary>Reusable buffers, so repeated matching does not allocate its stack every call.</summary>
    internal sealed class Scratch
    {
        internal int[] Stack { get; set; } = new int[256];
    }
}
