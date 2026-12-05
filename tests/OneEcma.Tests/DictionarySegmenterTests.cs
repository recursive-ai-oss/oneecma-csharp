using RecursiveAI.OneEcma.TextServices;
using Xunit;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>Dictionary word segmentation of Thai, Lao, Khmer, Burmese and Han/kana text, and its isolation from the plain UAX #29 rules.</summary>
public sealed class DictionarySegmenterTests
{
    private static string Split(string text, bool dictionary)
    {
        var parts = new List<string>();
        foreach (TextSegment s in TextSegmenter.Enumerate(text, SegmentGranularity.Word, dictionary))
        {
            parts.Add(text[s.Start..s.End]);
        }

        return string.Join("|", parts);
    }

    [Theory]
    [InlineData("ภาษาไทยเป็นภาษาราชการ", "ภาษา|ไทย|เป็น|ภาษา|ราชการ")]
    [InlineData("ພາສາລາວແມ່ນພາສາທາງການ", "ພາສາ|ລາວ|ແມ່ນ|ພາສາ|ທາງການ")]
    [InlineData("ភាសាខ្មែរគឺជាភាសាផ្លូវការ", "ភាសាខ្មែរ|គឺជា|ភាសាផ្លូវការ")]
    [InlineData("我们是中国人，今天天气很好。", "我们|是|中国人|，|今天|天气|很好|。")]
    [InlineData("私は日本語を勉強しています。", "私|は|日本語|を|勉強|し|てい|ます|。")]
    [InlineData("ไทย Hello 123 ไทย", "ไทย| |Hello| |123| |ไทย")]
    public void DictionaryWords(string text, string expected)
    {
        Assert.Equal(expected, Split(text, true));
    }

    [Fact]
    public void PlainRulesUnchangedWithoutTheDictionary()
    {
        Assert.Equal("ภ|า|ษ|า|ไ|ท|ย", Split("ภาษาไทย", false));
        Assert.Equal("我|们|是", Split("我们是", false));
    }

    [Fact]
    public void EveryPrefixSegmentsWithoutError()
    {
        string text = string.Concat(Enumerable.Repeat("ภาษาไทยเป็นภาษาราชการของประเทศไทย", 20)) + "我们是中国人ｶﾀｶﾅカタカナ";
        for (int n = 0; n <= text.Length; n++)
        {
            string part = text[..n];
            string joined = Split(part, true).Replace("|", "", StringComparison.Ordinal);
            Assert.Equal(part, joined);
        }
    }
}
