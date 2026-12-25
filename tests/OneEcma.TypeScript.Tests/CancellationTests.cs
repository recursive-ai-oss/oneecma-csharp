using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>
/// A cancelled check ends at once whatever the source is, and leaves what checks share as it was: lazily resolved types are
/// finished or untouched, and nothing kept from the check depends on its token.
/// </summary>
public class CancellationTests
{
    private static string Chain(int n, Func<int, string> link, string separator) => string.Join(separator, Enumerable.Range(0, n).Select(link));

    private static string Slow(string shape, int n) => shape switch
    {
        "conditions" => "declare const c: string | null; if (" + Chain(n, _ => "c", " && ") + ") {}",
        "switch" => "declare const s: string; switch (s) { " + Chain(n, i => $"case \"k{i}\": s;", " ") + " }",
        "comparisons" => "declare const s: string; if (" + Chain(n, i => $"s === \"k{i}\"", " || ") + ") {}",
        "relations" => Chain(n, i => $"interface I{i} {{ a: I{(i + 1) % n}; b: {i % 7} }} interface J{i} {{ a: J{(i + 1) % n}; b: number }}", " ") + " " + Chain(n, i => $"const v{i}: J{i} = null! as I{i};", " "),
        "statements" => Chain(n * 4, i => $"const v{i} = [{i}, 'x'].map(x => x);", " "),
        _ => throw new ArgumentOutOfRangeException(nameof(shape)),
    };

