using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

public class TypeCheckFeatureTests
{
    [Fact]
    public void Classes_with_inheritance_access_and_accessors()
    {
        C.Clean("""
            abstract class Shape {
              constructor(public readonly name: string) {}
              abstract area(): number;
              describe(): string { return `${this.name}:${this.area()}`; }
            }
            class Rect extends Shape {
              private cache = 0;
              static count = 0;
              constructor(private w: number, protected h: number) { super("rect"); Rect.count++; }
              area(): number { this.cache = this.w * this.h; return this.cache; }
              get wide(): boolean { return this.w > this.h; }
              set size(v: number) { this.w = v; }
            }
            const r = new Rect(1, 2);
            const d: string = r.describe();
            const a: number = r.area();
            const w: boolean = r.wide;
            r.size = 3;
            const s: Shape = r;
            """);
        Assert.Equal("Rect", C.TypeOf("class Rect { x = 1; }\nconst r = new Rect();", "r"));
        Assert.Equal("number", C.TypeOf("class A { n = 1; }\nclass B extends A {}\nconst x = new B().n;", "x"));
    }

    [Fact]
    public void Generic_classes_and_interfaces_substitute_type_arguments()
    {
        string src = """
            interface Box<T> { value: T; map<U>(f: (v: T) => U): Box<U>; }
            class Stack<T> {
              private items: T[] = [];
              push(x: T): void { this.items.push(x); }
              peek(): T | undefined { return this.items[this.items.length - 1]; }
            }
            declare const b: Box<number>;
            const m = b.map(v => String(v));
            const s = new Stack<string>();
            s.push("a");
            const top = s.peek();
            const inferred = new Stack<number>().peek();
            """;
        Assert.Equal("Box<string>", C.TypeOf(src, "m"));
        Assert.Equal("string | undefined", C.TypeOf(src, "top"));
        C.Fails("class Stack<T> { push(x: T) {} }\nnew Stack<string>().push(1);", "TS2345", 2);
    }

    [Fact]
    public void Structural_assignability_between_interfaces_and_classes()
    {
        C.Clean("""
            interface Named { name: string }
            class P { constructor(public name: string, public age: number) {} }
            const n: Named = new P("a", 1);
            const fn: (x: Named) => void = (p: { name: string; age?: number }) => {};
            """);
        C.Fails("interface Named { name: string }\nclass P { private name = \"x\"; }\nconst n: Named = new P();", "TS2322", 3);
    }

    [Fact]
    public void Narrowing_by_typeof_truthiness_nullish_and_equality()
    {
        C.Clean("""
            function f(x: string | number | undefined, y: string | null) {
              if (typeof x === "string") { x.toUpperCase(); }
              else if (typeof x === "number") { x.toFixed(); }
              else { const u: undefined = x; }
              if (x) { const t: string | number = x; }
              if (y !== null) { y.length; }
              if (y != null) { y.length; }
              const z = y ?? "d"; z.length;
              if (!y) { return; }
              y.length;
            }
            """);
        C.Fails("function f(x: string | number) {\n  if (typeof x === \"string\") { return; }\n  x.toUpperCase();\n}", "TS2339", 3);
    }

    [Fact]
    public void Narrowing_by_instanceof_in_and_discriminants()
    {
        C.Clean("""
            class A { a = 1 } class B { b = 2 }
            type Shape = { kind: "circle"; r: number } | { kind: "sq"; side: number };
            function f(x: A | B, s: Shape, o: { p: 1 } | { q: 2 }) {
              if (x instanceof A) { x.a; } else { x.b; }
              if (s.kind === "circle") { s.r; } else { s.side; }
              switch (s.kind) { case "circle": s.r; break; case "sq": s.side; break; }
              if ("p" in o) { o.p; } else { o.q; }
            }
            """);
        C.Fails("type S = { kind: \"a\"; x: 1 } | { kind: \"b\"; y: 2 };\nfunction f(s: S) {\n  if (s.kind === \"a\") { s.y; }\n}", "TS2339", 3);
    }

    [Fact]
    public void Narrowing_through_type_predicates_and_assertions_and_optional_chains()
    {
        C.Clean("""
            function isStr(x: unknown): x is string { return typeof x === "string"; }
            function assertNum(x: unknown): asserts x is number {}
            function f(v: unknown, o?: { a: { b: number } }) {
              if (isStr(v)) { v.length; }
              assertNum(v);
              v.toFixed();
              if (o?.a) { o.a.b; }
              if (Array.isArray(v)) { v.length; }
            }
            """);
    }

