using System.Runtime.CompilerServices;
using RecursiveAI.OneEcma.Syntax;

namespace RecursiveAI.OneEcma.Tests;

/// <summary><see cref="ScriptEngine.ForgetModules"/>: what is loaded again, what keeps working, what is collected, and replay.</summary>
[Collection(nameof(ManagedMemorySensitive))] // one test here reads how much memory the whole process holds
public sealed class ForgetModulesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ScriptEngine Make(IJsHost host, ExecutionMode mode = ExecutionMode.Fast, int compileAfter = 0)
        => new(new ScriptEngineOptions { Host = host, Mode = mode, CompileThreshold = compileAfter });

    private static double Number(ScriptEngine engine, JsValue ns, string name)
        => engine.Call(engine.GetProperty(ns.AsObject!, name), default, default, Ct).AsNumber;

    // main imports a cycle (a, b), a module with a top-level await, and JSON; it has a class hierarchy, a tagged template and import().
    private static void AddGraph(InMemoryModuleHost host, int version)
    {
        host.Add("main.js", $$"""
            import { A, ring } from './a.js';
            import { late } from './late.js';
            class Sub extends A { get two() { return super.one * 2; } }
            const tag = s => s;
            export const big = new Array(20000).fill({{version}});
            export const kept = tag`version ${1}`;
            export function value() { const s = new Sub(); let n = 0; for (let i = 0; i < 20; i++) n = s.two + ring() + late; return n + (() => 0)(); }
            export const lazy = () => import('./lazy.js').then(m => m.v);
            await lazy();
            """);
        host.Add("a.js", $$"""
            import { b } from './b.js';
            export class A { get one() { return {{version}}; } }
            export function a() { return {{version}}; }
            export function ring() { return b(); }
            """);
        host.Add("b.js", "import { a } from './a.js'; export function b() { return a(); }");
        host.Add("late.js", $"await null; export const late = {version};");
        host.Add("lazy.js", $"export const v = {version};");
    }

    private static readonly string[] Graph = ["main.js", "a.js", "b.js", "late.js", "lazy.js"];

    // The page is not forgotten: its inline caches see every version's objects.
    private const string Page = "var touch = ns => { let n = 0; for (let i = 0; i < 5; i++) n = ns.value() + ns.big.length + ns.kept.length; return n; };";

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<WeakReference> LoadUseForget(ScriptEngine engine, InMemoryModuleHost host, int version)
    {
        AddGraph(host, version);
        JsValue ns = engine.EvaluateModule("main.js", Ct);
        JsValue touch = engine.GetProperty(engine.Global, "touch");
        Assert.Equal((version * 4) + 20000 + 2, engine.Call(touch, default, [ns], Ct).AsNumber);
        JsValue value = engine.GetProperty(ns.AsObject!, "value");
        List<WeakReference> old = [new(ns.Ref!), new(value.Ref!), new(engine.GetProperty(ns.AsObject!, "big").Ref!), new(engine.GetProperty(ns.AsObject!, "kept").Ref!)];
        Assert.Equal(Graph.Length, engine.ForgetModules(Graph));
        return old;
    }

    private static int Alive(List<WeakReference> made)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        return made.Count(m => m.IsAlive);
    }

    [Theory]
    [InlineData(ExecutionMode.Fast, 0)]
    [InlineData(ExecutionMode.Fast, 1)]
    [InlineData(ExecutionMode.Friendly, 0)]
    public void ForgottenVersionsAreCollected(ExecutionMode mode, int compileAfter)
    {
        var host = new InMemoryModuleHost();
        ScriptEngine engine = Make(host, mode, compileAfter);
        engine.Evaluate(Page, "page.js", Ct);
        var old = new List<WeakReference>();
        for (int i = 1; i <= 25; i++)
        {
            old.AddRange(LoadUseForget(engine, host, i));
        }

        Assert.Equal(0, Alive(old));
        GC.KeepAlive(engine);
    }

    [Fact]
    public void MemoryStaysLevelAsModulesAreReloaded()
    {
        var host = new InMemoryModuleHost();
        ScriptEngine engine = Make(host);
        engine.Evaluate(Page, "page.js", Ct);
        for (int i = 1; i <= 10; i++)
        {
            LoadUseForget(engine, host, i);
        }

        long before = GC.GetTotalMemory(forceFullCollection: true);
        var old = new List<WeakReference>();
        for (int i = 11; i <= 110; i++)
        {
            old.AddRange(LoadUseForget(engine, host, i));
        }

        Assert.Equal(0, Alive(old));

        // Each version holds an array of over 300 KB; the record log keeps about 1 KB of source per version. On macOS the collector can
        // count the arrays of about a hundred versions for a while after they are dead, so a figure that is too high is taken again a
        // few versions later: a leak would only have grown.
        long grown = GC.GetTotalMemory(forceFullCollection: true) - before;
        for (int i = 111; i <= 260 && grown >= 3_000_000; i++)
        {
            LoadUseForget(engine, host, i);
            grown = GC.GetTotalMemory(forceFullCollection: true) - before;
        }

        Assert.True(grown < 3_000_000, $"{grown} bytes more after 250 versions, {before} before");
        GC.KeepAlive(engine);
    }

    [Fact]
    public void TheLogDoesNotHoldEveryTreeForEver()
    {
        var log = new RecordLog(4000);
        var host = new InMemoryModuleHost();
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host, Log = log });
        for (int i = 0; i < 100 && log.IsReplayable; i++)
        {
            var text = new Text.SourceText(new string(' ', 500) + i, "t.js");
            host.Add("t.js", SyntaxFactory.Program([SyntaxFactory.ExpressionStatement(SyntaxFactory.NumberLiteral(i, new Text.Span(0, 1)), null, new Text.Span(0, 1))], true, new Text.Span(0, 1)), text);
            engine.EvaluateModule("t.js", Ct);
            engine.ForgetModules(["t.js"]);
        }

        Assert.False(log.IsReplayable);
        Assert.Contains("syntax trees", log.NotReplayableReason);
    }

    [Fact]
    public void OldValuesKeepWorkingAndTheNextImportLoadsAgain()
    {
        var host = new InMemoryModuleHost();
        ScriptEngine engine = Make(host);
        host.Add("lib.js", "export const v = 1; export function f() { return v; } export class C { m() { return v; } }");
        host.Add("user.js", "import { f } from './lib.js'; export const bound = () => f(); export const late = async () => (await import('./lib.js')).v;");
        host.Add("run.js", "export const late = async () => (await import('./other.js')).v;");
        host.Add("other.js", "export const v = 1;");
        JsValue lib = engine.EvaluateModule("lib.js", Ct);
        JsValue user = engine.EvaluateModule("user.js", Ct);
        JsValue run = engine.EvaluateModule("run.js", Ct);
        double Late(JsValue ns) => engine.Await(engine.Call(engine.GetProperty(ns.AsObject!, "late"), default, default, Ct), Ct).AsNumber;
        Assert.Equal(1, Late(run));

        host.Add("lib.js", "export const v = 2; export function f() { return v; }");
        host.Add("other.js", "export const v = 2;");
        Assert.Equal(1, Number(engine, engine.EvaluateModule("lib.js", Ct), "f"));
        Assert.Equal(2, engine.ForgetModules(["lib.js", "other.js", "lib.js", "unknown.js"]));
        Assert.Equal(0, engine.ForgetModules(["lib.js", "unknown.js"]));

        // import() asks again, in a module bound statically to the old one too; its static binding stays.
        Assert.Equal(2, Late(user));
        Assert.Equal(2, Late(run));
        Assert.Equal(1, Number(engine, user, "bound"));
        Assert.Equal(1, Number(engine, lib, "f"));
        Assert.Equal(2, Number(engine, engine.EvaluateModule("lib.js", Ct), "f"));
        Assert.Same(user.Ref!, engine.EvaluateModule("user.js", Ct).Ref!);

        // Forgetting the importer rebinds it.
        Assert.Equal(1, engine.ForgetModules(["user.js"]));
        Assert.Equal(2, Number(engine, engine.EvaluateModule("user.js", Ct), "bound"));
    }

    [Fact]
    public void AMemberOfACycleStaysBoundToTheOthers()
    {
        var host = new InMemoryModuleHost();
        ScriptEngine engine = Make(host);
        host.Add("a.js", "import { b } from './b.js'; export const v = () => 1; export const through = () => b();");
        host.Add("b.js", "import { v } from './a.js'; export const b = () => v();");
        engine.EvaluateModule("a.js", Ct);
        host.Add("a.js", "import { b } from './b.js'; export const v = () => 2; export const through = () => b();");

        Assert.Equal(1, engine.ForgetModules(["a.js"]));
        Assert.Equal(1, Number(engine, engine.EvaluateModule("a.js", Ct), "through"));
        Assert.Equal(2, engine.ForgetModules(["a.js", "b.js"]));
        Assert.Equal(2, Number(engine, engine.EvaluateModule("a.js", Ct), "through"));
    }

    [Fact]
    public void AFailedModuleCanBeRetried()
    {
        var host = new InMemoryModuleHost().Add("m.js", "throw new Error('first');");
        ScriptEngine engine = Make(host);
        Assert.Throws<JsException>(() => engine.EvaluateModule("m.js", Ct));
        host.Add("m.js", "export const v = () => 3;");
        Assert.Throws<JsException>(() => engine.EvaluateModule("m.js", Ct));
        engine.ForgetModules(["m.js"]);
        Assert.Equal(3, Number(engine, engine.EvaluateModule("m.js", Ct), "v"));
    }

    [Fact]
    public void AModuleCanBeForgottenWhileItRuns()
    {
        var host = new InMemoryModuleHost();
        ScriptEngine engine = Make(host);
        int forgotten = 0;
        engine.DefineGlobalFunction("forget", 0, (_, _) =>
        {
            // Once: the module loaded again runs this too.
            if (forgotten == 0)
            {
                forgotten = engine.ForgetModules(["m.js", "dep.js"]);
            }

            return default;
        });
        host.Add("dep.js", "export const d = 1;");
        host.Add("m.js", "import { d } from './dep.js'; forget(); export const v = () => d; export const again = import('./m.js');");
        JsValue ns = engine.EvaluateModule("m.js", Ct);
        Assert.Equal(1, Number(engine, ns, "v"));
        Assert.Equal(1, Number(engine, engine.Await(engine.GetProperty(ns.AsObject!, "again"), Ct), "v"));
        Assert.NotSame(ns.Ref!, engine.GetProperty(ns.AsObject!, "again").Ref!);
        Assert.Equal(2, forgotten);
    }

    [Fact]
    public void AModuleWaitingAtATopLevelAwaitCanBeForgotten()
    {
        var host = new InMemoryModuleHost();
        ScriptEngine engine = Make(host);
        engine.Evaluate("var release; var gate = new Promise(r => release = r);", "page.js", Ct);
        host.Add("tla.js", "await gate; export const v = () => 1;");
        host.Add("top.js", "import { v } from './tla.js'; export const w = () => v();");
        JsValue first = engine.ImportModule("top.js", Ct);
        Assert.Equal(2, engine.ForgetModules(["tla.js", "top.js"]));
        host.Add("tla.js", "export const v = () => 2;");
        JsValue second = engine.EvaluateModule("top.js", Ct);
        Assert.Equal(2, Number(engine, second, "w"));
        engine.Evaluate("release()", "page.js", Ct);
        Assert.Equal(1, Number(engine, engine.Await(first, Ct), "w"));
    }

    private sealed class LaterHost : DefaultHost
    {
        public List<ModuleLoadRequest> Loads { get; } = [];

        public override void HostLoadImportedModule(ModuleLoadRequest request) => Loads.Add(request);
    }

    [Fact]
    public void AModuleStillLoadingCanBeForgotten()
    {
        var host = new LaterHost();
        ScriptEngine engine = Make(host);
        JsValue first = engine.ImportModule("top.js", Ct);

        // Asked of the host and not answered: not a module yet.
        Assert.Equal(0, engine.ForgetModules(["top.js"]));
        host.Loads[0].Complete(new HostModule("top.js", "import { d } from 'dep'; export const v = () => d;"));
        engine.RunHostCompletions(Ct);

        // Parsed, waiting for its dependency.
        Assert.Equal(1, engine.ForgetModules(["top.js"]));
        host.Loads[1].Complete(new HostModule("dep", "export const d = 5;"));
        engine.RunHostCompletions(Ct);
        Assert.Equal(5, Number(engine, engine.Await(first, Ct), "v"));

        JsValue second = engine.ImportModule("top.js", Ct);
        host.Loads[2].Complete(new HostModule("top.js", "export const v = () => 6;"));
        engine.RunHostCompletions(Ct);
        Assert.Equal(6, Number(engine, engine.Await(second, Ct), "v"));
    }

    [Fact]
    public void ACallFromAnotherThreadDuringARunIsRefused()
    {
        var host = new InMemoryModuleHost().Add("m.js", "export const v = 1;");
        ScriptEngine engine = Make(host);
        engine.EvaluateModule("m.js", Ct);
        Exception? thrown = null;
        engine.DefineGlobalFunction("elsewhere", 0, (_, _) =>
        {
            var thread = new Thread(() => thrown = Record.Exception(() => engine.ForgetModules(["m.js"])));
            thread.Start();
            thread.Join();
            return default;
        });
        engine.Evaluate("elsewhere()", "page.js", Ct);
        Assert.IsType<InvalidOperationException>(thrown);
        Assert.Equal(1, engine.ForgetModules(["m.js"]));
        Assert.Throws<ArgumentNullException>(() => engine.ForgetModules([null!]));
    }

    private static string Report(ScriptEngine engine, JsValue thrower)
    {
        JsException e = Assert.Throws<JsException>(() => engine.Call(thrower, default, default, Ct));
        return e.Report!.ToString() + engine.GetProperty(e.Value.AsObject!, "stack").AsString;
    }

    // The explanation comes from a replay of the log, which forgets and loads again as the run did.
    [Fact]
    public void ReportsOfAForgottenModulesFunctionsStayAsTheyWere()
    {
        static string FirstReport(bool reload)
        {
            var host = new InMemoryModuleHost().Add("m.js", "export function f() {\n  const order = { lines: [] };\n  return order.items.length;\n}");
            ScriptEngine engine = Make(host);
            JsValue f = engine.GetProperty(engine.EvaluateModule("m.js", Ct).AsObject!, "f");
            if (reload)
            {
                engine.ForgetModules(["m.js"]);
                host.Add("m.js", "export const other = 1;");
                engine.EvaluateModule("m.js", Ct);
            }

            return Report(engine, f);
        }

        string kept = FirstReport(reload: false);
        Assert.Contains("comes from here", kept);
        Assert.Equal(kept, FirstReport(reload: true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARunThatForgetsModulesReplays(bool trace)
    {
        int version = 0;
        var host = new InMemoryModuleHost();
        void Configure(ScriptEngine e) => e.DefineGlobalFunction("reload", 0, (_, _) => JsValue.FromNumber(e.ForgetModules(["m.js", "n.js"])));
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host, Configure = Configure });
        host.Add("m.js", $"export const v = {++version}; export const f = () => v;");
        host.Add("n.js", "export const load = () => import('./m.js');");
        engine.EvaluateModule("n.js", Ct);
        engine.Evaluate("var seen = []; var look = () => import('m.js').then(m => seen.push(m.v)); look()", "page.js", Ct);
        host.Add("m.js", $"export const v = {++version}; export const f = () => v;");
        engine.ForgetModules(["m.js"]);
        engine.Evaluate("look()", "page.js", Ct);
        host.Add("m.js", $"export const v = {++version};");
        engine.Evaluate("reload(); look()", "page.js", Ct);
        var error = Assert.Throws<JsException>(() => engine.Evaluate("if (seen.join() !== '1,2,3') throw seen.join(); seen.missing.deeper", "page.js", Ct));
        Assert.Contains("deeper", error.Message);
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);

        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Trace = trace, Configure = Configure }, Ct);
        Assert.Null(r.Divergence);
        var replayed = Assert.IsType<JsException>(r.Exception);
        Assert.Equal(error.Message, replayed.Message);
        if (trace)
        {
            Assert.Equal(error.Report!.ToString(), replayed.Report!.ToString());
        }
    }

    // Sites that have run in code that stays, then releases: emptying a cache must not make a new one.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void ReleasingARealmAllocatesNothingPerPropertySite(int compileAfter)
    {
        ScriptEngine engine = Make(new InMemoryModuleHost(), ExecutionMode.Fast, compileAfter);
        var script = new System.Text.StringBuilder("var o = { a: 1, b: 2 }; var p = Object.create(Object.create(o)); var all = [];");
        for (int f = 0; f < 1000; f++)
        {
            script.Append($"function f{f}(x){{return o.a+x.b+o.a+x.b+o.a+x.b+o.a+x.b+o.a+x.b+o.a+x.b+o.a+x.b+o.a+x.b+o.a+x.b+o.a+x.b}}all.push(f{f});");
        }

        script.Append("var sum = () => { let n = 0; for (let i = 0; i < 4; i++) for (const f of all) n += f(i < 2 ? o : p) + f({ b: 2, c: i }); return n; }; sum()");
        double expected = engine.Evaluate(script.ToString(), "sites.js", Ct).AsNumber;
        long total = 0;
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(expected, engine.Evaluate("sum()", "page.js", Ct).AsNumber);
            JsRealm realm = engine.CreateRealm();
            long before = GC.GetAllocatedBytesForCurrentThread();
            engine.ReleaseRealm(realm);
            total += GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.Equal(expected, engine.Evaluate("sum()", "page.js", Ct).AsNumber);
        Assert.True(total / 3 < 100_000, $"{total / 3} bytes per release");
    }
}