    [Theory]
    [InlineData("conditions", 60_000)]
    [InlineData("switch", 20_000)]
    [InlineData("comparisons", 20_000)]
    [InlineData("relations", 1_500)]
    [InlineData("statements", 10_000)]
    public void A_slow_check_ends_soon_after_it_is_cancelled(string shape, int n)
    {
        var universe = new TypeUniverse();
        var source = Slow(shape, n);
        var repl = new ReplEnvironment(universe);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var clock = new System.Diagnostics.Stopwatch();
        using var registration = cancel.Token.Register(clock.Start);
        cancel.CancelAfter(200);
        try
        {
            repl.CheckCell(source, cancellationToken: cancel.Token);
        }
        catch (OperationCanceledException)
        {
        }

        // far above what it takes, for a busy machine; without polling these run for many seconds
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"{clock.Elapsed} after the cancellation");
        Assert.True(new ReplEnvironment(universe).CheckCell("const a: number[] = [1].map(x => x);", cancellationToken: TestContext.Current.CancellationToken).Success);
    }

    // library types, recursive and generic aliases, classes and interfaces that resolve lazily, and errors that print them
    private const string Lazy = """
        type Json = string | number | Json[] | { [key: string]: Json };
        type Tree<T> = { value: T; children: Tree<T>[] };
        type Deep<T> = { [K in keyof T]?: T[K] extends object ? Deep<T[K]> : T[K] };
        interface Base<T> { get(): T; next?: Base<T[]>; }
        class Box<T> implements Base<T> { constructor(private v: T) {} get() { return this.v; } twice() { return [this.v, this.v]; } }
        const m = new Map<string, Set<number>>([["a", new Set([1])]]);
        const p = Promise.all([Promise.resolve(1), Promise.resolve("b")]);
        const t: Tree<Box<number>> = { value: new Box(1), children: [] };
        const d: Deep<Tree<string>> = { children: [] };
        const j: Json = { a: [1, "b"] };
        const e = Object.entries({ x: 1 }).map(([k, v]) => ({ k, v }));
        const r: Readonly<Partial<Record<"a" | "b", Array<Date>>>> = {};
        const wrong: number = t;
        const other: string = m.get("a");
        const more: boolean = new Box(e).twice();
        const last: Base<string> = new Box(2);
        const array: string = r.a?.entries();
        const now: string = Temporal.Now.instant();
        const money: string = new Intl.NumberFormat("en").formatToParts(1);
        const cell: string = Atomics.load(new Int32Array(1), 0);
        const buffer: string = new DataView(new ArrayBuffer(8)).getInt8(0);
        """;

    private static string Describe(TypeUniverse universe, ReplEnvironment repl, string source)
    {
        var cell = repl.CheckCell(source, "lazy.ts", TestContext.Current.CancellationToken);
        using (universe.EnterScope())
        {
            return string.Join("\n", cell.Diagnostics.Select(d => d.ToString())) + "\n"
                + string.Join("\n", cell.Declarations.Select(d => d.Name + ": " + d.Type + " { " + string.Join(", ", d.Type.Members.Values.Take(8).Select(x => x.Name + ": " + x.Type)) + " }"));
        }
    }

    /// <summary>Cancels a check of <paramref name="source"/> at its <paramref name="at"/>th poll; false when it has fewer.</summary>
    private static bool CancelledAt(TypeUniverse universe, ReplEnvironment repl, string source, int at)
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
            repl.CheckCell(source, "lazy.ts", cancel.Token);
            return false;
        }
        catch (OperationCanceledException)
        {
            return true;
        }
        finally
        {
            universe.Store.PollProbe = null;
        }
    }

    [Fact]
    public void A_check_cancelled_anywhere_leaves_the_universe_as_it_was()
    {
        var fresh = new TypeUniverse();
        var expected = Describe(fresh, new ReplEnvironment(fresh), Lazy);

        var shared = new TypeUniverse();
        int points = 0;
        // every early point, then ever wider apart
        for (int at = 1; CancelledAt(shared, new ReplEnvironment(shared), Lazy, at); at += 1 + at / 100)
        {
            points++;
            if (at % 16 == 0)
            {
                Assert.Equal(expected, Describe(shared, new ReplEnvironment(shared), Lazy));
            }
        }

        Assert.True(points > 50, $"only {points} points");
        Assert.Equal(expected, Describe(shared, new ReplEnvironment(shared), Lazy));
    }

    // a module and a cell whose types are worked out by the cells that come after them
    private const string Imported = """
        export type Tree<T> = { value: T; kids: Tree<T[]> | null };
        export type Json = string | Json[] | { [key: string]: Json };
        export type Deep<T> = { [K in keyof T]?: T[K] extends object ? Deep<T[K]> : T[K] };
        export type Wrap<T> = T extends string ? { s: T; next: Wrap<[T]> | null } : { o: Wrap<`${number}`> | null };
        export interface Chain<T> { head: T; tail?: Chain<Tree<T>>; }
        export function grow(n: number) { const t: Tree<number> = { value: n, kids: null }; const w: Wrap<"a"> = { s: "a", next: null }; return { t, w, twice: () => [t, t] }; }
        export class Store<T> { items: T[] = []; first(x: T) { const all = [x, ...this.items]; return { head: all[0], all } as const; } get size() { return this.items.length; } }
        export const table = { a: (x: Chain<string>) => x.tail?.tail?.head, b: <U,>(u: U) => ({ u, again: [u] as Deep<U[]> }) };
        """;

    private const string Committed = """
        import { Tree, Deep, Wrap, Chain, grow, Store, table } from './m';
        type Pair<T> = T extends number ? { n: T; rest: Pair<`${T}`> | null } : { s: T; rest: Pair<[T]> | null };
        type List<T> = { head: T; tail: List<{ of: T }> | null };
        interface Later<T> { get(): List<T>; pair: Pair<T>; }
        declare const later: Later<1>;
        declare function make<T>(x: T): Later<T>;
        const lazy = { use: () => grow(1).twice() };
        """;

    private const string Using = """
        const g = grow(2);
        const a: string = g.t;
        const b: string = g.twice();
        const c: number = new Store<Tree<string>>().first({ value: "", kids: null });
        const d: number = table.a(null!);
        const e: number = table.b(g.w);
        const f: number = later.get().tail!.tail;
        const h: number = later.pair.rest!.rest;
        const i: string = make(g).pair;
        const j: number = lazy.use();
        declare const k: Deep<Wrap<"b">>; const l: number = k;
        declare const m: Chain<boolean>; const n: number = m.tail!.tail!.head;
        """;

    private static ReplEnvironment AfterEarlierCells(TypeUniverse universe)
    {
        var repl = new ReplEnvironment(universe, new InMemoryModuleSources(new Dictionary<string, string> { ["m.ts"] = Imported }));
        var first = repl.CheckCell(Committed, "first.ts", TestContext.Current.CancellationToken);
        Assert.True(first.Success, string.Join("\n", first.Diagnostics));
        repl.Commit(first);
        return repl;
    }

    [Fact]
    public void A_check_cancelled_anywhere_leaves_what_earlier_cells_declared_whole()
    {
        var universe = new TypeUniverse();
        var expected = Describe(universe, AfterEarlierCells(universe), Using);
        Assert.Contains("TS2322", expected, StringComparison.Ordinal);

        int points = 0;
        for (int at = 1; ; at += 1 + at / 200)
        {
            var repl = AfterEarlierCells(universe);
            if (!CancelledAt(universe, repl, Using, at))
            {
                break;
            }

            points++;
            var after = Describe(universe, repl, Using);
            Assert.True(expected == after, $"cancelled at {at}:\n{after}\n--- expected:\n{expected}");
        }

        Assert.True(points > 50, $"only {points} points");
    }

    [Fact]
    public void Cancelling_after_every_point_of_a_first_check_is_harmless()
    {
        var fresh = new TypeUniverse();
        var expected = Describe(fresh, new ReplEnvironment(fresh), Lazy);

        // a new universe each time, so the library types are resolved for the first time by the check that is cancelled
        for (int at = 1; ; at += 1 + at / 8)
        {
            var universe = new TypeUniverse();
            if (!CancelledAt(universe, new ReplEnvironment(universe), Lazy, at))
            {
                break;
            }

            Assert.Equal(expected, Describe(universe, new ReplEnvironment(universe), Lazy));
        }
    }

    [Fact]
    public void A_type_read_first_after_its_check_does_not_answer_to_the_checks_token()
    {
        var modules = new InMemoryModuleSources(new Dictionary<string, string>
        {
            ["m.ts"] = "export class Box { twice(n: number) { const list = [n, n].map(x => x * 2); return list; } }",
        });
        var universe = new TypeUniverse();
        using var cancel = new CancellationTokenSource();
        var cell = new ReplEnvironment(universe, modules).CheckCell("import { Box } from './m'; const box: Box = null!;", cancellationToken: cancel.Token);
        Assert.True(cell.Success, string.Join("\n", cell.Diagnostics));
        cancel.Cancel();

        // nothing has asked what `twice` returns yet, so reading it runs the checker now, on a thread that checks nothing
        string? read = null;
        Exception? failure = null;
        var reader = new Thread(() =>
        {
            try
            {
                var box = cell.Declarations.Single(d => d.Name == "box").Type;
                read = box.Members["twice"].Type.CallSignatures[0].ReturnType.ToString();
            }
            catch (Exception e)
            {
                failure = e;
            }
        });
        reader.Start();
        reader.Join();
        Assert.Null(failure);
        Assert.Equal("number[]", read);
    }

    [Fact]
    public void A_first_read_that_fails_part_way_is_made_again_by_the_next()
    {
        var universe = new TypeUniverse();
        var type = universe.Store.NewObject([], [], [], null, null, []);
        bool fail = true;
        type.Resolver = self =>
        {
            self.OwnMembersRaw = [new MemberSymbol("first", universe.Number)];
            if (fail)
            {
                Assert.Single(self.Members); // something gathered from the half built type
                throw new OperationCanceledException();
            }

            self.OwnMembersRaw = [new MemberSymbol("first", universe.Number), new MemberSymbol("second", universe.String)];
        };

        Assert.Throws<OperationCanceledException>(() => type.OwnMembers);
        fail = false;
        string[] names = [];
        var reader = new Thread(() => names = [.. type.Members.Keys.Order(StringComparer.Ordinal)]);
        reader.Start();
        reader.Join();
        Assert.Equal(["first", "second"], names);
    }

    [Theory]
    [InlineData("const now: string = Temporal.Now.instant();")]
    [InlineData("const parts: string = new Intl.NumberFormat(\"en\").formatToParts(1);")]
    public void A_part_of_the_library_is_read_whole_by_the_check_that_first_needs_it(string source)
    {
        var fresh = new TypeUniverse();
        var expected = Describe(fresh, new ReplEnvironment(fresh), source);

        for (int at = 1; ; at++)
        {
            var universe = new TypeUniverse();
            if (!CancelledAt(universe, new ReplEnvironment(universe), source, at))
            {
                break;
            }

            Assert.Equal(expected, Describe(universe, new ReplEnvironment(universe), source));
        }
    }

    [Fact]
    public void What_a_check_keeps_does_not_depend_on_its_token()
    {
        var modules = new InMemoryModuleSources(new Dictionary<string, string> { ["m.ts"] = "export function f(n: number) { const doubled = n * 2; return doubled; }" });
        var repl = new ReplEnvironment(new TypeUniverse(), modules);
        using var cancel = new CancellationTokenSource();
        var first = repl.CheckCell("import { f } from './m'; export const g = f;", cancellationToken: cancel.Token);
        Assert.True(first.Success, string.Join("\n", first.Diagnostics));
        cancel.Cancel();

        // the body of `f` is only checked now, when something needs what it returns
        var second = repl.CheckCell("import { f } from './m'; const s: string = f(1);", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Contains(second.Diagnostics, d => d.ToString()!.Contains("TS2322", StringComparison.Ordinal));
    }
}
