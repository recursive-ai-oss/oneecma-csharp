using RecursiveAI.OneEcma.TypeScript.Checking;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>What one check may make is limited, however little source asks for it.</summary>
public sealed class CheckSizeTests
{
    private const string Digits = "type D = '0'|'1'|'2'|'3'|'4'|'5'|'6'|'7'|'8'|'9';\ntype K = `${D}${D}${D}${D}`;\n";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TypeUniverse Small(long limit) => new() { CheckSizeLimit = limit };

    private static string Errors(CellResult cell) =>
        string.Join(" ", cell.Diagnostics.Where(d => d.Severity == Severity.Error).Select(d => d.Code + ":" + d.Line));

    public static TheoryData<string> Sources => new()
    {
        // types made by templates, outside any instantiation
        Digits + string.Concat(Enumerable.Range(0, 20).Select(i => $"declare const v{i}: `p{i}-${{K}}`;\n")),
        // long texts, few types
        Digits + "type P = '" + new string('x', 5_000) + "';\ndeclare const v: `${P}${K}`;",
        // members of wide objects
        Digits + string.Concat(Enumerable.Range(0, 10).Select(i => $"declare const r{i}: Record<K, {i}>; r{i}['0000'];\n")),
        // unions of unions
        Digits + string.Concat(Enumerable.Range(0, 100).Select(i => $"declare const u{i}: K | 'u{i}';\n")),
    };

    [Theory]
    [MemberData(nameof(Sources))]
    public void A_check_that_makes_too_much_stops_at_the_same_place_and_leaves_the_universe_usable(string source)
    {
        var universe = Small(5_000_000);
        var first = Errors(new ReplEnvironment(universe).CheckCell(source, "a.ts", Ct));
        Assert.StartsWith("TS2589:", first);
        Assert.Equal(first, Errors(new ReplEnvironment(Small(5_000_000)).CheckCell(source, "a.ts", Ct)));

        var next = new ReplEnvironment(universe).CheckCell("type T = `${'a' | 'b'}-x`; const t: T = 'a-x'; const r: Record<T, number> = { 'a-x': 1, 'b-x': 2 };", "b.ts", Ct);
        Assert.True(next.Success, Errors(next));
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(3000)]
    public void A_cell_with_a_type_too_deep_to_work_out_does_not_fail_the_cells_after_it(int links)
    {
        var repl = new ReplEnvironment(new TypeUniverse());
        var first = repl.CheckCell(string.Concat(Enumerable.Range(0, links).Select(i => $"type t{i} = Partial<t{i + 1}>; ")) + $"type t{links} = {{ a: 1 }}; let v: t0 = {{}};", "a.ts", Ct);
        if (!first.Success)
        {
            return; // refusing the first cell is as good: nothing of it stays behind
        }

        repl.Commit(first);
        for (int i = 0; i < 2; i++)
        {
            var next = repl.CheckCell($"const z{i}: number = 1 + 1;", "b.ts", Ct);
            Assert.True(next.Success, Errors(next));
            repl.Commit(next);
        }
    }

    [Fact]
    public void The_limit_grows_with_the_source_read()
    {
        var source = Digits + "declare const v: K;\n";
        Assert.False(new ReplEnvironment(Small(1_000_000)).CheckCell(source, "a.ts", Ct).Success);
        Assert.True(new ReplEnvironment(Small(1_000_000)).CheckCell(source + "//" + new string(' ', 20_000), "a.ts", Ct).Success);
    }

    [Fact]
    public void Messages_past_the_allowance_are_cut_and_every_error_is_still_reported()
    {
        var source = "type P = '" + new string('x', 20_000) + "';\ndeclare const v: { p: P };\n" + string.Concat(Enumerable.Range(0, 3_000).Select(i => $"v.q{i};\n"));
        var errors = new ReplEnvironment(new TypeUniverse()).CheckCell(source, "a.ts", Ct).Diagnostics;
        Assert.Equal(3_000, errors.Count);
        Assert.True(errors[0].Message.Length is > 10_000 and < 11_000, $"{errors[0].Message.Length}");
        Assert.True(errors[^1].Message.Length < 1_100, $"{errors[^1].Message.Length}");
        Assert.True(errors.Sum(e => (long)e.Message.Length) < 25_000_000);
    }

    [Theory]
    [InlineData("p")]
    [InlineData("a-text-long-enough-that-the-store-holds-the-type-made-of-it-only-weakly-")]
    public void The_same_cell_gets_the_same_answer_again_in_one_universe(string prefix)
    {
        var source = Digits + string.Concat(Enumerable.Range(0, 3).Select(i => $"declare const v{i}: `{prefix}{i}_${{K}}`; v{i}.z;\n"));
        var repl = new ReplEnvironment(Small(12_000_000));
        var first = Errors(repl.CheckCell(source, "a.ts", Ct));
        Assert.Contains("TS2589", first, StringComparison.Ordinal);
        Assert.Equal(first, Errors(repl.CheckCell(source, "a.ts", Ct)));
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.Equal(first, Errors(repl.CheckCell(source, "a.ts", Ct)));
    }

    [Fact]
    public void A_program_that_runs_out_reports_it_once()
    {
        var heavy = Digits + string.Concat(Enumerable.Range(0, 20).Select(i => $"declare const v{i}: `p{i}-${{K}}`;\n"));
        var files = new Dictionary<string, string> { ["a.ts"] = heavy + "export {};", ["b.ts"] = heavy + "export {};", ["c.ts"] = "export const n: number = 'x';" };
        var result = ProgramChecker.Check(Small(3_000_000), new InMemoryModuleSources(files), files.Keys.Order(StringComparer.Ordinal), cancellationToken: Ct);
        Assert.Equal("TS2589", string.Join(" ", result.Diagnostics.Select(d => d.Diagnostic.Code)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void The_limit_must_be_positive(long limit) => Assert.Throws<ArgumentOutOfRangeException>(() => Small(limit));
}
