using System.Diagnostics;
using RecursiveAI.OneEcma.Diagnostics;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>Stopping runaway script: an interrupt ends a self-requeuing microtask chain, leaves the engine usable and replays to the same stop.</summary>
public sealed class InterruptCheckpointTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Chain = "globalThis.n = 0; Promise.resolve().then(function f() { n++; if (n === 200) { stop(); } Promise.resolve().then(f); });";

    private static ScriptEngine Make(ExecutionMode mode, IJsHost? host = null)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Mode = mode, Host = host, Limits = new EngineLimits { Fuel = long.MaxValue / 2, WallClockMs = 0 } });
        engine.DefineGlobalFunction("stop", 0, (_, _) =>
        {
            engine.Interrupt();
            return default;
        });
        return engine;
    }

    [Theory]
    [InlineData(ExecutionMode.Fast)]
    [InlineData(ExecutionMode.Friendly)]
    public void SelfRequeuingChainEndsInTerminatedAndTheQueueIsDropped(ExecutionMode mode)
    {
        ScriptEngine engine = Make(mode);
        engine.Evaluate("var done; Promise.resolve(7).then(v => { done = v; });", "a.js", Ct);
        Assert.Equal("7", engine.ToDisplayString(engine.Evaluate("done", "b.js", Ct)));

        JsLimitException ex = Assert.Throws<JsLimitException>(() => engine.Evaluate(Chain, "c.js", Ct));
        Assert.Equal(LimitKind.Terminated, ex.Kind);
        Assert.NotNull(ex.Report);
        Assert.False(engine.IsTerminated);
        Assert.False(engine.IsInterruptPending);

        // The request was consumed, the chain did not resume, and what settled before the stop kept its state.
        double at = engine.Evaluate("n", "d.js", Ct).AsNumber;
        engine.RunJobs(Ct);
        Assert.Equal(at, engine.Evaluate("n", "e.js", Ct).AsNumber);
        Assert.Equal("7", engine.ToDisplayString(engine.Evaluate("done", "f.js", Ct)));
        Assert.Equal("3", engine.ToDisplayString(engine.Evaluate("1 + 2", "g.js", Ct)));
    }

    [Theory]
    [InlineData(ExecutionMode.Fast)]
    [InlineData(ExecutionMode.Friendly)]
    public void ScriptCannotCatchTheStop(ExecutionMode mode)
    {
        ScriptEngine engine = Make(mode);
        JsLimitException ex = Assert.Throws<JsLimitException>(() => engine.Evaluate(
            "Promise.resolve().then(function f() { try { stop(); for (;;) {} } catch (e) { globalThis.caught = true; } });", "c.js", Ct));
        Assert.Equal(LimitKind.Terminated, ex.Kind);
        Assert.Equal("undefined", engine.ToDisplayString(engine.Evaluate("typeof caught", "d.js", Ct)));
    }

    [Theory]
    [InlineData(ExecutionMode.Fast)]
    [InlineData(ExecutionMode.Friendly)]
    public void AnInterruptThatFiresAfterTheRunIsPendingUntilItIsWithdrawn(ExecutionMode mode)
    {
        ScriptEngine engine = Make(mode);
        engine.Interrupt();
        Assert.True(engine.IsInterruptPending);
        Assert.True(engine.ClearInterrupt());
        Assert.False(engine.IsInterruptPending);
        Assert.False(engine.ClearInterrupt());
        Assert.Equal("2", engine.ToDisplayString(engine.Evaluate("1 + 1", "a.js", Ct)));

        // Without the withdrawal the pending request ends the next run, exactly once.
        engine.Interrupt();
        Assert.Equal(LimitKind.Terminated, Assert.Throws<JsLimitException>(() => engine.Evaluate("1 + 1", "b.js", Ct)).Kind);
        Assert.Equal("2", engine.ToDisplayString(engine.Evaluate("1 + 1", "c.js", Ct)));

        // A termination cannot be withdrawn.
        engine.Terminate();
        Assert.False(engine.ClearInterrupt());
        Assert.Equal(LimitKind.Terminated, Assert.Throws<JsLimitException>(() => engine.Evaluate("1", "d.js", Ct)).Kind);
    }

    private sealed class LoopHost : DefaultHost, IJsJobQueueHost
    {
        internal readonly Queue<Action> Fifo = new();

        public void EnqueuePromiseJob(HostJob job) => Fifo.Enqueue(() => job.Run());

        public void EnqueueFinalizationRegistryCleanupJob(HostJob job) => Fifo.Enqueue(() => job.Run());
    }

    [Theory]
    [InlineData(ExecutionMode.Fast)]
    [InlineData(ExecutionMode.Friendly)]
    public void HostOwnedCheckpointStopsAtAJobBoundaryAndTheEngineKeepsWorking(ExecutionMode mode)
    {
        var host = new LoopHost();
        ScriptEngine engine = Make(mode, host);
        engine.Evaluate(Chain, "c.js", Ct);
        int jobs = 0;
        JsLimitException? stopped = null;
        try
        {
            while (host.Fifo.TryDequeue(out Action? task) && ++jobs < 100_000)
            {
                task();
            }
        }
        catch (JsLimitException e)
        {
            stopped = e;
        }

        Assert.NotNull(stopped);
        Assert.Equal(LimitKind.Terminated, stopped!.Kind);
        Assert.True(jobs < 1000);

        // Whatever the host still queued is its own to drop; after that the next task runs normally.
        host.Fifo.Clear();
        Assert.False(engine.IsInterruptPending);
        Assert.Equal("3", engine.ToDisplayString(engine.Evaluate("1 + 2", "d.js", Ct)));
    }

    [Theory]
    [InlineData(ExecutionMode.Fast)]
    [InlineData(ExecutionMode.Friendly)]
    public void AnInterruptBetweenJobsEndsTheNextJobBeforeItRuns(ExecutionMode mode)
    {
        var host = new LoopHost();
        ScriptEngine engine = Make(mode, host);
        engine.Evaluate("globalThis.ran = 0; Promise.resolve().then(() => { ran++; });", "a.js", Ct);
        engine.Interrupt();
        Assert.Equal(LimitKind.Terminated, Assert.Throws<JsLimitException>(() => host.Fifo.Dequeue()()).Kind);
        Assert.Equal("0", engine.ToDisplayString(engine.Evaluate("ran", "b.js", Ct)));
    }

    private static (ScriptEngine Engine, ManualResetEventSlim Started) WithWatchdogHooks(ExecutionMode mode)
    {
        ScriptEngine engine = Make(mode);
        var started = new ManualResetEventSlim();
        engine.DefineGlobalFunction("started", 0, (_, _) =>
        {
            started.Set();
            return default;
        });
        return (engine, started);
    }

    [Theory]
    [InlineData(ExecutionMode.Fast, "started(); while (true) {}")]
    [InlineData(ExecutionMode.Friendly, "started(); while (true) {}")]
    [InlineData(ExecutionMode.Fast, "Promise.resolve().then(() => { started(); while (true) {} });")]
    [InlineData(ExecutionMode.Friendly, "Promise.resolve().then(() => { started(); while (true) {} });")]
    [InlineData(ExecutionMode.Fast, "started(); Promise.resolve().then(function f() { Promise.resolve().then(f); });")]
    [InlineData(ExecutionMode.Friendly, "started(); Promise.resolve().then(function f() { Promise.resolve().then(f); });")]
    public void AWatchdogThreadStopsARunawayTaskOrMicrotaskAndTheLogReplaysToTheSameStop(ExecutionMode mode, string source)
    {
        (ScriptEngine engine, ManualResetEventSlim started) = WithWatchdogHooks(mode);
        var sw = Stopwatch.StartNew();
        var watchdog = new Thread(() =>
        {
            started.Wait();
            Thread.Sleep(50);
            engine.Interrupt();
        });
        watchdog.Start();
        JsLimitException ex = Assert.Throws<JsLimitException>(() => engine.Evaluate(source, "w.js", Ct));
        watchdog.Join();
        started.Dispose();
        Assert.Equal(LimitKind.Terminated, ex.Kind);
        Assert.True(sw.ElapsedMilliseconds < 10_000);
        Assert.Equal("3", engine.ToDisplayString(engine.Evaluate("1 + 2", "x.js", Ct)));

        ReplayResult replay = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Trace = false, Limits = new EngineLimits { Fuel = long.MaxValue / 2, WallClockMs = 0 } }, Ct);
        Assert.Null(replay.Divergence);
        Assert.Equal(2, replay.Entries);
    }

    [Theory]
    [InlineData(false, ExecutionMode.Fast)]
    [InlineData(true, ExecutionMode.Fast)]
    [InlineData(false, ExecutionMode.Friendly)]
    public void AnInterruptedCheckpointReplaysToTheSameStop(bool trace, ExecutionMode mode)
    {
        ScriptEngine engine = Make(mode);
        Assert.Throws<JsLimitException>(() => engine.Evaluate(Chain, "c.js", Ct));
        Assert.Equal("3", engine.ToDisplayString(engine.Evaluate("1 + 2", "d.js", Ct)));

        // The replay is never interrupted by a thread: it stops where the recording did, then goes on with the next entry call.
        ReplayResult replay = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Trace = trace, Limits = new EngineLimits { Fuel = long.MaxValue / 2, WallClockMs = 0 } }, Ct);
        Assert.Null(replay.Divergence);
        Assert.Equal(2, replay.Entries);
        Assert.Equal("3", replay.Engine.ToDisplayString(replay.Value));
    }
}
