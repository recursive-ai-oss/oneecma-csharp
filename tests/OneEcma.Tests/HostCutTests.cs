using RecursiveAI.OneEcma.Diagnostics;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Limits of a run met under a host function: its own calls into script and its charges end at them, and a replay ends at the same
/// place without looking at a clock.
/// </summary>
public sealed class HostCutTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Every reading moves the clock on by a millisecond.
    private sealed class TickHost : DefaultHost
    {
        private double _now;

        public override double MonotonicMs() => Volatile.Read(ref _now);

        internal void Advance(double ms) => Volatile.Write(ref _now, _now + ms);
    }

    // The alarm that has the engine look at the clock is rung by a timer in real time, which may be late. A test that needs the next
    // look to happen waits for the ring.
    private static void AwaitAlarm(ScriptEngine e)
        => Assert.True(SpinWait.SpinUntil(() => e.AgentInternal.Alarm.Rung, TimeSpan.FromSeconds(60)), "the alarm did not ring");

    private sealed class Work
    {
        internal Action<ScriptEngine, JsValue> Body = (_, _) => { };
    }

    private const string Script = "globalThis.n = 0; try { work(SCRIPT) } finally { n = -1 }";

    private static ScriptEngine Make(Work work, TickHost clock, EngineLimits limits, bool again = false)
        => new(new ScriptEngineOptions
        {
            Host = clock,
            Limits = limits,
            Configure = e => e.MainRealm.DefineData(e.Global, "work", JsValue.FromObject(e.MainRealm.NewFunction("work", 1, (_, a) =>
            {
                work.Body(e, a[0]);
                return default;
            }, again))),
        });

    private static ReplayResult Replay(ScriptEngine engine, Work work, Action<ScriptEngine, JsValue> body, bool again)
    {
        Assert.Null(engine.RecordLog.NotReplayableReason);
        work.Body = body;
        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions
        {
            Trace = false,
            Configure = e => e.MainRealm.DefineData(e.Global, "work", JsValue.FromObject(e.MainRealm.NewFunction("work", 1, (_, a) =>
            {
                work.Body(e, a[0]);
                return default;
            }, again))),
        }, Ct);
        Assert.True(r.Divergence is null, r.Divergence);
        return r;
    }

    public static TheoryData<string, string, bool> Cuts()
    {
        var data = new TheoryData<string, string, bool>();
        foreach (string by in new[] { "clock", "late alarm", "cancel", "interrupt" })
        {
            foreach (string callee in new[] { "() => {}", "() => { for (let i = 0; i < 5000; i++) {} }" })
            {
                data.Add(by, callee, false);
                data.Add(by, callee, true);
            }
        }

        return data;
    }

    // A host loop of calls that spend no fuel, or some: it ends soon after the cause, and the replay after the same calls. With the
    // clock past the limit, either the alarm has rung and the next call is refused, or it has not and script runs on to its next
    // look at the clock ("late alarm").
    [Theory]
    [MemberData(nameof(Cuts))]
    public void AHostLoopOfCallsEndsAndReplays(string by, string callee, bool again)
    {
        var clock = new TickHost();
        var work = new Work();
        // For the late alarm, a limit whose timer does not come due while the test runs: only the host clock passes it.
        bool late = by == "late alarm";
        ScriptEngine engine = Make(work, clock, new EngineLimits { WallClockMs = late ? 600_000 : 1000 }, again);
        using var cancel = new CancellationTokenSource();
        int calls = 0;
        work.Body = (e, f) =>
        {
            for (; calls < 100_000; calls++)
            {
                if (calls == 20)
                {
                    if (by == "clock")
                    {
                        clock.Advance(2000);
                        AwaitAlarm(e);
                    }
                    else if (late)
                    {
                        clock.Advance(1_000_000);
                    }
                    else if (by == "cancel")
                    {
                        cancel.Cancel();
                    }
                    else
                    {
                        e.Interrupt();
                    }
                }

                e.Call(f, default, default, default);
            }
        };

        Exception end = Assert.ThrowsAny<Exception>(() => engine.Evaluate("globalThis.made = 0; " + Script.Replace("SCRIPT", "() => { made++; (" + callee + ")() }", StringComparison.Ordinal), "a.js", cancel.Token));
        Assert.True(calls < 100_000, "nothing ended the loop");
        if (by == "cancel")
        {
            Assert.IsAssignableFrom<OperationCanceledException>(end);
        }
        else
        {
            Assert.Equal(by == "interrupt" ? LimitKind.Terminated : LimitKind.WallClock, Assert.IsType<JsLimitException>(end).Kind);
        }

        // The log holds the calls the function made before the end: they are performed, and the last of them leaves its mark.
        ReplayResult r = Replay(engine, work, (_, _) => Assert.Fail("the function is not run"), again);
        // The replay ends in the state the recorded run ended in.
        double made = engine.Global.Get("made").AsNumber;
        Assert.Equal(made, r.Engine.Global.Get("made").AsNumber);
        Assert.Equal(engine.Global.Get("n").AsNumber, r.Engine.Global.Get("n").AsNumber);

        // A refused call leaves no mark. A call that began before the look has left one, though the loop never saw it finish; only the
        // call that loops long enough to meet a look by itself is sure to be that one.
        if (!late)
        {
            Assert.Equal(20, calls);
            Assert.Equal(20, made);
        }
        else if (callee != "() => {}")
        {
            Assert.Equal(20, calls);
            Assert.Equal(21, made);
        }
        else
        {
            Assert.InRange(made - calls, 0, 1);
        }
    }

    [Theory]
    [InlineData("for (;;) {}", true, false)]
    [InlineData("for (;;) {}", false, true)]
    [InlineData("for (;;) Math.abs(1)", true, false)]
    [InlineData("for (;;) Math.abs(1)", false, true)]
    public void ACallWithoutAnEndIsCutInTheReplayToo(string body, bool cancelled, bool again)
    {
        var work = new Work { Body = (e, f) => e.Call(f, default, default, default) };
        var engine = new ScriptEngine(new ScriptEngineOptions
        {
            Limits = new EngineLimits { WallClockMs = cancelled ? 0 : 200, Fuel = long.MaxValue / 4 },
            Configure = e => e.MainRealm.DefineData(e.Global, "work", JsValue.FromObject(e.MainRealm.NewFunction("work", 1, (_, a) =>
            {
                work.Body(e, a[0]);
                return default;
            }, again))),
        });
        using var cancel = new CancellationTokenSource();
        if (cancelled)
        {
            cancel.CancelAfter(200);
        }

        Assert.ThrowsAny<Exception>(() => engine.Evaluate("work(() => { " + body + " })", "a.js", cancel.Token));
        Replay(engine, work, work.Body, again);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHostLoopOfChargesReplays(bool again)
    {
        var clock = new TickHost();
        Action<ScriptEngine, JsValue> charge = (e, _) =>
        {
            for (int i = 0; i < 100; i++)
            {
                if (i == 10)
                {
                    clock.Advance(2000);
                }

                e.ChargeSteps(5000);
            }
        };
        var work = new Work { Body = charge };
        ScriptEngine engine = Make(work, clock, new EngineLimits { WallClockMs = 1000 }, again);
        Assert.Equal(LimitKind.WallClock, Assert.Throws<JsLimitException>(() => engine.Evaluate(Script.Replace("SCRIPT", "0", StringComparison.Ordinal), "a.js", Ct)).Kind);
        ReplayResult r = Replay(engine, work, charge, again);
        Assert.Equal(LimitKind.WallClock, r.Limit!.Kind);
    }

    // The function goes on after the limit of the run ended a call it made, and a replay would not run it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASwallowedCutMarksTheLog(bool again)
    {
        var clock = new TickHost();
        var work = new Work();
        ScriptEngine engine = Make(work, clock, new EngineLimits { WallClockMs = 1000 }, again);
        work.Body = (e, f) =>
        {
            clock.Advance(2000);
            AwaitAlarm(e);
            try
            {
                e.Call(f, default, default, default);
            }
            catch (JsLimitException)
            {
            }
        };
        Record.Exception(() => engine.Evaluate(Script.Replace("SCRIPT", "() => {}", StringComparison.Ordinal), "a.js", Ct));
        Assert.False(engine.RecordLog.IsReplayable);
    }

    // Every level of a recursion through a host function read the stop token, so each one ends by it on the way out. Exceptions
    // thrown again from nested catch blocks would use far more stack than going down did, and end the process.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStopDeepInHostCallsUnwinds(bool recorded)
    {
        const int Depth = 1500;
        Exception? end = null;
        int reached = 0;
        var thread = new Thread(
            () =>
            {
                var engine = new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { MaxNativeDepth = 2 * Depth, MaxCallDepth = 4 * Depth } });
                engine.DefineGlobalFunction("down", 1, (self, a) =>
                {
                    Assert.False(engine.StopToken.IsCancellationRequested);
                    if (++reached == Depth)
                    {
                        engine.Interrupt();
                        return default;
                    }

                    return engine.Call(a[0], default, default, default);
                });
                if (!recorded)
                {
                    engine.RecordLog.MarkNotReplayable("a test");
                }

                end = Record.Exception(() => engine.Evaluate("function f() { down(f) } f()", "a.js", Ct));
            },
            64 << 20);
        thread.Start();
        thread.Join();
        Assert.Equal(Depth, reached);
        Assert.Equal(LimitKind.Terminated, Assert.IsType<JsLimitException>(end).Kind);
    }

    private sealed class HookHost : DefaultHost
    {
        internal Action? Rejected;
        internal Action? Enqueued;

        public override void PromiseRejectionTracker(JsObject promise, bool handled) => Interlocked.Exchange(ref Rejected, null)?.Invoke();

        public override void JobEnqueued() => Interlocked.Exchange(ref Enqueued, null)?.Invoke();
    }

    // A call from a hook cannot be repeated by a replay, and says so also when a stop is waiting for it.
    [Theory]
    [InlineData("Promise.reject(1)")]
    [InlineData("Promise.resolve().then(() => {})")]
    public void AHookThatCallsInWithAStopPendingMarksTheLog(string script)
    {
        var host = new HookHost();
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host, ThrowOnUnhandledRejection = false });
        Action act = () =>
        {
            engine.Interrupt();
            engine.Evaluate("1", "hook.js", Ct);
        };
        host.Rejected = host.Enqueued = act;
        Record.Exception(() => engine.Evaluate(script, "a.js", Ct));
        Assert.False(engine.RecordLog.IsReplayable);
    }

    // Host functions run unrecorded then, and their loops must still meet the clock.
    [Fact]
    public void AHostLoopEndsAlsoWhenTheLogCannotReplay()
    {
        var clock = new TickHost();
        var work = new Work();
        ScriptEngine engine = Make(work, clock, new EngineLimits { WallClockMs = 1000 });
        engine.RecordLog.MarkNotReplayable("a test");
        work.Body = (e, f) =>
        {
            clock.Advance(2000);
            var real = System.Diagnostics.Stopwatch.StartNew();
            while (real.Elapsed < TimeSpan.FromSeconds(20))
            {
                e.Call(f, default, default, default);
            }
        };
        JsLimitException x = Assert.Throws<JsLimitException>(() => engine.Evaluate(Script.Replace("SCRIPT", "() => {}", StringComparison.Ordinal), "a.js", Ct));
        Assert.Equal(LimitKind.WallClock, x.Kind);
    }

    // A log that ends in a stop token's event ends there, not where the replay's own clock runs out.
    [Fact]
    public void AReplayWithAClockOfItsOwnReachesTheStopOfAToken()
    {
        var clock = new TickHost();
        Action<ScriptEngine> configure = e => e.DefineGlobalFunction("work", 0, (_, _) =>
        {
            // Past the deadline already, so the token fires as it is read.
            clock.Advance(1_000_000);
            Assert.True(e.StopToken.IsCancellationRequested);
            return default;
        });
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = clock, Limits = new EngineLimits { WallClockMs = 600_000 }, Configure = configure });
        Assert.Throws<JsLimitException>(() => engine.Evaluate("for (let i = 0; i < 3000000; i++) {} work()", "a.js", Ct));
        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Configure = configure, Limits = new EngineLimits { WallClockMs = 1 }, Trace = false }, Ct);
        Assert.True(r.Divergence is null, r.Divergence);
    }

    private sealed class QueueHost : DefaultHost, IJsJobQueueHost
    {
        public void EnqueuePromiseJob(HostJob job) => job.Run();

        public void EnqueueFinalizationRegistryCleanupJob(HostJob job) => job.Run();
    }

    // The host's queue puts an event of its own at the start of the log, before those of what Configure defines.
    [Fact]
    public void AFunctionDefinedInConfigureRunsAgainUnderAHostQueue()
    {
        Action<ScriptEngine> configure = e => e.DefineGlobalFunction("otherRealm", 0, (_, _) => e.CreateRealm().Evaluate("globalThis", "r.js"));
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = new QueueHost(), Configure = configure });
        engine.Evaluate("const other = otherRealm();", "a.js", Ct);
        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Configure = configure }, Ct);
        Assert.True(r.Divergence is null, r.Divergence);
    }

    // The event loop finds the request between entry calls: the log ends a run there that nothing started.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStopFoundByTheEventLoopReplays(bool terminate)
    {
        var tcs = new TaskCompletionSource();
        Action<ScriptEngine> configure = e => e.DefineGlobalFunction("work", 0, (_, _) => JsMarshal.FromTask(e.MainRealm, "work", () => tcs.Task));
        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = configure });
        engine.Evaluate("work()", "a.js", Ct);
        Task run = engine.RunUntilIdleAsync(Ct);
        if (terminate)
        {
            engine.Terminate();
        }
        else
        {
            engine.Interrupt();
        }

        tcs.SetResult();
        await Assert.ThrowsAsync<JsLimitException>(() => run);

        // The stop found at the next entry call has a number that counts the looks of the loop, which the replay did not make.
        if (!terminate)
        {
            engine.Interrupt();
        }

        Assert.Throws<JsLimitException>(() => engine.Evaluate("1", "b.js", Ct));
        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Configure = configure }, Ct);
        Assert.True(r.Divergence is null, r.Divergence);
        Assert.Equal(LimitKind.Terminated, r.Limit!.Kind);
    }
}
