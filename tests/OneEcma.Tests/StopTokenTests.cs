using RecursiveAI.OneEcma.Diagnostics;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>A host function that works for long watches <see cref="ScriptEngine.StopToken"/> and the run ends when it has returned.</summary>
public sealed class StopTokenTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class ClockHost : DefaultHost
    {
        private double _now = 1;

        public override double MonotonicMs() => Volatile.Read(ref _now);

        internal void Advance(double ms) => Volatile.Write(ref _now, _now + ms);
    }

    /// <summary>What the host function <c>work</c> does; a replay must not call it.</summary>
    private sealed class Work
    {
        internal Func<ScriptEngine, JsValue> Body = _ => default;
        internal int Calls;
        internal CancellationToken Seen;
    }

    private static ScriptEngine Make(Work work, ExecutionMode mode = ExecutionMode.Fast, double wallClockMs = 0, IJsHost? host = null)
        => new(new ScriptEngineOptions
        {
            Mode = mode,
            Host = host,
            Limits = new EngineLimits { WallClockMs = wallClockMs },
            Configure = e => e.DefineGlobalFunction("work", 0, (_, _) =>
            {
                work.Calls++;
                return work.Body(e);
            }),
        });

    private static void Fired(CancellationToken token) => Assert.True(token.WaitHandle.WaitOne(TimeSpan.FromSeconds(20)), "the token did not fire");

    private const string Script = "globalThis.seen = []; try { seen.push(work()); seen.push('after'); } catch (e) { seen.push('caught'); } finally { seen.push('finally'); }";

    private static string Seen(ScriptEngine e) => e.Evaluate("seen.join()", "seen.js", Ct).AsString;

    private static ReplayResult Replay(ScriptEngine engine, Work work)
    {
        Assert.Null(engine.RecordLog.NotReplayableReason);
        int calls = work.Calls;
        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions
        {
            Configure = e => e.DefineGlobalFunction("work", 0, (_, _) =>
            {
                work.Calls++;
                return default;
            }),
        }, Ct);
        Assert.True(r.Divergence is null, r.Divergence);
        Assert.Equal(calls, work.Calls);
        return r;
    }

    public static TheoryData<ExecutionMode, int> Outcomes()
    {
        var data = new TheoryData<ExecutionMode, int>();
        foreach (ExecutionMode mode in new[] { ExecutionMode.Fast, ExecutionMode.Friendly })
        {
            for (int outcome = 0; outcome < 3; outcome++)
            {
                data.Add(mode, outcome);
            }
        }

        return data;
    }

    // Return early, throw for the token, or fail in some other way.
    private static JsValue Leave(int outcome, CancellationToken token)
    {
        if (outcome == 1)
        {
            token.ThrowIfCancellationRequested();
        }

        return outcome == 2 ? throw new InvalidOperationException("gave up") : JsValue.FromString("early");
    }

    [Theory]
    [MemberData(nameof(Outcomes))]
    public void InterruptEndsTheRunAndTheEngineStaysUsable(ExecutionMode mode, int outcome)
    {
        var work = new Work();
        ScriptEngine engine = Make(work, mode);
        work.Body = e =>
        {
            work.Seen = e.StopToken;
            _ = Task.Run(e.Interrupt, Ct);
            Fired(work.Seen);
            return Leave(outcome, work.Seen);
        };
        JsLimitException x = Assert.Throws<JsLimitException>(() => engine.Evaluate(Script, "a.js", Ct));
        Assert.Equal(LimitKind.Terminated, x.Kind);
        Assert.False(engine.IsInterruptPending);
        Assert.False(engine.StopToken.IsCancellationRequested);
        Assert.Equal("", Seen(engine));

        ReplayResult r = Replay(engine, work);
        Assert.Null(r.Limit);
        Assert.Equal("", r.Value.AsString);
    }

    [Fact]
    public void TerminateEndsTheRunAndEveryLaterTokenIsCancelled()
    {
        var work = new Work();
        ScriptEngine engine = Make(work);
        work.Body = e =>
        {
            CancellationToken token = e.StopToken;
            _ = Task.Run(e.Terminate, Ct);
            Fired(token);
            return default;
        };
        Assert.Equal(LimitKind.Terminated, Assert.Throws<JsLimitException>(() => engine.Evaluate(Script, "a.js", Ct)).Kind);
        Assert.True(engine.StopToken.IsCancellationRequested);
        ReplayResult r = Replay(engine, work);
        Assert.Equal(LimitKind.Terminated, r.Limit!.Kind);
    }

    [Theory]
    [MemberData(nameof(Outcomes))]
    public void CancellingTheEvaluationEndsTheRun(ExecutionMode mode, int outcome)
    {
        var work = new Work();
        ScriptEngine engine = Make(work, mode);
        using var cancel = new CancellationTokenSource();
        work.Body = e =>
        {
            CancellationToken token = e.StopToken;
            cancel.CancelAfter(20);
            Fired(token);
            return Leave(outcome, token);
        };
        Assert.ThrowsAny<OperationCanceledException>(() => engine.Evaluate(Script, "a.js", cancel.Token));
        Assert.False(engine.StopToken.IsCancellationRequested);
        Assert.Equal("", Seen(engine));
        ReplayResult r = Replay(engine, work);
        Assert.Equal("", r.Value.AsString);
    }

    // Nothing in the engine runs while the host function waits: the token's own timer reads the host clock.
    [Theory]
    [MemberData(nameof(Outcomes))]
    public void TheWallClockLimitFiresTheTokenByTheHostClock(ExecutionMode mode, int outcome)
    {
        var work = new Work();
        var clock = new ClockHost();
        ScriptEngine engine = Make(work, mode, wallClockMs: 1000, host: clock);
        work.Body = e =>
        {
            CancellationToken token = e.StopToken;
            Assert.False(token.WaitHandle.WaitOne(1100), "the host clock has not moved");
            clock.Advance(2000);
            Fired(token);
            return Leave(outcome, token);
        };
        JsLimitException x = Assert.Throws<JsLimitException>(() => engine.Evaluate(Script, "a.js", Ct));
        Assert.Equal(LimitKind.WallClock, x.Kind);
        ReplayResult r = Replay(engine, work);
        Assert.Equal(x.Message, r.Limit!.Message);
    }

    [Theory]
    [InlineData(ExecutionMode.Fast)]
    [InlineData(ExecutionMode.Friendly)]
    public void ABudgetHasATokenOfItsOwn(ExecutionMode mode)
    {
        var work = new Work();
        var clock = new ClockHost();
        var limits = new EngineLimits { WallClockMs = 1000 };
        ScriptEngine engine = new(new ScriptEngineOptions
        {
            Mode = mode,
            Host = clock,
            Limits = limits,
            Configure = e => e.DefineGlobalFunction("work", 0, (_, _) => work.Body(e)),
        });
        work.Body = e =>
        {
            work.Seen = e.StopToken;
            clock.Advance(1500);
            Fired(work.Seen);
            return default;
        };

        Assert.Equal(LimitKind.WallClock, Assert.Throws<JsLimitException>(() => engine.RunWithBudget(() => engine.Evaluate(Script, "a.js", Ct))).Kind);
        CancellationToken budgeted = work.Seen;
        work.Body = e =>
        {
            work.Seen = e.StopToken;
            return JsValue.FromString("done");
        };
        Assert.Equal("done", engine.RunWithBudget(() => engine.Evaluate("work()", "b.js", Ct)).AsString);
        Assert.NotEqual(budgeted, work.Seen);
        Assert.False(work.Seen.IsCancellationRequested);
        Assert.Null(engine.RecordLog.NotReplayableReason);
        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Limits = limits, Configure = e => e.DefineGlobalFunction("work", 0, (_, _) => default) }, Ct);
        Assert.Null(r.Divergence);
        Assert.Equal("done", r.Value.AsString);
    }

    [Fact]
    public void ReadingTheTokenLeavesNoTraceInTheLog()
    {
        static byte[] Run(bool read)
        {
            var work = new Work { Body = e => JsValue.FromNumber(read && e.StopToken.IsCancellationRequested ? 2 : 1) };
            ScriptEngine engine = Make(work, wallClockMs: 60_000, host: new ClockHost());
            engine.Evaluate("work() + work()", "a.js", Ct);
            return engine.RecordLog.ToArray();
        }

        Assert.Equal(Run(false), Run(true));
    }

    [Fact]
    public void AnInterruptWhileIdleCancelsTheTokenAndCanBeWithdrawn()
    {
        var work = new Work();
        ScriptEngine engine = Make(work);
        CancellationToken token = engine.StopToken;
        engine.Interrupt();
        Assert.True(token.IsCancellationRequested);
        Assert.True(engine.ClearInterrupt());
        Assert.False(engine.StopToken.IsCancellationRequested);

        engine.Interrupt();
        Assert.True(engine.StopToken.IsCancellationRequested);
        Assert.Throws<JsLimitException>(() => engine.Evaluate("1", "a.js", Ct));
        Assert.False(engine.StopToken.IsCancellationRequested);

        work.Body = e =>
        {
            CancellationToken mine = e.StopToken;
            e.Interrupt();
            Assert.True(mine.IsCancellationRequested);
            Assert.False(e.ClearInterrupt());
            return default;
        };
        Assert.Throws<JsLimitException>(() => engine.Evaluate("work()", "b.js", Ct));
        Assert.Equal(2, engine.Evaluate("1 + 1", "c.js", Ct).AsNumber);
    }

    // The function calls back into script, the interrupt ends that script, and the function swallows the limit.
    [Fact]
    public void AFiredTokenEndsTheRunAlsoWhenTheLimitWasSwallowed()
    {
        var work = new Work();
        ScriptEngine engine = Make(work);
        work.Body = e =>
        {
            _ = e.StopToken;
            e.Interrupt();
            try
            {
                e.Evaluate("for (;;) {}", "inner.js", Ct);
            }
            catch (JsLimitException)
            {
            }

            return default;
        };
        Assert.Equal(LimitKind.Terminated, Assert.Throws<JsLimitException>(() => engine.Evaluate(Script, "a.js", Ct)).Kind);
        Assert.Equal("", Seen(engine));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ATaskThatWatchedTheTokenIsNotSeenByScript(bool interrupt)
    {
        var work = new Work();
        ScriptEngine engine = Make(work);
        using var cancel = new CancellationTokenSource();
        work.Body = e =>
        {
            CancellationToken token = e.StopToken;
            return JsMarshal.FromTask(e.MainRealm, "work", async () =>
            {
                await Task.Yield();
                if (interrupt)
                {
                    e.Interrupt();
                }
                else
                {
                    cancel.CancelAfter(20);
                }

                Fired(token);
                return 1;
            }, (_, n) => JsValue.FromNumber(n));
        };
        engine.Evaluate("globalThis.seen = []; work().then(() => seen.push('value'), () => seen.push('error'));", "a.js", Ct);
        if (interrupt)
        {
            Assert.Equal(LimitKind.Terminated, (await Assert.ThrowsAsync<JsLimitException>(() => engine.RunUntilIdleAsync(cancel.Token))).Kind);
        }
        else
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.RunUntilIdleAsync(cancel.Token));
        }

        engine.RunUntilIdle(Ct);
        Assert.Equal("", Seen(engine));
        Assert.False(engine.StopToken.IsCancellationRequested);
    }

    [Fact]
    public void AnInterruptDoesNotLoseWorkQueuedForTheLoop()
    {
        var work = new Work();
        ScriptEngine engine = Make(work);
        work.Body = e => JsMarshal.FromTask(e.MainRealm, "work", async () =>
        {
            await Task.Yield();
            return 7;
        }, (_, n) => JsValue.FromNumber(n));
        engine.Evaluate("work().then(v => { globalThis.got = v; });", "a.js", Ct);
        engine.Interrupt();
        Assert.Throws<JsLimitException>(() => engine.RunUntilIdle(Ct));
        engine.RunUntilIdle(Ct);
        Assert.Equal(7, engine.Evaluate("got", "b.js", Ct).AsNumber);
    }

    // A budget the function opened only happens again if the function runs again, where its token would not fire. A call into the
    // engine made after the token fired is refused before it starts, and leaves nothing to repeat. The token's timer and the
    // engine's own come due together, in either order, so the test makes each of them first.
    [Theory]
    [InlineData("budget", false)]
    [InlineData("budget", true)]
    [InlineData("loop", false)]
    [InlineData("loop", true)]
    [InlineData("evaluate", false)]
    [InlineData("evaluate", true)]
    public void AReplayOfWorkAfterTheStopIsExactOrRefused(string act, bool alarmFirst)
    {
        var work = new Work();
        var clock = new ClockHost();

        // Long enough that neither timer comes due by itself while the test runs.
        ScriptEngine engine = Make(work, wallClockMs: 600_000, host: clock);
        work.Body = e =>
        {
            if (act == "budget")
            {
                e.RunWithBudget(() => e.Evaluate("1", "b.js", Ct));
            }

            clock.Advance(1_000_000);
            if (alarmFirst)
            {
                e.AgentInternal.Alarm.Ring();
            }

            // The deadline has passed on the host clock, so the token fires as it is read.
            Assert.True(e.StopToken.IsCancellationRequested);
            Assert.Equal(alarmFirst, e.AgentInternal.Alarm.Rung);
            if (act != "budget")
            {
                try
                {
                    e.Evaluate(act == "loop" ? "for (;;) {}" : "Math.abs(1)", "inner.js", Ct);
                }
                catch (JsLimitException)
                {
                }
            }

            return default;
        };
        Assert.Equal(LimitKind.WallClock, Assert.Throws<JsLimitException>(() => engine.Evaluate(Script, "a.js", Ct)).Kind);
        if (act == "budget")
        {
            Assert.False(engine.RecordLog.IsReplayable);
        }
        else
        {
            Assert.Equal(LimitKind.WallClock, Replay(engine, work).Limit!.Kind);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ATaskThatReadsTheTokenLateIsNotSeenByScript(bool onAWorker)
    {
        var work = new Work();
        using var cancel = new CancellationTokenSource();
        ScriptEngine engine = Make(work);
        work.Body = e => JsMarshal.FromTask(e.MainRealm, "work", async () =>
        {
            int Early()
            {
                CancellationToken token = e.StopToken;
                cancel.Cancel();
                Fired(token);
                return 1;
            }

            if (onAWorker)
            {
                return await Task.Run(Early, Ct);
            }

            await Task.Yield();
            return Early();
        }, (_, n) => JsValue.FromNumber(n));
        engine.Evaluate("globalThis.seen = []; work().then(() => seen.push('value'), () => seen.push('error'));", "a.js", Ct);
        Assert.ThrowsAny<OperationCanceledException>(() => engine.RunUntilIdle(cancel.Token));
        engine.RunUntilIdle(Ct);
        Assert.Equal("", Seen(engine));
    }

    // Without any token: the action the loop was about to run when it found the request is still there afterwards.
    [Fact]
    public void AnInterruptDoesNotLoseQueuedWork()
    {
        ScriptEngine engine = Make(new Work());
        int ran = 0;
        engine.Dispatch(() => ran++);
        engine.Dispatch(() => ran += 10);
        engine.Interrupt();
        Assert.Throws<JsLimitException>(() => engine.RunUntilIdle(Ct));
        engine.RunUntilIdle(Ct);
        Assert.Equal(11, ran);
    }

    // Its own budget running out of time is for the host function to handle: the run around it goes on.
    [Fact]
    public void ABudgetTheFunctionOpenedItselfIsItsOwn()
    {
        var clock = new ClockHost();
        var limits = new EngineLimits { WallClockMs = 10_000 };
        ScriptEngine engine = new(new ScriptEngineOptions
        {
            Host = clock,
            Limits = limits,
            Configure = e => e.DefineGlobalFunction("work", 0, (_, _) =>
            {
                limits.WallClockMs = 1000;
                try
                {
                    e.RunWithBudget(() =>
                    {
                        CancellationToken token = e.StopToken;
                        clock.Advance(1500);
                        Fired(token);
                        token.ThrowIfCancellationRequested();
                    });
                }
                catch (OperationCanceledException)
                {
                }

                return JsValue.FromString("handled");
            }),
        });
        Assert.Equal("handled", engine.Evaluate("work()", "a.js", Ct).AsString);
    }

    // After an await a task runs a callback with a budget of its own, which runs out in a host function that read the token.
    [Fact]
    public void ATaskKeepsItsResultAfterItsOwnBudgetRanOut()
    {
        var clock = new ClockHost();
        var limits = new EngineLimits { WallClockMs = 10_000 };
        ScriptEngine engine = new(new ScriptEngineOptions { Host = clock, Limits = limits });
        engine.DefineGlobalFunction("slow", 0, (_, _) =>
        {
            CancellationToken token = engine.StopToken;
            clock.Advance(1500);
            Fired(token);
            return default;
        });
        engine.DefineGlobalFunction("work", 0, (_, _) => JsMarshal.FromTask(engine.MainRealm, "work", async () =>
        {
            await Task.Yield();
            limits.WallClockMs = 1000;
            try
            {
                engine.RunWithBudget(() => engine.Evaluate("slow()", "cb.js", Ct));
            }
            catch (JsLimitException)
            {
            }

            limits.WallClockMs = 10_000;
            return "done";
        }, (_, s) => JsValue.FromString(s)));
        engine.Evaluate("globalThis.got = 'pending'; work().then(v => got = v);", "a.js", Ct);
        engine.RunUntilIdle(Ct);
        Assert.Equal("done", engine.Evaluate("got", "b.js", Ct).AsString);
    }

    [Fact]
    public void WhatWasCutShortInOneRunDoesNotMarkALaterStop()
    {
        var clock = new ClockHost();
        var limits = new EngineLimits { WallClockMs = 1000 };
        ScriptEngine engine = new(new ScriptEngineOptions { Host = clock, Limits = limits });
        engine.DefineGlobalFunction("cut", 0, (_, _) =>
        {
            long fuel = limits.Fuel;
            limits.Fuel = 1000;
            try
            {
                engine.RunWithBudget(() => engine.Evaluate("for (;;) {}", "loop.js", Ct));
            }
            catch (JsLimitException)
            {
            }

            limits.Fuel = fuel;
            return default;
        });
        engine.DefineGlobalFunction("slow", 0, (_, _) =>
        {
            CancellationToken token = engine.StopToken;
            clock.Advance(2000);
            Fired(token);
            return default;
        });
        engine.Evaluate("cut()", "a.js", Ct);
        Assert.Throws<JsLimitException>(() => engine.Evaluate("slow()", "b.js", Ct));
        Assert.Null(engine.RecordLog.NotReplayableReason);
    }

    [Fact]
    public void ATaskPastTheWallClockEndsTheRunAndReplays()
    {
        var work = new Work();
        var clock = new ClockHost();
        ScriptEngine engine = Make(work, wallClockMs: 1000, host: clock);
        work.Body = e =>
        {
            CancellationToken token = e.StopToken;
            return JsMarshal.FromTask(e.MainRealm, "work", async () =>
            {
                await Task.Yield();
                clock.Advance(2000);
                Fired(token);
            });
        };
        engine.Evaluate("work().then(() => { globalThis.seen = 1; });", "a.js", Ct);
        Assert.Equal(LimitKind.WallClock, Assert.Throws<JsLimitException>(() => engine.RunUntilIdle(Ct)).Kind);
        ReplayResult r = Replay(engine, work);
        Assert.Equal(LimitKind.WallClock, r.Limit!.Kind);
    }
}