    [Fact]
    public void Narrowing_is_reset_by_assignment_and_loops()
    {
        C.Clean("""
            function f(x: string | null) {
              if (x === null) { x = "d"; }
              x.length;
              let y: string | number = 1;
              y.toFixed();
              y = "s";
              y.length;
            }
            """);
        C.Fails("function f(x: string | null) {\n  if (x !== null) {\n    while (true) { x = null; break; }\n    x.length;\n  }\n}", "TS18047", 4);
    }

    [Fact]
    public void Generic_inference_at_call_sites()
    {
        Assert.Equal("1", C.TypeOf("function id<T>(x: T): T { return x; }\nconst a = id(1);", "a"));
        Assert.Equal("string[]", C.TypeOf("function wrap<T>(x: T): T[] { return [x]; }\nconst a = wrap(\"s\");", "a"));
        Assert.Equal("[string, number]", C.TypeOf("function pair<A, B>(a: A, b: B): [A, B] { return [a, b]; }\nconst a = pair(\"s\", 1);", "a"));
        Assert.Equal("number", C.TypeOf("function first<T>(xs: T[]): T { return xs[0]; }\nconst a = first([1, 2]);", "a"));
        Assert.Equal("string", C.TypeOf("function pick<T, K extends keyof T>(o: T, k: K): T[K] { return o[k]; }\nconst a = pick({ n: \"x\" }, \"n\");", "a"));
        Assert.Equal("{ a: number }", C.TypeOf("function mk<T extends object>(v: T = {} as T) { return v; }\nconst a = mk({ a: 1 });", "a"));
        Assert.Equal("string[]", C.TypeOf("const a = [1, 2].map(n => `${n}`);", "a"));
        Assert.Equal("number", C.TypeOf("const a = [\"a\"].reduce((acc, s) => acc + s.length, 0);", "a"));
        Assert.Equal("Promise<[number, string]>", C.TypeOf("const a = Promise.all([Promise.resolve(1), Promise.resolve(\"s\")]);", "a"));
        Assert.Equal("Promise<number>", C.TypeOf("const a = new Promise<number>(r => r(1));", "a"));
        C.Fails("function same<T>(a: T, b: T) {}\nsame(1, \"x\");", "TS2345", 2);
    }

    [Fact]
    public void Async_functions_and_promises()
    {
        Assert.Equal("Promise<number>", C.TypeOf("async function f() { return 1; }\nconst p = f();", "p"));
        Assert.Equal("number", C.TypeOf("async function f() { return 1; }\nconst n = await f();", "n"));
        Assert.Equal("Promise<string | number>", C.TypeOf("async function f(b: boolean) { if (b) return 1; return \"s\"; }\nconst p = f(true);", "p"));
        C.Clean("async function g(): Promise<void> { await Promise.resolve(); }\nasync function h(): Promise<number> { return await Promise.resolve(2); }");
        C.Fails("async function g(): Promise<number> {\n  return \"s\";\n}", "TS2322", 2);
    }

    [Fact]
    public void Unions_intersections_literals_tuples_and_enums()
    {
        Assert.Equal("{ a: number } & { b: string }", C.TypeOf("declare const x: { a: number } & { b: string };\nconst y = x;", "y"));
        C.Clean("""
            type Dir = "up" | "down";
            const d: Dir = "up";
            enum Color { Red, Green = 5, Blue }
            const c: Color = Color.Green;
            const n: number = Color.Blue;
            const name: string = Color[0];
            enum S { A = "a", B = "b" }
            const s: S = S.A;
            const t: [number, string?] = [1];
            const [p, q] = t;
            const x: number & { tag: 1 } = 1 as number & { tag: 1 };
            """);
        C.Fails("type Dir = \"up\" | \"down\";\nconst d: Dir = \"left\";", "TS2322", 2);
        C.Fails("enum S { A = \"a\" }\nconst s: S = \"a\";", "TS2322", 2);
        Assert.Equal("Color", C.TypeOf("enum Color { Red }\nlet c = Color.Red;", "c"));
    }

