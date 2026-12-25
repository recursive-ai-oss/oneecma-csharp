using RecursiveAI.OneEcma.Diagnostics;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>An event loop that waits for host work which never comes still ends for a stop request, the wall clock and cancellation.</summary>
public sealed class StopWhileWaitingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public enum Cause
    {
        Interrupt,
        InterruptKeepingJobs,
        Terminate,
        WallClock,
        Cancel,
    }

    public enum Wait
    {
        RunUntilIdle,
        RunUntilIdleAsync,
        AwaitAsync,
    }

    // A clock the test moves, so the wall clock runs out when the loop is known to be waiting and not before.
    private sealed class Clock : DefaultHost
    {
        private int _late;

        internal void Expire() => Volatile.Write(ref _late, 1);

        public override double MonotonicMs() => Volatile.Read(ref _late) * 1e9;
    }

    public static TheoryData<Cause, Wait> Cases()
    {
        var data = new TheoryData<Cause, Wait>();
        foreach (Cause stop in Enum.GetValues<Cause>())
        {
            foreach (Wait loop in Enum.GetValues<Wait>())
            {
                data.Add(stop, loop);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task AWaitForHostWorkThatNeverComesEndsAndReplays(Cause stop, Wait loop)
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
            switch (stop)
            {
                case Cause.Interrupt: engine.Interrupt(); break;
                case Cause.InterruptKeepingJobs: engine.InterruptKeepingJobs(); break;
                case Cause.Terminate: engine.Terminate(); break;
                case Cause.WallClock: clock.Expire(); break;
                default: cancel.Cancel(); break;
            }
        });
        watchdog.Start();

        // The bound only keeps a failure from hanging the run.
        Exception ended = (await Record.ExceptionAsync(() => (loop switch
        {
            Wait.RunUntilIdle => Task.Run(() => engine.RunUntilIdle(cancel.Token), Ct),
            Wait.RunUntilIdleAsync => engine.RunUntilIdleAsync(cancel.Token),
            _ => engine.AwaitAsync(never, cancel.Token),
        }).WaitAsync(TimeSpan.FromSeconds(20), Ct)))!;
        watchdog.Join();
        pending.Complete();

        if (stop == Cause.Cancel)
        {
            Assert.IsAssignableFrom<OperationCanceledException>(ended);
        }
        else
        {
            JsLimitException limit = Assert.IsType<JsLimitException>(ended);
            Assert.Equal(stop == Cause.WallClock ? LimitKind.WallClock : LimitKind.Terminated, limit.Kind);
            Assert.NotNull(limit.Report);
        }

        Assert.False(engine.IsInterruptPending);
        if (stop is not (Cause.Terminate or Cause.WallClock))
        {
            Assert.Equal("a", engine.Evaluate("seen.join()", "b.js", Ct).AsString);
        }

        Assert.Null(engine.RecordLog.NotReplayableReason);
        ReplayResult replay = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Trace = false }, Ct);
        Assert.True(replay.Divergence is null, replay.Divergence);
        if (stop is not (Cause.Terminate or Cause.WallClock))
        {
            Assert.Equal("a", replay.Value.AsString);
        }
    }
}
