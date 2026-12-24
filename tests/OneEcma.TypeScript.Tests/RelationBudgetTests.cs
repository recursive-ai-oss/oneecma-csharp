using System.Diagnostics;
using RecursiveAI.OneEcma.TypeScript.Checking;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>
/// A relation between two large or self-similar types must finish: `'abc'.match(/b/) ?? ['']` once never returned and grew memory until the host died.
/// Each case runs on its own thread with a deadline, so a regression fails this test instead of hanging the run.
/// </summary>
public sealed class RelationBudgetTests
{
    private static (bool Ok, string Diags, long Ms) Run(string src)
    {
        var sw = Stopwatch.StartNew();
        string diags = "";
        var t = new Thread(() => diags = string.Join("\n", C.Cell(src).Diagnostics), 16 * 1024 * 1024) { IsBackground = true };
        t.Start();
        bool done = t.Join(TimeSpan.FromSeconds(120));
        return (done, diags, sw.ElapsedMilliseconds);
    }

    [Theory]
    [InlineData("const m = 'abc'.match(/b/) ?? ['']; m.length;")]
    [InlineData("const m = ['x'] ?? 'abc'.match(/b/); m?.length;")]
    [InlineData("const a = 'abc'.match(/b/); const b: string[] = a ?? []; b.length;")]
    [InlineData("const a: string[] = ['']; const b: RegExpMatchArray = a as RegExpMatchArray; const c = [b, a]; c.length;")]
    [InlineData("const m = 'abc'.match(/b/) || ['']; m.length;")]
    public void The_regexp_match_array_and_string_array_relation_finishes_quickly(string src)
    {
        var (done, diags, ms) = Run(src);
        Assert.True(done, "the typechecker did not return within 120 s");
        Assert.True(ms < 60_000, $"took {ms} ms");
        Assert.DoesNotContain("error", diags, StringComparison.OrdinalIgnoreCase);
    }

    private static string Wide(string name, int n, string self) =>
        $"interface {name} {{ " + string.Join(" ", Enumerable.Range(0, n).Select(i => $"p{i}: {self}; m{i}(x: {self}): {self}; g{i}<T>(f: (a: {self}) => T): {name}Opt<T>;")) + " }";

    [Fact]
    public void Two_large_self_referential_structural_types_finish_quickly_either_way()
    {
        string src = Wide("A", 40, "A") + "\ninterface AOpt<T> { v: T; next: A }\n" + Wide("B", 40, "B") + "\ninterface BOpt<T> { v: T; next: B }\n" +
            "declare const a: A; declare const b: B;\nconst x: B = a; const y: A = b;";
        var (done, d, ms) = Run(src);
        // the budget stops it with a diagnostic naming the line of the assignment, and the shared universe stays usable
        Assert.Contains("OETS0004", d);
        Assert.Contains("6:", d);
        C.Clean("const ok: string[] = ['a']; ok.length;");
        Assert.True(done, "the typechecker did not return within 120 s");
        Assert.True(ms < 60_000, $"took {ms} ms");
    }

    [Fact]
    public void Generic_method_heavy_array_like_types_finish_quickly()
    {
        string src = "interface L<T> { map<U>(f: (x: T) => U): L<U>; filter(f: (x: T) => boolean): L<T>; concat(...o: L<T>[]): L<T>; flat(): L<T>; entries(): L<[number, T]>; at(i: number): T | undefined; }\n" +
            "interface M extends L<string> { index?: number; }\ndeclare const a: L<string>; declare const b: M;\nconst c = [a, b]; const d = b ?? a; d.at(0);";
        var (done, d, ms) = Run(src);
        Assert.DoesNotContain("OETS0004", d);
        Assert.True(done, "the typechecker did not return within 120 s");
        Assert.True(ms < 60_000, $"took {ms} ms");
    }
}
