using RecursiveAI.OneEcma.Diagnostics;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>A host that owns the event loop: promise jobs and its own microtasks share one FIFO, and the host runs them.</summary>
public sealed class HostOwnedJobQueueTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class LoopHost : DefaultHost, IJsJobQueueHost
    {
        internal readonly Queue<Action> Fifo = new();
        internal readonly Queue<Action> Tasks = new();
        internal readonly List<(JsObject Promise, bool Handled)> Tracker = [];
        internal bool TrackRejections;
        internal bool Collect;
        internal int Made;
        internal int Called;

        public void EnqueuePromiseJob(HostJob job) => Fifo.Enqueue(() => job.Run());

        public void EnqueueFinalizationRegistryCleanupJob(HostJob job) => Tasks.Enqueue(() => job.Run());

        public object? MakeJobCallback(JsObject callback, JsRealm realm)
        {
            Made++;
            return realm;
        }

        public JsValue CallJobCallback(HostJobCallback callback, JsValue thisValue, ReadOnlySpan<JsValue> args)
        {
            Called++;
            Assert.IsType<JsRealm>(callback.HostDefined);
            return callback.Invoke(thisValue, args);
        }

        public bool TracksRejections => TrackRejections;

        public override void PromiseRejectionTracker(JsObject promise, bool handled) => Tracker.Add((promise, handled));

        public override bool WantsWeakCollection() => Collect;
    }

    /// <summary>The host's <c>queueMicrotask</c>: a script function queued on the same FIFO as promise jobs.</summary>
    private static void Install(ScriptEngine engine, LoopHost host)
    {
        engine.DefineGlobalFunction("queueMicrotask", 1, (_, a) =>
        {
            JsValue fn = a[0];
            host.Fifo.Enqueue(() => engine.MainRealm.Call(fn, default));
            return JsValue.Undefined;
        });
    }

    private static (ScriptEngine Engine, LoopHost Host) Boot(Action<LoopHost>? configure = null)
    {
        var host = new LoopHost();
        configure?.Invoke(host);
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host, Configure = e => Install(e, host) });
        return (engine, host);
    }

    private static ReplayResult Replay(ScriptEngine engine, bool trace = false)
        => ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Trace = trace, Configure = e => Install(e, new LoopHost()) }, Ct);

    private static void Checkpoint(ScriptEngine engine, LoopHost host)
    {
        while (host.Fifo.TryDequeue(out Action? task))
        {
            task();
        }

        engine.ClearKeptObjects();
    }

    private static string Eval(ScriptEngine e, string src) => e.ToDisplayString(e.Evaluate(src, "q.js", Ct));

    [Fact]
    public void PromiseJobsAndHostMicrotasksShareOneFifo()
    {
        (ScriptEngine engine, LoopHost host) = Boot();
        engine.Evaluate("""
            globalThis.log = [];
            Promise.resolve().then(() => { log.push('p1'); queueMicrotask(() => log.push('m3')); });
            queueMicrotask(() => log.push('m1'));
            Promise.resolve().then(() => log.push('p2'));
            queueMicrotask(() => log.push('m2'));
            """, "page.js", Ct);
        Assert.Equal("", Eval(engine, "log.join()"));
        Checkpoint(engine, host);
        string recorded = Eval(engine, "log.join()");
        Assert.Equal("p1,m1,p2,m2,m3", recorded);
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);

        ReplayResult r = Replay(engine);
        Assert.Null(r.Divergence);
        Assert.Equal(recorded, r.Engine.ToDisplayString(r.Value));
    }

    [Fact]
    public void AnEngineWithoutAJobHostStillDrainsItsOwnQueue()
    {
        var engine = new ScriptEngine();
        Eval(engine, "globalThis.n = 0; Promise.resolve().then(() => { n = 1; }); void 0;");
        Assert.Equal("1", Eval(engine, "n"));
        Assert.Throws<JsException>(() => engine.Evaluate("Promise.reject(new Error('x'))", "u.js", Ct));
    }

    [Fact]
    public void AnErrorInAMicrotaskIsExplainedIdenticallyByAFreshReplay()
    {
        (ScriptEngine engine, LoopHost host) = Boot();
        engine.Evaluate("""
            globalThis.order = { id: 1, lineItems: [] };
            queueMicrotask(() => { order.lineItems.push(1); });
            queueMicrotask(() => { const total = order.items.reduce((s, i) => s + i, 0); });
            """, "page.js", Ct);
        JsException? failure = null;
        try
        {
            Checkpoint(engine, host);
        }
        catch (JsException e)
        {
            failure = e;
        }

        Assert.NotNull(failure);
        string live = DiagnosticRenderer.Render(failure.Report!);
        Assert.DoesNotContain("explanation unavailable", live, StringComparison.Ordinal);
        Assert.Contains("lineItems", live, StringComparison.Ordinal);
        ReplayResult r = Replay(engine, trace: true);
        Assert.Null(r.Divergence);
        Assert.Equal(live, DiagnosticRenderer.Render(r.Report!));
    }

    [Fact]
    public void TheHostSeesEveryRejectionAndNothingIsThrownAtTheEndOfTheCall()
    {
        (ScriptEngine engine, LoopHost host) = Boot(h => h.TrackRejections = true);
        engine.Evaluate("globalThis.log = []; globalThis.p = Promise.reject({ code: 7 });", "page.js", Ct);
        Checkpoint(engine, host);
        (JsObject promise, bool handled) = Assert.Single(host.Tracker);
        Assert.False(handled);

        // unhandledrejection: the host reads the reason through the promise it was given.
        JsRealm realm = engine.MainRealm;
        JsValue reason = realm.AsPromise(JsValue.FromObject(promise))!.Result;
        Assert.Equal(7, realm.Get(reason.AsObject!, "code").AsNumber);

        // rejectionhandled: a handler added later.
        engine.Evaluate("p.catch((e) => log.push('caught' + e.code));", "late.js", Ct);
        Checkpoint(engine, host);
        Assert.Equal((promise, true), host.Tracker[1]);
        string recorded = Eval(engine, "log.join()");
        Assert.Equal("caught7", recorded);
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);
        ReplayResult r = Replay(engine);
        Assert.Null(r.Divergence);
        Assert.Equal(recorded, r.Engine.ToDisplayString(r.Value));
    }

    [Fact]
    public void ClearKeptObjectsLetsAWeakRefTargetGoAndTheCleanupJobIsTheHostsToRun()
    {
        (ScriptEngine engine, LoopHost host) = Boot(h => h.Collect = true);
        engine.Evaluate("""
            globalThis.log = [];
            globalThis.reg = new FinalizationRegistry((v) => log.push('cleaned ' + v));
            globalThis.wr = (function () { const o = {}; reg.register(o, 'x'); return new WeakRef(o); })();
            """, "page.js", Ct);

        // The WeakRef keeps its target until the host ends the microtask checkpoint, so nothing died at the end of the call.
        engine.RunJobs(Ct);
        Assert.Empty(host.Tasks);
        engine.ClearKeptObjects();
        engine.RunJobs(Ct);

        // The target has survived collections by now, so it goes at a point that collects the whole heap, which comes once enough
        // has been allocated.
        for (int i = 0; host.Tasks.Count == 0 && i < 4096; i++)
        {
            GC.KeepAlive(new byte[1 << 20]);
            engine.RunJobs(Ct);
        }

        Assert.Single(host.Tasks);
        Assert.Equal("", Eval(engine, "log.join()"));
        host.Tasks.Dequeue()();
        string recorded = Eval(engine, "log.join() + '|' + (wr.deref() === undefined)");
        Assert.Equal("cleaned x|true", recorded);
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);

        ReplayResult r = Replay(engine);
        Assert.Null(r.Divergence);
        Assert.Equal(recorded, r.Engine.ToDisplayString(r.Value));
    }

    [Fact]
    public void ReactionHandlersGoThroughTheHostsJobCallbackHooks()
    {
        (ScriptEngine engine, LoopHost host) = Boot();
        engine.Evaluate("globalThis.log = []; Promise.resolve(5).then((v) => log.push(v)); Promise.resolve().then(() => log.push('b'));", "page.js", Ct);
        Assert.Equal(2, host.Made);
        Assert.Equal(0, host.Called);
        Checkpoint(engine, host);
        Assert.Equal(2, host.Called);
        Assert.Equal("5,b", Eval(engine, "log.join()"));
    }
    private sealed class ModuleLoopHost : DefaultHost, IJsJobQueueHost
    {
        internal readonly Dictionary<string, string> Files = new(StringComparer.Ordinal);
        internal readonly Queue<Action> Fifo = new();
        internal readonly Queue<Action> Tasks = new();
        internal readonly List<HostJob> LoadJobs = [];

        public void EnqueuePromiseJob(HostJob job) => Fifo.Enqueue(() => job.Run());

        public void EnqueueFinalizationRegistryCleanupJob(HostJob job) => Tasks.Enqueue(() => job.Run());

        public void EnqueueModuleLoadJob(HostJob job)
        {
            LoadJobs.Add(job);
            Tasks.Enqueue(() => job.Run());
        }

        public override void HostLoadImportedModule(ModuleLoadRequest request)
        {
            string id = request.Specifier.TrimStart('.', '/');
            _ = Task.Run(async () =>
            {
                await Task.Delay(3);
                if (Files.TryGetValue(id, out string? text))
                {
                    request.Complete(new HostModule(id, text));
                }
                else
                {
                    request.NotFound();
                }
            });
        }
    }

    [Fact]
    public void ModuleLoadsTheHostFinishesLaterAreTasksOfTheHostsOwnLoop()
    {
        var host = new ModuleLoopHost();
        host.Files["main.js"] = "import { x } from './dep.js'; globalThis.out = x + 1; Promise.resolve().then(() => { globalThis.out += 100; });";
        host.Files["dep.js"] = "export const x = 41;";
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host });
        JsValue p = engine.ImportModule("main.js", Ct);
        PromiseObjectState(engine, p, out JsPromiseState state);
        Assert.Equal(JsPromiseState.Pending, state);

        for (int i = 0; i < 2000 && state == JsPromiseState.Pending; i++)
        {
            engine.RunHostCompletions(Ct);
            while (host.Tasks.TryDequeue(out Action? task))
            {
                task();
            }

            while (host.Fifo.TryDequeue(out Action? micro))
            {
                micro();
            }

            engine.ClearKeptObjects();
            PromiseObjectState(engine, p, out state);
            if (state == JsPromiseState.Pending)
            {
                Thread.Sleep(2);
            }
        }

        Assert.Equal(JsPromiseState.Fulfilled, state);
        Assert.Equal(2, host.LoadJobs.Count);
        Assert.All(host.LoadJobs, j => Assert.Equal(HostJobKind.ModuleLoad, j.Kind));
        Assert.All(host.LoadJobs, j => Assert.Null(j.Callback));
        while (host.Fifo.TryDequeue(out Action? rest))
        {
            rest();
        }

        string recorded = Eval(engine, "String(out)");
        Assert.Equal("142", recorded);
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);
        ReplayResult r = Replay(engine);
        Assert.Null(r.Divergence);
        Assert.Equal(recorded, r.Engine.ToDisplayString(r.Value));
    }

    private static void PromiseObjectState(ScriptEngine engine, JsValue p, out JsPromiseState state)
        => state = engine.MainRealm.AsPromise(p)!.State;
}
