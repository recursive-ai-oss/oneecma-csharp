using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma.Tests;

/// <summary><see cref="ScriptEngine.ReleaseRealm"/>: what goes, what keeps working, and that a replay stays in step.</summary>
[Collection(nameof(ManagedMemorySensitive))] // one test here reads how much memory the whole process holds
public sealed class ReleaseRealmTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ScriptEngine Make(ExecutionMode mode = ExecutionMode.Fast, int compileAfter = 0, IJsHost? host = null)
        => new(new ScriptEngineOptions { Mode = mode, CompileThreshold = compileAfter, Host = host });

    // The page's own code: it is called with another realm's objects, so its inline caches and free lists see them.
    private const string PageScript = """
        var log = [];
        function touch(w) {
            const o = w.make(1);
            let sum = o.x + o.get() + w.proto.kind.length + w.counter + o.hasOwnProperty('x') + w.list.map(v => v).length + 'abc'.length;
            o.y = 2;
            w.name = 'n';
            (function (a, b) { var keep = () => a; return b; })(o, w);
            try { (function (a) { let held = a; throw held.x; })(o); } catch (e) { }
            try { w.fail(); } catch (e) { sum += e.message.length + (e.stack.length > 0); }
            return sum;
        }
        """;

    private const string FrameScript = """
        var counter = 1, list = [1, 2], proto = { kind: 'frame' };
        class Box { #v; constructor(x) { this.x = x; this.#v = x; } get() { return this.#v; } }
        function make(x) { return new Box(x); }
        function fail() { throw new TypeError('frame failure'); }
        function tag(s) { return s; }
        var t = tag`a${1}b`, re = /a+/g.exec('caaat'), fmt = new Intl.NumberFormat('de').format(1.5), big = 2n ** 80n;
        var weak = new WeakRef(make(2)), registry = new FinalizationRegistry(() => {});
        registry.register(make(3), 1);
        var iterator = (function* () { yield 1; yield 2; })(); iterator.next();
        var pending = new Promise(() => {});
        (async () => { await pending; })();
        (async () => { for (let i = 0; i < 3; i++) await null; })();
        Atomics.waitAsync(new Int32Array(new SharedArrayBuffer(4)), 0, 0);
        for (let i = 0; i < 20; i++) make(i).get();
        """;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Realm, WeakReference Global) UseAndRelease(ScriptEngine engine)
    {
        JsRealm frame = engine.CreateRealm();
        frame.Evaluate(FrameScript, "frame.js", Ct);
        JsValue touch = engine.Evaluate("touch", "page.js", Ct);
        for (int i = 0; i < 3; i++)
        {
            engine.Call(touch, default, [JsValue.FromObject(frame.Global)], Ct);
        }

        engine.ReleaseRealm(frame);
        Assert.True(frame.IsReleased);
        return (new WeakReference(frame), new WeakReference(frame.Global));
    }

    private static int Alive(List<(WeakReference Realm, WeakReference Global)> made)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        return made.Count(m => m.Realm.IsAlive || m.Global.IsAlive);
    }

    [Theory]
    [InlineData(ExecutionMode.Fast, 0)]
    [InlineData(ExecutionMode.Fast, 1)]
    [InlineData(ExecutionMode.Friendly, 0)]
    public void EveryReleasedRealmIsCollected(ExecutionMode mode, int compileAfter)
    {
        ScriptEngine engine = Make(mode, compileAfter);
        engine.Evaluate(PageScript, "page.js", Ct);
        var made = new List<(WeakReference, WeakReference)>();
        for (int i = 0; i < 60; i++)
        {
            made.Add(UseAndRelease(engine));
        }

        Assert.Equal(0, Alive(made));
        GC.KeepAlive(engine);
    }

    [Fact]
    public void MemoryStaysLevelAsRealmsComeAndGo()
    {
        ScriptEngine engine = Make();
        engine.Evaluate(PageScript, "page.js", Ct);
        for (int i = 0; i < 100; i++)
        {
            UseAndRelease(engine);
        }

        long before = GC.GetTotalMemory(forceFullCollection: true);
        for (int i = 0; i < 400; i++)
        {
            UseAndRelease(engine);
        }

        // A frame realm that stays costs well over 100 KB, so 400 of them would add more than 40 MB. Other tests run beside this one.
        long grown = GC.GetTotalMemory(forceFullCollection: true) - before;
        Assert.True(grown < 20 << 20, $"grew by {grown} bytes");
        GC.KeepAlive(engine);
    }

    [Theory]
    [InlineData(ExecutionMode.Fast, 1)]
    [InlineData(ExecutionMode.Friendly, 0)]
    public void ObjectsAnotherRealmStillHoldsKeepWorking(ExecutionMode mode, int compileAfter)
    {
        ScriptEngine engine = Make(mode, compileAfter);
        JsRealm frame = engine.CreateRealm();
        frame.Evaluate("var o = { n: 1, inc() { return ++this.n; } }; function boom() { null.x; } function code() { return eval('o.n') + Function('return 1')(); }", "frame.js", Ct);
        engine.SetProperty(engine.Global, "w", JsValue.FromObject(frame.Global));
        engine.Evaluate("var o = w.o, boom = w.boom, code = w.code;", "page.js", Ct);
        JsValue inc = frame.Evaluate("o.inc.bind(o)", "frame.js", Ct);
        engine.ReleaseRealm(frame);
        engine.ReleaseRealm(frame); // releasing again does nothing

        Assert.Equal("2,2,3", engine.Evaluate("[o.inc(), o.n, code()].join()", "page.js", Ct).ToString());
        Assert.Equal(3, frame.Call(inc, default).AsNumber);
        Assert.Equal(3, frame.Get(frame.Global, "o").AsObject is { } held ? frame.Get(held, "n").AsNumber : 0);
        Assert.True(frame.NewObject() is not null);
        var error = Assert.Throws<JsException>(() => engine.Evaluate("boom()", "page.js", Ct));
        Assert.Equal("Cannot read properties of null (reading 'x')", engine.GetProperty(error.Value.AsObject!, "message").ToString());
        Assert.Contains("at boom (frame.js:1:", engine.GetProperty(error.Value.AsObject!, "stack").ToString(), StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => frame.Evaluate("1", "late.js", Ct));
        Assert.Throws<ArgumentException>(() => engine.ReleaseRealm(engine.MainRealm));
        Assert.Throws<ArgumentException>(() => engine.ReleaseRealm(Make().CreateRealm()));
    }

    [Fact]
    public void QueuedJobsOfAReleasedRealmNeverRunAndOthersDo()
    {
        ScriptEngine engine = Make();
        JsRealm frame = engine.CreateRealm();
        engine.DefineGlobalFunction("release", 0, (_, _) =>
        {
            engine.ReleaseRealm(frame);
            return JsValue.Undefined;
        });
        engine.Evaluate("var log = [];", "page.js", Ct);
        frame.DefineData(frame.Global, "log", engine.Evaluate("log", "page.js", Ct));
        frame.DefineData(frame.Global, "release", engine.Evaluate("release", "page.js", Ct));
        frame.DefineData(frame.Global, "host", JsValue.FromObject(engine.Global));
        engine.Evaluate("function onPage(v) { log.push('page handler ' + v); }", "page.js", Ct);

        // The script releases its own realm and runs to its end.
        frame.Evaluate("""
            Promise.resolve(1).then(() => log.push('frame then'));
            (async () => { await null; log.push('frame await'); })();
            Promise.resolve({ then() { log.push('frame thenable'); } });
            Promise.resolve(2).then(host.onPage);
            release();
            log.push('after release');
            Promise.resolve(3).then(() => log.push('later frame then'));
            (async () => { await null; log.push('later frame await'); })();
            """, "frame.js", Ct);

        Assert.Equal("after release,page handler 2", engine.Evaluate("log.join()", "page.js", Ct).ToString());

        // A promise of the released realm settled later runs the page's reactions only.
        frame = engine.CreateRealm();
        JsPromise promise = frame.NewPromise();
        engine.SetProperty(engine.Global, "p", promise.Value);
        frame.DefineData(frame.Global, "p", promise.Value);
        frame.DefineData(frame.Global, "log", engine.Evaluate("log", "page.js", Ct));
        frame.Evaluate("p.then(() => log.push('frame reaction'));", "frame.js", Ct);
        engine.Evaluate("log.length = 0; p.then(v => log.push('page ' + v));", "page.js", Ct);
        engine.ReleaseRealm(frame);
        promise.Resolve(JsValue.FromNumber(4));
        engine.RunUntilIdle(Ct);
        Assert.Equal("page 4", engine.Evaluate("log.join()", "page.js", Ct).ToString());
    }

    private sealed class LoopHost : DefaultHost, IJsJobQueueHost
    {
        internal readonly List<HostJob> Jobs = [];
        internal readonly List<ModuleLoadRequest> Loads = [];

        public void EnqueuePromiseJob(HostJob job) => Jobs.Add(job);

        public void EnqueueFinalizationRegistryCleanupJob(HostJob job) => Jobs.Add(job);

        public override void HostLoadImportedModule(ModuleLoadRequest request) => Loads.Add(request);
    }

    [Fact]
    public void AHostQueueAndAModuleLoadAreDiscarded()
    {
        var host = new LoopHost();
        ScriptEngine engine = Make(host: host);
        JsRealm frame = engine.CreateRealm();
        engine.Evaluate("var log = []; Promise.resolve().then(() => log.push('page'));", "page.js", Ct);
        frame.DefineData(frame.Global, "log", engine.Evaluate("log", "page.js", Ct));
        frame.Evaluate("Promise.resolve().then(() => log.push('frame')); import('m.js').then(() => log.push('imported'), () => log.push('failed'));", "frame.js", Ct);
        engine.ReleaseRealm(frame);

        Assert.Equal([false, true], host.Jobs.Select(j => j.IsDiscarded));
        Assert.Single(host.Loads).Complete(new HostModule("m.js", "log.push('module body');"));
        engine.RunHostCompletions(Ct);
        for (int i = 0; i < host.Jobs.Count; i++)
        {
            host.Jobs[i].Run(Ct);
        }

        Assert.False(engine.HasPendingHostOperations);
        Assert.Equal("page", engine.Evaluate("log.join()", "page.js", Ct).ToString());
    }

    [Fact]
    public void ModulesOfAReleasedRealmGoWithIt()
    {
        var host = new LoopHost();
        ScriptEngine engine = Make(host: host);
        var made = new List<(WeakReference, WeakReference)> { ImportAndRelease(engine, host) };
        Assert.Equal(0, Alive(made));
        GC.KeepAlive(engine);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference, WeakReference) ImportAndRelease(ScriptEngine engine, LoopHost host)
    {
        JsRealm frame = engine.CreateRealm();
        frame.Evaluate("import('m.js').then(m => { globalThis.ns = m; });", "frame.js", Ct);
        host.Loads[0].Complete(new HostModule("m.js", "export const f = () => 1;"));
        engine.RunHostCompletions(Ct);
        for (int i = 0; i < host.Jobs.Count; i++)
        {
            host.Jobs[i].Run(Ct);
        }

        Assert.True(frame.Get(frame.Global, "ns").IsObject);
        host.Jobs.Clear();
        host.Loads.Clear();
        engine.ReleaseRealm(frame);
        return (new WeakReference(frame), new WeakReference(frame.Global));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AReplayAcrossAReleaseGivesTheSameRun(bool trace)
    {
        static void Configure(ScriptEngine e)
        {
            var frames = new List<JsRealm>();
            e.DefineGlobalFunction("open", 0, (_, _) =>
            {
                frames.Add(e.CreateRealm());
                return JsValue.FromObject(frames[^1].Global);
            });
            e.DefineGlobalFunction("close", 0, (_, _) =>
            {
                e.ReleaseRealm(frames[^1]);
                return JsValue.Undefined;
            });
        }

        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = Configure });
        JsRealm first = engine.CreateRealm();
        first.Evaluate("var f = () => 'kept'; Promise.resolve().then(() => {});", "first.js", Ct);
        engine.SetProperty(engine.Global, "kept", first.Get(first.Global, "f"));
        engine.ReleaseRealm(first);
        first.DefineData(first.Global, "a", JsValue.FromNumber(1));
        JsRealm second = engine.CreateRealm();
        second.Evaluate("var v = 2", "second.js", Ct);
        engine.ReleaseRealm(second);
        engine.Evaluate("var w = open(); w.eval('var x = 1'); close(); var y = w.x + open().Array.of(1).length;", "page.js", Ct);
        var error = Assert.Throws<JsException>(() => engine.Evaluate("kept() + y + w.x; w.missing.deeper", "page.js", Ct));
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

    // Enough distinct functions that the engine's list of codes changes from its small array to its weak table.
    private static string ManyFunctions(int count)
        => string.Concat(Enumerable.Range(0, count).Select(i => $"function f{i}(o) {{ return o.n; }} f{i}({{ n: 1 }});"));

    // Page code that runs, and suspends, while it is the only realm; it sees the frame's objects only afterwards.
    private const string EarlyScript = """
        function read(o) { return o.kind + o.method(); }
        function pooled(o) { let held = o; return held.kind.length; }
        function* reader() { let o = yield; while (true) { o = yield o && read(o); } }
        function during() { var w = open(); let sum = ''; for (let i = 0; i < 20; i++) { sum = read(w.proto) + pooled(w.proto); } return sum; }
        var own = Object.create({ kind: 'own', method() { return 1; } });
        for (let i = 0; i < 30; i++) { read(own); pooled(own); }
        var suspended = reader(); suspended.next(); suspended.next(own);
        """;

    private const string LateFrameScript = "var proto = Object.create({ kind: 'frame', method() { return 2; } });";

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference, WeakReference) OpenUseRelease(ScriptEngine engine, List<JsRealm> open)
    {
        // The realm is made by a host function while during() is on the stack, then read by code that ran before it existed.
        engine.Evaluate("during()", "page.js", Ct);
        JsRealm frame = open[^1];
        open.Clear();
        engine.SetProperty(engine.Global, "w", JsValue.FromObject(frame.Global));
        engine.Evaluate("suspended.next(w.proto); pooled(w.proto); read(w.proto); w = undefined; suspended.next(own);", "page.js", Ct);
        engine.ReleaseRealm(frame);
        return (new WeakReference(frame), new WeakReference(frame.Global));
    }

    [Theory]
    [InlineData(ExecutionMode.Fast, 0, 0)]
    [InlineData(ExecutionMode.Fast, 1, 0)]
    [InlineData(ExecutionMode.Friendly, 0, 0)]
    [InlineData(ExecutionMode.Fast, 0, 100)]
    [InlineData(ExecutionMode.Fast, 1, 100)]
    public void CodeThatRanBeforeTheRealmExistedLetsGoOfIt(ExecutionMode mode, int compileAfter, int otherFunctions)
    {
        ScriptEngine engine = Make(mode, compileAfter);
        var open = new List<JsRealm>();
        engine.DefineGlobalFunction("open", 0, (_, _) =>
        {
            JsRealm frame = engine.CreateRealm();
            frame.Evaluate(LateFrameScript, "frame.js", Ct);
            open.Add(frame);
            return JsValue.FromObject(frame.Global);
        });
        engine.Evaluate(ManyFunctions(otherFunctions) + EarlyScript, "early.js", Ct);
        var made = new List<(WeakReference, WeakReference)> { OpenUseRelease(engine, open) };
        Assert.Equal(0, Alive(made));
        Assert.Equal("own1", engine.Evaluate("read(own)", "page.js", Ct).ToString());
        GC.KeepAlive(engine);
    }

    [Fact]
    public void CodeFromEvalIsNotKeptWithoutEnd()
    {
        ScriptEngine engine = Make();
        engine.Evaluate("for (let i = 0; i < 500; i++) { eval('var a' + i + ' = ' + i); Function('return ' + i)(); }", "page.js", Ct);
        Assert.InRange(engine.AgentInternal.HeldCodeCount, 0, Agent.MaxHeldCodes);
    }

    [Theory]
    [InlineData(ExecutionMode.Fast, 1)]
    [InlineData(ExecutionMode.Friendly, 0)]
    public void ACacheOfFinishedCodeDoesNotPinAWeakRefTarget(ExecutionMode mode, int compileAfter)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Mode = mode, CompileThreshold = compileAfter, InstallTest262Host = true });
        engine.Evaluate("var w; (function () { var p = { x: 1 }, o = Object.create(p); o.x; o.x; w = new WeakRef(p); })();", "page.js", Ct);
        Assert.Equal("undefined", engine.Evaluate("$262.gc(); typeof w.deref()", "page.js", Ct).ToString());
    }
}
