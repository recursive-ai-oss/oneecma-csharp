using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Lowering;
using Report = RecursiveAI.OneEcma.Diagnostics.Diagnostic;
using ReportSeverity = RecursiveAI.OneEcma.Diagnostics.Severity;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary><see cref="TypeScriptRunner"/>: scripts, bodies and module graphs, what stops a run and what reports say.</summary>
public class RunnerTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static TypeScriptRunner Runner(Dictionary<string, string>? files = null, TypeCheckMode types = TypeCheckMode.Report,
        bool enforce = false, List<Report>? warnings = null) => new(new TypeScriptRunnerOptions
        {
            TypeCheck = types,
            EnforceAccess = enforce,
            Modules = files is null ? null : new Checking.InMemoryModuleHost(files),
            OnDiagnostics = d => warnings?.AddRange(d),
        });

    private static string Export(TypeScriptRunner runner, TypeScriptResult result, string name) =>
        runner.Engine.ToDisplayString(runner.Engine.GetProperty(result.Value.AsObject!, name));

    [Fact]
    public void Scripts_share_declarations_and_a_script_of_declarations_has_no_value()
    {
        var runner = Runner();
        Assert.True(runner.RunScript("const q: number = 2\nfunction h(a: number) { return a * q }", cancellationToken: Token).Value.IsUndefined);
        var result = runner.RunScript("await Promise.resolve(h(21))", cancellationToken: Token);
        Assert.Equal("42", result.Value.ToString());
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void A_body_returns_its_value_and_keeps_its_declarations_to_itself()
    {
        var runner = Runner();
        Assert.Equal("3", runner.RunAsyncBody("const a: number = await Promise.resolve(3);\nreturn a;", cancellationToken: Token).Value.ToString());
        Assert.Equal("undefined", runner.RunScript("typeof a", cancellationToken: Token).Value.ToString());
    }

    [Theory]
    [InlineData(TypeCheckMode.Report)]
    [InlineData(TypeCheckMode.Skip)]
    public void Modules_of_both_languages_import_each_other_by_every_usual_path(TypeCheckMode mode)
    {
        var runner = Runner(types: mode, files: new()
        {
            ["main.ts"] = """
                import { a } from "./a";
                import { b } from "./b.js";
                import { c } from "./c.ts";
                import { d } from "./dir";
                import { e } from "./e.js";
                import { typed } from "./f.js";
                export * from "./shapes";
                export { Point } from "./shapes";
                import { Point as Local } from "./shapes";
                export { Local };
                export const later: number = await Promise.resolve(1);
                export const all: string = [a, b, c, d, e, typed].join("");
                """,
            ["a.ts"] = "export const a: string = 'a';",
            ["b.ts"] = "export const b: string = 'b';",
            ["c.ts"] = "export const c: string = 'c';",
            ["dir/index.ts"] = "export const d: string = 'd';",
            ["e.js"] = "import { g } from './g.ts'; export const e = g;",
            ["g.ts"] = "export const g: string = 'e';",
            ["f.d.ts"] = "export declare const typed: string;",
            ["f.js"] = "export const typed = 'f';",
            ["shapes.ts"] = "export interface Point { x: number }\nexport const origin: Point = { x: 0 };",
        });
        var result = runner.RunModule("main.ts", Token);
        Assert.Empty(result.Diagnostics);
        Assert.Equal("abcdef", Export(runner, result, "all"));
        Assert.Contains("shapes.ts", result.Modules.Keys);
    }

    [Fact]
    public void A_file_without_imports_may_await_and_a_check_parses_the_javascript_it_reaches()
    {
        var runner = Runner(new() { ["alone.ts"] = "await Promise.resolve(1);", ["main.ts"] = "import './broken.js';", ["broken.js"] = "let = ;" });
        Assert.Empty(runner.RunModule("alone.ts", Token).Diagnostics);
        var check = runner.Check("main.ts", Token);
        Assert.Contains(check.Diagnostics, d => d.Source.Name == "broken.js" && d.Severity == ReportSeverity.Error);
    }

    [Fact]
    public void A_javascript_entry_checks_the_typescript_it_reaches()
    {
        var warnings = new List<Report>();
        var runner = Runner(new() { ["main.js"] = "import { n } from './n.ts'; export const out = n;", ["n.ts"] = "export const n: number = 'x';" }, warnings: warnings);
        Assert.Equal("x", Export(runner, runner.RunModule("main.js", Token), "out"));
        Assert.Equal("TS2322", Assert.Single(warnings).Code);
    }

    [Fact]
    public void A_type_error_in_an_imported_module_is_a_warning_and_the_program_runs()
    {
        var warnings = new List<Report>();
        var files = new Dictionary<string, string> { ["main.ts"] = "import { n } from './lib';\nexport const out = n;", ["lib.ts"] = "export const n: number = 'x';" };
        var runner = Runner(files, warnings: warnings);
        var result = runner.RunModule("main.ts", Token);
        Assert.Equal("x", Export(runner, result, "out"));
        Report warning = Assert.Single(warnings);
        Assert.Equal(ReportSeverity.Warning, warning.Severity);
        Assert.StartsWith("warning[TS2322]: Type '\"x\"' is not assignable to type 'number'.\n --> lib.ts:1:26\n", warning.ToString(), StringComparison.Ordinal);
        Assert.True(result.Success);

        var strict = Assert.Throws<TypeScriptException>(() => Runner(files, TypeCheckMode.Require).RunModule("main.ts", Token));
        Assert.Equal(ReportSeverity.Error, Assert.Single(strict.Diagnostics).Severity);

        var unchecked_ = new List<Report>();
        var skip = Runner(files, TypeCheckMode.Skip, warnings: unchecked_);
        Assert.Equal("x", Export(skip, skip.RunModule("main.ts", Token), "out"));
        Assert.Empty(unchecked_);

        var check = Runner(files).Check("main.ts", Token);
        Assert.False(check.Success);
    }

    [Theory]
    [InlineData(TypeCheckMode.Report)]
    [InlineData(TypeCheckMode.Skip)]
    public void Source_that_does_not_parse_or_cannot_be_lowered_never_runs(TypeCheckMode mode)
    {
        foreach (string broken in new[] { "export let x = ;", "namespace N { export const a = 1 }\nexport {}" })
        {
            var runner = Runner(new() { ["main.ts"] = "import './lib';\nprint('ran');", ["lib.ts"] = broken }, mode);
            var thrown = Assert.Throws<TypeScriptException>(() => runner.RunModule("main.ts", Token));
            Assert.Contains(thrown.Diagnostics, d => d.Severity == ReportSeverity.Error && d.Kind == "SyntaxError" && d.Source.Name == "lib.ts");
            Assert.Throws<TypeScriptException>(() => runner.RunScript(broken, cancellationToken: Token));
        }
    }

    [Fact]
    public void A_dynamic_import_in_require_mode_refuses_unchecked_code()
    {
        var runner = Runner(new() { ["main.ts"] = "const name: string = './lib';\nexport const out = await import(name).then(() => 'ran', (e: Error) => e.message);", ["lib.ts"] = "export const n: number = 'x';" }, TypeCheckMode.Require);
        Assert.Contains("lib.ts:1:26", Export(runner, runner.RunModule("main.ts", Token), "out"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_runtime_error_in_an_imported_module_points_into_the_typescript_and_cites_the_type()
    {
        var runner = Runner(new()
        {
            ["main.ts"] = "import { total } from './lib';\ntotal();",
            ["lib.ts"] = "interface Order { items: number[] }\nexport function total(): number {\n  const order = JSON.parse('{}') as Order;\n  return order.items.length;\n}",
        });
        var thrown = Assert.Throws<JsException>(() => runner.RunModule("main.ts", Token));
        string report = thrown.Report!.ToString();
        Assert.StartsWith("error[TypeError]: Cannot read properties of undefined (reading 'length')\n --> lib.ts:4:", report, StringComparison.Ordinal);
        Assert.Contains("`order.items` is undefined", report, StringComparison.Ordinal);
        Assert.Contains("= note: `order` is declared as `Order`", report, StringComparison.Ordinal);
    }

    [Fact]
    public void A_runtime_error_on_a_line_with_a_type_error_cites_it()
    {
        var thrown = Assert.Throws<JsException>(() => Runner().RunScript("const u = { name: 'q' };\nu.nme.length", cancellationToken: Token));
        Assert.Contains("= note: the type checker reported TS2551 on this line:", thrown.Report!.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, "1")]
    [InlineData(true, "TypeError")]
    public void Access_modifiers_hold_at_run_time_only_on_request(bool enforce, string expected)
    {
        var runner = Runner(enforce: enforce);
        const string source = "class A { private n = 1 }\nlet out: string;\ntry { out = String((new A() as any).n) } catch (e) { out = (e as Error).name }\nout";
        Assert.Equal(expected, runner.RunScript(source, cancellationToken: Token).Value.ToString());
    }

    [Fact]
    public void Types_are_readable_from_what_ran()
    {
        var runner = Runner();
        var result = runner.RunScript("class Point { x = 1 }\nPoint", cancellationToken: Token);
        Assert.True(JsRealm.TryGetClassMembers(result.Value, out var members));
        Assert.Contains(members, m => m.Name == "x");
        Assert.Contains(result.Declarations, d => d.Name == "Point");
    }

    public static IEnumerable<object[]> Programs() => new[] { "bank", "inventory", "mixed", "pipeline", "shapes" }.Select(p => new object[] { p });

    /// <summary>The expected output is what Node prints for the same files.</summary>
    [Theory]
    [MemberData(nameof(Programs))]
    public void Sample_programs_print_what_Node_prints(string program)
    {
        string dir = T.CorpusPath("programs", program);
        var files = Directory.EnumerateFiles(dir).ToDictionary(f => Path.GetFileName(f), File.ReadAllText);
        foreach (TypeCheckMode mode in new[] { TypeCheckMode.Report, TypeCheckMode.Skip })
        {
            var output = new System.Text.StringBuilder();
            var runner = Runner(files, mode);
            runner.Engine.DefineGlobalFunction("print", 1, (_, args) =>
            {
                var parts = new string[args.Length];
                for (int i = 0; i < args.Length; i++)
                {
                    parts[i] = runner.Engine.ToDisplayString(args[i]);
                }

                output.Append(string.Join(' ', parts)).Append('\n');
                return JsValue.Undefined;
            });
            runner.Engine.Evaluate("globalThis.console = { log: print };", cancellationToken: Token);
            runner.RunModule("main.ts", Token);
            Assert.Equal(File.ReadAllText(T.CorpusPath("programs", program + ".out")).ReplaceLineEndings("\n"), output.ToString());
        }
    }
}
