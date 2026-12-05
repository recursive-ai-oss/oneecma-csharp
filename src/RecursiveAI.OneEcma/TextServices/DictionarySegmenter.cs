using RecursiveAI.OneEcma.Intl.Data;

namespace RecursiveAI.OneEcma.TextServices;

/// <summary>
/// Dictionary word segmentation for the scripts UAX #29 cannot break by rule: Thai, Lao, Khmer, Burmese and
/// Han with kana (UAX #29 section 4.1 and ECMA-402 leave the locale-sensitive refinement to the implementation).
/// A run of one script is split by dynamic programming over the word list of that script. This is our own
/// matcher over data derived from published word lists, so its output is plausible rather than identical to any
/// other implementation's; docs/text-services.md describes the rules.
/// </summary>
internal static class DictionarySegmenter
{
    // Characters looked at per call. The best split of the first words does not depend on text far ahead.
    private const int Window = 128;

    // Cost of text no word covers, in the units of the Chinese/Japanese list (frequent words cost 30 to 100).
    private const int UnknownCost = 255;

    private const int ThaiClass = 1, LaoClass = 2, KhmerClass = 3, MyanmarClass = 4, CjClass = 5;

    /// <summary>The dictionary script of a code point, or 0 when the character is not segmented by dictionary.</summary>
    internal static int ClassOf(int cp)
    {
        if (cp < 0x0E00)
        {
            return 0;
        }

        return cp switch
        {
            <= 0x0E7F => ThaiClass,
            <= 0x0EFF => LaoClass,
            >= 0x1000 and <= 0x109F => MyanmarClass,
            >= 0x1780 and <= 0x17FF => KhmerClass,
            >= 0x3005 and <= 0x3007 and not 0x3006 => CjClass,
            >= 0x3041 and <= 0x309F => CjClass,
            >= 0x30A0 and <= 0x30FF and not 0x30FB => CjClass,
            >= 0x31F0 and <= 0x31FF => CjClass,
            >= 0x3400 and <= 0x4DBF => CjClass,
            >= 0x4E00 and <= 0x9FFF => CjClass,
            >= 0xA9E0 and <= 0xA9FF => MyanmarClass,
            >= 0xAA60 and <= 0xAA7F => MyanmarClass,
            >= 0xF900 and <= 0xFAFF => CjClass,
            >= 0xFF66 and <= 0xFF9F => CjClass,
            >= 0x1B000 and <= 0x1B16F => CjClass,
            >= 0x20000 and <= 0x323AF => CjClass,
            _ => 0,
        };
    }

    /// <summary>True for a dictionary-script character that counts as a letter for isWordLike: not a mark, sign or punctuation of those scripts.</summary>
    internal static bool IsLetter(WordBreak wb, int cp) =>
        ClassOf(cp) != 0 && wb is not (WordBreak.Extend or WordBreak.Format or WordBreak.ZWJ or WordBreak.Numeric)
        && cp is not (0x0E3F or 0x0E4F or 0x0E5A or 0x0E5B) and not (>= 0x17D4 and <= 0x17DB) and not (>= 0x104A and <= 0x104F);

    private static bool IsKatakana(int cp) => cp is (>= 0x30A1 and <= 0x30FA) or (>= 0x30FC and <= 0x30FF) or (>= 0x31F0 and <= 0x31FF) or (>= 0xFF66 and <= 0xFF9F);

    /// <summary>
    /// The end of the word that starts at <paramref name="start"/>, whose first character has dictionary class <paramref name="cls"/>.
    /// </summary>
    internal static int NextWordEnd(ReadOnlySpan<char> text, int start, int cls)
    {
        BreakData data = CldrData.Breaks;

        // The window: the run of this script from start, at most Window characters, never ending inside a cluster.
        int end = start;
        while (end < text.Length)
        {
            int cp = Utf16.CodePointAt(text, end, out int len);
            WordBreak wb = data.WordBreakOf(cp);
            bool ignorable = wb is WordBreak.Extend or WordBreak.Format or WordBreak.ZWJ;
            if (wb == WordBreak.Numeric || (ClassOf(cp) != cls && !(ignorable && end > start)))
            {
                break;
            }

            if (end - start >= Window && !ignorable)
            {
                break;
            }

            end += len;
        }

        ReadOnlySpan<char> run = text[start..end];
        int n = run.Length;
        WordDictionary dict = CldrData.Dictionary(cls switch { ThaiClass => "thai", LaoClass => "lao", KhmerClass => "khmer", MyanmarClass => "myanmar", _ => "cj" });
        bool costs = dict.HasCosts;

        // best[i]: lowest cost of splitting run[i..]; next[i]: where the first piece ends; known[i]: that piece is a word.
        // Without word costs the order is fewest unknown clusters, then fewest words. Solving from the end lets a
        // tie go to the longer first word.
        var best = new int[n + 1];
        var next = new int[n + 1];
        var known = new bool[n + 1];
        Span<int> lens = stackalloc int[Window];
        Span<int> wcost = stackalloc int[Window];
        int unknown = costs ? UnknownCost : 1000;
        for (int i = n - 1; i >= 0; i--)
        {
            // Unknown text: one character with its marks, or a whole katakana run.
            int cp = Utf16.CodePointAt(run, i, out int clen);
            int u = i + clen;
            if (costs && IsKatakana(cp))
            {
                while (u < n && IsKatakana(Utf16.CodePointAt(run, u, out int l2)))
                {
                    u += l2;
                }
            }

            while (u < n && IsMark(data, run, u))
            {
                Utf16.CodePointAt(run, u, out int l3);
                u += l3;
            }

            best[i] = best[u] + unknown;
            next[i] = u;
            known[i] = false;

            int m = dict.Match(run[i..], lens, wcost);
            for (int k = 0; k < m; k++)
            {
                int j = i + lens[k];

                // A word may not end before a combining mark that belongs to its last character.
                if (j < n && IsMark(data, run, j))
                {
                    continue;
                }

                int c = best[j] + (costs ? wcost[k] : 1);
                if (c <= best[i])
                {
                    best[i] = c;
                    next[i] = j;
                    known[i] = true;
                }
            }
        }

        // The first piece; adjacent unknown pieces form one segment.
        int segEnd = next[0];
        if (!known[0])
        {
            while (segEnd < n && !known[segEnd])
            {
                segEnd = next[segEnd];
            }
        }

        return start + segEnd;
    }

    private static bool IsMark(BreakData data, ReadOnlySpan<char> text, int index)
    {
        int cp = Utf16.CodePointAt(text, index, out _);
        return data.WordBreakOf(cp) is WordBreak.Extend or WordBreak.Format or WordBreak.ZWJ;
    }
}
