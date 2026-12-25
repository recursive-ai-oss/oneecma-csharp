using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>
/// A deadline also ends a check that unfolds, without end, a type that an earlier cell or an imported module declared, and the
/// types it shares with later cells are whole afterwards.
/// </summary>
public class SharedRunawayCancellationTests
{
    private const string Inter = "type N<T> = T extends {z:1} ? T : N<T & {[k:string]: T}>;";

    // the declarations, a use that does not end, and a use of the same ones that does
    private static readonly Dictionary<string, (string Declare, string Runaway, string Use)> Sources = new()
    {
        ["tree"] = ("type B<N extends any[]> = N[\"length\"] extends 40 ? 1 : B<[...N,1]> | B<[...N,2]>;",
            "const x: B<[]> = 2;", "const a: B<[1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1]> = 2;"),
        ["inter"] = (Inter, "const x: N<{}> = 1;", "const a: N<{z:1}> = {z:1}; const b: N<{z:1}> = 2; const c: string = a;"),
        ["union"] = ("type N<T, C extends any[]> = C[\"length\"] extends 40 ? T : N<T & ({a:C}|{b:C}), [...C,1]>;",
            "const x: N<{}, []> = 1;", "const a: N<{q:1}, [1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1,1]> = 2;"),
        ["function"] = ("type F<T> = (x: F<T[]>) => F<[T]>;", "declare const a: F<1>; declare let b: F<2>; b = a;", "declare const c: F<1>; const s: string = c;"),
        ["partial"] = ("type DP<T> = { [K in keyof T]?: DP<T[K]> }; interface I<T> { a: I<T[]>, b: I<[T]> }",
            "const x: DP<I<1>> = {a:{b:{a:{}}}}; declare const y: DP<I<2>>; const z: DP<I<1>> = y;", "const s: DP<I<1>> = 1; declare const i: I<3>; const t: string = i.a.b;"),
        ["wrapped"] = (Inter, "declare const p: Partial<N<{}>>; const s: string = p;", "const a: Partial<N<{z:1}>> = {z:2};"),
    };

    public static TheoryData<string, bool> Cases
    {
        get
        {
            var cases = new TheoryData<string, bool>();
            foreach (var name in Sources.Keys)
            {
                cases.Add(name, false);
                cases.Add(name, true);
            }

            return cases;
        }
    }

    private static string Said(CellResult cell) => string.Join("\n", cell.Diagnostics.Select(d => d.ToString()));

    private static ReplEnvironment Declared(TypeUniverse universe, string declarations, bool imported)
    {
        var exported = declarations.Replace("type ", "export type ", StringComparison.Ordinal).Replace("interface ", "export interface ", StringComparison.Ordinal);
        var repl = new ReplEnvironment(universe, new InMemoryModuleSources(new Dictionary<string, string> { ["m.ts"] = exported }));
        var names = string.Join(", ", System.Text.RegularExpressions.Regex.Matches(declarations, @"\b(?:type|interface) (\w+)").Select(m => m.Groups[1].Value));
        var first = repl.CheckCell(imported ? $"import {{ {names} }} from './m';" : declarations, "first.ts", TestContext.Current.CancellationToken);
        Assert.True(first.Success, Said(first));
        repl.Commit(first);
        return repl;
    }

    private static (string Source, string Runaway, string Use) Cell(string name, bool imported)
    {
        var (declare, runaway, use) = Sources[name];
        var import = imported ? $"import {{ {string.Join(", ", System.Text.RegularExpressions.Regex.Matches(declare, @"\b(?:type|interface) (\w+)").Select(m => m.Groups[1].Value))} }} from './m'; " : "";
        return (declare, import + runaway, import + use);
    }

    private static void EndsSoonAfterTheDeadline(ReplEnvironment repl, string source)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var clock = new System.Diagnostics.Stopwatch();
        using var registration = cancel.Token.Register(clock.Start);
        cancel.CancelAfter(500);
        try
        {
            repl.CheckCell(source, cancellationToken: cancel.Token);
        }
        catch (OperationCanceledException)
        {
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"{clock.ElapsedMilliseconds} ms after the deadline");

