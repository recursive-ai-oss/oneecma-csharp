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

        Assert.Equal(2, engine.Evaluate("1 + 1", cancellationToken: Ct).AsNumber);

        Assert.Null(engine.RecordLog.NotReplayableReason);
        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Trace = false, Configure = Configure }, Ct);
        Assert.True(r.Divergence is null, r.Divergence);
        Assert.Equal(2, r.Value.AsNumber);

        // The pump took what the task left and nothing waits any more. Script never got the promise, so its value is not converted,
        // except where the task was done before the call ended.
        Assert.False(engine.HasPendingHostOperations);
        Assert.Equal(outcome == "done before the call ends" ? 1 : 0, ran);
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
