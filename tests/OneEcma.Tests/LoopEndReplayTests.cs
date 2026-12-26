using RecursiveAI.OneEcma.Diagnostics;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>A wall clock or a cancellation that ends an event loop between entry calls ends the replay there too.</summary>
public sealed class LoopEndReplayTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public enum Cause
    {
        RunClock,
        BudgetClock,
        Cancel,
        CancelledBeforeTheCall,
    }

    public enum Wait
    {
        RunUntilIdle,
        RunUntilIdleAsync,
        Await,
        AwaitAsync,
    }

    // A clock the test moves, so it runs out when the loop is known to be waiting and not before.
    private sealed class Clock : DefaultHost
    {
        private int _late;

        internal void Expire() => Volatile.Write(ref _late, 1);

        public override double MonotonicMs() => Volatile.Read(ref _late) * 1e9;
    }

    public static TheoryData<Cause, Wait> Cases()
    {
        var data = new TheoryData<Cause, Wait>();
        foreach (Cause cause in Enum.GetValues<Cause>())
        {
            foreach (Wait wait in Enum.GetValues<Wait>())
            {
                data.Add(cause, wait);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task TheReplayEndsWhereTheLoopDid(Cause cause, Wait wait)
    {
        var clock = new Clock();
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = clock, Limits = new EngineLimits { WallClockMs = 1000 } });
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        using var waiting = new ManualResetEventSlim();
        JsValue never = engine.Evaluate("var seen = ['a']; new Promise(() => {})", "a.js", Ct);
        HostOperation pending = engine.StartHostOperation();
        engine.Dispatch(waiting.Set);
        var watchdog = new Thread(() =>
        {
            waiting.Wait(Ct);
            Thread.Sleep(120);
            if (cause is Cause.RunClock or Cause.BudgetClock)
            {
                clock.Expire();
            }
            else
            {
                cancel.Cancel();
            }
        });
        if (cause == Cause.CancelledBeforeTheCall)
        {
            await cancel.CancelAsync();
        }
        else
        {
            watchdog.Start();
        }

        Task Run() => wait switch
        {
            Wait.RunUntilIdle => Task.Run(() => engine.RunUntilIdle(cancel.Token), Ct),
            Wait.Await => Task.Run(() => engine.Await(never, cancel.Token), Ct),
            Wait.RunUntilIdleAsync => engine.RunUntilIdleAsync(cancel.Token),
            _ => engine.AwaitAsync(never, cancel.Token),
        };

        // The bound only keeps a failure from hanging the run.
        Exception ended = (await Record.ExceptionAsync(() => (cause == Cause.BudgetClock
            ? engine.RunWithBudgetAsync(Run)
            : Run()).WaitAsync(TimeSpan.FromSeconds(20), Ct)))!;
        if (cause != Cause.CancelledBeforeTheCall)
        {
            watchdog.Join();
        }

        pending.Complete();
        bool clockRanOut = cause is Cause.RunClock or Cause.BudgetClock;
        if (clockRanOut)
        {
            Assert.Equal(LimitKind.WallClock, Assert.IsType<JsLimitException>(ended).Kind);
        }
        else
        {
            Assert.IsAssignableFrom<OperationCanceledException>(ended);
        }

        Assert.Null(engine.RecordLog.NotReplayableReason);
        byte[] atTheEnd = engine.RecordLog.ToArray();
        foreach (bool trace in new[] { false, true })
        {
            ReplayResult replay = ScriptEngine.Replay(RecordLog.FromArray(atTheEnd), new ReplayOptions { Trace = trace }, Ct);
            Assert.True(replay.Divergence is null, replay.Divergence);
            Assert.Equal(clockRanOut ? LimitKind.WallClock : LimitKind.Cancelled, replay.Limit?.Kind);
            if (ended is JsLimitException limit)
            {
                Assert.Equal(limit.Message, replay.Limit!.Message);
            }
        }

        // What the host does next is replayed after it. (No built-in call: the run's clock may be spent.)
        Assert.Equal("a", engine.Evaluate("seen[0]", "b.js", Ct).AsString);
        ReplayResult after = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Trace = false }, Ct);
        Assert.True(after.Divergence is null, after.Divergence);
        Assert.Null(after.Limit);
        Assert.Equal("a", after.Value.AsString);
    }

    // A cancelled token: one turn of the host's own loop takes nothing and says so in the log; with nothing to take it does as ever.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheReplayEndsWhereACancelledTurnDid(bool queued)
    {
        var engine = new ScriptEngine();
        engine.Evaluate("var seen = ['a']", "a.js", Ct);
        int ran = 0;
        if (queued)
        {
            engine.Dispatch(() => ran++);
        }

        var cancelled = new CancellationToken(true);
        if (queued)
        {
            Assert.ThrowsAny<OperationCanceledException>(() => engine.RunHostCompletions(cancelled));
        }
        else
        {
            Assert.True(engine.RunHostCompletions(cancelled));
        }

        ReplayResult replay = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Trace = false }, Ct);
        Assert.True(replay.Divergence is null, replay.Divergence);
        Assert.Equal(queued ? LimitKind.Cancelled : null, replay.Limit?.Kind);

        Assert.True(engine.RunHostCompletions(Ct));
        Assert.Equal(queued ? 1 : 0, ran);
        Assert.Equal("a", engine.Evaluate("seen[0]", "b.js", Ct).AsString);
        ReplayResult after = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Trace = false }, Ct);
        Assert.True(after.Divergence is null, after.Divergence);
        Assert.Equal("a", after.Value.AsString);
    }

    // The loop inside a host function: the replay does not run it. It must end the same way or say that it does not.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ALoopInsideAHostFunctionDoesNotReplayDifferentlyInSilence(bool clockRanOut)
    {
        var clock = new Clock();
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = clock, Limits = new EngineLimits { WallClockMs = 1000 } });
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        using var waiting = new ManualResetEventSlim();
        engine.DefineGlobalFunction("wait", 0, (_, _) =>
        {
            engine.Dispatch(waiting.Set);
            engine.RunUntilIdle(cancel.Token);
            return default;
        });
        HostOperation pending = engine.StartHostOperation();
        var watchdog = new Thread(() =>
        {
            waiting.Wait(Ct);
            Thread.Sleep(120);
            if (clockRanOut)
            {
                clock.Expire();
            }
            else
            {
                cancel.Cancel();
            }
        });
        watchdog.Start();
        Exception ended = Record.Exception(() => engine.Evaluate("wait(); 'went on'", "a.js", cancel.Token))!;
        watchdog.Join();
        pending.Complete();
        Assert.NotNull(ended);
        if (engine.RecordLog.NotReplayableReason is null)
        {
            ReplayResult replay = ScriptEngine.Replay(
                RecordLog.FromArray(engine.RecordLog.ToArray()),
                new ReplayOptions { Trace = false, Configure = e => e.DefineGlobalFunction("wait", 0, static (_, _) => default) },
                Ct);
            Assert.True(replay.Divergence is not null || replay.Limit is not null, "the replay went on: " + replay.Value);
        }
    }
}
