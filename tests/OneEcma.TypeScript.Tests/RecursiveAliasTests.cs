using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Syntax;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>Recursive type aliases that tsc accepts typecheck; only aliases that are circular without any deferral stay TS2456.</summary>
public class RecursiveAliasTests
{
    [Theory]
    [InlineData("type J = string | J[];\nconst j: J = ['a', ['b', ['c']]];")]
    [InlineData("type Fn = (a: Fn) => Fn;\ndeclare const f: Fn;\nconst r = f(f)(f);")]
    [InlineData("type Tree = { value: number; children: Tree[] };\nconst t: Tree = { value: 1, children: [{ value: 2, children: [] }] };")]
    [InlineData("type Tree = { value: number; left?: Tree; right?: Tree };\nconst t: Tree = { value: 1, left: { value: 2 } };")]
    [InlineData("type Json = null | boolean | number | string | Json[] | { [k: string]: Json };\nconst j: Json = { a: [1, 'x', null, { b: true }] };")]
    [InlineData("type A = A[];\nconst a: A = [[], [[]]];")]
    [InlineData("type P = Promise<P> | number;\ndeclare const p: P;")]
    [InlineData("type M = Map<string, M>;\nconst m: M = new Map();")]
    [InlineData("type Pair = [number, Pair] | null;\nconst p: Pair = [1, [2, null]];")]
    [InlineData("type L = { head: number; tail: L } | null;\nconst l: L = { head: 1, tail: { head: 2, tail: null } };")]
    [InlineData("type Fn = (a: Fn) => Fn;\nconst id: Fn = a => a;")]
    public void Valid_recursive_aliases_check(string src) => C.Clean(src);

    [Fact]
    public void Recursive_alias_still_rejects_wrong_values_and_types_reads()
    {
        C.Fails("type J = string | J[];\nconst j: J = ['a', [1]];", "TS2322", 2);
        C.Fails("type Tree = { value: number; children: Tree[] };\nconst t: Tree = { value: 1, children: [{ value: 'x', children: [] }] };", "TS2322", 2);
        Assert.Equal("number", C.TypeOf("type Tree = { value: number; children: Tree[] };\ndeclare const t: Tree;\nconst x = t.children[0].children[0].value;", "x"));
        Assert.Equal("string", C.TypeOf("type J = string | J[];\ndeclare const j: J;\nfunction f(a: J) { return typeof a === 'string' ? a : 'arr'; }\nconst x = f(j);", "x"));
    }

    [Theory]
    [InlineData("type A = B;\ntype B = A;", 1)]
    [InlineData("type A = A;", 1)]
    [InlineData("type A = A | string;", 1)]
    [InlineData("type A = B | string;\ntype B = A | number;", 1)]
    [InlineData("type A = Partial<A>;", 1)]
    [InlineData("type K = keyof K;", 1)]
    [InlineData("type A<T> = A<T[]>;", 1)]
    public void Truly_circular_aliases_are_TS2456(string src, int line) => C.Fails(src, "TS2456", line);

    [Fact]
    public void A_recursive_alias_is_usable_from_a_later_cell_and_across_modules()
    {
        var repl = C.Repl();
        var a = repl.CheckCell("type J = string | J[];", cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(a.Success);
        repl.Commit(a);
        var b = repl.CheckCell("const j: J = ['a', ['b']];\nconst n: J = 1;", cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(b.Success);
        Assert.Contains(b.Diagnostics, d => d.Line == 2 && d.Code == "TS2322");

        var r = C.Program(new() { ["a.ts"] = "export type J = string | J[];", ["b.ts"] = "import { J } from './a';\nexport const j: J = ['a', ['b']];" }, "b.ts");
        Assert.True(r.Success, string.Join("\n", r.Diagnostics));
    }

    [Fact]
    public void A_recursive_alias_prints_by_name()
    {
        var r = C.Cell("type J = string | J[];\ndeclare const j: J;\nconst x = j;");
        Assert.Equal("J", r.Declarations.First(d => d.Name == "x").Type.ToString());
    }
}

public class DeclareHostTests
{
    [Theory]
    [InlineData("/** Prints a line. */\nfunction say(text: string): void;")]
    [InlineData("/**\n * Multi-line\n * doc.\n */\nconst answer: number;")]
    [InlineData("// note\n/** doc */\nfunction f(): void;")]
    [InlineData("  \n\nfunction g(): void;")]
    [InlineData("function h(): void;")]
    [InlineData("/** An interface. */\ninterface Thing { n: number }")]
    public void A_declaration_with_leading_comments_declares(string src)
    {
        var repl = new ReplEnvironment(new TypeUniverse());
        repl.DeclareHost(src);
    }

    [Fact]
    public void A_declared_function_is_callable_and_a_bad_declaration_still_throws_with_its_line()
    {
        var repl = new ReplEnvironment(new TypeUniverse());
        repl.DeclareHost("/** Prints a line. */\nfunction say(text: string): void;");
        Assert.True(repl.CheckCell("say('x');", cancellationToken: TestContext.Current.CancellationToken).Success);
        Assert.False(repl.CheckCell("say(1);", cancellationToken: TestContext.Current.CancellationToken).Success);
        var ex = Assert.Throws<ArgumentException>(() => repl.DeclareHost("/** x */\nfunction bad(a: Missing): void;"));
        Assert.Contains("2:", ex.Message);
    }
}