        // far above what it takes, for a busy machine; with the deadline ignored these run for many seconds
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2.5), $"{clock.Elapsed} after the deadline");
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_deadline_ends_it_and_later_cells_use_the_type_as_before(string name, bool imported)
    {
        var (declare, runaway, use) = Cell(name, imported);
        var universe = new TypeUniverse();
        var expected = Said(Declared(universe, declare, imported).CheckCell(use, cancellationToken: TestContext.Current.CancellationToken));
        Assert.NotEmpty(expected);

        var repl = Declared(universe, declare, imported);
        EndsSoonAfterTheDeadline(repl, runaway);
        Assert.Equal(expected, Said(repl.CheckCell(use, cancellationToken: TestContext.Current.CancellationToken)));
    }

    // the first to need the body of an imported function is a later cell
    [Fact]
    public void A_deadline_ends_it_in_the_body_of_an_imported_function()
    {
        const string module = "export " + Inter + " export function f() { const n = 1; const y: N<{}> = n; return n; } export function g() { return 1; }";
        var repl = new ReplEnvironment(new TypeUniverse(), new InMemoryModuleSources(new Dictionary<string, string> { ["m.ts"] = module }));
        var first = repl.CheckCell("import { f, g } from './m';", "first.ts", TestContext.Current.CancellationToken);
        if (first.Success)
        {
            repl.Commit(first);
        }

        EndsSoonAfterTheDeadline(repl, "import { f } from './m'; const s: string = f();");
        var next = repl.CheckCell("import { g } from './m'; const s: string = g();", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Contains("TS2322", Said(next), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cancelled_anywhere_while_it_unfolds_the_shared_type_stays_whole(bool imported)
    {
        var (declare, runaway, use) = Cell("inter", imported);
        var universe = new TypeUniverse();
        var expected = Said(Declared(universe, declare, imported).CheckCell(use, cancellationToken: TestContext.Current.CancellationToken));

        var repl = Declared(universe, declare, imported);
        int points = 0;
        for (int at = 1; at < 600; at += 1 + at / 8)
        {
            using var cancel = new CancellationTokenSource();
            int left = at;
            universe.Store.PollProbe = () =>
            {
                if (--left == 0)
                {
                    cancel.Cancel();
                }
            };
            try
            {
                Assert.Throws<OperationCanceledException>(() => repl.CheckCell(runaway, cancellationToken: cancel.Token));
            }
            finally
            {
                universe.Store.PollProbe = null;
            }

            points++;
            Assert.Equal(expected, Said(repl.CheckCell(use, cancellationToken: TestContext.Current.CancellationToken)));
        }

        Assert.True(points > 20, $"only {points} points");
    }

    // each reaches, in its own union, an instance of itself that is still being made
    private const string CircularConstraint = "type R<T> = [T][0]; function f<T extends R<U> | 1, U extends R<T> | 2>(a: T) { const s: string = a; a.x; }";

    private static readonly Dictionary<string, (string Declare, string Use)> Reentrant = new()
    {
        ["constant"] = ("type R<T> = T | [R<0>][0];", "let x: R<1>;"),
        ["default"] = ("type R<T = string> = T | [R<string[]>][0] | [R<number[][]>][0];", "let x: R;"),
        ["swapped"] = ("type R<A,B> = A | [R<A,A>][0] | [R<B,A>][0];", "let x: R<1,2>;"),
        ["enum"] = ("enum E { A } type R<T> = T | [R<E>][0];", "let x: R<1>;"),
        ["conditional"] = ("type U<T> = T extends number ? U<T> | 1 : T;", "const x: U<1> = 1;"),
        ["constraint"] = (CircularConstraint, ""),
    };

    public static TheoryData<string> ReentrantNames => new(Reentrant.Keys);

    private static CellResult? CheckOn(int stackMb, ReplEnvironment repl, string source)
    {
        CellResult? result = null;
        Exception? failure = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
                    cancel.CancelAfter(500);
                    result = repl.CheckCell(source, "cell.ts", typeCheck: true, allowReturn: false, keepWithErrors: true, cancel.Token);
                }
                catch (Exception e)
                {
                    failure = e;
                }
            },
            stackMb << 20);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        thread.Start();
        thread.Join();
        Assert.True(failure is null or OperationCanceledException, failure?.ToString());
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"took {clock.Elapsed} on {stackMb} MB");
        return result;
    }

    [Theory]
    [MemberData(nameof(ReentrantNames))]
    public void A_type_that_reaches_itself_while_being_made_ends_in_a_diagnostic(string name)
    {
        var (declare, use) = Reentrant[name];
        foreach (var stackMb in new[] { 1, 8, 256 })
        {
            var cell = CheckOn(stackMb, new ReplEnvironment(new TypeUniverse()), declare + " " + use);
            Assert.NotNull(cell);
            Assert.False(cell.Success);

            var repl = new ReplEnvironment(new TypeUniverse());
            var first = CheckOn(stackMb, repl, declare);
            Assert.NotNull(first);
            repl.CommitAnyway(first);
            CheckOn(stackMb, repl, use);
            var after = CheckOn(stackMb, repl, "const s: string = 1;");
            Assert.Contains("TS2322", Said(after!), StringComparison.Ordinal);
        }
    }
}
