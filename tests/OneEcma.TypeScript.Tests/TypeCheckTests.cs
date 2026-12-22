using RecursiveAI.OneEcma.TypeScript.Checking;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

public class TypeCheckBasicsTests
{
    [Theory]
    [InlineData("const x = 5;", "x", "5")]
    [InlineData("let x = 5;", "x", "number")]
    [InlineData("let s = \"a\";", "s", "string")]
    [InlineData("const s = \"a\";", "s", "\"a\"")]
    [InlineData("let b = true;", "b", "boolean")]
    [InlineData("const n = null;", "n", "null")]
    [InlineData("let big = 10n;", "big", "bigint")]
    [InlineData("const a = [1, 2, 3];", "a", "number[]")]
    [InlineData("const a = [1, \"x\"];", "a", "(string | number)[]")]
    [InlineData("const t = [1, \"x\"] as const;", "t", "readonly [1, \"x\"]")]
    [InlineData("const o = { a: 1, b: \"x\" };", "o", "{ a: number; b: string }")]
    [InlineData("const o = { a: 1 } as const;", "o", "{ readonly a: 1 }")]
    [InlineData("const f = (x: number) => x * 2;", "f", "(x: number) => number")]
    [InlineData("const f = async (x: number) => x;", "f", "(x: number) => Promise<number>")]
    [InlineData("function g(a: string, b?: number): boolean { return true; }", "g", "(a: string, b?: number) => boolean")]
    [InlineData("function g<T>(a: T): T { return a; }", "g", "<T>(a: T) => T")]
    [InlineData("const m = new Map<string, number>();", "m", "Map<string, number>")]
    [InlineData("const s = new Set([1, 2]);", "s", "Set<number>")]
    [InlineData("const p = Promise.resolve(3);", "p", "Promise<number>")]
    [InlineData("let u: string | undefined;", "u", "string | undefined")]
    [InlineData("const j = JSON.parse(\"1\");", "j", "any")]
    [InlineData("const k = Object.keys({ a: 1 });", "k", "string[]")]
    [InlineData("const e = Object.entries({ a: 1, b: 2 });", "e", "[string, number][]")]
    [InlineData("const t = typeof 5;", "t", "\"string\" | \"number\" | \"bigint\" | \"boolean\" | \"symbol\" | \"undefined\" | \"object\" | \"function\"")]
    [InlineData("const x = 1 + 2;", "x", "number")]
    [InlineData("const x = \"a\" + 1;", "x", "string")]
    [InlineData("const x = [1, 2].map(n => n + 1);", "x", "number[]")]
    [InlineData("const x = [1, 2].map(n => String(n));", "x", "string[]")]
    [InlineData("const x = [1, 2, 3].filter(n => n > 1);", "x", "number[]")]
    [InlineData("const x = [1, 2, 3].reduce((a, n) => a + n, 0);", "x", "number")]
    [InlineData("const x = [\"a\", \"b\"].join(\",\");", "x", "string")]
    [InlineData("const x = [1, 2].find(n => n > 1);", "x", "number | undefined")]
    public void Types_are_inferred(string src, string name, string expected) => Assert.Equal(expected, C.TypeOf(src, name));

    [Fact]
    public void Declared_types_win_over_initializers()
    {
        Assert.Equal("string | number", C.TypeOf("let v: string | number = 1;", "v"));
        Assert.Equal("readonly number[]", C.TypeOf("const r: readonly number[] = [1];", "r"));
        Assert.Equal("[number, string]", C.TypeOf("const t: [number, string] = [1, \"a\"];", "t"));
    }

    [Fact]
    public void Destructuring_gives_each_binding_its_type()
    {
        string src = "const { a, b: { c } } = { a: 1, b: { c: \"x\" } }; const [x, y] = [true, 2] as [boolean, number]; const [h, ...rest] = [1, 2, 3];";
        Assert.Equal("number", C.TypeOf(src, "a"));
        Assert.Equal("string", C.TypeOf(src, "c"));
        Assert.Equal("boolean", C.TypeOf(src, "x"));
        Assert.Equal("number", C.TypeOf(src, "y"));
        Assert.Equal("number[]", C.TypeOf(src, "rest"));
    }

