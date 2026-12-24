using System.Diagnostics;
using RecursiveAI.OneEcma.TypeScript.Syntax;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>Hosts parse source that is still arriving, so every prefix of a file must end quickly and in little memory.</summary>
public class PrefixSweepTests
{
    private const long MaxBytes = 16 * 1024 * 1024;
    private const int MaxSeconds = 5;

    public static TheoryData<string> Seeds => new(SeedFiles.Names);

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Every_prefix_parses(string name)
    {
        string source = SeedFiles.Read(name);
        Bounded(Enumerable.Range(0, source.Length + 1).Select(n => source[..n]));
    }

    // each level opens something the parser may try two ways; trying both at every level would take for ever
    [Theory]
    [InlineData("(")]
    [InlineData("(a = ")]
    [InlineData("(a?: ")]
    [InlineData("async (")]
    [InlineData("a<")]
    [InlineData("new a<")]
    [InlineData("a?.<")]
    [InlineData("f<T>(")]
    [InlineData("@d<")]
    [InlineData("<a ")]
    [InlineData("a<`${")]
    [InlineData("<a>(")]
    [InlineData("<T>(x = ")]
    [InlineData("a ? (b) : ")]
    [InlineData("a ? (")]
    [InlineData("(a): ")]
    [InlineData("[")]
    [InlineData("{a: ")]
    [InlineData("({[a]: ")]
    [InlineData("`${")]
    [InlineData("f(x => ")]
    [InlineData("class A extends B<")]
    [InlineData("type T = (")]
    [InlineData("let x: (a: ")]
    [InlineData("let x: {a(b: ")]
    [InlineData("let x: A<(")]
    [InlineData("@d(")]
    public void Unfinished_nesting_parses(string opening) =>
        Bounded(new[] { 8, 16, 24, 40, 200, 100_000 }.Select(n => string.Concat(Enumerable.Repeat(opening, n))));

    // the same nesting, closed: each of these once took far more time or memory than its length calls for
    [Theory]
    [InlineData("a<", "", ">")]
    [InlineData("a<", "", ">()")]
    [InlineData("(a = ", "1", ") => 1")]
    [InlineData("(a = (b) => ", "1", ") => 1")]
    public void Deep_finished_nesting_parses(string opening, string middle, string closing) =>
        Bounded(new[] { 40, 100, 200, 5_000, 100_000 }.Select(n => string.Concat(Enumerable.Repeat(opening, n)) + middle + string.Concat(Enumerable.Repeat(closing, n))));

    [Theory]
    [InlineData("[")]
    [InlineData("a?.<")]
    public void Nesting_past_the_limit_is_said_once_and_last(string opening)
    {
        var file = Parser.Parse("deep.ts", string.Concat(Enumerable.Repeat(opening, 2 * new OneEcma.Syntax.ParseOptions().MaxDepth)));
        Assert.Single(file.Diagnostics, d => d.Code == "OETS0001");
    }

    // finished text that reads two ways at every level: the parser gives up rather than doubling its work
    [Fact]
    public void Endlessly_ambiguous_source_is_refused()
    {
        const int Depth = 60;
        string source = string.Concat(Enumerable.Repeat("a ? (x = ", Depth)) + "1" + string.Concat(Enumerable.Repeat(") : 1", Depth));
        Bounded([source]);
        Assert.Equal("OETS0002", Parser.Parse("ambiguous.ts", source).Diagnostics[^1].Code);
    }

    [Theory]
    [InlineData("const f = (a = (1), b = `)${(2)}`) => a;")]
    [InlineData("const f = (a = 4 / 2, re = /)/) => a;")]
    [InlineData("const f = async <T,>(a: T = (null as T)): Promise<T> => a;")]
    [InlineData("declare const c: boolean; const x = c ? (1) : (2); const g = c ? (a: number) => a : (b = 2) => b;")]
    [InlineData("const f = <U extends `${string}:${\"L\" | \"R\"}x`>(a: U) => a;")]
    [InlineData("declare function g<T>(): void; g< <U>(u: U) => U >(); g<Array< <U>(u: U) => U>>();")]
    [InlineData("declare const h: any; h<new <U>() => U>(); h<{ m<U>(): U }>(); h<`a${Array<number>}`>`x`;")]
    public void Arrow_heads_are_still_found(string source) =>
        Assert.All(Parser.Parse("arrow.ts", source).Diagnostics, d => Assert.Equal("TS9005", d.Code));

    private static void Bounded(IEnumerable<string> sources)
    {
        string current = "";
        long started = Stopwatch.GetTimestamp();
        string? failure = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    foreach (string source in sources)
                    {
                        current = source;
                        Volatile.Write(ref started, Stopwatch.GetTimestamp());
                        // the whole process, since deep source is parsed on another thread
                        long before = GC.GetTotalAllocatedBytes(precise: true);
                        var file = Parser.Parse("prefix.ts", source);
                        long used = GC.GetTotalAllocatedBytes(precise: true) - before;
                        TextRegionScanner.RegionAt(source, source.Length);
                        Assert.All(file.Diagnostics, d => Assert.InRange(d.Span.Start, 0, source.Length));

                        // memory is proportional to the text, with room for speculative parses
                        long allowed = MaxBytes + (source.Length * 2048L);
                        Assert.True(used <= allowed, $"{used} bytes allocated");
                    }
                }
                catch (Exception e)
                {
                    failure = e.ToString();
                }
            },
            1024 * 1024)
        { IsBackground = true };
        thread.Start();
        while (!thread.Join(100))
        {
            Assert.True(Stopwatch.GetElapsedTime(Volatile.Read(ref started)).TotalSeconds < MaxSeconds, "no end after " + MaxSeconds + " s: " + Tail(current));
        }

        Assert.True(failure is null, failure + "\nin: " + Tail(current));
    }

    private static string Tail(string s) => s.Length <= 200 ? s : s.Length + " chars ending " + s[^200..];
}

public class BadEscapeTests
{
    // a bad "\u" takes nothing after it: the closing quote still closes, and cut-off source cannot run past its end
    [Theory]
    [InlineData("const a = \"\\u\"; const b = 1;")]
    [InlineData("const a = `\\u`; const b = 1;")]
    [InlineData("const a = `\\u")]
    [InlineData("const a = `\\u{")]
    [InlineData("const a = \"\\u1")]
    public void A_bad_unicode_escape_stops_at_the_u(string source)
    {
        var file = Parser.Parse("escape.ts", source);
        Assert.All(file.Diagnostics, d => Assert.True(d.Code is "TS1125" or "TS1002" or "TS1160" or "TS1005", d.ToString()));
        Assert.Equal(source.EndsWith(';') ? 2 : 1, file.Statements.Count);
    }
}
