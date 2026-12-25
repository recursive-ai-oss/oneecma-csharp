namespace RecursiveAI.OneEcma.Tests;

/// <summary>A host's own work and memory count against the script's budget, and a recorded run replays with them.</summary>
public sealed class HostChargeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static EngineLimits Limits() => new() { Fuel = 100_000, MaxAllocatedBytes = 1 << 20 };

    private static void Configure(ScriptEngine e)
    {
        e.DefineGlobalFunction("work", 1, (_, a) => { e.ChargeSteps((long)a[0].AsNumber); return JsValue.FromNumber(1); });
        e.DefineGlobalFunction("take", 1, (_, a) => { e.ChargeMemory((long)a[0].AsNumber); return JsValue.FromNumber(1); });
        e.DefineGlobalFunction("give", 1, (_, a) => { e.ReleaseMemory((long)a[0].AsNumber); return JsValue.FromNumber(1); });

        // Returns a new buffer, so a replay runs it again and its charge is matched with the recorded one.
        e.DefineGlobalFunction("buffer", 1, (_, a) =>
        {
            int n = (int)a[0].AsNumber;
            e.ChargeMemory(n);
            return JsValue.FromObject(e.MainRealm.NewArrayBuffer(new byte[n], charge: false));
        });

        // Catches the limit and answers with data.
        e.DefineGlobalFunction("tryTake", 1, (_, a) =>
        {
            try
            {
                e.ChargeMemory((long)a[0].AsNumber);
                return JsValue.FromNumber(1);
            }
            catch (JsLimitException)
            {
                return JsValue.FromNumber(0);
            }
        });

        // Charges after an await, in the host's continuation: once for a result that is data, once for one that is not.
        e.DefineGlobalFunction("later", 1, (_, a) =>
        {
            long bytes = (long)a[0].AsNumber;
            return JsMarshal.FromTask(e.MainRealm, "later", () => ChargeLater(e, bytes), (_, n) => JsValue.FromNumber(n));
        });
        e.DefineGlobalFunction("laterBuffer", 1, (_, a) =>
        {
            long bytes = (long)a[0].AsNumber;
            return JsMarshal.FromTask(e.MainRealm, "laterBuffer", () => ChargeLater(e, bytes), (realm, n) => JsValue.FromObject(realm.NewArrayBuffer(new byte[n], charge: false)));
        });

        foreach (var (name, steps, early) in new[] { ("takeThenWait", false, true), ("waitThenTake", false, false), ("workThenWait", true, true), ("waitThenWork", true, false) })
        {
            e.DefineGlobalFunction(name, 1, (_, a) =>
            {
                long n = (long)a[0].AsNumber;
                return JsMarshal.FromTask(e.MainRealm, name, () => Charging(e, n, steps, early), (_, v) => JsValue.FromNumber(v));
            });
        }

        e.DefineGlobalFunction("interrupted", 0, (_, _) => JsMarshal.FromTask(e.MainRealm, "interrupted", () => Interrupted(e)));
    }

    private static async Task<int> Charging(ScriptEngine e, long amount, bool steps, bool early)
    {
        if (!early)
        {
            await Task.Yield();
        }

        if (steps)
        {
            e.ChargeSteps(amount);
        }
        else
        {
            e.ChargeMemory(amount);
        }

        await Task.Yield();
        return 1;
    }

    private static async Task Interrupted(ScriptEngine e)
    {
        await Task.Yield();
        e.Interrupt();
        e.ChargeSteps(50_000);
    }

    private static async Task<int> ChargeLater(ScriptEngine e, long bytes)
    {
        await Task.Yield();
        e.ChargeMemory(bytes);
        return (int)bytes;
    }

    private static ScriptEngine Engine() => new(new ScriptEngineOptions { Limits = Limits(), Configure = Configure });

    private static ReplayResult Replay(ScriptEngine engine)
    {
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);
        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Limits = Limits(), Configure = Configure }, Ct);
        Assert.Null(r.Divergence);
        return r;
    }

    [Theory]
    [InlineData("for (;;) { try { work(30000) } catch (e) {} }", LimitKind.Fuel)]
    [InlineData("try { work(9007199254740991) } catch (e) {}", LimitKind.Fuel)]
    [InlineData("for (;;) { try { take(300000) } catch (e) {} }", LimitKind.Memory)]
    [InlineData("var keep = []; for (;;) keep.push(buffer(300000));", LimitKind.Memory)]
    public void ARunEndedByAHostChargeReplaysToTheSameEnd(string source, LimitKind kind)
    {
        ScriptEngine engine = Engine();
        JsLimitException recorded = Assert.Throws<JsLimitException>(() => engine.Evaluate(source, "t.js", Ct));
        Assert.Equal(kind, recorded.Kind);

        ReplayResult r = Replay(engine);
        Assert.Equal(recorded.Kind, r.Limit?.Kind);
        Assert.Equal(recorded.Message, r.Limit?.Message);
    }

    [Theory]
    [InlineData("var n = 0; for (var i = 0; i < 50; i++) { n += work(1000); take(500000); give(500000); } n", "50")]
    [InlineData("var b = buffer(600000); take(100); b.byteLength", "600000")]
    [InlineData("[tryTake(2000000), tryTake(1000)].join()", "0,1")]
    public void ARunWithinItsLimitsReplaysToTheSameValue(string source, string expected)
    {
        ScriptEngine engine = Engine();
        Assert.Equal(expected, engine.ToDisplayString(engine.Evaluate(source, "t.js", Ct)));

        ReplayResult r = Replay(engine);
        Assert.Null(r.Limit);
        Assert.Equal(expected, r.Engine.ToDisplayString(r.Value));
    }

    // In a budget the engine goes on after the limit, so the function it passed through runs again in the replay.
    [Theory]
    [InlineData("work(200000)")]
    [InlineData("take(2000000)")]
    public void ALimitFromAChargeInABudgetReplaysAndTheNextCallRuns(string source)
    {
        ScriptEngine engine = Engine();
        JsLimitException recorded = engine.RunWithBudget(
            () => Assert.Throws<JsLimitException>(() => engine.Evaluate(source, "a.js", Ct)),
            freshAllocation: true);
        engine.Evaluate("take(10) + work(10)", "b.js", Ct);

        ReplayResult r = Replay(engine);
        Assert.Null(r.Limit);
        Assert.Equal("2", r.Engine.ToDisplayString(r.Value));
        Assert.NotNull(recorded);
    }

    [Theory]
    [InlineData("return await later(1000);")]
    [InlineData("return (await laterBuffer(1000)).byteLength;")]
    public async Task AChargeAfterAnAwaitIsReplayed(string source)
    {
        ScriptEngine engine = Engine();
        string recorded = await Outcome(engine, engine.EvaluateAsyncBody(source, "t.js", Ct));
        ReplayResult r = Replay(engine);
        Assert.Equal(recorded, await Outcome(r.Engine, JsValue.FromObject(r.Engine.EntryPromise(0)!)));
    }

    private static async Task<string> Outcome(ScriptEngine engine, JsValue promise)
        => engine.ToDisplayString(await engine.AwaitAsync(promise, Ct));

    [Theory]
    [InlineData("takeThenWait(2000000)", LimitKind.Memory)]
    [InlineData("waitThenTake(2000000)", LimitKind.Memory)]
    [InlineData("workThenWait(1000000)", LimitKind.Fuel)]
    [InlineData("waitThenWork(1000000)", LimitKind.Fuel)]
    [InlineData("interrupted()", LimitKind.Terminated)]
    public void ALimitInAHostTaskEndsTheRunAndScriptCannotCatchIt(string call, LimitKind kind)
    {
        ScriptEngine engine = Engine();
        JsLimitException limit = Assert.Throws<JsLimitException>(() =>
        {
            engine.Evaluate("var seen = 'nothing'; " + call + ".then(() => seen = 'value', () => seen = 'caught'); (async () => { try { await " + call + " } catch (e) { seen = 'caught' } })()", "t.js", Ct);
            engine.RunUntilIdle(Ct);
        });
        Assert.Equal(kind, limit.Kind);
        Assert.Equal("nothing", engine.ToDisplayString(engine.Evaluate("seen", "s.js", Ct)));
    }

    [Theory]
    [InlineData("takeThenWait(600000)")]
    [InlineData("waitThenTake(600000)")]
    [InlineData("waitThenWork(60000)")]
    public void AReplayStopsWhereAHostTaskReachedItsLimit(string call)
    {
        ScriptEngine engine = Engine();
        JsLimitException recorded = Assert.Throws<JsLimitException>(() =>
        {
            engine.Evaluate("async function go() { try { await " + call + "; await " + call + " } catch (e) {} } go()", "t.js", Ct);
            engine.RunUntilIdle(Ct);
        });

        ReplayResult r = Replay(engine);
        Assert.Equal(recorded.Kind, r.Limit?.Kind);
        Assert.Equal(recorded.Message, r.Limit?.Message);
    }

    // Three tasks fail; only the first may end a run, and budgets opened after it work as usual.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SeveralTasksReachingLimitsEndOneRun(bool budgeted)
    {
        ScriptEngine engine = Engine();
        void Run(Action body)
        {
            if (budgeted)
            {
                engine.RunWithBudget(body, freshAllocation: true);
            }
            else
            {
                body();
            }
        }

        JsLimitException? recorded = null;
        Run(() => recorded = Assert.Throws<JsLimitException>(() =>
        {
            engine.Evaluate("var seen = []; for (const p of [waitThenTake(2000000), waitThenTake(3000000), waitThenWork(1000000)]) p.then(() => seen.push('value'), () => seen.push('caught'))", "a.js", Ct);
            engine.RunUntilIdle(Ct);
        }));
        for (int i = 0; i < 3; i++)
        {
            Run(() =>
            {
                engine.Evaluate("seen.length", "b.js", Ct);
                engine.RunUntilIdle(Ct);
            });
        }

        Assert.Equal("0", engine.ToDisplayString(engine.Evaluate("seen.length", "c.js", Ct)));
        ReplayResult r = Replay(engine);
        Assert.Null(r.Limit);
        Assert.Equal("0", r.Engine.ToDisplayString(r.Value));
        Assert.Equal(LimitKind.Memory, recorded!.Kind);
    }

    [Fact]
    public void ALimitForABudgetThatHasClosedIsDropped()
    {
        ScriptEngine engine = Engine();
        engine.RunWithBudget(() => { engine.Evaluate("var seen = 'pending'; waitThenTake(2000000).then(() => seen = 'value', () => seen = 'caught')", "a.js", Ct); }, freshAllocation: true);
        engine.RunWithBudget(() => engine.RunUntilIdle(Ct), freshAllocation: true);
        Assert.Equal("pending", engine.ToDisplayString(engine.Evaluate("seen", "b.js", Ct)));
        Assert.Null(Replay(engine).Limit);
    }

    // Unlike a limit of the budget that closed, the host's request to stop is about whatever is running when it is noticed.
    [Fact]
    public void AnInterruptNoticedByATaskOfAClosedBudgetEndsTheRunningCall()
    {
        ScriptEngine engine = Engine();
        engine.RunWithBudget(() => { engine.Evaluate("interrupted()", "a.js", Ct); }, freshAllocation: true);
        JsLimitException recorded = engine.RunWithBudget(() => Assert.Throws<JsLimitException>(() => engine.RunUntilIdle(Ct)), freshAllocation: true);
        Assert.Equal(LimitKind.Terminated, recorded.Kind);
        Assert.Equal(recorded.Message, Replay(engine).Limit?.Message);
    }

    // The charges leave so little fuel that the loop after them ends the run: the replay must end it too.
    [Fact]
    public void ChargesBetweenCallsAndInBudgetsAreReplayed()
    {
        ScriptEngine engine = Engine();
        engine.ChargeSteps(99_000);
        engine.ChargeMemory(1000);
        engine.ReleaseMemory(1000);
        engine.RunWithBudget(
            () =>
            {
                engine.ChargeSteps(50_000);
                engine.Evaluate("work(10)", "a.js", Ct);
            },
            freshAllocation: true);
        Assert.Throws<JsLimitException>(() => engine.ChargeMemory(long.MaxValue));
        JsLimitException recorded = Assert.Throws<JsLimitException>(() => engine.Evaluate("for (var i = 0; i < 10000; i++) {}", "b.js", Ct));

        ReplayResult r = Replay(engine);
        Assert.Equal(recorded.Message, r.Limit?.Message);
    }

    [Fact]
    public void ReleaseGivesBackOnlyWhatTheHostChargedInTheSameCount()
    {
        ScriptEngine engine = Engine();
        engine.Evaluate("var kept = new ArrayBuffer(600000)", "t.js", Ct);
        engine.ChargeMemory(100_000);
        engine.ReleaseMemory(long.MaxValue);
        Assert.Throws<JsLimitException>(() => engine.ChargeMemory(500_000)); // the script's 600,000 bytes still count
        engine.ChargeMemory(300_000); // the refused charge counted nothing

        engine.RunWithBudget(
            () =>
            {
                engine.ReleaseMemory(300_000); // charged under the other count: nothing to give back here
                engine.ChargeMemory(1_000_000);
                Assert.Throws<JsLimitException>(() => engine.ChargeMemory(100_000));
            },
            freshAllocation: true);

        Assert.Throws<JsLimitException>(() => engine.ChargeMemory(300_000));
        engine.ReleaseMemory(300_000);
        engine.ChargeMemory(300_000);
    }

    [Fact]
    public void NegativeAmountsAreRefused()
    {
        ScriptEngine engine = Engine();
        Assert.Throws<ArgumentOutOfRangeException>(() => engine.ChargeSteps(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => engine.ChargeMemory(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => engine.ReleaseMemory(-1));
    }

    [Fact]
    public void AnAdoptedArrayIsChargedUnlessTheHostSaysOtherwise()
    {
        ScriptEngine engine = Engine();
        engine.MainRealm.NewArrayBuffer(new byte[2 << 20], charge: false);
        Assert.Throws<JsLimitException>(() => engine.MainRealm.NewArrayBuffer(new byte[2 << 20], charge: true));
    }
}
