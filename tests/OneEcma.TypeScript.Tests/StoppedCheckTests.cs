using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Lowering;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>A check that ends early has not checked what it did not get to, and none of that may pass as checked.</summary>
public sealed class StoppedCheckTests
{
    private const string Digits = "type D = '0'|'1'|'2'|'3'|'4'|'5'|'6'|'7'|'8'|'9';\ntype K = `${D}${D}${D}${D}`;\n";
    private const string Secret = "export class C { private secret = 's3cret'; }\nexport function peek(o: any): string { return o.secret; }\n";
    private const string Peek = "import { C, peek } from './b';\nlet r: string; try { r = peek(new C()); } catch (e) { r = 'refused'; }\n(globalThis as any).out = r;\n";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Heavy() => Digits + string.Concat(Enumerable.Range(0, 20).Select(i => $"declare const p{i}: `p{i}-${{K}}`;\n"));

    private static TypeScriptRunner Runner(Dictionary<string, string> files, long? limit, bool enforce = true) => new(new TypeScriptRunnerOptions
    {
        Universe = limit is { } l ? new TypeUniverse { CheckSizeLimit = l } : new TypeUniverse(),
        EnforceAccess = enforce,
        Modules = new InMemoryModuleSources(files),
    });

    private static async Task<string> Out(TypeScriptRunner runner)
    {
        await runner.RunModuleAsync("a.ts", Ct);
        return runner.Engine.Evaluate("String(globalThis.out)", cancellationToken: Ct).AsString;
    }

    [Fact]
    public async Task A_run_whose_check_stops_does_not_run()
    {
        var files = new Dictionary<string, string> { ["a.ts"] = Peek + Heavy(), ["b.ts"] = Secret };
        Assert.Equal("refused", await Out(Runner(files, limit: null)));

        var runner = Runner(files, limit: 3_000_000);
        var error = await Assert.ThrowsAsync<TypeScriptException>(() => runner.RunModuleAsync("a.ts", Ct));
        Assert.Contains(error.Diagnostics, d => d.Code == "TS2589");
        Assert.Equal("undefined", runner.Engine.Evaluate("String(globalThis.out)", cancellationToken: Ct).AsString);
    }

    [Fact]
    public async Task A_comment_directive_does_not_take_the_stop_away()
    {
        var heavy = Heavy().Replace("declare const", "// @ts-ignore\ndeclare const", StringComparison.Ordinal);
        var files = new Dictionary<string, string> { ["a.ts"] = Peek + heavy, ["b.ts"] = Secret };
        await Assert.ThrowsAsync<TypeScriptException>(() => Runner(files, limit: 3_000_000).RunModuleAsync("a.ts", Ct));
    }

    [Fact]
    public async Task A_syntax_error_in_a_module_not_reached_is_reported_as_one()
    {
        var files = new Dictionary<string, string> { ["a.ts"] = "import './s';\n" + Heavy(), ["s.ts"] = "let let = ;\n" };
        var error = await Assert.ThrowsAsync<TypeScriptException>(() => Runner(files, limit: 3_000_000).RunModuleAsync("a.ts", Ct));
        Assert.Contains(error.Diagnostics, d => d.Source.Name == "s.ts" && d.Kind == "SyntaxError");
    }

    [Fact]
    public void A_module_not_reached_is_not_a_success_and_is_never_lowered()
    {
        var files = new Dictionary<string, string> { ["a.ts"] = "import { n } from './b';\n" + Heavy(), ["b.ts"] = "export const n: number = 'not a number';\n" };
        var result = ProgramChecker.Check(new TypeUniverse { CheckSizeLimit = 3_000_000 }, new InMemoryModuleSources(files), ["a.ts"], cancellationToken: Ct);
        Assert.False(result.Success);
        Assert.All(result.Modules.Values, m => Assert.False(m.Success));
        foreach (var module in result.Modules.Values)
        {
            foreach (bool allow in new[] { false, true })
            {
                Assert.Throws<InvalidOperationException>(() => TsLowering.LowerModule(module, new LoweringOptions { EnforceAccess = false, AllowTypeErrors = allow }));
            }
        }
    }

    [Fact]
    public void A_cell_whose_check_stops_is_not_lowered()
    {
        var cell = new ReplEnvironment(new TypeUniverse { CheckSizeLimit = 3_000_000 }).CheckCell(Heavy(), "a.ts", Ct);
        Assert.False(cell.Success);
        Assert.Throws<InvalidOperationException>(() => TsLowering.LowerCell(cell, new LoweringOptions { EnforceAccess = false, AllowTypeErrors = true }));
    }

    // the older count of types ends a module's check too; type errors need not stop a run, but access rules rest on the check
    [Fact]
    public async Task A_module_whose_check_ended_early_does_not_run_without_the_access_rules_asked_for()
    {
        const string Endless = "type Grow<T> = T extends unknown ? Grow<T[]> : never;\ndeclare const g: Grow<string>;\n";
        var files = new Dictionary<string, string> { ["a.ts"] = "import { C, peek } from './b';\n(globalThis as any).out = peek(new C());\n", ["b.ts"] = Endless + Secret };
        var error = await Assert.ThrowsAsync<JsException>(() => Runner(files, limit: null).RunModuleAsync("a.ts", Ct));
        Assert.Contains("SyntaxError", error.Message, StringComparison.Ordinal);
        Assert.Equal("s3cret", await Out(Runner(files, limit: null, enforce: false)));
    }

    [Fact]
    public void A_module_kept_from_an_earlier_cell_allows_for_its_source()
    {
        var module = "export type Make<P extends string> = `${P}-${'0'|'1'|'2'|'3'|'4'|'5'|'6'|'7'|'8'|'9'}${'0'|'1'|'2'|'3'|'4'|'5'|'6'|'7'|'8'|'9'}${'0'|'1'|'2'|'3'|'4'|'5'|'6'|'7'|'8'|'9'}${'0'|'1'|'2'|'3'|'4'|'5'|'6'|'7'|'8'|'9'}`;\nexport const one = 1;\n/*" + new string('x', 20_000) + "*/\n";
        var sources = new InMemoryModuleSources(new Dictionary<string, string> { ["m.ts"] = module });
        var cell = "import { Make } from './m';\n" + string.Concat(Enumerable.Range(0, 4).Select(i => $"declare const q{i}: Make<'q{i}'>;\n"));
        foreach (long limit in new long[] { 6_000_000, 10_000_000, 15_000_000, 20_000_000, 25_000_000 })
        {
            var fresh = new ReplEnvironment(new TypeUniverse { CheckSizeLimit = limit }, sources).CheckCell(cell, "c.ts", Ct);
            var warm = new ReplEnvironment(new TypeUniverse { CheckSizeLimit = limit }, sources);
            var first = warm.CheckCell("import { one } from './m';\none;", "w.ts", Ct);
            if (first.Success)
            {
                warm.Commit(first);
            }

            Assert.True(!fresh.Success || warm.CheckCell(cell, "c.ts", Ct).Success, $"refused only by the warm one at {limit}");
        }
    }
}
