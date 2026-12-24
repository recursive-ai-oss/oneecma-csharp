using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Syntax;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>
/// A conditional or mapped type that is still open keeps its mapping and builds its branches when something reads them. Building them at once
/// never ended for recursive aliases, which then reported TS2589 without ever being given a concrete type.
/// </summary>
public sealed class OpenConditionalTests(ITestOutputHelper output)
{
    private const string Helpers =
        "type IsAny<T> = 0 extends 1 & NoInfer<T> ? true : false;\n" +
        "type IsNever<T> = [T] extends [never] ? true : false;\n" +
        "type If<C extends boolean, A, B> = C extends true ? A : B;\n";

    /// <summary>Checks a cell in a universe of its own and returns the errors and how many types the check made.</summary>
    private static (string Errors, int Types) Measure(string src)
    {
        var universe = new TypeUniverse();
        var repl = new ReplEnvironment(universe);
        repl.CheckCell("const warm = 1;", cancellationToken: TestContext.Current.CancellationToken);
        int before = universe.Store.TypesCreated;
        var result = repl.CheckCell(src, cancellationToken: TestContext.Current.CancellationToken);
        var errors = result.Diagnostics.Where(d => d.Severity == Severity.Error).Select(d => d.Code + ":" + d.Line);
        return (string.Join(" ", errors), universe.Store.TypesCreated - before);
    }

    [Theory]
    // each step wraps the argument in something new, so no two instantiations are the same
    [InlineData("type Strip<T> = T extends { tag: any } ? Strip<Peel<T>> : T;\ntype Peel<T extends { tag: unknown }> = { [K in keyof T['tag']]: T extends infer U & { tag: K } ? U : never }[keyof T['tag']] | (T extends infer U & { tag: T['tag'] } ? U : never);")]
    [InlineData("type Walk<T> = T extends string ? Walk<T[]> | Walk<{ a: T }> : Walk<[T]>;")]
    [InlineData("type All<T extends unknown[], R = true> = T extends [infer H, ...infer Rest] ? If<IsNever<H>, All<Rest, false>, If<IsAny<H>, All<Rest, R | boolean>, All<Rest, R>>> : R;\ntype Every<T extends boolean[]> = If<IsAny<T>, false, All<T>>;")]
    [InlineData("type Words<S extends string, W extends string = ''> = S extends `${infer F}${infer R}` ? If<IsAny<F>, Words<R, `${W}${F}`>, W | Words<R, F>> : [W];\ntype Kebab<S> = S extends string ? Words<S> : S;")]
    [InlineData("type Deep<T> = { [K in keyof T]: T[K] extends object ? Deep<Deep<T[K]>> : Deep<T[K][]> };")]
    [InlineData("type Ping<T> = IsNever<T> extends true ? T : Pong<T[]> | Pong<{ p: T }>;\ntype Pong<T> = IsAny<T> extends true ? T : Ping<T[]> | Ping<{ q: T }>;")]
    public void A_recursive_generic_alias_that_is_never_given_a_type_costs_little(string src)
    {
        var (errors, types) = Measure(Helpers + src);
        output.WriteLine($"{types} types");
        Assert.Equal("", errors);
        Assert.True(types < 2_000, $"{types} types made");
    }

    /// <summary>A ring of aliases, each naming the next twice with a new argument: what instantiating both branches at once would double at every step.</summary>
    private static string Ring(int n) => string.Join("\n", Enumerable.Range(0, n).Select(i =>
        $"type A{i}<T> = T extends string ? A{(i + 1) % n}<T[]> | A{(i + 1) % n}<{{ x{i}: T }}> : T;"));

    [Fact]
    public void The_cost_grows_with_the_source_and_no_faster()
    {
        var (e1, small) = Measure(Ring(10));
        var (e2, large) = Measure(Ring(40));
        output.WriteLine($"{small} types for 10 aliases, {large} for 40");
        Assert.Equal("", e1);
        Assert.Equal("", e2);
        Assert.True(large < small * 6, $"{small} types for 10 aliases, {large} for 40");
    }