    [Fact]
    public void Utility_and_mapped_types()
    {
        string decl = "interface U { id: number; name: string; age?: number }\n";
        Assert.Equal("{ id?: number; name?: string; age?: number | undefined }", C.TypeOf(decl + "declare const p: Partial<U>;\nconst x = p;", "x"));
        Assert.Equal("{ id: number; name: string; age: number }", C.TypeOf(decl + "declare const p: Required<U>;\nconst x = p;", "x"));
        Assert.Equal("{ readonly id: number; readonly name: string; readonly age?: number | undefined }", C.TypeOf(decl + "declare const p: Readonly<U>;\nconst x = p;", "x"));
        Assert.Equal("{ id: number; name: string }", C.TypeOf(decl + "declare const p: Pick<U, \"id\" | \"name\">;\nconst x = p;", "x"));
        Assert.Equal("{ id: number; name: string }", C.TypeOf(decl + "declare const p: Omit<U, \"age\">;\nconst x = p;", "x"));
        // Union members print in type-creation order (as in tsc), and the universe is shared by parallel tests, so a literal another test made first can come first.
        Assert.Contains(C.TypeOf("declare const p: Record<\"a\" | \"b\", number>;\nconst x = p;", "x"), new[] { "{ a: number; b: number }", "{ b: number; a: number }" });
        Assert.Equal("string | number", C.TypeOf("type X = Exclude<string | number | null, null>;\ndeclare const p: X;\nconst x = p;", "x"));
        Assert.Equal("number", C.TypeOf("function f() { return 1; }\ndeclare const p: ReturnType<typeof f>;\nconst x = p;", "x"));
        Assert.Equal("string", C.TypeOf("declare const p: NonNullable<string | null | undefined>;\nconst x = p;", "x"));
        Assert.Equal("number", C.TypeOf("declare const p: Awaited<Promise<Promise<number>>>;\nconst x = p;", "x"));
        Assert.Equal("{ [key: string]: number }", C.TypeOf("declare const p: Record<string, number>;\nconst x = p;", "x"));
        Assert.Contains(C.TypeOf("type K = keyof { a: 1; b: 2 };\ndeclare const k: K;\nconst x = k;", "x"), new[] { "\"a\" | \"b\"", "\"b\" | \"a\"" });
        C.Fails(decl + "const p: Pick<U, \"id\"> = { id: 1, name: \"x\" };", "TS2353", 2);
    }

    [Fact]
    public void Functions_overloads_rest_optional_and_this()
    {
        C.Clean("""
            function over(a: string): string;
            function over(a: number): number;
            function over(a: any): any { return a; }
            const s: string = over("a");
            const n: number = over(1);
            function rest(...xs: number[]) { return xs.length; }
            rest(); rest(1, 2, 3);
            const spread = rest(...[1, 2]);
            function opt(a: number, b?: string, c = 3) {}
            opt(1); opt(1, "x"); opt(1, undefined, 4);
            """);
        C.Fails("function over(a: string): string;\nfunction over(a: number): number;\nfunction over(a: any): any { return a; }\nover(true);", "TS2769", 4);
        Assert.Equal("number", C.TypeOf("const o = { n: 1, get() { return this.n; } };\nconst v = o.get();", "v"));
    }

    [Fact]
    public void Template_literals_optional_chaining_and_nullish_assignment()
    {
        C.Clean("""
            const o: { a?: { b?: () => number[] } } = {};
            const n = o.a?.b?.()[0];
            let name: string | undefined;
            name ??= "x";
            const t = `v=${n} ${name}`;
            """);
        Assert.Equal("number | undefined", C.TypeOf("const o: { a?: { n: number } } = {};\nconst v = o.a?.n;", "v"));
    }

    [Fact]
    public void Decorators_are_checked_and_jsdoc_concepts_are_collected()
    {
        var r = C.Cell("""
            /** Docs for the policy. */
            const StreamPolicyDoc = "Streams are limited.";
            /** Manages builds. */
            class Svc {
              /** Max streams. */
              maxStreams = 3;
              @transient
              private timers = new Map<string, number>();
              /** Starts. */
              @topic(StreamPolicyDoc)
              start(): void {}
            }
            """);
        Assert.True(r.Success, string.Join("\n", r.Diagnostics));
        var t = r.Declarations.Single(d => d.Name == "Svc").Type.InstanceType!;
        Assert.Equal("Manages builds.", t.Doc.Summary);
        Assert.Equal("Max streams.", t.GetMember("maxStreams")!.Doc.Summary);
        Assert.True(t.GetMember("timers")!.Doc.IsTransient);
        Assert.Equal(AccessLevel.Private, t.GetMember("timers")!.Access);
        Assert.Equal("StreamPolicyDoc", t.GetMember("start")!.Doc.Links.Single().Name);
        Assert.False(t.GetMember("maxStreams")!.Doc.IsTransient);
        C.Fails("class A {\n  @missing x = 1;\n}", "TS2304", 2);
    }

