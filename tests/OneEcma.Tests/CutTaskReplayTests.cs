using RecursiveAI.OneEcma.Diagnostics;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A run that ends inside a host function after it started a task. The log has no event of that call, so it must have none of the
/// task's settlement either: a replay does not start the task.
/// </summary>
public sealed class CutTaskReplayTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("result")]
    [InlineData("error")]
    [InlineData("limit")]
    [InlineData("done before the call ends")]
    public void TheTaskOfACutCallLeavesNothingInTheLog(string outcome)
    {
        // The test says when the task ends, and the function interrupts the engine itself: nothing depends on timing.
        var task = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        int ran = 0;
        void Configure(ScriptEngine e)
        {
            JsValue nothing = JsValue.FromObject(e.MainRealm.NewFunction("nothing", 0, (_, _) => default));
            e.DefineGlobalFunction("work", 0, (_, _) =>
            {
                if (outcome == "done before the call ends")
                {
                    task.TrySetResult(1);
                }

                JsValue promise = JsMarshal.FromTask(e.MainRealm, "work", () => task.Task, (_, x) =>
                {
                    ran++;
                    return JsValue.FromNumber(x);
                });
                e.Interrupt();
                e.MainRealm.Call(nothing, default, []);
                return promise;
            });
        }

        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = Configure });
        Assert.Throws<JsLimitException>(() => engine.Evaluate("work(); for (;;) {}", cancellationToken: Ct));
        if (outcome == "error")
        {
            task.SetException(new InvalidOperationException("no"));
        }
        else if (outcome == "limit")
        {
            task.SetException(new JsLimitException(LimitKind.Memory, "full", []));
        }
        else
        {
            task.TrySetResult(1);
        }

        try
        {
            engine.RunUntilIdle(Ct);
        }
        catch (JsLimitException) when (outcome == "limit")
        {
        }
        catch (JsException) when (outcome == "error")
        {
            // The rejection nobody can handle is the host's to hear of; a replay would not, and the log says so.
            Assert.NotNull(engine.RecordLog.NotReplayableReason);
            return;
        }

        Assert.Equal(2, engine.Evaluate("1 + 1", cancellationToken: Ct).AsNumber);

        Assert.Null(engine.RecordLog.NotReplayableReason);
        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Trace = false, Configure = Configure }, Ct);
        Assert.True(r.Divergence is null, r.Divergence);
        Assert.Equal(2, r.Value.AsNumber);

        // The pump took what the task left and nothing waits any more. The promise settled and its value was converted, though no script held it.
        Assert.False(engine.HasPendingHostOperations);
        Assert.Equal(outcome is "result" or "done before the call ends" ? 1 : 0, ran);
    }

    // Script was given the promise before the call was cut: it settles as any other, and the log says that no replay can follow.
    public static TheoryData<string, bool, string, bool> Held()
    {
        var data = new TheoryData<string, bool, string, bool>();
        foreach (string handedOver in (string[])["argument", "global"])
        {
            foreach (bool doneBefore in (bool[])[false, true])
            {
                foreach (string stop in (string[])["interrupt", "fuel"])
                {
                    data.Add(handedOver, doneBefore, stop, false);
                    data.Add(handedOver, doneBefore, stop, true);
                }
            }
        }

        return data;
    }

    // Script was given the promise before the call was cut: it settles as any other, and the log says that no replay can follow.
    [Theory]
    [MemberData(nameof(Held))]
    public void APromiseScriptHoldsSettlesAfterItsCallIsCut(string handedOver, bool doneBefore, string stop, bool rejected)
    {
        var task = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        void End()
        {
            if (rejected)
            {
                task.TrySetException(new InvalidOperationException("no"));
            }
            else
            {
                task.TrySetResult(7);
            }
        }

        void Configure(ScriptEngine e) => e.DefineGlobalFunction("work", 2, (_, a) =>
        {
            if (doneBefore)
            {
                End();
            }

            JsValue promise = JsMarshal.FromTask(e.MainRealm, "work", () => task.Task, (_, x) => JsValue.FromNumber(x));
            if (handedOver == "global")
            {
                e.MainRealm.DefineData(e.MainRealm.Global, "held", promise);
            }
            else
            {
                e.MainRealm.Call(a[0], default, [promise]);
            }

            if (stop == "interrupt")
            {
                e.Interrupt();
            }

            e.MainRealm.Call(a[1], default, []);
            return promise;
        });

        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = Configure, Limits = new EngineLimits { Fuel = 100_000 } });
        string loop = stop == "fuel" ? "() => { for (;;) {} }" : "() => 1";
        string take = handedOver == "global" ? "() => 0" : "p => { globalThis.held = p }";
        Assert.Throws<JsLimitException>(() => engine.Evaluate("var seen = 'none'; work(" + take + ", " + loop + ")", cancellationToken: Ct));
        End();

        // What is left of the engine's own fuel may be nothing: the host goes on under a budget.
        string seen = engine.RunWithBudget(() =>
        {
            try
            {
                engine.RunUntilIdle(Ct);
            }
            catch (JsException) when (rejected)
            {
                // Reported before script could attach a handler.
            }

            engine.Evaluate("held.then(v => { seen = v }, e => { seen = 'rejected' }); 0", cancellationToken: Ct);
            engine.RunUntilIdle(Ct);
            return engine.ToDisplayString(engine.Evaluate("String(seen)", cancellationToken: Ct));
        });

        Assert.Equal(rejected ? "rejected" : "7", seen);
        Assert.False(engine.HasPendingHostOperations);
        Assert.NotNull(engine.RecordLog.NotReplayableReason);
    }

    // Under a budget the call that a limit ends is in the log and runs again, and so is the settlement of a task that was done
    // when the function got it: the replay has to read it before it goes on with what ended the function.
    [Theory]
    [InlineData("interrupt")]
    [InlineData("fuel")]
    [InlineData("error")]
    public void ACallThatFailsAfterATaskThatWasDoneAtOnceReplays(string ends)
    {
        bool once = true;
        void Configure(ScriptEngine e) => e.DefineGlobalFunction("work", 1, (_, a) =>
        {
            JsValue promise = JsMarshal.FromTask(e.MainRealm, "work", () => Task.FromResult(1), (_, x) => JsValue.FromNumber(x));
            if (ends == "error")
            {
                throw e.MainRealm.NewException("TypeError", "after");
            }

            if (ends == "interrupt" && once)
            {
                once = false;
                e.Interrupt();
            }

            e.MainRealm.Call(a[0], default, []);
            return promise;
        });

        EngineLimits Limits() => new() { Fuel = 100_000 };
        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = Configure, Limits = Limits() });
        string script = ends == "fuel" ? "work(() => { for (;;) {} })" : "work(() => {})";
        Assert.ThrowsAny<Exception>(() => engine.RunWithBudget(() => engine.Evaluate(script, cancellationToken: Ct)));
        engine.RunUntilIdle(Ct);

        Assert.Null(engine.RecordLog.NotReplayableReason);
        ReplayResult replay = ScriptEngine.Replay(
            RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Configure = Configure, Limits = Limits(), Trace = false }, Ct);
        Assert.True(replay.Divergence is null, replay.Divergence);
    }

    // A task that was done at once is settled in the log after its call: when the call throws, the replay has to start it again.
    [Theory]
    [InlineData("throws a .NET exception")]
    [InlineData("throws a value")]
    [InlineData("throws an error")]
    [InlineData("its task failed, throws")]
    public void ACallThatThrowsAfterATaskThatWasDoneAtOnceReplays(string call)
    {
        void Configure(ScriptEngine e) => e.DefineGlobalFunction("work", 0, (_, _) =>
        {
            JsMarshal.FromTask(
                e.MainRealm,
                "work",
                () => call == "its task failed, throws" ? throw new InvalidOperationException("early") : Task.FromResult(1),
                (_, x) => JsValue.FromNumber(x));
            throw call switch
            {
                "throws a value" => new JsException(JsValue.FromNumber(7)),
                "throws an error" => e.MainRealm.NewException("TypeError", "after"),
                _ => new InvalidOperationException("after"),
            };
        });

        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = Configure, ThrowOnUnhandledRejection = false });
        string ran = engine.Evaluate("var s; try { work() } catch (x) { s = String(x) } s", cancellationToken: Ct).ToString()!;

        AssertReplays(engine, Configure, ran);
    }

    // Tasks of one call are settled in the log in the order they finished, not started: such a call is not run again.
    [Theory]
    [InlineData("returns the second promise")]
    [InlineData("returns a function")]
    public void ACallWithAnUnfinishedAndADoneTaskReplays(string call)
    {
        var never = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Configure(ScriptEngine e) => e.DefineGlobalFunction("work", 0, (_, _) =>
        {
            JsValue Start(Task<int> task) => JsMarshal.FromTask(e.MainRealm, "work", () => task, (_, x) => JsValue.FromNumber(x));
            Start(never.Task);
            JsValue done = Start(Task.FromResult(2));
            return call == "returns a function" ? JsValue.FromObject(e.MainRealm.NewFunction("f", 0, (_, _) => done)) : done;
        });

        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = Configure });
        string script = call == "returns a function" ? "var s = 0; work()().then(x => s = x)" : "var s = 0; work().then(x => s = x)";
        engine.Evaluate(script, cancellationToken: Ct);

        // As a returned function, which runs the host function again, this diverged before and still does: it must only end.
        ReplayResult replay = ScriptEngine.Replay(
            RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Configure = Configure, Trace = false }, Ct);
        if (call != "returns a function")
        {
            Assert.True(replay.Divergence is null, replay.Divergence);
        }
    }

    // A function that returns nothing is not run by a replay, so what it wrote comes from the log, whatever state it keeps.
    [Fact]
    public void AFunctionWithStateAndADoneTaskThatReturnsNothingIsNotRunAgain()
    {
        int calls = 0;
        void Configure(ScriptEngine e) => e.DefineGlobalFunction("work", 1, (_, a) =>
        {
            JsMarshal.FromTask(e.MainRealm, "work", () => Task.FromResult(1), (_, x) => JsValue.FromNumber(x));
            e.SetProperty(a[0].AsObject!, "counter", JsValue.FromNumber(calls += 2));
            return default;
        });

        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = Configure });
        Assert.Equal(2, engine.Evaluate("var o = {}; work(o); o.counter", cancellationToken: Ct).AsNumber);
        calls = 0;
        AssertReplays(engine, Configure, "2");
        Assert.Equal(0, calls);
    }

    private static void AssertReplays(ScriptEngine engine, Action<ScriptEngine> configure, string ran)
    {
        Assert.Null(engine.RecordLog.NotReplayableReason);
        ReplayResult replay = ScriptEngine.Replay(
            RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Configure = configure, Trace = false, ThrowOnUnhandledRejection = false }, Ct);
        Assert.True(replay.Divergence is null, replay.Divergence);
        Assert.Equal(ran, replay.Value.ToString());
    }

    // The function a limit ended is not run again, so the replay has to be told what it had counted: a later stop is numbered by it.
    [Fact]
    public void AStopAfterACutCallIsReplayedWhereItWas()
    {
        void Configure(ScriptEngine e)
        {
            JsValue nothing = JsValue.FromObject(e.MainRealm.NewFunction("nothing", 0, (_, _) => default));
            e.DefineGlobalFunction("work", 0, (_, _) =>
            {
                // What a built-in charges for large copies: each makes the engine look for a stop.
                for (int i = 0; i < 16; i++)
                {
                    e.AgentInternal.Alloc(2 << 20);
                }

                e.Interrupt();
                return e.MainRealm.Call(nothing, default, []);
            });
            e.DefineGlobalFunction("arm", 0, (_, _) =>
            {
                e.Interrupt();
                return default;
            });
            e.DefineGlobalFunction("probe", 0, (_, _) => default);
        }

        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = Configure });
        Assert.Throws<JsLimitException>(() => engine.Evaluate("work()", cancellationToken: Ct));
        Assert.Throws<JsLimitException>(() => engine.Evaluate("arm(); for (let i = 0; i < 20000; i++) {} probe()", cancellationToken: Ct));

        Assert.Null(engine.RecordLog.NotReplayableReason);
        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Trace = false, Configure = Configure }, Ct);
        Assert.True(r.Divergence is null, r.Divergence);
        Assert.Equal(LimitKind.Terminated, r.Limit?.Kind);
    }
}