    [Theory]
    [InlineData("type Grow<T> = T extends unknown ? Grow<T[]> : never;\ndeclare const x: Grow<string>;")]
    [InlineData("type Grow<T> = { next: Grow<T[]> } extends infer U ? U extends object ? Grow<U> : never : never;\ndeclare const x: Grow<string>;")]
    [InlineData("type Grow<T> = T extends string ? Grow<`a${T}`> | Grow<`b${T}`> : never;\ndeclare const x: Grow<'x'>;")]
    [InlineData("type Grow<T extends unknown[]> = T extends [] ? never : Grow<[...T, 1]> | Grow<[...T, 2]>;\ndeclare const x: Grow<[0]>;")]
    public void A_type_that_is_infinite_is_reported_once(string src)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var (errors, types) = Measure(src);
        output.WriteLine($"{types} types, {sw.ElapsedMilliseconds} ms: {errors}");
        Assert.Equal("TS2589", string.Join(" ", errors.Split(' ').Select(e => e.Split(':')[0])));
        Assert.True(types < 2_000, $"{types} types made");
    }

    [Fact]
    public void The_same_infinite_type_written_twice_in_one_cell_is_reported_once()
    {
        var (errors, _) = Measure("type Grow<T> = T extends unknown ? Grow<T[]> : never;\ndeclare const x: Grow<string>;\ndeclare const y: Grow<string>;\nconst n: number = y;");
        // at the alias, which this cell declares
        Assert.Equal("TS2589:1", errors);
    }

    [Fact]
    public void An_infinite_alias_from_an_earlier_cell_is_reported_where_it_is_used()
    {
        var repl = C.Repl();
        var first = C.Cell("type Grow<T> = T extends unknown ? Grow<T[]> : never;", repl);
        repl.Commit(first);
        var second = C.Cell("const a = 1;\ndeclare const x: Grow<string>;", repl);
        Assert.Equal(["TS2589:2"], second.Diagnostics.Where(d => d.Severity == Severity.Error).Select(d => d.Code + ":" + d.Line));

        // the failure is not remembered as an answer: a retry fails the same way
        var again = C.Cell("declare const y: Grow<string>;", repl);
        Assert.False(again.Success);
        Assert.Contains(again.Diagnostics, d => d.Code == "TS2589");
    }

    [Theory]
    // the branches built later must still see every mapping made on the way
    // (union members print in the order the shared universe first made them, so the literals here appear in no other test)
    [InlineData("type D<X> = X extends string ? X[] : never;\ntype Wrap<Y> = D<Y>;\ndeclare function f<U>(u: U): Wrap<U>;\ndeclare const k: 'open1' | 'open2';\nconst r = f(k);", "r", "\"open1\"[] | \"open2\"[]")]
    [InlineData("type R<T, E> = T extends Promise<infer V> ? [V, E] : [T, E];\ntype S<A> = R<Promise<A[]>, A>;\ndeclare function g<B>(b: B): S<B>;\nconst r = g(1);", "r", "[number[], number]")]
    [InlineData("type El<T> = T extends (infer U)[] ? El<U> : T;\ntype Of<A> = El<A[]>;\ndeclare function g<B>(b: B): Of<B>;\nconst r = g([['s']]);", "r", "string")]
    [InlineData("type Boxed<T> = { [K in keyof T]: T[K] extends string ? { s: T[K] } : { n: T[K] } };\ndeclare function b<T>(t: T): Boxed<T>;\nconst r = b({ a: 'x' }).a.s;", "r", "string")]
    public void An_instantiated_open_type_resolves_with_the_arguments(string src, string name, string type) => Assert.Equal(type, C.TypeOf(src, name));

    [Fact]
    public void Open_instantiations_still_reject_what_does_not_fit()
    {
        C.Fails("type C<T> = T extends string ? 'y' : 'n';\ntype Both<U> = C<U[]> | C<U>;\nfunction f<V>(v: Both<V>) { const n: number = v; }", "TS2322", 3);
        C.Fails("type L<T> = T extends string ? L<T[]> : T;\nfunction f<V>(v: L<V>) { const n: number = v; }", "TS2322", 2);

        // two open instantiations of one recursive type unfold into new types for as long as anything compares them
        var (_, types) = Measure("type L<T> = T extends string ? L<T[]> | L<{ a: T }> : T;\nfunction f<A, B>(a: L<A>): L<B> { return a; }\nfunction g<A>(a: L<A>): string { return a; }");
        Assert.True(types < 5_000, $"{types} types made");
    }
}
