namespace RecursiveAI.OneEcma.Tests;

/// <summary>Budgets a host opens around its entries into script: fuel, wall clock and, on request, the allocation count.</summary>
public sealed class BudgetTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Spin = "function spin(n) { for (var i = 0; i < n; i++) {} return n; }";

    // Every reading moves the clock on by one millisecond, so a deadline fires after a number of polls.
    private sealed class TickHost : DefaultHost
    {
        private double _now;

        public override double MonotonicMs() => ++_now;
    }

    private static EngineLimits Small() => new() { Fuel = 100_000, MaxAllocatedBytes = 4 << 20 };

    // run(f) calls back on the budget around it; inner(f) gives the call a budget of its own; tryInner(f) also catches the limit.
    private static void Define(ScriptEngine e)
    {
        e.DefineGlobalFunction("run", 1, (_, a) => e.Call(a[0], default, default, Ct));
        e.DefineGlobalFunction("inner", 1, (_, a) =>
        {
            JsValue f = a[0];
            return e.RunWithBudget(() => e.Call(f, default, default, Ct), freshAllocation: true);
        });
        e.DefineGlobalFunction("tryInner", 1, (_, a) =>
        {
            JsValue f = a[0];
            try
            {
                return e.RunWithBudget(() => e.Call(f, default, default, Ct), freshAllocation: true);
            }
            catch (JsLimitException x)
            {
                return JsValue.FromString("caught " + x.Kind);
            }
        });
    }

    private static ScriptEngine Make(ExecutionMode mode, EngineLimits? limits = null, IJsHost? host = null)
        => new(new ScriptEngineOptions { Mode = mode, Limits = limits ?? Small(), Host = host, Configure = Define });

    private static string Eval(ScriptEngine e, string source) => e.ToDisplayString(e.Evaluate(source, "a.js", Ct));

    private static LimitKind Fails(ScriptEngine e, string source) => Assert.Throws<JsLimitException>(() => e.Evaluate(source, "a.js", Ct)).Kind;

    private static void ReplaysTo(ScriptEngine e, EngineLimits limits, string last)
    {
        Assert.True(e.RecordLog.IsReplayable, e.RecordLog.NotReplayableReason);
        var log = RecordLog.FromArray(e.RecordLog.ToArray());
        foreach (bool trace in new[] { false, true })
        {
            ReplayResult r = ScriptEngine.Replay(log, new ReplayOptions { Trace = trace, Limits = limits, Configure = Define }, Ct);
            Assert.Null(r.Divergence);
            Assert.Equal(last, r.Engine.ToDisplayString(r.Value));
        }
    }

    [Theory]
    [InlineData(ExecutionMode.Fast)]
    [InlineData(ExecutionMode.Friendly)]
    public void EntriesWithBudgetsOutliveTheLifetimeTotalAndARunawayOneStillStops(ExecutionMode mode)
    {
        EngineLimits limits = Small();
        ScriptEngine e = Make(mode, limits);
        e.RunWithBudget(() => e.Evaluate(Spin + "var total = 0;", "s.js", Ct));
        JsValue spin = e.Evaluate("spin", "g.js", Ct);
        for (int i = 0; i < 20; i++)
        {
            e.RunWithBudget(() => e.Evaluate("total += spin(20000)", "a.js", Ct));
            e.RunWithBudget(() => e.Call(spin, default, [JsValue.FromNumber(20000)], Ct));
            e.RunWithBudget(() => e.Evaluate("Promise.resolve().then(() => { total += spin(20000); });", "b.js", Ct));
            e.RunWithBudget(() => e.RunJobs(Ct));
        }

        JsLimitException x = Assert.Throws<JsLimitException>(() => e.RunWithBudget(() => e.Evaluate("for (;;) {}", "c.js", Ct)));
        Assert.Equal(LimitKind.Fuel, x.Kind);
        Assert.Contains("100000 steps", x.Message, StringComparison.Ordinal);
        Assert.Equal("800000", e.RunWithBudget(() => Eval(e, "total")));

        // The budgets took nothing from the lifetime one, which still ends an engine that does without them.
        Assert.Equal("60000", Eval(e, "spin(60000)"));
        Assert.Equal(LimitKind.Fuel, Fails(e, "spin(60000)"));
        Assert.Equal("1", e.RunWithBudget(() => Eval(e, "spin(1)")));
        ReplaysTo(e, limits, "1");
    }

    [Theory]
    [InlineData(ExecutionMode.Fast)]
    [InlineData(ExecutionMode.Friendly)]
    public void ANestedCallSharesTheBudgetUnlessTheHostOpensOne(ExecutionMode mode)
    {
        EngineLimits limits = Small();
        ScriptEngine e = Make(mode, limits);
        e.Evaluate(Spin, "s.js", Ct);
        const string shared = "spin(60000); run(() => spin(60000));";
        Assert.Equal(LimitKind.Fuel, Assert.Throws<JsLimitException>(() => e.RunWithBudget(() => e.Evaluate(shared, "a.js", Ct))).Kind);

        // With a budget of its own the inner work is not counted outside, and the outer remainder is exactly what it was.
        Assert.Equal("30000", e.RunWithBudget(() => Eval(e, "spin(60000); inner(() => spin(90000)); inner(() => spin(90000)); spin(30000)")));
        Assert.Throws<JsLimitException>(() => e.RunWithBudget(() => e.Evaluate("spin(60000); inner(() => spin(90000)); spin(50000)", "b.js", Ct)));
        Assert.Equal("5", e.RunWithBudget(() => Eval(e, "spin(5)")));
        ReplaysTo(e, limits, "5");
    }

    [Theory]
    [InlineData(ExecutionMode.Fast)]
    [InlineData(ExecutionMode.Friendly)]
    public void TheOuterBudgetComesBackWhenTheInnerWorkThrows(ExecutionMode mode)
    {
        EngineLimits limits = Small();
        ScriptEngine e = Make(mode, limits);
        e.Evaluate(Spin, "s.js", Ct);

        // The host catches the inner limit; script goes on with what it had left, no more.
        Assert.Equal("caught Fuel,30000", e.RunWithBudget(() => Eval(e, "spin(60000); [tryInner(() => spin(200000)), spin(30000)]")));
        Assert.Throws<JsLimitException>(() => e.RunWithBudget(() => e.Evaluate("spin(60000); tryInner(() => spin(200000)); spin(50000)", "b.js", Ct)));

        // A script error through the inner budget.
        Assert.Equal("no,30000", e.RunWithBudget(() => Eval(e, "spin(60000); var r; try { inner(() => { spin(90000); throw 'no'; }) } catch (x) { r = x } [r, spin(30000)]")));
        Assert.Throws<JsLimitException>(() => e.RunWithBudget(() => e.Evaluate("spin(60000); try { inner(() => { throw 1; }) } catch {} spin(50000)", "c.js", Ct)));

        // An uncaught inner limit ends the whole run, through a host function that opens nothing too, and the next entry is unharmed.
        Assert.Throws<JsLimitException>(() => e.RunWithBudget(() => e.Evaluate("run(() => inner(() => spin(200000)))", "d.js", Ct)));
        Assert.Throws<JsLimitException>(() => e.RunWithBudget(() => e.Evaluate("inner(() => { for (;;) {} })", "e.js", Ct)));
        Assert.Equal("7", e.RunWithBudget(() => Eval(e, "spin(7)")));
        ReplaysTo(e, limits, "7");

        // Outside any budget the same holds for the lifetime one.
        Assert.Equal("caught Fuel,30000", Eval(e, "spin(60000); [tryInner(() => spin(200000)), spin(30000)]"));
        Assert.Equal(LimitKind.Fuel, Fails(e, "spin(30000)"));
    }

    [Theory]
    [InlineData(ExecutionMode.Fast)]
    [InlineData(ExecutionMode.Friendly)]
    public void AllocationIsPerBudgetOnlyWhenAsked(ExecutionMode mode)
    {
        const string Keep = "globalThis.kept ??= []; kept.push('x'.repeat(300000) + kept.length); kept.at(-1).charCodeAt(0); kept.length";
        EngineLimits limits = Small();
        ScriptEngine e = Make(mode, limits);
        string last = "";
        for (int i = 0; i < 20; i++)
        {
            last = e.RunWithBudget(() => Eval(e, Keep), freshAllocation: true);
        }

        // More is held than one budget may request.
        Assert.Equal("20", last);
        JsLimitException x = Assert.Throws<JsLimitException>(() => e.RunWithBudget(() => e.Evaluate("'y'.repeat(3000000).charCodeAt(0)", "b.js", Ct), freshAllocation: true));
        Assert.Equal(LimitKind.Memory, x.Kind);
        e.RunWithBudget(() => e.Evaluate("tryInner(() => 'y'.repeat(3000000)); 'z'.repeat(1000000).charCodeAt(0)", "c.js", Ct), freshAllocation: true);
        ReplaysTo(e, limits, "122");

        // A budget without it, like no budget at all, keeps adding to the engine's count.
        Assert.Throws<JsLimitException>(() =>
        {
            for (int i = 0; i < 20; i++)
            {
                e.RunWithBudget(() => e.Evaluate(Keep, "d.js", Ct));
            }
        });
    }

    [Fact]
    public void AChargeIsGivenBackToTheBudgetThatPaidIt()
    {
        ScriptEngine e = Make(ExecutionMode.Fast, new EngineLimits());
        e.Evaluate("var go; var p = new Promise(r => go = r); for (let i = 0; i < 500; i++) p.then(() => {});", "a.js", Ct);
        long held = e.AgentInternal.Allocated;

        // Reactions charged to the engine's count run inside a fresh budget: that budget gains nothing, the engine gets them back.
        e.RunWithBudget(
            () =>
            {
                e.Evaluate("var mine = 'm'.repeat(100000); mine.charCodeAt(0);", "b.js", Ct);
                long before = e.AgentInternal.Allocated;
                e.Evaluate("go()", "c.js", Ct);
                Assert.True(e.AgentInternal.Allocated >= before);
            },
            freshAllocation: true);
        Assert.True(e.AgentInternal.Allocated <= held - (500 * 96));

        // The same from a nested budget: jobs queued outside and drained inside.
        e.Evaluate("var go2; var q = new Promise(r => go2 = r); for (let i = 0; i < 500; i++) q.then(() => {});", "d.js", Ct);
        long outer = e.AgentInternal.Allocated;
        e.DefineGlobalFunction("drain", 0, (_, _) => e.RunWithBudget(() => e.Evaluate("0", "nested.js", Ct), freshAllocation: true));
        e.Evaluate("go2(); drain()", "e.js", Ct);
        Assert.True(e.AgentInternal.Allocated < outer);

        // Charges of a budget that has closed are given to nobody.
        e.RunWithBudget(() => e.Evaluate("var go3; var s = new Promise(r => go3 = r); for (let i = 0; i < 500; i++) s.then(() => {});", "f.js", Ct), freshAllocation: true);
        long engine = e.AgentInternal.Allocated;
        e.Evaluate("go3()", "g.js", Ct);
        Assert.True(e.AgentInternal.Allocated >= engine);
    }

    [Theory]
    [InlineData(ExecutionMode.Fast)]
    [InlineData(ExecutionMode.Friendly)]
    public void AWallClockLimitInsideABudgetReplaysAtTheSamePoll(ExecutionMode mode)
    {
        var limits = new EngineLimits { WallClockMs = 200 };
        ScriptEngine e = Make(mode, limits, new TickHost());
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(LimitKind.WallClock, Assert.Throws<JsLimitException>(() => e.RunWithBudget(() => e.Evaluate("var n = 0; for (;;) n++;", "a.js", Ct))).Kind);
        }

        Assert.Equal("caught WallClock", e.RunWithBudget(() => Eval(e, "tryInner(() => { for (;;) n++; })")));
        string n = e.RunWithBudget(() => Eval(e, "n"));
        ReplaysTo(e, limits, n);
    }

    [Theory]
    [InlineData(ExecutionMode.Fast)]
    [InlineData(ExecutionMode.Friendly)]
    public void AnErrorAfterBudgetsIsStillExplained(ExecutionMode mode)
    {
        ScriptEngine e = Make(mode);
        e.Evaluate(Spin + "var order = { id: 1, lineItems: [] };", "s.js", Ct);
        Assert.Throws<JsLimitException>(() => e.RunWithBudget(() => e.Evaluate("for (;;) {}", "a.js", Ct)));
        e.RunWithBudget(() => e.Evaluate("tryInner(() => spin(200000))", "b.js", Ct));
        JsException x = Assert.Throws<JsException>(() => e.RunWithBudget(() => e.Evaluate("spin(10); order.items.length", "c.js", Ct)));
        Assert.DoesNotContain(x.Report!.Notes, note => note.Contains("explanation unavailable", StringComparison.Ordinal));
        Assert.Contains("lineItems", x.Report.Help.Count > 0 ? string.Join(' ', x.Report.Help) : string.Empty, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ExecutionMode.Fast)]
    [InlineData(ExecutionMode.Friendly)]
    public void CallbacksTheEventLoopRunsGetBudgetsOfTheirOwn(ExecutionMode mode)
    {
        EngineLimits limits = Small();
        ScriptEngine e = Make(mode, limits);
        e.Evaluate(Spin + "var events = 0; function on() { spin(60000); events++; Promise.resolve().then(() => spin(20000)); }", "s.js", Ct);
        JsValue on = e.Evaluate("on", "g.js", Ct);
        for (int i = 0; i < 4; i++)
        {
            e.Dispatch(() => e.RunWithBudget(() => e.Call(on, default, default, Ct)));
        }

        e.RunUntilIdle(Ct);
        Assert.Equal("4", e.RunWithBudget(() => Eval(e, "events")));
        ReplaysTo(e, limits, "4");
    }

    [Fact]
    public async Task AnAsyncBudgetCoversTheWaitAndASyncOneRefusesATask()
    {
        ScriptEngine e = Make(ExecutionMode.Fast);
        e.Evaluate(Spin, "s.js", Ct);
        for (int i = 0; i < 5; i++)
        {
            JsValue v = await e.RunWithBudgetAsync(() => e.EvaluateAsync("(async () => { await 1; return spin(60000); })()", "a.js", Ct));
            Assert.Equal(60000, v.AsNumber);
        }

        await Assert.ThrowsAsync<JsLimitException>(() => e.RunWithBudgetAsync(async () => { await e.EvaluateAsync("spin(200000)", "b.js", Ct); }));
        Exception? refused = Record.Exception(() => { _ = e.RunWithBudget(async () => await Task.Yield()); });
        Assert.IsType<InvalidOperationException>(refused);
        await e.RunWithBudgetAsync(async () => await Assert.ThrowsAsync<InvalidOperationException>(() => e.RunWithBudgetAsync(() => Task.CompletedTask)));
        Assert.True(e.RecordLog.IsReplayable, e.RecordLog.NotReplayableReason);
    }
}
