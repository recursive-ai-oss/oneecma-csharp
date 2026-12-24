using System.Collections.Immutable;
using RecursiveAI.OneEcma.Text;
using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Lowering;
using EngineModules = RecursiveAI.OneEcma.InMemoryModuleHost;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>
/// A host that grants different capabilities to different modules, over lowered cells and modules on one long-lived engine. It knows a party by the
/// <see cref="SourceText"/> instance it handed to the engine, never by name.
/// </summary>
public sealed class JobContextTreeTests
{
    // The loop makes `run` hot enough to be compiled before it waits.
    private const string Broad = """
        declare function power(label: string): void;
        export async function run(label: string) { for (let i = 0; i < 12_000; i++) { } await 0; power(label); }
        export async function twice(label: string) { try { await Promise.reject(new Error('x')); } catch { power(label); } await run(label); }
        export class Tool { async use(label: string) { for await (const x of [label]) { power(x); } } }
        export function give(f: (p: (label: string) => void) => void) { f(label => power(label)); }
        """;

    private sealed class World
    {
        private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
        private readonly Dictionary<SourceText, string> _owners = new(ReferenceEqualityComparer.Instance);
        private readonly Checking.InMemoryModuleSources _checkHost;
        private readonly ReplEnvironment _repl;
        private readonly ScriptEngine _engine;
        internal readonly List<string> Used = [];

        internal World(string narrow)
        {
            var files = new Dictionary<string, string> { ["b.ts"] = Broad, ["n.ts"] = narrow };
            _checkHost = new Checking.InMemoryModuleSources(files);
            CheckResultOk(ProgramChecker.Check(C.Universe, _checkHost, files.Keys, cancellationToken: Ct), out var modules);
            _engine = new ScriptEngine(new ScriptEngineOptions
            {
                Host = modules,
                ThrowOnUnhandledRejection = false,
                ExplainErrors = false,
                CaptureJobContext = r => Parties(r.Engine),
            });
            LoweringRuntime.Install(_engine.MainRealm);
            _engine.DefineGlobalFunction("power", 1, (_, _) =>
            {
                Used.Add(string.Join(",", Parties(_engine).Order(StringComparer.Ordinal)));
                return default;
            });
            _repl = C.Repl(host: _checkHost);
            _repl.DeclareHost("declare function power(label: string): void;");
        }

        private void CheckResultOk(ProgramResult result, out EngineModules modules)
        {
            Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            modules = new EngineModules();
            foreach (var (path, module) in result.Modules)
            {
                var lowered = TsLowering.LowerModule(module, new LoweringOptions { EnforceAccess = false, Modules = _checkHost });
                _owners.Add(lowered.Source, path[..1]);
                modules.Add(path, lowered.Program, lowered.Source);
            }
        }

        private ImmutableHashSet<string> Parties(ScriptEngine e) =>
            ((e.JobContext as ImmutableHashSet<string>) ?? []).Union(e.CaptureStack(int.MaxValue).Frames
                .Where(f => !f.IsHost && !f.IsNative)
                .Select(f => _owners.GetValueOrDefault(f.Source, "unknown source " + f.Source.Name)));

        // Every cell has the same file name, so only the instance tells them apart.
        internal JsValue Cell(string owner, string source)
        {
            var cell = _repl.CheckCell(source, "cell.ts", Ct);
            Assert.True(cell.Success, string.Join("\n", cell.Diagnostics));
            var lowered = TsLowering.LowerCell(cell, new LoweringOptions { EnforceAccess = false, Modules = _checkHost });
            _owners.Add(lowered.Source, owner);
            JsValue promise = _engine.EvaluateCell(lowered.Program, lowered.Source, Ct);
            _repl.Commit(cell);
            Assert.Null(_engine.JobContext);
            return promise;
        }
    }

    public static TheoryData<string> NarrowBodies =>
    [
        "run('x');",
        "twice('x');",
        "new Tool().use('x');",
        "give(p => { Promise.resolve('x').then(p); });",
        "give(async p => { await 0; p('x'); });",
        "Promise.resolve('x').then(run);",
        "(async () => { await 0; run('x'); })();",
        "import('./b').then(m => { m.run('x'); });",
    ];

    [Theory]
    [MemberData(nameof(NarrowBodies))]
    public void A_narrow_module_stays_in_the_context_after_the_broad_module_awaits(string body)
    {
        var w = new World("import { run, twice, Tool, give } from './b';\nexport function go() { " + body + " }");
        w.Cell("1", "import { go } from './n'; go();");
        Assert.NotEmpty(w.Used);
        Assert.All(w.Used, parties => Assert.Equal("1,b,n", parties));
    }

    [Theory]
    [MemberData(nameof(NarrowBodies))]
    public void A_cell_that_waits_goes_on_under_its_own_context_after_later_cells(string body)
    {
        var w = new World("import { run, twice, Tool, give } from './b';\nexport function go() { " + body + " }");
        w.Cell("1", "let open = () => {}; const gate = new Promise<void>(r => { open = () => r(undefined); });");
        w.Cell("2", "import { go } from './n'; await gate; go();");
        w.Cell("3", "power('own'); await 0; power('own');");
        Assert.Equal(["3", "3"], w.Used);
        w.Used.Clear();
        w.Cell("4", "open();");
        Assert.NotEmpty(w.Used);
        Assert.All(w.Used, parties => Assert.Equal("2,b,n", parties));
        w.Used.Clear();
        w.Cell("5", "await 0; power('own');");
        Assert.Equal(["5"], w.Used);
    }
}