    [Fact]
    public void Cell_reports_declarations_with_kinds_and_types()
    {
        var r = C.Cell("let a = 1; const b = \"x\"; var c = [1]; function f(n: number) { return n; } class K { x = 1; } interface I { y: string } type T = string | number; enum E { A, B }");
        Assert.True(r.Success, string.Join("\n", r.Diagnostics));
        var by = r.Declarations.ToDictionary(d => d.Name);
        Assert.Equal("let", by["a"].Keyword);
        Assert.Equal("const", by["b"].Keyword);
        Assert.Equal("var", by["c"].Keyword);
        Assert.Equal("function", by["f"].Keyword);
        Assert.Equal("(n: number) => number", by["f"].Type.ToString());
        Assert.Equal("class", by["K"].Keyword);
        Assert.Equal("typeof K", by["K"].Type.ToString());
        Assert.True(by["I"].IsTypeOnly);
        Assert.Equal("string | number", by["T"].Type.ToString());
        Assert.Equal("enum", by["E"].Keyword);
    }

    [Fact]
    public void Cell_sees_globals_and_earlier_cells_and_a_failing_cell_declares_nothing()
    {
        var repl = C.Repl();
        repl.DefineGlobal("limit", C.Universe.Store.Number);
        var c1 = repl.CheckCell("const doubled = limit * 2; function twice(n: number) { return n * 2; }", cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(c1.Success, string.Join("\n", c1.Diagnostics));
        repl.Commit(c1);
        var c2 = repl.CheckCell("const r = twice(doubled);", cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(c2.Success, string.Join("\n", c2.Diagnostics));
        Assert.Equal("number", c2.Declarations.Single().Type.ToString());
        var bad = repl.CheckCell("const q = twice(\"x\");", cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(bad.Success);
        Assert.Empty(bad.Declarations);
        Assert.Throws<InvalidOperationException>(() => repl.Commit(bad));
        Assert.Equal("number", repl.Bindings["doubled"].ToString());
    }

    [Fact]
    public void Cells_allow_top_level_await_and_report_the_result_type()
    {
        var r = C.Cell("const v = await Promise.resolve(\"s\");\nv.length");
        Assert.True(r.Success, string.Join("\n", r.Diagnostics));
        Assert.Equal("number", r.ResultType!.ToString());
    }

    [Fact]
    public void Rebinding_a_name_in_a_later_cell_is_allowed_but_not_within_one_cell()
    {
        var repl = C.Repl();
        var a = repl.CheckCell("let x = 1;", cancellationToken: TestContext.Current.CancellationToken);
        repl.Commit(a);
        var b = repl.CheckCell("let x = \"now a string\"; const y = x.length;", cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(b.Success, string.Join("\n", b.Diagnostics));
        C.Fails("let z = 1;\nlet z = 2;", "TS2300", 2);
    }
}

public class TypeCheckErrorTests
{
    [Fact] public void Assigning_the_wrong_type() => C.Fails("let n: number = 1;\nn = \"a\";", "TS2322", 2, "Type '\"a\"' is not assignable to type 'number'");
    [Fact] public void Wrong_initializer() => C.Fails("const s: string = 5;", "TS2322", 1);
    [Fact] public void Unknown_name_with_suggestion() => C.Fails("const counter = 1;\nconst y = countr;", "TS2304", 2, "Did you mean 'counter'");
    [Fact] public void Missing_property_with_suggestion() => C.Fails("const o = { name: \"a\" };\no.nmae;", "TS2551", 2, "Did you mean 'name'");
    [Fact] public void Missing_property() => C.Fails("const o = { a: 1 };\nconst x = o.b;", "TS2339", 2, "Property 'b' does not exist on type '{ a: number }'");
    [Fact] public void Wrong_argument_type() => C.Fails("function f(n: number) {}\nf(\"x\");", "TS2345", 2, "Argument of type '\"x\"' is not assignable to parameter of type 'number'");
    [Fact] public void Too_many_arguments() => C.Fails("function f(n: number) {}\nf(1, 2);", "TS2554", 2, "Expected 1 arguments, but got 2");
    [Fact] public void Too_few_arguments() => C.Fails("function f(n: number, m: number) {}\nf(1);", "TS2554", 2, "Expected 2 arguments, but got 1");
    [Fact] public void Not_callable() => C.Fails("const n = 5;\nn();", "TS2349", 2);
    [Fact] public void Possibly_undefined() => C.Fails("function f(s?: string) {\n  return s.length;\n}", "TS18048", 2, "'s' is possibly 'undefined'");
    [Fact] public void Possibly_null() => C.Fails("declare const v: { a: number } | null;\nv.a;", "TS18047", 2);
    [Fact] public void Unknown_needs_narrowing() => C.Fails("declare const u: unknown;\nu.x;", "TS18046", 2);
    [Fact] public void Const_reassignment() => C.Fails("const c = 1;\nc = 2;", "TS2588", 2);
    [Fact] public void Readonly_property() => C.Fails("const o: { readonly a: number } = { a: 1 };\no.a = 2;", "TS2540", 2);
    [Fact] public void Missing_return() => C.Fails("function f(): number {\n}", "TS2355", 1);
    [Fact] public void Wrong_return_type() => C.Fails("function f(): number {\n  return \"a\";\n}", "TS2322", 2);
    [Fact] public void Implicit_any_parameter() => C.Fails("function f(a) { return a; }", "TS7006", 1);
    [Fact] public void Bad_operator_operands() => C.Fails("const x = {} + 1;", "TS2365", 1);
    [Fact] public void No_overlap_comparison() => C.Fails("declare const k: \"a\" | \"b\";\nif (k === \"c\") {}", "TS2367", 2);
    [Fact] public void Private_access() => C.Fails("class A { private x = 1; }\nnew A().x;", "TS2341", 2, "Property 'x' is private");
    [Fact] public void Protected_access() => C.Fails("class A { protected x = 1; }\nnew A().x;", "TS2445", 2);
    [Fact] public void Abstract_instantiation() => C.Fails("abstract class A {}\nnew A();", "TS2511", 2);
    [Fact] public void Missing_interface_member() => C.Fails("interface I { a: number; b: string }\nconst i: I = { a: 1 };", "TS2322", 2, "Property 'b' is missing");
    [Fact] public void Excess_property() => C.Fails("interface I { a: number }\nconst i: I = { a: 1, extra: 2 };", "TS2353", 2, "'extra' does not exist");
    [Fact] public void Excess_property_in_argument() => C.Fails("function f(o: { a: number }) {}\nf({ a: 1, z: 2 });", "TS2353", 2);
    [Fact] public void Bad_implements() => C.Fails("interface I { m(): void }\nclass A implements I {\n}", "TS2420", 2);
    [Fact] public void Abstract_member_not_implemented() => C.Fails("abstract class B { abstract m(): void }\nclass D extends B {\n}", "TS2515", 2);
    [Fact] public void Derived_must_call_super() => C.Fails("class B {}\nclass D extends B {\n  constructor() {}\n}", "TS2377", 3);
    [Fact] public void Type_assertion_without_overlap() => C.Fails("const x = 5 as string;", "TS2352", 1);
    [Fact] public void Index_with_wrong_key() => C.Fails("const o = { a: 1 };\nconst k: string = \"a\";\no[k];", "TS7053", 3);
    [Fact] public void Tuple_out_of_bounds() => C.Fails("const t: [number, string] = [1, \"a\"];\nt[2];", "TS2493", 2);
    [Fact] public void Missing_import_member() => Assert.Contains(C.Program(new() { ["a.ts"] = "export const x = 1;", ["b.ts"] = "import { y } from \"./a\";" }, "b.ts").Diagnostics, d => d.Path == "b.ts" && d.Diagnostic.Code == "TS2305" && d.Diagnostic.Line == 1);
    [Fact] public void Unknown_module() => Assert.Contains(C.Program(new() { ["b.ts"] = "\nimport { y } from \"./nope\";" }).Diagnostics, d => d.Diagnostic.Code == "TS2307" && d.Diagnostic.Line == 2);
    [Fact] public void Await_in_wrong_type_is_fine_but_promise_misuse_is_not() => C.Fails("async function f() { return 1; }\nconst n: number = f();", "TS2322", 2);
    [Fact] public void Using_a_value_as_a_type() => C.Fails("const v = 1;\nlet x: v;", "TS2749", 2);
    [Fact] public void Generic_constraint_violation() => C.Fails("function f<T extends { id: number }>(x: T) {}\nf({ name: \"a\" });", "TS2345", 2);
    [Fact] public void Spread_of_non_iterable() => C.Fails("const x = [...5];", "TS2488", 1);
    [Fact] public void Syntax_errors_are_reported_with_lines() => C.Fails("const a = 1;\nconst = 2;", "TS1003", 2);
    [Fact] public void Out_of_scope_constructs_are_diagnostics() => C.Fails("type R<T> = T extends Promise<infer U> ? U : never;", "TS9003", 1);
}
