using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Syntax;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>Generic recursive aliases typecheck like tsc: used with concrete arguments, wrong values rejected, printed by name with arguments.</summary>
public class GenericRecursiveAliasTests
{
    [Theory]
    [InlineData("type Tree<T> = { value: T; children: Tree<T>[] };\nconst t: Tree<number> = { value: 1, children: [{ value: 2, children: [] }] };")]
    [InlineData("type List<T> = { head: T; tail: List<T> | null };\nconst l: List<string> = { head: 'a', tail: { head: 'b', tail: null } };")]
    [InlineData("type Nested<T> = T | Nested<T>[];\nconst n: Nested<number> = [1, [2, [3]], 4];\nconst m: Nested<string> = 'x';")]
    [InlineData("interface Node<T> { value: T; next: Node<T> | null }\ntype Chain<T> = Node<T>;\nconst c: Chain<number> = { value: 1, next: { value: 2, next: null } };")]
    [InlineData("type Pair<A, B> = { a: A; b: B; rest: Pair<A, B>[] };\nconst p: Pair<number, string> = { a: 1, b: 'x', rest: [{ a: 2, b: 'y', rest: [] }] };")]
    [InlineData("type Tree<T> = { value: T; children: Tree<T>[] };\ntype Forest<T> = Tree<T>[];\nconst f: Forest<boolean> = [{ value: true, children: [] }];")]
    [InlineData("type JsonOf<T> = T | JsonOf<T>[] | { [k: string]: JsonOf<T> };\nconst j: JsonOf<number> = { a: [1, { b: 2 }] };")]
    [InlineData("type Tree<T> = { value: T; children: Tree<T>[] };\nfunction depth<T>(t: Tree<T>): number { return 1 + Math.max(0, ...t.children.map(depth)); }\nconst d: number = depth<number>({ value: 1, children: [] });")]
    [InlineData("type Tree<T> = { value: T; children: Tree<T>[] };\nfunction first<T>(t: Tree<T>): T { return t.children.length ? first(t.children[0]) : t.value; }\nconst x: number = first({ value: 1, children: [] as Tree<number>[] });")]
    [InlineData("type Tree<T> = { value: T; children: Tree<T>[] };\nconst t: Tree<Tree<number>> = { value: { value: 1, children: [] }, children: [] };")]
    public void Valid_generic_recursive_aliases_check(string src) => C.Clean(src);

    [Fact]
    public void Wrong_values_are_TS2322_on_the_right_line()
    {
        C.Fails("type Tree<T> = { value: T; children: Tree<T>[] };\nconst t: Tree<number> = { value: 1, children: [{ value: 'x', children: [] }] };", "TS2322", 2);
        C.Fails("type Tree<T> = { value: T; children: Tree<T>[] };\nconst a = 1;\nconst t: Tree<number> = { value: 1, children: [{ value: 2, children: [{ value: 3, children: 5 }] }] };", "TS2322", 3);
        C.Fails("type List<T> = { head: T; tail: List<T> | null };\nconst l: List<string> = { head: 'a', tail: { head: 2, tail: null } };", "TS2322", 2);
        C.Fails("type Nested<T> = T | Nested<T>[];\nconst n: Nested<number> = [1, ['x']];", "TS2322", 2);
        C.Fails("type Tree<T> = { value: T; children: Tree<T>[] };\nconst t: Tree<number> = { value: 'no', children: [] };", "TS2322", 2);
        C.Fails("type Tree<T> = { value: T; children: Tree<T>[] };\ndeclare const a: Tree<string>;\nconst b: Tree<number> = a;", "TS2322", 3);
    }

    [Fact]
    public void Reads_through_a_recursive_generic_alias_have_the_instantiated_type()
    {
        Assert.Equal("number", C.TypeOf("type Tree<T> = { value: T; children: Tree<T>[] };\ndeclare const t: Tree<number>;\nconst x = t.children[0].children[0].value;", "x"));
        Assert.Equal("string", C.TypeOf("type List<T> = { head: T; tail: List<T> | null };\ndeclare const l: List<string>;\nconst x = l.tail!.tail!.head;", "x"));
        Assert.Equal("number", C.TypeOf("type Nested<T> = T | Nested<T>[];\ndeclare const n: Nested<number>;\nfunction f(a: Nested<number>): number { return typeof a === 'number' ? a : 0; }\nconst x = f(n);", "x"));
    }

    [Fact]
    public void They_print_by_alias_name_with_arguments()
    {
        Assert.Equal("Tree<number>", C.TypeOf("type Tree<T> = { value: T; children: Tree<T>[] };\ndeclare const t: Tree<number>;\nconst x = t;", "x"));
        Assert.Equal("Tree<number>[]", C.TypeOf("type Tree<T> = { value: T; children: Tree<T>[] };\ndeclare const t: Tree<number>;\nconst x = t.children;", "x"));
        Assert.Equal("Nested<string>", C.TypeOf("type Nested<T> = T | Nested<T>[];\ndeclare const t: Nested<string>;\nconst x = t;", "x"));
        Assert.Equal("List<Tree<number>>", C.TypeOf("type Tree<T> = { value: T; children: Tree<T>[] };\ntype List<T> = { head: T; tail: List<T> | null };\ndeclare const t: List<Tree<number>>;\nconst x = t;", "x"));
    }

