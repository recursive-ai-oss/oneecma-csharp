using RecursiveAI.OneEcma.TypeScript.Checking;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>
/// Conditions put together from many others: checking them costs about the same per operand however many there are, counted in
/// steps of the checker so that a busy machine changes nothing, and narrows as short ones do.
/// </summary>
public class ConditionTests
{
    private const string Declarations = "declare const c: string | null; declare const d: number | undefined; declare let x: string | null; ";

    private static string Chain(int n, Func<int, string> link, string separator) => string.Join(separator, Enumerable.Range(0, n).Select(link));

    private static string Source(string shape, int n) => Declarations + shape switch
    {
        "and" => "if (" + Chain(n, _ => "c", " && ") + ") { c.length; }",
        "or" => "if (" + Chain(n, _ => "c", " || ") + ") { c.length; }",
        "nullish" => "const v = " + Chain(n, _ => "c", " ?? ") + ";",
        "mixed" => "if (" + Chain(n, i => i % 2 == 0 ? "c && !d" : "!(d || c)", " || ") + ") {}",
        "nested" => "if (" + new string('(', n) + "c" + Chain(n, i => i % 2 == 0 ? " && d)" : " || c)", "") + ") {}",
        "ternary" => "const v = " + Chain(n, _ => "c && d ? 1 : ", "") + "2;",
        "test" => "const v = " + new string('(', n) + "c" + Chain(n, _ => " ? d : c)", "") + " ? 1 : 2;",
        _ => throw new ArgumentOutOfRangeException(nameof(shape)),
    };

    private static long Steps(string shape, int n)
    {
        var universe = new TypeUniverse();
        var cell = new ReplEnvironment(universe).CheckCell(Source(shape, n), cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(cell.Success, string.Join("\n", cell.Diagnostics));
        return universe.Store.ConditionSteps;
    }

    [Theory]
    [InlineData("and")]
    [InlineData("or")]
    [InlineData("nullish")]
    [InlineData("mixed")]
    [InlineData("nested")]
    [InlineData("ternary")]
    [InlineData("test")]
    public void Work_grows_with_the_length_of_a_condition_not_its_square(string shape)
    {
        long small = Steps(shape, 100);
        long large = Steps(shape, 800);
        Assert.InRange(large, small, small * 10);
    }

    [Theory]
    [InlineData("if (x !== null && x.length > 0 && x.trim()) { x.length; }")]
    [InlineData("if (x === null || !x.length || !x.trim()) {} else { x.length; }")]
    [InlineData("const n: number = x !== null ? x.length : d !== undefined ? d : 0;")]
    [InlineData("declare const flag: boolean; if (x !== null && (flag || (x = \"a\")) && x.length) {}")]
    [InlineData("if (x !== null && (x = \"a\") && x.length > 0 && (x = \"b\") && x.length) { x.length; }")]
    public void Each_operand_is_checked_under_what_the_ones_before_it_prove(string body)
    {
        var cell = C.Cell(Declarations + body);
        Assert.True(cell.Success, string.Join("\n", cell.Diagnostics));
    }

    [Fact]
    public void An_assignment_inside_a_condition_takes_back_what_was_known()
    {
        var cell = C.Cell(Declarations + "if (x !== null && (d || !(x = null)) && x.length) {}");
        Assert.False(cell.Success);
    }

    private static string Switch(string shape, int n) => shape switch
    {
        "labels" => "declare const s: string; switch (s) { " + Chain(n, i => $"case \"k{i}\":", " ") + " { s.length; } break; }",
        "union" => "type K = " + Chain(n, i => $"\"k{i}\"", " | ") + "; declare const s: K; switch (s) { " + Chain(n, i => $"case \"k{i}\": break;", " ") + " default: { const t: never = s; } }",
        "discriminated" => Chain(n, i => $"interface I{i} {{ kind: \"k{i}\" }}", " ") + " type U = " + Chain(n, i => "I" + i, " | ") + "; declare const u: U; switch (u.kind) { " + Chain(n, i => $"case \"k{i}\": break;", " ") + " default: { const t: never = u; } }",
        _ => throw new ArgumentOutOfRangeException(nameof(shape)),
    };

    // what the check allocates on this thread stands for its work: narrowing each case by filtering a union builds a new one each time
    private static long Allocated(string shape, int n)
    {
        var repl = new ReplEnvironment(new TypeUniverse());
        repl.CheckCell(Switch(shape, 4), cancellationToken: TestContext.Current.CancellationToken);
        var source = Switch(shape, n);
        long before = GC.GetAllocatedBytesForCurrentThread();
        var cell = repl.CheckCell(source, cancellationToken: TestContext.Current.CancellationToken);
        long after = GC.GetAllocatedBytesForCurrentThread();
        Assert.True(cell.Success, string.Join("\n", cell.Diagnostics));
        return after - before;
    }

    [Theory]
    [InlineData("labels")]
    [InlineData("union")]
    [InlineData("discriminated")]
    public void Work_grows_with_the_number_of_cases_of_a_switch_not_its_square(string shape)
    {
        long small = Allocated(shape, 250);
        long large = Allocated(shape, 2000);
        Assert.InRange(large, small, small * 20);
    }

}
