using RecursiveAI.OneEcma.Diagnostics;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// <see cref="ScriptEngine.InterruptKeepingJobs"/> ends the running work and leaves the queued jobs, where
/// <see cref="ScriptEngine.Interrupt"/> and <see cref="ScriptEngine.Terminate"/> drop them; a replay does as the recording did.
/// </summary>
public sealed class InterruptKeepingJobsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Two pieces of async work behind one promise; the first is stopped while it runs.
    private const string Then = "var seen = []; var p = Promise.resolve(); p.then(() => { stop(); for (;;) {} }); p.then(() => seen.push('b'));";

    private const string Await = "var seen = []; var p = Promise.resolve();" +
        " (async () => { await p; stop(); for (;;) {} })(); (async () => { await p; seen.push('b'); })();";

    // The same ended at a built-in call and not at a loop turn.
    private const string AwaitInBuiltins = "var seen = []; var p = Promise.resolve();" +
        " (async () => { await p; stop(); for (;;) Math.abs(1); })(); (async () => { await p; seen.push('b'); })();";

    private static EngineLimits Unbounded => new() { Fuel = long.MaxValue / 2, WallClockMs = 0 };

    private static void Define(ScriptEngine engine, Action<ScriptEngine> stop) => engine.DefineGlobalFunction("stop", 0, (_, _) =>
    {
        stop(engine);
        return default;
    });

    private static ScriptEngine Make(ExecutionMode mode, Action<ScriptEngine> stop, Func<JsRealm, object?>? capture = null)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Mode = mode, Limits = Unbounded, CaptureJobContext = capture });
        Define(engine, stop);
        return engine;
    }

    private static string Seen(ScriptEngine engine) => engine.Evaluate("seen.join()", "seen.js", Ct).AsString;

    private static ReplayResult Replay(ScriptEngine engine, bool trace, Action<ScriptEngine>? configure = null)
    {
        Assert.Null(engine.RecordLog.NotReplayableReason);
        ReplayResult replay = ScriptEngine.Replay(
            RecordLog.FromArray(engine.RecordLog.ToArray()),
            new ReplayOptions { Trace = trace, Limits = Unbounded, Configure = configure ?? (e => Define(e, static _ => { })) },
            Ct);
        Assert.True(replay.Divergence is null, replay.Divergence);
        return replay;
    }

    [Theory]
    [InlineData(ExecutionMode.Fast, Then, true, "b")]
    [InlineData(ExecutionMode.Fast, Await, true, "b")]
    [InlineData(ExecutionMode.Friendly, Then, true, "b")]
    [InlineData(ExecutionMode.Friendly, AwaitInBuiltins, true, "b")]
    [InlineData(ExecutionMode.Fast, Then, false, "")]
    [InlineData(ExecutionMode.Fast, Await, false, "")]
    [InlineData(ExecutionMode.Friendly, AwaitInBuiltins, false, "")]
    public void OnlyTheKeepingFormLeavesTheQueuedJobsAndBothReplay(ExecutionMode mode, string source, bool keep, string expected)
    {
        ScriptEngine engine = Make(mode, e =>
        {
            if (keep)
            {
                e.InterruptKeepingJobs();
            }
            else
            {
                e.Interrupt();
            }
        });
        JsLimitException ex = Assert.Throws<JsLimitException>(() => engine.Evaluate(source, "a.js", Ct));
        Assert.Equal(LimitKind.Terminated, ex.Kind);
        Assert.Equal("Execution was interrupted by the host", ex.Message);
        Assert.Null(ex.JobContext);
        Assert.False(engine.IsInterruptPending);
        engine.RunJobs(Ct);
        Assert.Equal(expected, Seen(engine));

        foreach (bool trace in new[] { false, true })
        {
            ReplayResult replay = Replay(engine, trace);
            Assert.Equal(3, replay.Entries);
            Assert.Equal(expected, replay.Value.AsString);
        }
    }

    // The request is found as the host function calls into script, so the function's own call leaves no event, only the counts of
    // the cut, which a replay has to take before it looks for the mark of the kept jobs.
    [Theory]
    [InlineData(ExecutionMode.Fast, Then)]
    [InlineData(ExecutionMode.Fast, Await)]
    [InlineData(ExecutionMode.Friendly, Then)]
    [InlineData(ExecutionMode.Friendly, Await)]
    public void TheJobsAreKeptWhenTheRequestEndsACallAHostFunctionMakes(ExecutionMode mode, string source)
    {
        ScriptEngine engine = Make(mode, static e =>
        {
            JsValue noop = e.GetProperty(e.Global, "noop");
            e.InterruptKeepingJobs();
            e.Call(noop, default, [], Ct);
        });
        Assert.Throws<JsLimitException>(() => engine.Evaluate("var noop = () => {};" + source, "a.js", Ct));
        engine.RunJobs(Ct);
        Assert.Equal("b", Seen(engine));

        foreach (bool trace in new[] { false, true })
        {
            Assert.Equal("b", Replay(engine, trace).Value.AsString);
        }
    }

    [Theory]
    [InlineData(ExecutionMode.Fast)]
    [InlineData(ExecutionMode.Friendly)]
    public void APromiseTheHostResolvedRunsItsOtherReactions(ExecutionMode mode)
    {
        ScriptEngine engine = Make(mode, static e => e.InterruptKeepingJobs());
        JsRealm realm = engine.MainRealm;
        JsPromise promise = realm.NewPromise();
        realm.DefineData(realm.Global, "p", promise.Value);
        engine.Evaluate("var seen = []; p.then(() => { stop(); for (;;) {} }); p.then(() => seen.push('b'));", "a.js", Ct);
        Assert.Throws<JsLimitException>(() =>
        {
            promise.Resolve(default);
            engine.RunJobs(Ct);
        });
        engine.RunJobs(Ct);
        Assert.Equal("b", Seen(engine));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AStopTokenTheHostFunctionReadDoesNotChangeWhatIsKept(bool nested)
    {
        // With nesting, the function that calls back into script has read the token and the request is noticed by the script it
        // called: the run is ended a second time as that function returns, and must still know which form was asked for.
        ScriptEngine engine = Make(ExecutionMode.Fast, e =>
        {
            if (!nested)
            {
                _ = e.StopToken;
            }

            e.InterruptKeepingJobs();
        });
        engine.DefineGlobalFunction("nest", 1, (self, args) =>
        {
            _ = engine.StopToken;
            return engine.Call(args[0], default, [], Ct);
        });
        string source = nested ? Then.Replace("stop(); for (;;) {}", "nest(() => { stop(); for (;;) {} })", StringComparison.Ordinal) : Then;
        Assert.Throws<JsLimitException>(() => engine.Evaluate(source, "a.js", Ct));
        engine.RunJobs(Ct);
        Assert.Equal("b", Seen(engine));

        // Work that a function ended by its token had done in the engine cannot be replayed, with either form of interrupt.
        if (!nested)
        {
            Assert.Equal("b", Replay(engine, trace: false).Value.AsString);
        }
    }

    [Theory]
    [InlineData(ExecutionMode.Fast)]
    [InlineData(ExecutionMode.Friendly)]
    public void AChainThatHadQueuedItsNextJobGoesOnAtTheNextDrain(ExecutionMode mode)
    {
        bool keep = true;
        ScriptEngine engine = Make(mode, e =>
        {
            if (keep)
            {
                e.InterruptKeepingJobs();
            }
            else
            {
                e.Interrupt();
            }
        });
        Assert.Throws<JsLimitException>(() => engine.Evaluate(
            "var n = 0; Promise.resolve().then(function f() { n++; Promise.resolve().then(f); if (n % 100 === 0) stop(); });", "a.js", Ct));
        Assert.Throws<JsLimitException>(() => engine.RunJobs(Ct));

        // The watchdog's form still ends it.
        keep = false;
        Assert.Throws<JsLimitException>(() => engine.RunJobs(Ct));
        double at = engine.Evaluate("n", "b.js", Ct).AsNumber;
        engine.RunJobs(Ct);
        Assert.Equal(at, engine.Evaluate("n", "c.js", Ct).AsNumber);
        Replay(engine, trace: false);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WhenBothArePendingTheJobsAreDropped(bool keepingFirst)
    {
        ScriptEngine engine = Make(ExecutionMode.Fast, e =>
        {
            if (keepingFirst)
            {
                e.InterruptKeepingJobs();
                e.Interrupt();
            }
            else
            {
                e.Interrupt();
                e.InterruptKeepingJobs();
            }
        });
        Assert.Throws<JsLimitException>(() => engine.Evaluate(Then, "a.js", Ct));
        engine.RunJobs(Ct);
        Assert.Equal("", Seen(engine));
    }

    // The engine may take the first request at any moment, also while the second is being made: the second must not get lost.
    [Fact]
    public void AnInterruptMadeAsTheEngineTakesAKeepingOneIsNotLost()
    {
        var engine = new ScriptEngine();
        long entries = 0;
        long dropping = 0;
        bool done = false;
        var runner = new Thread(() =>
        {
            while (!Volatile.Read(ref done))
            {
                try
                {
                    engine.RunJobs(Ct);
                }
                catch (JsLimitException e)
                {
                    if (!e.KeepsJobs)
                    {
                        Interlocked.Increment(ref dropping);
                    }
                }

                Interlocked.Increment(ref entries);
            }
        });
        runner.Start();
        try
        {
            for (int round = 0; round < 50_000; round++)
            {
                long before = Interlocked.Read(ref dropping);
                engine.InterruptKeepingJobs();
                engine.Interrupt();

                // Two whole entry calls with nothing pending: whatever was going to stop for these requests has.
                long seen = -1;
                var spin = new SpinWait();
                while (Interlocked.Read(ref dropping) == before)
                {
                    if (!engine.IsInterruptPending)
                    {
                        long now = Interlocked.Read(ref entries);
                        if (seen < 0)
                        {
                            seen = now;
                        }
                        else if (now >= seen + 2)
                        {
                            break;
                        }
                    }

                    spin.SpinOnce(sleep1Threshold: -1);
                }

                Assert.True(Interlocked.Read(ref dropping) > before, $"Interrupt() was lost in round {round}");
            }
        }
        finally
        {
            Volatile.Write(ref done, true);
            runner.Join();
        }
    }

    [Theory]
    [InlineData(ExecutionMode.Fast)]
    [InlineData(ExecutionMode.Friendly)]
    public void TerminateStillDropsEverything(ExecutionMode mode)
    {
        var ran = new List<string>();
        ScriptEngine engine = Make(mode, static e =>
        {
            e.InterruptKeepingJobs();
            e.Terminate();
        });
        engine.DefineGlobalFunction("note", 0, (_, _) =>
        {
            ran.Add("b");
            return default;
        });
        Assert.Throws<JsLimitException>(() => engine.Evaluate(Then.Replace("seen.push('b')", "note()", StringComparison.Ordinal), "a.js", Ct));
        Assert.True(engine.IsTerminated);
        Assert.Equal(LimitKind.Terminated, Assert.Throws<JsLimitException>(() => engine.RunJobs(Ct)).Kind);
        Assert.Empty(ran);
        Assert.Empty(engine.AgentInternal.Jobs);
        ReplayResult replay = Replay(engine, trace: false, e =>
        {
            Define(e, static _ => { });
            e.DefineGlobalFunction("note", 0, static (_, _) => default);
        });
        Assert.Empty(replay.Engine!.AgentInternal.Jobs);
    }

    [Theory]
    [InlineData(ExecutionMode.Fast)]
    [InlineData(ExecutionMode.Friendly)]
    public void ARequestMadeWhileIdleEndsTheNextEntryCallAndLosesNoJob(ExecutionMode mode)
    {
        ScriptEngine engine = Make(mode, static _ => { });
        JsRealm realm = engine.MainRealm;
        JsPromise promise = realm.NewPromise();
        realm.DefineData(realm.Global, "p", promise.Value);
        engine.Evaluate("var seen = []; p.then(() => seen.push('b'));", "a.js", Ct);
        engine.InterruptKeepingJobs();
        Assert.True(engine.IsInterruptPending);
        Assert.True(engine.ClearInterrupt());
        Assert.False(engine.IsInterruptPending);

        promise.Resolve(default);
        engine.InterruptKeepingJobs();
        Assert.Throws<JsLimitException>(() => engine.RunJobs(Ct));
        engine.RunJobs(Ct);
        Assert.Equal("b", Seen(engine));
    }

    [Fact]
    public void ARejectionNotedBeforeTheStopIsStillReported()
    {
        ScriptEngine engine = Make(ExecutionMode.Fast, static e => e.InterruptKeepingJobs());
        Assert.Throws<JsLimitException>(() => engine.Evaluate("Promise.reject(1); stop(); for (;;) {}", "a.js", Ct));
        Assert.Equal(1, Assert.Throws<JsException>(() => engine.RunJobs(Ct)).Value.AsNumber);
        Replay(engine, trace: false);
    }

    [Fact]
    public void AStopFoundWhileTheEventLoopWaitsReplays()
    {
        using var waiting = new ManualResetEventSlim();
        ScriptEngine engine = Make(ExecutionMode.Fast, static _ => { });
        engine.Evaluate("var seen = ['a'];", "a.js", Ct);
        HostOperation pending = engine.StartHostOperation();
        engine.Dispatch(waiting.Set);
        var watchdog = new Thread(() =>
        {
            waiting.Wait(Ct);
            engine.InterruptKeepingJobs();
        });
        watchdog.Start();
        Assert.Throws<JsLimitException>(() => engine.RunUntilIdle(Ct));
        watchdog.Join();
        pending.Complete();
        Assert.Equal("a", Seen(engine));
        Assert.Equal("a", Replay(engine, trace: false).Value.AsString);
    }

    [Theory]
    [InlineData(ExecutionMode.Fast, Then)]
    [InlineData(ExecutionMode.Friendly, Await)]
    public void TheLimitSaysWhichWorkItEnded(ExecutionMode mode, string source)
    {
        ScriptEngine engine = Make(mode, static e => e.InterruptKeepingJobs(), static realm => realm.Engine.JobContext);
        engine.JobContext = "A";
        Assert.Equal("A", Assert.Throws<JsLimitException>(() => engine.Evaluate(source, "a.js", Ct)).JobContext);

        // The job's own context, not the one of the call that drains the queue.
        engine.JobContext = "B";
        engine.Evaluate("var q = Promise.resolve()", "b.js", Ct);
        var host = engine.MainRealm.NewPromise();
        engine.MainRealm.DefineData(engine.MainRealm.Global, "later", host.Value);
        engine.Evaluate("later.then(() => { for (;;) stop(); });", "c.js", Ct);
        engine.JobContext = "C";
        JsLimitException inJob = Assert.Throws<JsLimitException>(() =>
        {
            host.Resolve(default);
            engine.RunJobs(Ct);
        });
        Assert.Equal("B", inJob.JobContext);
        Assert.Equal("C", engine.JobContext);

        // Between entry calls nothing runs: the context of the call that is ended.
        engine.InterruptKeepingJobs();
        Assert.Equal("C", Assert.Throws<JsLimitException>(() => engine.RunJobs(Ct)).JobContext);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARecordingMadeByVersion160DropsTheJobsAsItDid(bool trace)
    {
        // Recorded by 1.6.0: Then, with stop() calling Interrupt(), then RunJobs and "seen.join()", which gave the empty string.
        const string Log =
            "T0VSTAIPCHN0b3AAAdwBdmFyIHNlZW4gPSBbXTsgdmFyIHAgPSBQcm9taXNlLnJlc29sdmUoKTsgcC50aGVuKCgpID0+IHsgc3RvcCgpOyBmb3IgKDs7KSB7fSB9KTsg" +
            "cC50aGVuKCgpID0+IHNlZW4ucHVzaCgnYicpKTsIYS5qcwsAAAhzdG9wAAAfCA4BSkV4ZWN1dGlvbiB3YXMgaW50ZXJydXB0ZWQgYnkgdGhlIGhvc3QDDgABFnNlZW4u" +
            "am9pbigpCGIuanMOAA==";
        ReplayResult replay = ScriptEngine.Replay(
            RecordLog.FromArray(Convert.FromBase64String(Log)),
            new ReplayOptions { Trace = trace, Configure = e => Define(e, static _ => { }) },
            Ct);
        Assert.True(replay.Divergence is null, replay.Divergence);
        Assert.Equal(3, replay.Entries);
        Assert.Equal("", replay.Value.AsString);
    }
}
