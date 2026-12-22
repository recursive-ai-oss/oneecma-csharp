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

    // what can stand before a statement that begins with a regular expression
    [Theory]
    [InlineData("")]
    [InlineData("if (a) ")]
    [InlineData("if(a)")]
    [InlineData("if (a) // c\n")]
    [InlineData("if (f(x)) ")]
    [InlineData("if (a) {} else ")]
    [InlineData("if (a) x = 1; else ")]
    [InlineData("while (a) ")]
    [InlineData("for (;;) ")]
    [InlineData("for await (const x of y) ")]
    [InlineData("with (a) ")]
    [InlineData("do ", " while (c);")]
    [InlineData("{} ")]
    [InlineData("if (a) { b() } else { c() } ")]
    [InlineData("function f() {} ")]
    [InlineData("function f(): void {} ")]
    [InlineData("function f(): string | void {} ")]
    [InlineData("function f(): () => void {} ")]
    [InlineData("function f(): { a: 1 } {} ")]
    [InlineData("class A { m(): void {} n() { ", " } }")]
    [InlineData("switch (x) { default: {} ", " }")]
    [InlineData("const f = () => {\n}\n")]
    [InlineData("a.then(() => { if (b) ", " })")]
    [InlineData("x = `${() => { if (a) ", " }}`")]
    [InlineData("out: for (;;) { break out\n", " }")]
    [InlineData("out: for (;;) { continue out\n", " }")]
    [InlineData("import x from \"y\"\n")]
    [InlineData("import 'y'\n")]
    [InlineData("export * from \"y\"\n")]
    public void A_statement_can_begin_with_a_regular_expression(string before, string after = "")
    {
        // the '<' would open a type argument list, and so change the reading, were the '/' a division
        string source = before + "/</.test(b);" + after;
        var expected = LexerRegions.Of(source);
        Assert.NotNull(expected);
        Assert.Equal(TextRegion.RegularExpression, expected[before.Length + 1]);
        string letters = string.Concat(expected.Select(Letter));
        for (int split = 0; split <= source.Length; split++)
        {
            var scanner = new TextRegionScanner();
            scanner.Append(source.AsSpan(0, split));

            // what has arrived is already right, but for a '/' with nothing after it yet
            for (int i = 0; i < split; i++)
            {
                Assert.True((i == split - 1 && source[i] == '/') || scanner.RegionAt(i) == expected[i], $"split {split}, offset {i}: {scanner.RegionAt(i)}");
            }

            scanner.Append(source.AsSpan(split));
            Assert.Equal(letters, string.Concat(Enumerable.Range(0, source.Length).Select(i => Letter(scanner.RegionAt(i)))));
        }
    }

    // and where a '/' after a bracket or a brace divides
    [Theory]
    [InlineData("x = f(a) / 2 / 1;")]
    [InlineData("x = (a) / 2 / 1;")]
    [InlineData("x = obj.if(a) / 2 / 1;")]
    [InlineData("x = {} / 2 / 1;")]
    [InlineData("x = { a: {} } / 2 / 1;")]
    [InlineData("x = a.from / 2 / 1;")]
    [InlineData("x = void {} / 2 / 1;")]
    public void Division_is_not_a_regular_expression(string source) => Assert.Equal(new string('.', source.Length), Mask(source));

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
