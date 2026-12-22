using RecursiveAI.OneEcma.TypeScript.Syntax;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

public class TextRegionTests
{
    // one letter for each character: . code, c comment, s string, t template, r regular expression
    private static string Mask(string source)
    {
        var scanner = new TextRegionScanner();
        scanner.Append(source);
        return string.Concat(Enumerable.Range(0, source.Length).Select(i => Letter(scanner.RegionAt(i))));
    }

    private static char Letter(TextRegion region) => region switch
    {
        TextRegion.Comment => 'c',
        TextRegion.String => 's',
        TextRegion.Template => 't',
        TextRegion.RegularExpression => 'r',
        _ => '.',
    };

    [Theory]
    [InlineData("a(\"x\")", "..sss.")]
    [InlineData("'a\\'b' c", "ssssss..")]
    [InlineData("\"open\nx", "sssss..")]
    [InlineData("a // b\nc", "..cccc..")]
    [InlineData("a /* b\n */ c", "..cccccccc..")]
    [InlineData("`a${b}c`", "tttt.ttt")]
    [InlineData("`${{a:`}`}}`", "ttt...ttt.tt")]
    [InlineData("a /b/ c", ".......")]
    [InlineData("= /b/g;", "..rrrr.")]
    [InlineData("(a) /re/", "........")]
    [InlineData("if (a) /re/", ".......rrrr")]
    [InlineData("} /re/", "..rrrr")]
    [InlineData("x = {} / 2 / 1", "..............")]
    [InlineData("x! / 2 / 1", "..........")]
    [InlineData("x = !/a/", ".....rrr")]
    [InlineData("i++ / 2 / 1", "...........")]
    [InlineData("a.return / 2 / 1", "................")]
    [InlineData("return /[/]/", ".......rrrrr")]
    [InlineData("a<b<c>> (/>/)", ".........rrr.")]
    public void Regions(string source, string expected) => Assert.Equal(expected, Mask(source));

    [Theory]
    [InlineData("print(\"", TextRegion.String)]
    [InlineData("print(\"a\")", TextRegion.Code)]
    [InlineData("const t = `a ${b} ", TextRegion.Template)]
    [InlineData("const t = `a ${b", TextRegion.Code)]
    [InlineData("// note", TextRegion.Comment)]
    [InlineData("/* note *", TextRegion.Comment)]
    [InlineData("x = /ab", TextRegion.RegularExpression)]
    [InlineData("x = /ab/", TextRegion.Code)]
    [InlineData("x = /", TextRegion.Code)]
    public void What_is_still_open_at_the_end(string source, TextRegion expected) =>
        Assert.Equal(expected, TextRegionScanner.RegionAt(source, source.Length));

    [Fact]
    public void A_closing_tag_is_text_only_inside_a_literal()
    {
        const string source = "print(\"</cell>\")\n</cell>";
        Assert.Equal(TextRegion.String, TextRegionScanner.RegionAt(source, source.IndexOf("</", StringComparison.Ordinal)));
        Assert.Equal(TextRegion.Code, TextRegionScanner.RegionAt(source, source.LastIndexOf("</", StringComparison.Ordinal)));
    }

    [Fact]
    public void The_one_shot_call_looks_past_a_slash()
    {
        Assert.Equal(TextRegion.Comment, TextRegionScanner.RegionAt("a //", 2));
        Assert.Equal(TextRegion.RegularExpression, TextRegionScanner.RegionAt("= /a/", 2));
    }

    public static TheoryData<string> Seeds => new(SeedFiles.Names);

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Agrees_with_the_lexer_at_every_position(string name)
    {
        string source = SeedFiles.Read(name);
        var expected = LexerRegions.Of(source);
        Assert.NotNull(expected);
        string mask = Mask(source);
        for (int i = 0; i < source.Length; i++)
        {
            Assert.True(mask[i] == Letter(expected[i]), $"offset {i}: {mask[i]} but the lexer says {expected[i]}: {source[Math.Max(0, i - 40)..i]}^{source[i..Math.Min(source.Length, i + 20)]}");
        }
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Text_arriving_in_pieces_reads_the_same(string name)
    {
        string source = SeedFiles.Read(name);
        string whole = Mask(source);
        var scanner = new TextRegionScanner();
        for (int i = 0; i < source.Length; i++)
        {
            scanner.Append(source.AsSpan(i, 1));

            // everything before the newest character is settled
            for (int back = Math.Max(0, i - 8); back < i; back++)
            {
                Assert.Equal(whole[back], Letter(scanner.RegionAt(back)));
            }
        }

        Assert.Equal(whole, string.Concat(Enumerable.Range(0, source.Length).Select(i => Letter(scanner.RegionAt(i)))));
    }

    [Theory]
    [InlineData("`${")]
    [InlineData("({[")]
    [InlineData("}\"'`/*")]
    [InlineData("/[\\")]
    public void Very_long_hostile_text_is_read_once(string piece)
    {
        var scanner = new TextRegionScanner();
        for (int i = 0; i < 300_000; i++)
        {
            scanner.Append(piece);
            scanner.RegionAt(scanner.Length);
        }

        scanner.RegionAt(scanner.Length / 2);
    }
}
