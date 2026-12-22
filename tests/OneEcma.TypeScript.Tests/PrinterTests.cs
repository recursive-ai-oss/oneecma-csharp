using RecursiveAI.OneEcma;
using RecursiveAI.OneEcma.Syntax;
using RecursiveAI.OneEcma.TypeScript.BrowserBundle;
using RecursiveAI.OneEcma.TypeScript.Syntax;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

public class PrinterTests
{
    private static string PrintTs(string src)
    {
        var f = T.Ok(src);
        return BrowserJsPrinter.Print(f);
    }

    public static IEnumerable<object[]> CorpusFiles() =>
        Directory.GetFiles(T.CorpusPath(), "*.ts").Select(p => new object[] { Path.GetFileName(p) });

    public static IEnumerable<object[]> RunFiles() =>
        Directory.GetFiles(T.CorpusPath("run"), "*.ts").Select(p => new object[] { Path.GetFileName(p) });

    private static void AssertValidModule(string js, string name)
    {
        var r = JsParser.Parse(js, new ParseOptions { Goal = ParseGoal.Module, FileName = name });
        Assert.False(r.HasErrors, $"{name}: printer output is not valid JS:\n{string.Join("\n", r.Diagnostics)}\n----\n{js}");
    }

    [Theory]
    [MemberData(nameof(CorpusFiles))]
    public void Corpus_output_is_valid_javascript_module(string file)
    {
        var f = T.Ok(File.ReadAllText(T.CorpusPath(file)), file);
        string js = BrowserJsPrinter.Print(f);
        AssertValidModule(js, file);
    }

    [Theory]
    [MemberData(nameof(RunFiles))]
    public void Run_corpus_output_is_valid_and_prints_expected_result_under_OneEcma(string file)
    {
        string src = File.ReadAllText(T.CorpusPath("run", file));
        string expect = src.Split('\n')[0].Replace("// expect:", "", StringComparison.Ordinal).Trim();
        var f = T.Ok(src, file);
        string js = BrowserJsPrinter.Print(f);
        var parsed = JsParser.Parse(js, new ParseOptions { Goal = ParseGoal.Script, FileName = file }, TestContext.Current.CancellationToken);
        Assert.False(parsed.HasErrors, $"{file}:\n{string.Join("\n", parsed.Diagnostics)}\n----\n{js}");
        var engine = new ScriptEngine();
        var result = engine.Evaluate(js, file, TestContext.Current.CancellationToken);
        Assert.True(expect == result.ToString(), $"{file}: expected '{expect}' got '{result}'\n----\n{js}");
    }

    [Fact]
    public void Types_and_erasable_syntax_are_removed()
    {
        string js = PrintTs("""
            interface I { a: number }
            type T = string;
            declare const d: number;
            declare function df(): void;
            function over(a: string): void;
            function over(a: any) { return a as string satisfies string; }
            class C<T> extends B<T> implements I {
              private readonly x: number = 1;
              y?: string;
              z!: number;
              abstract m(): void;
              m2(a?: number): void {}
              [k: string]: any;
            }
            const v = <any>w!;
            let f = <T,>(x: T): T => x;
            """);
        Assert.DoesNotContain("interface", js);
        Assert.DoesNotContain("type T", js);
        Assert.DoesNotContain("declare", js);
        Assert.DoesNotContain("private", js);
        Assert.DoesNotContain("readonly", js);
        Assert.DoesNotContain("satisfies", js);
        Assert.DoesNotContain("implements", js);
        Assert.DoesNotContain(": number", js);
        Assert.DoesNotContain("<any>", js);
        Assert.Contains("class C extends B {", js);
        Assert.Contains("x = 1;", js);
        Assert.Contains("y;", js);
        Assert.Contains("z;", js);
        Assert.Contains("m2(a) {}", js);
        Assert.Contains("const v = w;", js);
        Assert.Contains("let f = (x) => x;", js);
        Assert.Equal(1, js.Split("function over").Length - 1);
        AssertValidModule(js, "erase");
    }