    [Fact]
    public void Generators_iterables_and_for_of()
    {
        C.Clean("""
            function* gen() { yield 1; yield 2; }
            for (const n of gen()) { const x: number = n; }
            for (const [k, v] of new Map([["a", 1]])) { const a: string = k; const b: number = v; }
            for (const ch of "abc") { ch.length; }
            for (const i in { a: 1 }) { i.length; }
            const arr = [...gen(), ...[3]];
            const s = new Set([1]);
            for (const x of s) { x.toFixed(); }
            """);
        Assert.Equal("Generator<number, void, unknown>", C.TypeOf("function* gen() { yield 1; }\nconst g = gen();", "g"));
        C.Fails("for (const x of 5) {}", "TS2488", 1);
    }
}

public class FieldOwnershipTests
{
    private const string EntityPrelude = """
        declare class Entity { readonly unitId: string; }
        declare class EntityMap<T> { get(k: string): T | undefined; values(): T[]; }
        class Lib extends Entity { building = false; items: string[] = []; config = { name: "a" }; }
        class Oss extends Entity {
          max = 3;
          libs = new EntityMap<Lib>();
          bump(): void { this.max++; this.max = this.max + 1; }
          static total = 0;
        }
        declare const oss: Oss;
        """;

    [Fact]
    public void Own_methods_may_write_fields_and_subclasses_too()
    {
        C.Clean(EntityPrelude + "\nclass Sub extends Oss { reset() { this.max = 0; } }");
    }

    [Fact]
    public void Writes_from_outside_the_class_are_compile_errors()
    {
        C.Fails(EntityPrelude + "\noss.max = 5;", "EN0001", 11, "'max'");
        C.Fails(EntityPrelude + "\noss.max++;", "EN0001", 11);
        C.Fails(EntityPrelude + "\noss.max += 2;", "EN0001", 11);
        C.Fails(EntityPrelude + "\nOss.total = 1;", "EN0001", 11);
        C.Fails(EntityPrelude + "\n({ max: oss.max }).max = 1;\nconst other = new Oss();\nother.max = 1;", "EN0001", 13);
        C.Fails(EntityPrelude + "\nclass Other { f(o: Oss) { o.max = 1; } }", "EN0001", 11);
    }

    [Fact]
    public void Writes_through_an_entity_field_are_rejected_and_arrays_are_read_only_views()
    {
        C.Fails(EntityPrelude + "\ndeclare const lib: Lib;\nlib.config.name = \"b\";", "EN0001", 12);
        C.Fails(EntityPrelude + "\ndeclare const lib: Lib;\nlib.items.push(\"x\");", "TS2339", 12);
        C.Fails(EntityPrelude + "\ndeclare const lib: Lib;\nlib.items[0] = \"x\";", "TS2542", 12);
        C.Clean(EntityPrelude + "\ndeclare const lib: Lib;\nconst n: number = lib.items.length; const m = lib.items.map(s => s.length);");
    }

    [Fact]
    public void Plain_data_objects_and_interfaces_are_unaffected()
    {
        C.Clean("interface P { x: number }\nconst p: P = { x: 1 };\np.x = 2;\nconst o = { y: 1 };\no.y = 2;\nconst arr = [1];\narr.push(2);");
    }

    [Fact]
    public void Private_names_are_rejected_in_entity_subclasses_only()
    {
        C.Fails(EntityPrelude + "\nclass Bad extends Entity {\n  #secret = 1;\n}", "EN0002", 12, "#secret");
        C.Clean("class Plain { #ok = 1; get() { return this.#ok; } }");
    }

    private sealed class Provider : ISymbolProvider
    {
        public TypeSymbol? Concrete { get; set; }

        public TypeSymbol? ResolveGlobal(string name) => name == "root" ? Concrete : null;

        public TypeSymbol? ResolveMember(TypeSymbol owner, string memberName, MemberSymbol? declared) => owner.Name == "Root" && memberName == "oss" ? Concrete?.GetMember("oss")?.Type : null;
    }

