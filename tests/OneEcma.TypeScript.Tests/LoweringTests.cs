using RecursiveAI.OneEcma;
using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Lowering;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>Lowered trees run on OneEcma with no JavaScript text anywhere.</summary>
public class LoweringTests
{
    private static (ScriptEngine Engine, ReplEnvironment Repl) NewRepl()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { ThrowOnUnhandledRejection = false, ExplainErrors = false });
        LoweringRuntime.Install(engine.MainRealm);
        return (engine, C.Repl());
    }

    private static string Run(string src, (ScriptEngine Engine, ReplEnvironment Repl)? repl = null)
    {
        var (engine, env) = repl ?? NewRepl();
        var cell = env.CheckCell(src, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(cell.Success, "typecheck failed:\n" + string.Join("\n", cell.Diagnostics) + "\n" + src);
        var lowered = TsLowering.LowerCell(cell, new LoweringOptions { EnforceAccess = true });
        var promise = engine.EvaluateCell(lowered.Program, lowered.Source, TestContext.Current.CancellationToken);
        var value = engine.Await(promise);
        env.Commit(cell);
        return value.ToString();
    }

    [Fact]
    public void An_instantiation_expression_runs_as_the_value_it_names() =>
        Assert.Equal("2,u", Run("const S = Set<number>; const id = <T,>(x: T) => x; const s = id<string>; `${new S([1, 2]).size},${s('u')}`"));

    private const string Decorated = """
        function twice(_: undefined, c: ClassFieldDecoratorContext) { return (v: number) => v * 2; }
        function plus(_: undefined, c: ClassFieldDecoratorContext) { return (v: number) => v + 1; }
        class A { @twice @plus x = 1; @plus __proto__x = 5; }
        class B extends A { @plus y = 10; }
        const b = new B();
        `${b.x},${b.__proto__x},${b.y}`
        """;

    // The initializers are kept in a WeakMap of the runtime's own.
    [Fact]
    public void Field_initializers_do_not_depend_on_what_script_does_to_WeakMap() =>
        Assert.Equal("4,6,11", Run("WeakMap.prototype.get = WeakMap.prototype.set = () => { throw new Error('mine') };\n" + Decorated));

    [Fact]
    public void A_failed_lowered_run_replays()
    {
        static void Configure(ScriptEngine e) => LoweringRuntime.Install(e.MainRealm);
        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = Configure, ThrowOnUnhandledRejection = false });
        var cell = C.Repl().CheckCell("const n = 4; if (n === 4) { throw new Error(`x is ${n}`) }", cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(cell.Success, string.Join("\n", cell.Diagnostics));
        var lowered = TsLowering.LowerCell(cell, new LoweringOptions { EnforceAccess = true });
        var thrown = Assert.ThrowsAny<JsException>(() => engine.Await(engine.EvaluateCell(lowered.Program, lowered.Source, TestContext.Current.CancellationToken), TestContext.Current.CancellationToken));
        Assert.Contains("x is 4", thrown.Message);
        Assert.DoesNotContain("explanation unavailable", thrown.Report?.ToString());
        var replay = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Configure = Configure }, TestContext.Current.CancellationToken);
        Assert.Contains("x is 4", replay.Exception?.Message);
    }

    // class.ts is not here: it reads a private member through `as any`, which lowering rejects at run time on purpose (own test below).
    public static IEnumerable<object[]> RunFiles() =>
        new[] { "decorators.ts", "generics.ts", "enum.ts", "es2022.ts" }.Select(f => new object[] { f });

    [Theory]
    [MemberData(nameof(RunFiles))]
    public void Corpus_cells_lower_and_run_with_the_expected_result(string file)
    {
        string src = File.ReadAllText(T.CorpusPath("run", file));
        string expect = src.Split('\n')[0].Replace("// expect:", "", StringComparison.Ordinal).Trim();
        Assert.Equal(expect, Run(src));
    }

    [Fact]
    public void Parenthesized_unary_base_of_an_exponent_lowers() => Assert.Equal("4", Run("String((-2) ** 2)"));

    [Fact]
    public void Parenthesized_unary_base_of_an_exponent_lowers_with_its_parentheses()
    {
        Assert.Equal("4", Run("(-2) ** 2"));
        Assert.Equal("4", Run("async function f() { return (await Promise.resolve(-2)) ** 2; }\nawait f()"));
    }

    [Fact]
    public void Top_level_declarations_persist_and_can_be_redeclared_by_a_later_cell()
    {
        var r = NewRepl();
        Run("let x = 1; const y = 2; function f(a: number) { return a + x + y; } class K { v = f(1); }", r);
        Assert.Equal("4", Run("new K().v", r));
        // the same names again: a global lexical binding would throw here
        Run("const x = 'now a string'; let y = 5; class K { v = 'again'; }", r);
        Assert.Equal("now a string|5|again", Run("[x, y, new K().v].join('|')", r));
    }

    [Fact]
    public void Top_level_await_and_destructuring_and_chains()
    {
        Assert.Equal("3||7", Run("""
            const { a, b: [c, d = 5] } = { a: 1, b: [2] } as { a: number; b: number[] };
            const o: { p?: { q: number } } = {};
            const v = await Promise.resolve(7);
            [a + c, o.p?.q, v].join("|")
            """));
    }

    [Fact]
    public void Enums_parameter_properties_accessors_and_generators()
    {
        Assert.Equal("1,9,5|3|9|1,2,3", Run("""
            enum Color { Red, Green = 5, Blue = 9 }
            enum S { A = "a", B = "b" }
            class P { constructor(public x: number, private y: number = 2) {} get sum() { return this.x + this.y; } }
            class Base { constructor(public n: number) {} }
            class Derived extends Base { constructor(public m: number) { super(m + 1); } }
            function* gen() { yield 1; yield 2; yield 3; }
            [Color.Red + 1, Color.Blue, Color.Green].join() + "|" + new P(1).sum + "|" + (new Derived(4).n + new Derived(4).m) + "|" + [...gen()].join()
            """));
    }

    [Fact]
    public void Accessor_fields_static_blocks_tagged_templates_switch_and_optional_calls()
    {
        Assert.Equal("5|s:3|b||7,8|a_b1|ok", Run("""
            class A {
              accessor n = 5;
              static tag: string;
              static { A.tag = "s"; }
              static #hidden = 3;
              static reveal() { return A.#hidden; }
            }
            const tag = (s: TemplateStringsArray, ...v: number[]) => s.raw.join("_") + v.join();
            function pick(x: number): string { switch (x) { case 1: return "a"; case 2: return "b"; default: return "z"; } }
            const holder: { f?: () => number; g?: { h?: number[] } } = { g: { h: [7, 8] } };
            const parts = [new A().n, A.tag + ":" + A.reveal(), pick(2), holder.f?.(), holder.g?.h?.join(), tag`a${1}b`, "ok"];
            parts.join("|")
            """));
    }

    [Fact]
    public void Plain_classes_stay_standard_ts_field_writes_are_only_enforced_for_entity_classes()
    {
        Assert.Equal("2", Run("class Counter { n = 1; } const c = new Counter(); c.n = 2; String(c.n)"));
        var r = new ReplEnvironment(new TypeUniverse(new OwnEveryClass())).CheckCell("class Counter { n = 1; } const c = new Counter(); c.n = 2;", cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(r.Success);
    }

    [Fact]
    public void Function_and_class_values_carry_their_symbols_jsdoc_and_links()
    {
        var (engine, env) = NewRepl();
        Run("""
            /** Adds two numbers. */
            function add(a: number, b: number): number { return a + b; }
            /**
             * A counter.
             * @topic CounterDoc
             */
            class Counter {
              /** Current count. */
              count = 0;
              /** Bumps it. */
              inc(by: number): void { this.count += by; }
            }
            """, (engine, env));
        var global = engine.MainRealm.Global;
        Assert.True(JsRealm.TryGetHostData(engine.MainRealm.Get(global, "add"), out var data));
        var sig = Assert.IsType<RecursiveAI.OneEcma.TypeScript.Types.SignatureSymbol>(data);
        Assert.Equal("Adds two numbers.", sig.Doc.Summary);
        Assert.Equal("number", sig.ReturnType.ToString());
        Assert.Equal(["a", "b"], sig.Parameters.Select(p => p.Name));

        var counter = engine.MainRealm.Get(global, "Counter");
        Assert.True(JsRealm.TryGetHostData(counter, out var cdata));
        var type = Assert.IsType<RecursiveAI.OneEcma.TypeScript.Types.TypeSymbol>(cdata);
        Assert.Equal("A counter.", type.Doc.Summary);
        Assert.Contains(type.Doc.Links, c => c.Name == "CounterDoc");
        Assert.True(JsRealm.TryGetClassMembers(counter, out var members));
        Assert.Contains(members, m => m.Name == "count" && m.Kind == ClassMemberInfoKind.Field && m.HostData is RecursiveAI.OneEcma.TypeScript.Types.MemberSymbol { Doc.Summary: "Current count." });
        Assert.Contains(members, m => m.Name == "inc" && m.HostData is RecursiveAI.OneEcma.TypeScript.Types.SignatureSymbol { Doc.Summary: "Bumps it." });
    }

    [Fact]
    public void Transient_and_concept_decorators_are_metadata_not_runtime_calls()
    {
        var (engine, env) = NewRepl();
        // neither `transient` nor `topic` exists as a runtime global: a call would be a ReferenceError
        Assert.Equal("1", Run("""
            class U { @transient cache = new Map<string, number>(); @topic(Doc) @transient x = 1; }
            declare const Doc: unknown;
            String(new U().x)
            """, (engine, env)));
        engine.MainRealm.Get(engine.MainRealm.Global, "U");
        Assert.True(JsRealm.TryGetClassMembers(engine.MainRealm.Get(engine.MainRealm.Global, "U"), out var members));
        Assert.Contains(members, m => m.Name == "cache" && m.HostData is RecursiveAI.OneEcma.TypeScript.Types.MemberSymbol { Doc.IsTransient: true });
    }

    [Fact]
    public void Runtime_errors_report_the_ts_line()
    {
        var (engine, env) = NewRepl();
        var cell = env.CheckCell("const a = 1;\nconst b = 2;\n\nfunction boom(): never {\n  throw new Error('bad');\n}\nboom();", cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(cell.Success);
        var lowered = TsLowering.LowerCell(cell, new LoweringOptions { EnforceAccess = false });
        var p = engine.EvaluateCell(lowered.Program, lowered.Source, TestContext.Current.CancellationToken);
        var promise = engine.MainRealm.AsPromise(p)!;
        Assert.Equal(JsPromiseState.Rejected, promise.State);
        Assert.True(JsRealm.TryGetErrorPosition(promise.Result, out var frame));
        Assert.Equal(5, frame.Position.Line);
    }

    [Fact]
    public void Without_being_asked_lowering_enforces_no_access_at_run_time()
    {
        var (engine, env) = NewRepl();
        var cell = env.CheckCell("class Vault { private secret = 7; } const a: any = new Vault(); a.secret", cancellationToken: TestContext.Current.CancellationToken);
        var lowered = TsLowering.LowerCell(cell, new LoweringOptions { EnforceAccess = false });
        var promise = engine.EvaluateCell(lowered.Program, lowered.Source, TestContext.Current.CancellationToken);
        Assert.Equal("7", engine.Await(promise, TestContext.Current.CancellationToken).ToString());
    }

    [Fact]
    public void Ts_private_is_enforced_at_run_time_for_values_typed_any()
    {
        var (engine, env) = NewRepl();
        Run("class Vault { private secret = 7; protected guarded = 8; peek() { return this.secret; } same(o: Vault) { return o.secret; } }", (engine, env));
        Assert.Equal("7|7", Run("const v = new Vault(); [v.peek(), v.same(new Vault())].join('|')", (engine, env)));
        var ex = Assert.Throws<JsException>(() => Run("const a: any = new Vault(); a.secret", (engine, env)));
        Assert.Contains("'secret' is private", ex.Message);
        var ex2 = Assert.Throws<JsException>(() => Run("const b: any = new Vault(); b['guarded']", (engine, env)));
        Assert.Contains("'guarded' is protected", ex2.Message);
        Assert.Equal("true", Run("const c: any = new Vault(); String(c.peek() === 7)", (engine, env)));
    }

    [Fact]
    public void A_cell_that_fails_to_typecheck_is_never_lowered_or_run()
    {
        var (engine, env) = NewRepl();
        var cell = env.CheckCell("globalThis.touched = 1;\nconst n: number = 'x';", cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(cell.Success);
        Assert.Throws<InvalidOperationException>(() => TsLowering.LowerCell(cell, new LoweringOptions { EnforceAccess = false }));
        Assert.True(engine.MainRealm.Get(engine.MainRealm.Global, "touched").IsUndefined);
    }

    [Fact]
    public void Modules_lower_import_each_other_and_load_through_the_in_memory_host()
    {
        var files = new Dictionary<string, string>
        {
            ["lib/math.ts"] = "export const PI2 = 6; export function sq(n: number): number { return n * n; } export default class Acc { total = 0; add(n: number) { this.total += n; return this; } }",
            ["lib/use.ts"] = "import Acc, { sq, PI2 } from './math'; import type { } from './math'; export const out = new Acc().add(sq(3)).add(PI2).total;",
        };
        var host = new RecursiveAI.OneEcma.TypeScript.Checking.InMemoryModuleSources(files);
        var result = ProgramChecker.Check(C.Universe, host, files.Keys, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        var es = new RecursiveAI.OneEcma.InMemoryModuleHost();
        foreach (var (path, module) in result.Modules)
        {
            var l = TsLowering.LowerModule(module, new LoweringOptions { EnforceAccess = false, Modules = host });
            es.Add(path, l.Program, l.Source);
        }

        var engine = new ScriptEngine(new ScriptEngineOptions { Host = es, ThrowOnUnhandledRejection = false, ExplainErrors = false });
        LoweringRuntime.Install(engine.MainRealm);
        var cell = C.Repl(host: host).CheckCell("import { out } from './lib/use'; out", cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(cell.Success, string.Join("\n", cell.Diagnostics));
        var lowered = TsLowering.LowerCell(cell, new LoweringOptions { EnforceAccess = false, Modules = host });
        var v = engine.Await(engine.EvaluateCell(lowered.Program, lowered.Source, TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
        Assert.Equal("15", v.ToString());
    }

    private sealed class OwnEveryClass : TypeScriptExtension
    {
        public override bool HasOwnedFields(Types.TypeSymbol cls) => true;
    }
}