    [Fact]
    public void Type_only_imports_and_exports_are_dropped_and_unused_imports_elided()
    {
        string js = BrowserJsPrinter.Print(T.Ok(File.ReadAllText(T.CorpusPath("modules.ts")), "modules.ts"));
        Assert.DoesNotContain("./types", js);
        Assert.DoesNotContain("./only-types", js);
        Assert.DoesNotContain("TypeUsed", js);
        Assert.DoesNotContain("Inline", js);
        Assert.DoesNotContain("Hidden", js);
        Assert.DoesNotContain("A2", js);
        Assert.Contains("import { Used } from \"./mod\";", js);
        Assert.Contains("import Def from \"./def\";", js);
        Assert.Contains("import * as Ns from \"./ns\";", js);
        Assert.Contains("import \"./side-effect\";", js);
        Assert.Contains("export { v as w };", js);
        Assert.Contains("export * from \"./re\";", js);
        Assert.Contains("export default class extends Used {", js);
    }

    [Fact]
    public void Enums_lower_to_the_iife_pattern_with_reverse_mapping_for_numbers_only()
    {
        string js = PrintTs("export enum E { A, B = 5, C, S = 'x', D = 'ab'.length }");
        Assert.Contains("export var E;", js);
        Assert.Contains("E[E[\"A\"] = 0] = \"A\";", js);
        Assert.Contains("E[E[\"B\"] = 5] = \"B\";", js);
        Assert.Contains("E[E[\"C\"] = 6] = \"C\";", js);
        Assert.Contains("E[\"S\"] = \"x\";", js);
        Assert.Contains("E[E[\"D\"] = 'ab'.length] = \"D\";", js);
        Assert.Contains("})(E || (E = {}));", js);
        AssertValidModule(js, "enum");
    }

    [Fact]
    public void Parameter_properties_are_assigned_after_super()
    {
        string js = PrintTs("class A extends B { constructor(private x: number, public y = 2, z: number) { super(x); log(); } }");
        int sup = js.IndexOf("super(x);", StringComparison.Ordinal);
        int ax = js.IndexOf("this.x = x;", StringComparison.Ordinal);
        int ay = js.IndexOf("this.y = y;", StringComparison.Ordinal);
        int log = js.IndexOf("log();", StringComparison.Ordinal);
        Assert.True(sup >= 0 && sup < ax && ax < ay && ay < log, js);
        Assert.DoesNotContain("this.z", js);
        Assert.Contains("constructor(x, y = 2, z)", js);
    }

    [Fact]
    public void Decorated_classes_use_the_inline_shim_only_when_needed()
    {
        string plain = PrintTs("class A { x = 1; }");
        Assert.DoesNotContain("__tsDecorate", plain);
        string deco = PrintTs("@topic(Doc) class A { @transient x = 1; }");
        Assert.StartsWith("const __tsFields", deco);
        Assert.Contains("let A = __tsDecorate(class A {", deco);
        Assert.Contains("class: [topic(Doc)]", deco);
        Assert.Contains("[\"field\", \"x\", false, false, [transient]]", deco);
        AssertValidModule(deco, "deco");
    }

    [Fact]
    public void Decorator_expressions_may_name_private_members()
    {
        string js = PrintTs("class A { #r = 1; @guard<A>((a) => a.#r) m() {} }");
        AssertValidModule(js, "private-in-decorator");
        Assert.Contains("static { __tsPending.set(this,", js);
    }

    [Fact]
    public void Statements_that_would_start_with_a_brace_after_erasure_stay_parenthesised()
    {
        string js = PrintTs("({}) as any;\n(function () {})!();\nconst f = () => <any>{ a: 1 };");
        AssertValidModule(js, "brace");
        Assert.Contains("=> ({ a: 1 })", js);
    }

    [Fact]
    public void Printer_is_deterministic()
    {
        var f = T.Ok(File.ReadAllText(T.CorpusPath("entity-basic.ts")));
        Assert.Equal(BrowserJsPrinter.Print(f), BrowserJsPrinter.Print(f));
    }

    [Fact]
    public void The_printer_is_the_only_js_text_emitter()
    {
        // Running code never goes through JavaScript text: the only public type that produces JS lives in the BrowserBundle namespace.
        var types = typeof(Parser).Assembly.GetExportedTypes().Where(t => t.Namespace == "RecursiveAI.OneEcma.TypeScript.BrowserBundle").ToList();
        Assert.Single(types);
        Assert.Equal("BrowserJsPrinter", types[0].Name);
    }
}
