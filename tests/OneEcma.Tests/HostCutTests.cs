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
        foreach (string by in new[] { "clock", "cancel", "interrupt" })
        {
            foreach (string callee in new[] { "() => {}", "() => { for (let i = 0; i < 5000; i++) {} }" })
            {
                data.Add(by, callee, false);
                data.Add(by, callee, true);
            }
        }

        return data;
    }

    // A host loop of calls that spend no fuel, or some: it ends soon after the cause, and the replay after the same calls.
    [Theory]
    [MemberData(nameof(Cuts))]
    public void AHostLoopOfCallsEndsAndReplays(string by, string callee, bool again)
    {
        var clock = new TickHost();
        var work = new Work();
        ScriptEngine engine = Make(work, clock, new EngineLimits { WallClockMs = 1000 }, again);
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
                    }
                    else if (by == "cancel")
                    {
                        cancel.Cancel();
                    }
                    else
                    {
                        e.Interrupt();
                    }

                    // The timer that says when to look runs in real time.
                    if (by == "clock")
                    {
                        Thread.Sleep(1200);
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
            Assert.Equal(by == "clock" ? LimitKind.WallClock : LimitKind.Terminated, Assert.IsType<JsLimitException>(end).Kind);
        }

        // The log holds the calls the function made before the end: they are performed, and the last of them leaves its mark.
        ReplayResult r = Replay(engine, work, (_, _) => Assert.Fail("the function is not run"), again);
        Assert.Equal(calls, r.Engine.Evaluate("made", "b.js", Ct).AsNumber);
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
    [Fact]
    public void ASwallowedCutMarksTheLog()
    {
        var clock = new TickHost();
        var work = new Work();
        ScriptEngine engine = Make(work, clock, new EngineLimits { WallClockMs = 1000 });
        work.Body = (e, f) =>
        {
            clock.Advance(2000);
            Thread.Sleep(1200);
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
        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Configure = configure }, Ct);
        Assert.True(r.Divergence is null, r.Divergence);
        Assert.Equal(LimitKind.Terminated, r.Limit!.Kind);
    }
}