    [Fact]
    public void A_symbol_provider_supplies_the_real_subclass_of_children()
    {
        var repl0 = C.Repl();
        var prelude = repl0.CheckCell("class Entity {}\nclass Oss extends Entity { max = 3; build(): string { return \"\"; } }\nclass Root extends Entity {}\nconst proto = { oss: new Oss() };", cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(prelude.Success, string.Join("\n", prelude.Diagnostics));
        var oss = prelude.Declarations.Single(d => d.Name == "Oss").Type.InstanceType!;
        var root = prelude.Declarations.Single(d => d.Name == "Root").Type.InstanceType!;
        var provider = new Provider { Concrete = C.Universe.Store.NewObject([new MemberSymbol("oss", oss)], [], [], null, null, []) };
        var repl = new ReplEnvironment(C.Universe, null, provider);
        repl.DefineGlobal("rootUnit", root);
        var r = repl.CheckCell("const m: number = rootUnit.oss.max; const s: string = rootUnit.oss.build();\nconst viaGlobal = root;", cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(r.Success, string.Join("\n", r.Diagnostics));
    }
}

public class ModuleGraphTests
{
    [Fact]
    public void Imports_resolve_types_and_values_across_files_including_cycles_and_reexports()
    {
        var files = new Dictionary<string, string>
        {
            ["src/model.ts"] = "export interface User { id: number; name: string }\nexport class Repo { find(id: number): User | undefined { return undefined; } }\nexport const DEFAULT: User = { id: 0, name: \"x\" };\nexport default function make(): Repo { return new Repo(); }",
            ["src/index.ts"] = "export * from \"./model\";\nexport { helper as h } from \"./util\";",
            ["src/util.ts"] = "import type { User } from \"./model\";\nimport { Repo } from \"./model\";\nexport function helper(u: User, r: Repo): string { return u.name + r.find(u.id)?.name; }\nexport const later = () => other();\nimport { other } from \"./cyc\";",
            ["src/cyc.ts"] = "import { later } from \"./util\";\nexport function other(): number { return later() ? 1 : 2; }",
            ["app.ts"] = "import make from \"./src/model\";\nimport { User, DEFAULT, h } from \"./src/index\";\nimport * as ns from \"./src/model\";\nconst u: User = DEFAULT;\nconst s: string = h(u, make());\nconst r: ns.Repo = new ns.Repo();\nconst bad: number = h(u, r);",
        };
        var res = C.Program(files, "app.ts");
        Assert.Equal(["app.ts"], res.Diagnostics.Select(d => d.Path).Distinct().ToList());
        var d = Assert.Single(res.Diagnostics);
        Assert.Equal((7, "TS2322"), (d.Diagnostic.Line, d.Diagnostic.Code));
        Assert.True(res.Modules.ContainsKey("src/util.ts"));
        Assert.Equal("(u: User, r: Repo) => string", res.Modules["src/util.ts"].ExportedValues["helper"].ToString());
        Assert.Contains("h", res.Modules["src/index.ts"].ExportedValues.Keys);
    }

    [Fact]
    public void An_error_in_an_imported_module_is_reported_against_that_file()
    {
        var res = C.Program(new() { ["a.ts"] = "import { x } from \"./b\";\nconst n: number = x;", ["b.ts"] = "export const x = 1 + {};" }, "a.ts");
        Assert.Contains(res.Diagnostics, d => d.Path == "b.ts" && d.Diagnostic.Code == "TS2365" && d.Diagnostic.Line == 1);
        Assert.False(res.Success);
    }

    [Fact]
    public void Typeonly_exports_cannot_be_used_as_values_and_syntax_errors_stop_the_file()
    {
        var res = C.Program(new() { ["a.ts"] = "export interface I { a: 1 }", ["b.ts"] = "import { I } from \"./a\";\nconst v = I;" }, "b.ts");
        Assert.Contains(res.Diagnostics, d => d.Path == "b.ts" && d.Diagnostic.Line == 2);
        var syn = C.Program(new() { ["s.ts"] = "const = ;" });
        Assert.False(syn.Success);
    }

    [Fact]
    public void A_cell_can_import_modules()
    {
        var host = new Checking.InMemoryModuleSources(new Dictionary<string, string> { ["lib/m.ts"] = "export function inc(n: number) { return n + 1; }" });
        var repl = new ReplEnvironment(C.Universe, host);
        var r = repl.CheckCell("import { inc } from \"lib/m\";\nconst v = inc(1);", cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(r.Success, string.Join("\n", r.Diagnostics));
        var bad = repl.CheckCell("import { inc } from \"lib/m\";\ninc(\"s\");", cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(bad.Success);
    }

    [Fact]
    public void An_async_generator_may_delegate_to_a_sync_iterable_and_its_values_are_awaited()
    {
        C.Clean("""
            async function* ag(): AsyncGenerator<number> { yield* [1, 2]; yield* [Promise.resolve(3)]; }
            async function* ag2() { yield* [1, 2]; }
            """);
        C.Fails("async function* bad() { yield* 5; }", "TS2488", 1);
    }
}
