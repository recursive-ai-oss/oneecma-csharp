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

    // finished text that reads two ways at every level: the parser gives up rather than doubling its work
    [Fact]
    public void Endlessly_ambiguous_source_is_refused()
    {
        const int Depth = 60;
        string source = string.Concat(Enumerable.Repeat("a ? (x = ", Depth)) + "1" + string.Concat(Enumerable.Repeat(") : 1", Depth));
        Bounded([source]);
    }

    [Theory]
    [InlineData("const f = (a = (1), b = `)${(2)}`) => a;")]
    [InlineData("const f = (a = 4 / 2, re = /)/) => a;")]
    [InlineData("const f = async <T,>(a: T = (null as T)): Promise<T> => a;")]
    [InlineData("declare const c: boolean; const x = c ? (1) : (2); const g = c ? (a: number) => a : (b = 2) => b;")]
    public void Arrow_heads_are_still_found(string source) => Assert.Empty(Parser.Parse("arrow.ts", source).Diagnostics);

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
                        long before = GC.GetAllocatedBytesForCurrentThread();
                        var file = Parser.Parse("prefix.ts", source);
                        long used = GC.GetAllocatedBytesForCurrentThread() - before;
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
