using System.Text;

namespace RecursiveAI.OneEcma.LocaleDataGen;

/// <summary>
/// Packs the word lists of the dictionary-based word segmentation (Thai, Lao, Khmer, Burmese and the Chinese and Japanese list)
/// from the data files of the ICU release (the files in data/brkitr/dictionaries). Only the word lists are read.
/// Layout after the container header: byte 1 when the words carry a cost, varint word count, then per word in code unit order:
/// varint code points shared with the previous word, UTF-8 string of the rest (varint length prefix), varint cost when the list has costs.
/// </summary>
internal static class Dictionaries
{
    internal static readonly (string File, string Output, bool Costs)[] Lists =
    [
        ("thaidict.txt", "dict-thai.bin", false),
        ("laodict.txt", "dict-lao.bin", false),
        ("khmerdict.txt", "dict-khmer.bin", false),
        ("burmesedict.txt", "dict-myanmar.bin", false),
        ("cjdict.txt", "dict-cj.bin", true),
    ];

    internal static byte[] Write(string path, bool costs)
    {
        var words = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (string raw in File.ReadLines(path, Encoding.UTF8))
        {
            string line = raw.Trim('\uFEFF', '\r', ' ', '\t');
            if (line.Length == 0 || line[0] == '#' || raw.TrimStart('\uFEFF', ' ', '\t').StartsWith('#'))
            {
                continue;
            }

            string word = line;
            int cost = 0;
            int tab = line.IndexOf('\t', StringComparison.Ordinal);
            if (tab >= 0)
            {
                word = line[..tab].Trim();
                cost = int.Parse(line[(tab + 1)..].Trim(), System.Globalization.CultureInfo.InvariantCulture);
            }

            if (word.Length == 0)
            {
                continue;
            }

            // A word listed twice keeps its lowest cost.
            if (!words.TryGetValue(word, out int existing) || cost < existing)
            {
                words[word] = cost;
            }
        }

        var file = new List<byte>();
        Bin.Magic(file, Format.KindDictionary);
        file.Add(costs ? (byte)1 : (byte)0);
        Bin.Varint(file, (uint)words.Count);
        string previous = "";
        foreach (var (word, cost) in words)
        {
            int shared = 0;
            int i = 0;
            while (i < word.Length && i < previous.Length && word[i] == previous[i])
            {
                // Share whole code points only.
                int step = char.IsHighSurrogate(word[i]) ? 2 : 1;
                if (i + step > word.Length || i + step > previous.Length || (step == 2 && word[i + 1] != previous[i + 1]))
                {
                    break;
                }

                shared++;
                i += step;
            }

            Bin.Varint(file, (uint)shared);
            Bin.Utf8(file, word[i..]);
            if (costs)
            {
                Bin.Varint(file, (uint)cost);
            }

            previous = word;
        }

        return [.. file];
    }
}