    [Fact]
    public void They_work_across_cells_and_modules()
    {
        var repl = C.Repl();
        var a = repl.CheckCell("type Tree<T> = { value: T; children: Tree<T>[] };", cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(a.Success, string.Join("\n", a.Diagnostics));
        repl.Commit(a);
        var ok = repl.CheckCell("const t: Tree<number> = { value: 1, children: [{ value: 2, children: [] }] };", cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(ok.Success, string.Join("\n", ok.Diagnostics));
        var bad = repl.CheckCell("const x = 1;\nconst t: Tree<number> = { value: 1, children: [{ value: 'z', children: [] }] };", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Contains(bad.Diagnostics, d => d.Code == "TS2322" && d.Line == 2);

        var good = C.Program(new()
        {
            ["a.ts"] = "export type Tree<T> = { value: T; children: Tree<T>[] };\nexport type Nested<T> = T | Nested<T>[];",
            ["b.ts"] = "import { Tree, Nested } from './a';\nexport const t: Tree<number> = { value: 1, children: [{ value: 2, children: [] }] };\nexport const n: Nested<string> = ['a', ['b']];",
        }, "b.ts");
        Assert.True(good.Success, string.Join("\n", good.Diagnostics));
        var wrong = C.Program(new()
        {
            ["a.ts"] = "export type Tree<T> = { value: T; children: Tree<T>[] };",
            ["b.ts"] = "import { Tree } from './a';\nexport const t: Tree<number> = { value: 1, children: [{ value: 'z', children: [] }] };",
        }, "b.ts");
        Assert.Contains(wrong.Diagnostics, d => d.Path == "b.ts" && d.Diagnostic.Code == "TS2322" && d.Diagnostic.Line == 2);
    }

    [Theory]
    [InlineData("type A<T> = A<T>;", 1)]
    [InlineData("type A<T> = A<T> | T;", 1)]
    [InlineData("type A<T> = B<T>;\ntype B<T> = A<T>;", 1)]
    [InlineData("type A<T> = Partial<A<T>>;", 1)]
    [InlineData("type A<T> = T extends string ? A<T> : 1;", 1)]
    public void Truly_circular_or_conditional_generic_aliases_stay_TS2456(string src, int line) => C.Fails(src, "TS2456", line);

    [Fact]
    public async Task Non_regular_recursion_is_bounded_not_a_hang()
    {
        var t = Task.Run(() => C.Cell("type N<T> = { v: T; next: N<T[]> | null };\ndeclare const n: N<number>;\nconst x = n.next!.next!.v;"));
        var done = await Task.WhenAny(t, Task.Delay(TimeSpan.FromSeconds(120), TestContext.Current.CancellationToken));
        Assert.True(done == t, "hung");
        var r = await t;
        Assert.True(r.Success || r.Diagnostics.Any(d => d.Code is "TS2589" or "TS2456"));
    }

    [Fact]
    public void A_long_read_chain_reuses_the_instance_instead_of_unfolding_a_type_per_level()
    {
        string chain = string.Concat(Enumerable.Repeat(".children[0]", 200));
        Assert.Equal("Tree<number>", C.TypeOf("type Tree<T> = { value: T; children: Tree<T>[] };\ndeclare const t: Tree<number>;\nconst x = t" + chain + ";", "x"));
        C.Fails("type Tree<T> = { value: T; children: Tree<T>[] };\ndeclare const t: Tree<number>;\nconst x: string = t" + chain + ".value;", "TS2322", 3);
    }

    [Fact]
    public void A_non_recursive_generic_alias_is_unchanged()
    {
        Assert.Equal("{ a: number; b: string[] }", C.TypeOf("type P<A, B> = { a: A; b: B[] };\ndeclare const p: P<number, string>;\nconst x = p;", "x"));
    }

    // while its body is read, such an alias names itself where its members are not known yet
    [Theory]
    [InlineData("type All<T> = T extends [infer H, ...infer R] ? H & All<R> : unknown;\nconst v: All<[{ a: 1 }, { b: 2 }]> = { a: 1, b: 2 };\nconst n: number = v.a + v.b;", "const s: string = v.b;")]
    [InlineData("type Params<P> = P extends `${string}:${infer N}/${infer R}` ? { [K in N | keyof Params<`/${R}`>]: string } : {};\ndeclare const v: Params<'/:a/:b/'>;\nconst s: string = v.a + v.b;", "const n: number = v.b;")]
    public void A_recursive_alias_may_name_itself_under_and_or_keyof(string source, string wrong)
    {
        var right = new ReplEnvironment(new TypeUniverse()).CheckCell(source, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(right.Success, string.Join("\n", right.Diagnostics));

        var refused = new ReplEnvironment(new TypeUniverse()).CheckCell(source + "\n" + wrong, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Contains(refused.Diagnostics, d => d.Code == "TS2322");
    }
}
