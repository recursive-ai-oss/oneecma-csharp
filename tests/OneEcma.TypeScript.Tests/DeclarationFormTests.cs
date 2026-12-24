using RecursiveAI.OneEcma;
using RecursiveAI.OneEcma.TypeScript.BrowserBundle;
using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Lowering;
using RecursiveAI.OneEcma.TypeScript.Syntax;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>Namespaces, module blocks, global augmentation, import aliases, <c>export =</c> and <c>using</c>.</summary>
public class DeclarationFormTests
{
    private static string Run(string src)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { ThrowOnUnhandledRejection = false, ExplainErrors = false });
        LoweringRuntime.Install(engine.MainRealm);
        var cell = C.Cell(src);
        Assert.True(cell.Success, "typecheck failed:\n" + string.Join("\n", cell.Diagnostics) + "\n" + src);
        var lowered = TsLowering.LowerCell(cell, new LoweringOptions { EnforceAccess = false });
        return engine.Await(engine.EvaluateCell(lowered.Program, lowered.Source, TestContext.Current.CancellationToken)).ToString();
    }

    /// <summary>Checks, lowers and runs a module graph, returning what <c>main.ts</c> exports as <c>result</c>.</summary>
    private static string RunModules(Dictionary<string, string> files)
    {
        var checkHost = new Checking.InMemoryModuleSources(files);
        var checkedProgram = C.Program(files, "main.ts");
        Assert.True(checkedProgram.Success, "typecheck failed:\n" + string.Join("\n", checkedProgram.Diagnostics));
        var modules = new RecursiveAI.OneEcma.InMemoryModuleHost();
        foreach (var (path, module) in checkedProgram.Modules)
        {
            var lowered = TsLowering.LowerModule(module, new LoweringOptions { EnforceAccess = false, Modules = checkHost });
            modules.Add(path, lowered.Program, lowered.Source);
        }

        var engine = new ScriptEngine(new ScriptEngineOptions { Host = modules, ThrowOnUnhandledRejection = false, ExplainErrors = false });
        LoweringRuntime.Install(engine.MainRealm);
        var ns = engine.Await(engine.EvaluateAsyncBody("return (await import('main.ts')).result", "run.js", TestContext.Current.CancellationToken));
        return ns.ToString();
    }

    [Theory]
    [InlineData("namespace A { export const x = 1; export function f() { return x + 1; } } A.x + A.f()", "3")]
    [InlineData("namespace A { export let n = 0; export function bump() { n++; } } A.bump(); A.bump(); A.n", "2")]
    [InlineData("namespace A.B.C { export const d = 'deep'; } A.B.C.d", "deep")]
    [InlineData("namespace A { export const x = 1; } namespace A { export const y = x + 1; export class K { v = y; } } [A.x, A.y, new A.K().v].join()", "1,2,2")]
    [InlineData("namespace A { export namespace B { export const y = 2; } export const z = B.y; } A.z + A.B.y", "4")]
    [InlineData("function f() { return 1; } namespace f { export const two = 2; } f() + f.two", "3")]
    [InlineData("class K { static a = 1; } namespace K { export const b = 2; } K.a + K.b", "3")]
    [InlineData("enum E { A } namespace E { export function name(e: E) { return E[e]; } } E.name(E.A)", "A")]
    [InlineData("namespace A { export const A = 5; export const twice = A * 2; } A.twice", "10")]
    [InlineData("namespace A { export const { p, q: r } = { p: 1, q: 2 }; export const sum = p + r; export const o = { p }; } A.sum + A.o.p", "4")]
    [InlineData("namespace Types { export interface P { n: number } } const p: Types.P = { n: 1 }; p.n", "1")]
    [InlineData("namespace A { export enum E { X, Y } export const y = E.Y; } A.y + A.E.X", "1")]
    [InlineData("namespace A { export const x = 7; } import y = A.x; y", "7")]
    [InlineData("namespace E { export const n = 1; } enum E { A } E.n + E[0]", "1A")]
    [InlineData("namespace O { enum E { A } namespace E { export const n = 1; } export const v = E[E.A] + E.n; } O.v", "A1")]
    [InlineData("const x = 1; namespace A { const x = 2; export function f() { return x; } } A.f() + x", "3")]
    public void Namespaces_run(string src, string expected) => Assert.Equal(expected, Run(src));

    [Theory]
    [InlineData("namespace A { const hidden = 1; } A.hidden", "TS")]
    [InlineData("namespace A { export const x = 1; } A.x = 2;", "TS2540")]
    [InlineData("namespace A { export interface P { n: number } } const v = A;", "TS2708")]
    [InlineData("namespace A { export const x: number = 'no'; }", "TS2322")]
    [InlineData("namespace A { } let v: A.Missing;", "TS2694")]
    [InlineData("using r = 1;\n", "TS1156")]
    [InlineData("{ using r = 1; }", "TS2850")]
    public void Misuse_is_reported(string src, string code)
    {
        var errors = C.Errors(src);
        Assert.Contains(errors, e => e.Code.StartsWith(code, StringComparison.Ordinal));
    }

    [Fact]
    public void An_alias_a_cell_declares_is_there_for_the_next_cell()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { ThrowOnUnhandledRejection = false, ExplainErrors = false });
        LoweringRuntime.Install(engine.MainRealm);
        var repl = C.Repl();
        string Next(string source)
        {
            var cell = repl.CheckCell(source, cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(cell.Success, string.Join("\n", cell.Diagnostics));
            var lowered = TsLowering.LowerCell(cell, new LoweringOptions { EnforceAccess = false });
            var value = engine.Await(engine.EvaluateCell(lowered.Program, lowered.Source, TestContext.Current.CancellationToken));
            repl.Commit(cell);
            return value.ToString();
        }

        Next("namespace A { export const x = 7; } import y = A.x;");
        Assert.Equal("7", Next("y"));
    }

    [Fact]
    public void Declare_global_and_ambient_modules_add_names()
    {
        var result = C.Program(
            new()
            {
                ["main.ts"] = "import { y } from 'x'; import style from './a.css'; import z from 'z'; export const result: string = y + greeting + style.a + z + Math.round(1);",
                ["modules.d.ts"] = "declare module 'x' { export const y: string; }\ndeclare module '*.css';\ndeclare module 'z';",
                ["globals.d.ts"] = "export {};\ndeclare global { const greeting: string; }",
            },
            "modules.d.ts", "globals.d.ts", "main.ts");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
    }

    [Fact]
    public void A_global_declaration_file_is_seen_by_every_module()
    {
        var result = C.Program(
            new()
            {
                ["main.ts"] = "export const result: string = build.tag + (null as unknown as Env.Kind);",
                ["globals.d.ts"] = "declare const build: { tag: string };\ndeclare namespace Env { type Kind = 'a' | 'b'; }",
            },
            "globals.d.ts", "main.ts");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
    }

    [Fact]
    public void Export_assignment_is_the_default_export_and_the_required_value() => Assert.Equal("3|3|3|3", RunModules(new()
    {
        ["lib.ts"] = "function add(a: number, b: number) { return a + b; }\nnamespace add { export const zero = 0; }\nexport = add;",
        ["main.ts"] = """
            import viaRequire = require('./lib');
            import byDefault from './lib';
            import * as star from './lib';
            import { zero } from './lib';
            export const result: string = [viaRequire(1, 2), byDefault(1, 2), star(1, 2), 3 + zero].join('|');
            """,
    }));

    [Fact]
    public void Require_of_an_es_module_is_its_namespace_and_exported_namespaces_import() => Assert.Equal("5|5", RunModules(new()
    {
        ["lib.ts"] = "export namespace N { export const v = 5; export interface T { a: number } }",
        ["main.ts"] = "import lib = require('./lib');\nimport { N } from './lib';\nexport import V = N.v;\nexport const result: string = [lib.N.v, V].join('|');",
    }));

    [Fact]
    public void Export_as_namespace_names_the_module_globally()
    {
        var result = C.Program(
            new()
            {
                ["umd.d.ts"] = "export const v: number;\nexport as namespace Umd;",
                ["main.ts"] = "export const result: number = Umd.v;",
            },
            "umd.d.ts", "main.ts");
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
    }

    [Fact]
    public void Using_disposes_at_the_end_of_its_block() => Assert.Equal("a,body,close a,0,close 0,1,close 1,b,close b", Run("""
        const log: string[] = [];
        function res(name: string): Disposable { log.push(name); return { [Symbol.dispose]() { log.push('close ' + name); } }; }
        { using r = res('a'); log.push('body'); }
        for (using r of [res('0')]) { }
        for (let i = 1; i < 2; i++) { using r = res(String(i)); }
        async function f() { await using r = { async [Symbol.asyncDispose]() { log.push('close b'); } }; log.push('b'); }
        await f();
        log.join()
        """));

    [Theory]
    [InlineData("enum E { A = -1, B, C = -(2 + 3), D } [E.A, E.B, E.C, E.D, E[-1]].join()", "-1,0,-5,-4,A")]
    [InlineData("const enum E { A = 1 / 0, B = -1 / 0 } [E.A, E.B].join()", "Infinity,-Infinity")]
    [InlineData("enum E { A = `x`, B = `${'y'}z` } [E.A, E.B, Object.keys(E).length].join()", "x,yz,2")]
    [InlineData("let a: number | null = null; let b = 0; String((a ?? b) || 2) + String(a ?? (b || 3))", "23")]
    public void Lowering_of_enums_and_mixed_logical_operators(string src, string expected) => Assert.Equal(expected, Run(src));

    [Fact]
    public void A_host_can_still_refuse_what_the_front_end_now_supports()
    {
        const string source = "namespace A {}\ndeclare module 'm' {}\nexport {};\ndeclare global {}\nimport x = require('y');\nexport = x;\nexport as namespace Z;\nusing u = null;\n{ await using v = null; }";
        var refused = Parser.Parse("a.ts", source, new RefuseAll()).Diagnostics.Select(d => d.Code).ToList();
        Assert.Equal(
            ["Namespace", "ModuleBlock", "GlobalAugmentation", "ImportAlias", "ExportAssignment", "NamespaceExport", "UsingDeclaration", "AwaitUsingDeclaration"],
            refused);
    }

    private sealed class RefuseAll : TypeScriptExtension
    {
        public override ExtensionDiagnostic? RejectFeature(LanguageFeature feature, string construct, SourceSpan span) => new(feature.ToString(), construct);
    }

    [Theory]
    [InlineData("namespace A { export const x = 1; export function f() { return x; } }", "A.x = 1;", "return A.x;")]
    [InlineData("namespace A.B { export class C {} }", "A.B || (A.B = {})", "B.C = C;")]
    [InlineData("namespace N { export const v = 1; }\nimport w = N.v;\nexport = w;", "const w = N.v;", "export default w;")]
    public void The_printer_writes_namespaces_as_objects(string src, string first, string second)
    {
        string js = BrowserJsPrinter.Print(T.Ok(src));
        Assert.Contains(first, js);
        Assert.Contains(second, js);
    }

    [Theory]
    [InlineData("namespace A { ", "} ")]
    [InlineData("declare global { ", "} ")]
    public void Deep_nesting_ends_in_a_diagnostic(string open, string close)
    {
        string source = string.Concat(Enumerable.Repeat(open, 5000)) + string.Concat(Enumerable.Repeat(close, 5000));
        Assert.NotEmpty(Parser.Parse("a.ts", source).Diagnostics);
    }

    [Theory]
    [InlineData("if (1) namespace N { export const a = 1; }")]
    [InlineData("label: namespace N { export const a = 1; }")]
    [InlineData("switch (1) { case 1: namespace N { export const a = 1; } }")]
    [InlineData("function f() { while (1) namespace N {} }")]
    [InlineData("{ namespace N {} }")]
    public void A_misplaced_namespace_is_a_diagnostic(string source) => Assert.Contains(T.Parse(source).Diagnostics, d => d.Code == "TS1235");

    [Fact]
    public void A_long_dotted_name_and_alias_cycles_end()
    {
        Assert.NotEmpty(Parser.Parse("a.ts", "namespace a" + string.Concat(Enumerable.Repeat(".a", 100_000)) + " {}").Diagnostics);
        Assert.False(C.Cell("import a = b.x; import b = a.y; let v: a.T = a;").Success);
        Assert.False(C.Program(new() { ["a.ts"] = "import b = require('./b'); export = b;", ["b.ts"] = "import a = require('./a'); export = a;" }, "a.ts").Modules.Count == 0);
    }
}
