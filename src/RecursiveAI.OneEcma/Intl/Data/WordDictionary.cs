namespace RecursiveAI.OneEcma.Intl.Data;

/// <summary>
/// A sorted word list for dictionary-based word segmentation (UAX #29 leaves Thai, Lao, Khmer, Burmese and
/// Han/kana text to a dictionary). Words are stored in one character array in UTF-16 code unit order, so all the
/// words that start at a text position are found by narrowing a binary search one character at a time.
/// Lists with costs (Chinese and Japanese) carry a per-word cost, lower meaning more frequent. The layout is
/// specified in docs/locale-data.md.
/// </summary>
internal sealed class WordDictionary
{
    private readonly char[] _chars;
    private readonly int[] _offsets;
    private readonly int[]? _costs;

    private WordDictionary(char[] chars, int[] offsets, int[]? costs)
    {
        _chars = chars;
        _offsets = offsets;
        _costs = costs;
    }

    /// <summary>The number of words.</summary>
    internal int Count => _offsets.Length - 1;

    /// <summary>True when words have a cost.</summary>
    internal bool HasCosts => _costs is not null;

    internal static WordDictionary Open(byte[] data)
    {
        BlobReader r = BlobReader.Open(data, BlobReader.KindDictionary);
        bool costs = r.Byte() == 1;
        int count = r.Varint();
        var chars = new List<char>(count * 4);
        var offsets = new int[count + 1];
        int[]? costList = costs ? new int[count] : null;
        int prevStart = 0;
        int prevLength = 0;
        for (int i = 0; i < count; i++)
        {
            int shared = r.Varint();
            string rest = r.String();

            // The shared prefix counts code points; find where it ends in the previous word.
            int units = 0;
            for (int cp = 0; cp < shared; cp++)
            {
                units += char.IsHighSurrogate(chars[prevStart + units]) ? 2 : 1;
            }

            if (units > prevLength)
            {
                throw new InvalidDataException("Word list is corrupt.");
            }

            int start = chars.Count;
            offsets[i] = start;
            for (int k = 0; k < units; k++)
            {
                chars.Add(chars[prevStart + k]);
            }

            foreach (char c in rest)
            {
                chars.Add(c);
            }

            prevStart = start;
            prevLength = chars.Count - start;
            if (costList is not null)
            {
                costList[i] = r.Varint();
            }
        }

        offsets[count] = chars.Count;
        return new WordDictionary([.. chars], offsets, costList);
    }

    /// <summary>
    /// Lists every word that is a prefix of <paramref name="text"/>, shortest first.
    /// </summary>
    /// <param name="text">The text, starting at the position to match.</param>
    /// <param name="lengths">Receives the length in UTF-16 code units of each match.</param>
    /// <param name="costs">Receives the cost of each match (0 for lists without costs).</param>
    /// <returns>The number of matches written (at most the span length).</returns>
    internal int Match(ReadOnlySpan<char> text, Span<int> lengths, Span<int> costs)
    {
        int lo = 0;
        int hi = Count;
        int found = 0;
        for (int k = 0; lo < hi; k++)
        {
            // The only word of length k in the range sorts first.
            if (_offsets[lo + 1] - _offsets[lo] == k)
            {
                if (k > 0 && found < lengths.Length)
                {
                    lengths[found] = k;
                    costs[found] = _costs is null ? 0 : _costs[lo];
                    found++;
                }

                lo++;
            }

            if (k >= text.Length || lo >= hi)
            {
                break;
            }

            char c = text[k];
            int a = LowerBound(lo, hi, k, c);
            int b = LowerBound(a, hi, k, (char)(c + 1));
            if (c == char.MaxValue)
            {
                b = hi;
            }

            lo = a;
            hi = b;
        }

        return found;
    }

    // First index in [lo, hi) whose character at position k is not below c. Every word there is longer than k.
    private int LowerBound(int lo, int hi, int k, char c)
    {
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (_chars[_offsets[mid] + k] < c)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }
}
