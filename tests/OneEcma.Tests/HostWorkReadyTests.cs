using System.Collections.Concurrent;

namespace RecursiveAI.OneEcma.Tests;

public sealed class HostWorkReadyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void OnAnotherThread(Action action)
    {
        var t = new Thread(() => action());
        t.Start();
        t.Join();
    }

    // A global work() that returns a promise for the next of the given tasks.
    private static void DefineWork(ScriptEngine engine, params Task<int>[] tasks)
    {
        int next = 0;
        engine.DefineGlobalFunction("work", 0, (_, _) => JsMarshal.FromTask(engine.MainRealm, "work", () => tasks[next++], (_, x) => JsValue.FromNumber(x)));
    }

    [Fact]
    public void AnIdleHostIsToldOnceWhenATaskCompletes()
    {
        var task = new TaskCompletionSource<int>();
        var engine = new ScriptEngine();
        DefineWork(engine, task.Task);
        engine.Evaluate("globalThis.got = 0; work().then(v => got = v);", cancellationToken: Ct);
        int calls = 0;
        engine.HostWorkReady += () => Interlocked.Increment(ref calls);

        Assert.False(engine.RunHostCompletions(Ct));
        Assert.Equal(0, calls);
        OnAnotherThread(() => task.SetResult(7));
        Assert.Equal(1, calls);
        Assert.True(engine.RunHostCompletions(Ct));
        Assert.Equal(7, engine.Evaluate("got", cancellationToken: Ct).AsNumber);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void ABatchOfCompletionsIsOneCall()
    {
        TaskCompletionSource<int>[] tasks = [.. Enumerable.Range(0, 100).Select(_ => new TaskCompletionSource<int>())];
        var engine = new ScriptEngine();
        DefineWork(engine, [.. tasks.Select(t => t.Task)]);
        engine.Evaluate("globalThis.n = 0; for (let i = 0; i < 100; i++) work().then(() => n++);", cancellationToken: Ct);
        int calls = 0;
        engine.HostWorkReady += () => Interlocked.Increment(ref calls);

        OnAnotherThread(() =>
        {
            foreach (TaskCompletionSource<int> t in tasks)
            {
                t.SetResult(1);
            }
        });
        Assert.Equal(1, calls);
        Assert.True(engine.RunHostCompletions(Ct));
        Assert.Equal(100, engine.Evaluate("n", cancellationToken: Ct).AsNumber);

        // The queue is empty again, so the next piece of work is a change.
        engine.Dispatch(() => { });
        Assert.Equal(2, calls);
    }

    [Fact]
    public void WorkThatArrivesWhileTheEngineIsPumpedIsNotLost()
    {
        var engine = new ScriptEngine();
        int calls = 0, ran = 0;
        engine.HostWorkReady += () => calls++;

        // Behind an item that is still queued: the running pump takes both, and no call is added.
        engine.Dispatch(() => OnAnotherThread(() => engine.Dispatch(() => ran++)));
        engine.Dispatch(() => ran++);
        Assert.Equal(1, calls);
        engine.RunHostCompletions(Ct);
        Assert.Equal(1, calls);
        Assert.Equal(2, ran);

        // With nothing queued behind the running item, work that arrives is a change.
        engine.Dispatch(() => OnAnotherThread(() => engine.Dispatch(() => ran++)));
        engine.RunHostCompletions(Ct);
        Assert.Equal(3, calls);
        Assert.Equal(3, ran);
    }

    [Fact]
    public void SubscribingWithWorkQueuedCallsAtOnce()
    {
        var engine = new ScriptEngine();
        engine.Dispatch(() => { });
        int first = 0, second = 0;
        engine.HostWorkReady += () => first++;
        Assert.Equal(1, first);
        Action other = () => second++;
        engine.HostWorkReady += other;
        // The event is raised, to every handler.
        Assert.Equal((2, 1), (first, second));

        engine.RunHostCompletions(Ct);
        engine.HostWorkReady -= other;
        engine.Dispatch(() => { });
        Assert.Equal((3, 1), (first, second));
    }

    [Fact]
    public void EachEngineTellsItsOwnHost()
    {
        var threads = new Thread[2];
        int[] results = new int[2];
        for (int i = 0; i < threads.Length; i++)
        {
            int id = i;
            threads[i] = new Thread(() =>
            {
                var engine = new ScriptEngine();
                using var wake = new SemaphoreSlim(0);
                engine.HostWorkReady += () => wake.Release();
                engine.DefineGlobalFunction("work", 0, (_, _) => JsMarshal.FromTask(engine.MainRealm, "work", async () =>
                {
                    await Task.Delay(1).ConfigureAwait(false);
                    return id + 1;
                }, (_, x) => JsValue.FromNumber(x)));
                engine.Evaluate("globalThis.sum = 0; (async () => { for (let i = 0; i < 20; i++) sum += await work(); })();", cancellationToken: CancellationToken.None);
                while (!engine.RunHostCompletions(CancellationToken.None) && wake.Wait(10_000, CancellationToken.None))
                {
                }

                results[id] = (int)engine.Evaluate("sum", cancellationToken: CancellationToken.None).AsNumber;
            });
            threads[i].Start();
        }

        foreach (Thread t in threads)
        {
            t.Join();
        }

        Assert.Equal([20, 40], results);
    }

    [Fact]
    public void NoWakeUpIsLostUnderLoad()
    {
        const int Producers = 4, Each = 20_000;
        var engine = new ScriptEngine();
        using var wake = new AutoResetEvent(false);
        engine.HostWorkReady += () => wake.Set();
        int ran = 0;
        Thread[] producers = [.. Enumerable.Range(0, Producers).Select(p => new Thread(() =>
        {
            var random = new Random(p);
            for (int i = 0; i < Each; i++)
            {
                engine.Dispatch(() => ran++);
                Thread.SpinWait(random.Next(400));
            }
        }))];
        foreach (Thread t in producers)
        {
            t.Start();
        }

        // The loop pumps only when told to: one lost call and it waits out the timeout.
        while (ran < Producers * Each)
        {
            Assert.True(wake.WaitOne(10_000), "no wake-up with " + (Producers * Each - ran) + " actions left");
            engine.RunHostCompletions(Ct);
        }

        foreach (Thread t in producers)
        {
            t.Join();
        }
    }

    [Fact]
    public void AHandlerThatThrowsIsCalledAgainWhileWorkIsLeft()
    {
        var engine = new ScriptEngine();
        using var told = new ManualResetEventSlim();
        int calls = 0, ran = 0;
        engine.Dispatch(() => ran++);

        // Nothing more is queued and nothing calls into the engine: only the event itself can try again.
        engine.HostWorkReady += () =>
        {
            if (Interlocked.Increment(ref calls) < 3)
            {
                throw new InvalidOperationException("broken loop");
            }

            told.Set();
        };
        Assert.True(told.Wait(10_000, Ct), "not called again");
        engine.RunHostCompletions(Ct);
        Assert.Equal(1, ran);
        Assert.Equal(3, Volatile.Read(ref calls));
    }

    [Fact]
    public void AHandlerThatAlwaysThrowsIsCalledEverMoreSeldomAndKeepsNoEngineAlive()
    {
        int[] calls = new int[1];
        WeakReference<ScriptEngine> engine = DroppedWithABrokenHandler(calls);
        Thread.Sleep(1000);

        // Pauses of 10, 20, 40 ms and so on make seven calls in the first second; a fixed one of 10 ms would make about a hundred.
        Assert.InRange(Volatile.Read(ref calls[0]), 2, 10);
        for (int i = 0; i < 100 && Alive(engine); i++)
        {
            Thread.Sleep(20);
            GC.Collect();
        }

        Assert.False(Alive(engine), "the pause between calls keeps the engine alive");
    }

    // In a frame of its own, so that no temporary of the test holds the engine while it collects.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static bool Alive(WeakReference<ScriptEngine> engine) => engine.TryGetTarget(out _);

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference<ScriptEngine> DroppedWithABrokenHandler(int[] calls)
    {
        var engine = new ScriptEngine();
        engine.HostWorkReady += () =>
        {
            Interlocked.Increment(ref calls[0]);
            throw new InvalidOperationException("broken loop");
        };
        engine.Dispatch(() => { });
        return new WeakReference<ScriptEngine>(engine);
    }

    [Fact]
    public void AHandlerThatDoesNothingIsNotCalledAgainByItself()
    {
        var engine = new ScriptEngine();
        int calls = 0;
        engine.HostWorkReady += () => Interlocked.Increment(ref calls);
        engine.Dispatch(() => { });
        Thread.Sleep(100);
        Assert.Equal(1, Volatile.Read(ref calls));
    }

    [Fact]
    public void WorkLeftByAPumpThatThrowsIsAnnouncedAgain()
    {
        var engine = new ScriptEngine();
        int calls = 0, ran = 0;
        engine.HostWorkReady += () => calls++;
        engine.Dispatch(() => throw new InvalidOperationException("first"));
        engine.Dispatch(() => ran++);
        Assert.ThrowsAny<Exception>(() => engine.RunHostCompletions(Ct));
        Assert.Equal(2, calls);
        engine.RunHostCompletions(Ct);
        Assert.Equal(1, ran);

        // An interrupt ends the pump before it takes anything.
        engine.Dispatch(() => ran++);
        engine.Interrupt();
        Assert.Throws<JsLimitException>(() => engine.RunHostCompletions(Ct));
        Assert.Equal(4, calls);
        engine.RunHostCompletions(Ct);
        Assert.Equal(2, ran);
    }

    [Fact]
    public void EveryCallThatEndsWithWorkLeftAnnouncesIt()
    {
        var engine = new ScriptEngine();
        int calls = 0;
        engine.HostWorkReady += () => calls++;
        engine.Dispatch(() => { });
        for (int i = 0; i < 5; i++)
        {
            engine.Interrupt();
            Assert.Throws<JsLimitException>(() => engine.RunHostCompletions(Ct));
        }

        Assert.Equal(6, calls);
        engine.Evaluate("1 + 1", cancellationToken: Ct);
        Assert.Equal(7, calls);
        engine.RunHostCompletions(Ct);
        Assert.Equal(7, calls);
    }

    // The documented loop: sleep until told, then pump. A wake-up that is lost shows as a wait that times out.
    private static void Loop(ScriptEngine engine, AutoResetEvent wake, Func<bool> done)
    {
        while (!done())
        {
            Assert.True(wake.WaitOne(10_000), "work was left without a wake-up");
            try
            {
                engine.RunHostCompletions(Ct);
            }
            catch (Exception e) when (e is InvalidOperationException or JsLimitException or JsException)
            {
            }
        }
    }

    [Fact]
    public void AWaitAsyncTimeoutThatRunsOutDuringADrainWakesTheHost()
    {
        var main = new ScriptEngine();
        var e = new ScriptEngine();
        e.SetProperty(e.Global, "sab", e.Deserialize(main.Serialize(main.Evaluate("new SharedArrayBuffer(8)", cancellationToken: Ct))));
        using var wake = new AutoResetEvent(false);
        e.HostWorkReady += () => wake.Set();
        bool settled = false;
        e.DefineGlobalFunction("seen", 0, (_, _) =>
        {
            settled = true;
            return default;
        });
        e.Evaluate("Atomics.waitAsync(new Int32Array(sab), 0, 0, 100).value.then(seen);", cancellationToken: Ct);

        // The timer fires while the first action runs, with the second still queued.
        e.Dispatch(() => Thread.Sleep(400));
        e.Dispatch(() => { });
        Loop(e, wake, () => settled);
    }

    // An engine whose work() promise is already queued to settle, with seen() to tell that a reaction ran.
    private static (ScriptEngine Engine, Func<bool> Seen) SettlingEngine(AutoResetEvent wake, string script)
    {
        var task = new TaskCompletionSource<int>();
        var engine = new ScriptEngine();
        bool seen = false;
        engine.HostWorkReady += () => wake.Set();
        DefineWork(engine, task.Task);
        engine.DefineGlobalFunction("seen", 0, (_, _) =>
        {
            seen = true;
            return default;
        });
        engine.DefineGlobalFunction("stop", 0, (_, _) =>
        {
            engine.InterruptKeepingJobs();
            return default;
        });
        engine.Evaluate(script, cancellationToken: Ct);
        task.SetResult(7);
        return (engine, () => seen);
    }

    [Fact]
    public void AJobLeftByAnActionThatThrowsIsAnnounced()
    {
        using var wake = new AutoResetEvent(false);
        (ScriptEngine engine, Func<bool> seen) = SettlingEngine(wake, "work().then(seen);");
        engine.Dispatch(() => throw new InvalidOperationException("boom"));
        Loop(engine, wake, seen);
    }

    [Theory]
    [InlineData("const p = work(); p.then(() => { stop(); for (;;) {} }); p.then(seen);")]
    [InlineData("const p = work(); p.then(() => { stop(); }); p.then(seen);")]
    public void AJobKeptByAnInterruptIsAnnounced(string script)
    {
        using var wake = new AutoResetEvent(false);
        (ScriptEngine engine, Func<bool> seen) = SettlingEngine(wake, script);
        Loop(engine, wake, seen);
    }

    [Fact]
    public void AJobKeptWhenRunJobsOrAnEvaluationThrowsIsAnnounced()
    {
        foreach (bool evaluate in new[] { false, true })
        {
            using var wake = new AutoResetEvent(false);
            var engine = new ScriptEngine();
            bool seen = false;
            engine.DefineGlobalFunction("seen", 0, (_, _) =>
            {
                seen = true;
                return default;
            });
            engine.DefineGlobalFunction("stop", 0, (_, _) =>
            {
                engine.InterruptKeepingJobs();
                return default;
            });
            engine.HostWorkReady += () => wake.Set();
            const string Script = "const p = Promise.resolve(); p.then(() => { stop(); for (;;) {} }); p.then(seen);";
            if (evaluate)
            {
                Assert.Throws<JsLimitException>(() => engine.Evaluate(Script, cancellationToken: Ct));
            }
            else
            {
                JsPromise go = engine.MainRealm.NewPromise();
                engine.SetProperty(engine.Global, "go", go.Value);
                engine.Evaluate(Script.Replace("Promise.resolve()", "go", StringComparison.Ordinal), cancellationToken: Ct);
                Assert.Throws<JsLimitException>(() =>
                {
                    go.Resolve(default);
                    engine.RunJobs(Ct);
                });
            }

            Loop(engine, wake, () => seen);
        }
    }

    [Fact]
    public void ARejectionNotYetReportedWhenAPumpThrowsIsAnnounced()
    {
        using var wake = new AutoResetEvent(false);
        var task = new TaskCompletionSource<int>();
        var engine = new ScriptEngine();
        engine.HostWorkReady += () => wake.Set();
        DefineWork(engine, task.Task);
        engine.Evaluate("work();", cancellationToken: Ct);
        task.SetException(new InvalidOperationException("task failed"));
        engine.Dispatch(() => throw new InvalidOperationException("boom"));

        Assert.True(wake.WaitOne(0));
        Assert.ThrowsAny<Exception>(() => engine.RunHostCompletions(Ct));
        Assert.True(wake.WaitOne(0));
        JsException e = Assert.Throws<JsException>(() => engine.RunHostCompletions(Ct));
        Assert.Contains("task failed", e.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARefusedPumpIsAnnouncedWhenTheEngineIsFree(bool queueJobsOnly)
    {
        using var wake = new AutoResetEvent(false);
        using var inside = new ManualResetEventSlim();
        using var leave = new ManualResetEventSlim();
        var engine = new ScriptEngine();
        int ran = 0;
        engine.HostWorkReady += () => wake.Set();
        engine.DefineGlobalFunction("block", 0, (_, _) =>
        {
            inside.Set();
            leave.Wait(Ct);
            return default;
        });
        var other = new Thread(() => engine.Evaluate("block()", cancellationToken: CancellationToken.None));
        other.Start();
        inside.Wait(Ct);
        engine.Dispatch(() => ran++);
        for (int i = 0; i < 5; i++)
        {
            wake.WaitOne(0);
            Assert.Throws<InvalidOperationException>(() =>
            {
                if (queueJobsOnly)
                {
                    engine.RunJobs(Ct);
                }
                else
                {
                    engine.RunHostCompletions(Ct);
                }
            });
        }

        // No call while the other thread is inside: the host would only be refused again.
        Assert.False(wake.WaitOne(0));
        leave.Set();
        other.Join();
        Loop(engine, wake, () => ran == 1);
    }

    [Fact]
    public void WorkLeftByAFailedPumpInsideAnEvaluationIsAnnouncedWhenItEnds()
    {
        using var wake = new AutoResetEvent(false);
        var engine = new ScriptEngine();
        int ran = 0;
        engine.DefineGlobalFunction("pump", 0, (_, _) =>
        {
            Assert.ThrowsAny<Exception>(() => engine.RunHostCompletions(Ct));

            // The handler's call for this is used up before the outer call ends.
            wake.WaitOne(0);
            return default;
        });
        engine.HostWorkReady += () => wake.Set();
        engine.Dispatch(() => throw new InvalidOperationException("boom"));
        engine.Dispatch(() => ran++);
        engine.Evaluate("pump()", cancellationToken: Ct);
        Loop(engine, wake, () => ran == 1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PumpsThatEndBeforeTakingAnythingLeaveNoWorkUnannounced(bool cancelled)
    {
        using var wake = new AutoResetEvent(false);
        (ScriptEngine engine, Func<bool> seen) = SettlingEngine(wake, "work().then(seen);");
        wake.WaitOne(0);
        for (int i = 0; i < 2; i++)
        {
            if (cancelled)
            {
                Assert.ThrowsAny<OperationCanceledException>(() => engine.RunHostCompletions(new CancellationToken(true)));
            }
            else
            {
                engine.Interrupt();
                Assert.Throws<JsLimitException>(() => engine.RunHostCompletions(Ct));
            }

            Assert.True(wake.WaitOne(0));
        }

        wake.Set();
        Loop(engine, wake, seen);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHandlerThatEntersTheEngineAfterAFailedCallDoesNotChangeTheReplay(bool enter)
    {
        var engine = new ScriptEngine();
        bool done = false;
        engine.HostWorkReady += () =>
        {
            if (enter && !done)
            {
                done = true;
                engine.Evaluate("globalThis.h = 1", cancellationToken: Ct);
            }
        };
        Assert.Throws<JsException>(() => engine.Evaluate("Promise.resolve().then(() => {}); throw new Error('a')", cancellationToken: Ct));
        engine.RunJobs(Ct);

        ReplayResult replay = ScriptEngine.Replay(engine.RecordLog, cancellationToken: Ct);
        Assert.True(replay.Divergence is null, replay.Divergence);
        Assert.Equal(enter, done);
    }

    [Theory]
    [InlineData("GetProperty")]
    [InlineData("Resolve")]
    [InlineData("Call")]
    [InlineData("an action")]
    public void JobsLeftByACallThatCompletesAreRunByTheLoop(string how)
    {
        using var wake = new AutoResetEvent(false);
        var engine = new ScriptEngine();
        bool seen = false;
        engine.HostWorkReady += () => wake.Set();
        engine.DefineGlobalFunction("seen", 0, (_, _) =>
        {
            seen = true;
            return default;
        });
        switch (how)
        {
            case "GetProperty":
                var o = (JsObject)engine.Evaluate("({ get g() { Promise.resolve().then(seen); return 1; } })", cancellationToken: Ct).AsObject!;
                engine.GetProperty(o, "g");
                break;
            case "Resolve":
                JsPromise p = engine.MainRealm.NewPromise();
                engine.SetProperty(engine.Global, "p", p.Value);
                engine.Evaluate("p.then(seen)", cancellationToken: Ct);
                p.Resolve(default);
                break;
            case "Call":
                engine.Call(engine.Evaluate("(() => { Promise.resolve().then(seen); })", cancellationToken: Ct), default, cancellationToken: Ct);
                break;
            default:
                engine.Dispatch(() => engine.Evaluate("Promise.resolve().then(seen)", cancellationToken: Ct));
                break;
        }

        if (!seen)
        {
            Loop(engine, wake, () => seen);
        }
    }

    // Four failing actions, then a good one: the handler pumps and catches, and nothing else ever happens.
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(50)]
    public void AHandlerThatPumpsAFailingEngineIsCalledUntilTheWorkIsDone(int failing)
    {
        var engine = new ScriptEngine();
        using var done = new ManualResetEventSlim();
        for (int i = 0; i < failing; i++)
        {
            engine.Dispatch(() => throw new InvalidOperationException("boom"));
        }

        engine.Dispatch(done.Set);
        int depth = 0, deepest = 0;
        engine.HostWorkReady += () =>
        {
            deepest = Math.Max(deepest, Interlocked.Increment(ref depth));
            try
            {
                engine.RunHostCompletions(Ct);
            }
            catch (InvalidOperationException)
            {
            }
            finally
            {
                Interlocked.Decrement(ref depth);
            }
        };
        Assert.True(done.Wait(30_000, Ct), "a call was lost");
        Assert.Equal(1, deepest);
    }

    [Fact]
    public void AHandlerWhosePumpAlwaysFailsDoesNotHoldItsThread()
    {
        var engine = new ScriptEngine();
        engine.Dispatch(() => { });
        int calls = 0;
        Action handler = () =>
        {
            Interlocked.Increment(ref calls);
            try
            {
                engine.RunHostCompletions(new CancellationToken(true));
            }
            catch (OperationCanceledException)
            {
            }
        };

        // Returns, though every pump fails and raises the event again; those calls come from the pool, one a moment.
        var watch = System.Diagnostics.Stopwatch.StartNew();
        engine.HostWorkReady += handler;
        Thread.Sleep(100);
        engine.HostWorkReady -= handler;
        Assert.InRange(Volatile.Read(ref calls), 2, watch.ElapsedMilliseconds + 2);
    }

    [Fact]
    public void OneEnginesHandlerDoesNotAffectAnothers()
    {
        ScriptEngine[] engines = [.. Enumerable.Range(0, 5).Select(_ => new ScriptEngine())];
        int woken = 0;
        for (int i = 0; i < engines.Length; i++)
        {
            int next = i + 1;
            engines[i].HostWorkReady += () =>
            {
                woken++;
                if (next < engines.Length)
                {
                    engines[next].Dispatch(() => { });
                }
            };
        }

        engines[0].Dispatch(() => { });
        Assert.Equal(5, woken);
    }

    [Fact]
    public void TwoThreadsTakingTurnsLoseNoWakeUp()
    {
        const int Rounds = 400;
        var engine = new ScriptEngine(new ScriptEngineOptions { ExplainErrors = false });
        using var wake = new AutoResetEvent(false);
        var turn = new object();
        engine.HostWorkReady += () => wake.Set();
        int seen = 0, ran = 0;
        engine.DefineGlobalFunction("seen", 0, (_, _) =>
        {
            seen++;
            return default;
        });

        // Scripts that throw leave their job behind; the dispatching thread meanwhile finds the engine in any state.
        var scripts = new Thread(() =>
        {
            for (int i = 0; i < Rounds; i++)
            {
                lock (turn)
                {
                    Assert.Throws<JsException>(() => engine.Evaluate("Promise.resolve().then(seen); throw 0", cancellationToken: CancellationToken.None));
                }
            }
        });
        var actions = new Thread(() =>
        {
            for (int i = 0; i < Rounds; i++)
            {
                engine.Dispatch(() => ran++);
                Thread.SpinWait(500);
            }
        });
        scripts.Start();
        actions.Start();
        while (Volatile.Read(ref seen) < Rounds || Volatile.Read(ref ran) < Rounds)
        {
            Assert.True(wake.WaitOne(10_000), "work was left without a wake-up");
            lock (turn)
            {
                engine.RunHostCompletions(Ct);
            }
        }

        scripts.Join();
        actions.Join();
    }

    [Fact]
    public void SubscribingInTheMiddleOfACallDoesNotSpinTheLoopThatIsRefused()
    {
        using var wake = new AutoResetEvent(false);
        using var inside = new ManualResetEventSlim();
        using var leave = new ManualResetEventSlim();
        var engine = new ScriptEngine();
        int ran = 0, calls = 0;
        engine.DefineGlobalFunction("block", 0, (_, _) =>
        {
            inside.Set();
            leave.Wait(Ct);
            return default;
        });
        var other = new Thread(() => engine.Evaluate("block()", cancellationToken: CancellationToken.None));
        other.Start();
        inside.Wait(Ct);
        engine.HostWorkReady += () =>
        {
            Interlocked.Increment(ref calls);
            wake.Set();
        };
        engine.Dispatch(() => ran++);
        Assert.True(wake.WaitOne(10_000));
        Assert.Throws<InvalidOperationException>(() => engine.RunHostCompletions(Ct));
        Assert.False(wake.WaitOne(100));
        leave.Set();
        other.Join();
        Loop(engine, wake, () => ran == 1);

        // One for the work and one for the end of the other call, not one for every refusal.
        Assert.InRange(Volatile.Read(ref calls), 2, 3);
    }

    [Fact]
    public void ATerminatedEngineCallsNoMore()
    {
        var engine = new ScriptEngine();
        int calls = 0;
        engine.HostWorkReady += () => calls++;
        engine.Terminate();
        engine.Dispatch(() => { });
        engine.HostWorkReady += () => calls++;
        Assert.Equal(0, calls);
    }

    [Fact]
    public void AWaitAsyncTimeoutWakesTheHost()
    {
        var main = new ScriptEngine();
        var other = new ScriptEngine();
        other.SetProperty(other.Global, "sab", other.Deserialize(main.Serialize(main.Evaluate("new SharedArrayBuffer(8)", cancellationToken: Ct))));
        using var wake = new SemaphoreSlim(0);
        other.Evaluate("globalThis.out = []; const a = new Int32Array(sab); Atomics.waitAsync(a, 0, 0, 200).value.then(v => out.push(v));", cancellationToken: Ct);

        // One wait was started before the handler subscribed, one after.
        other.HostWorkReady += () => wake.Release();
        other.Evaluate("Atomics.waitAsync(a, 1, 0, 30).value.then(v => out.push('short'));", cancellationToken: Ct);
        while (!other.RunHostCompletions(Ct))
        {
            Assert.True(wake.Wait(10_000, Ct), "no wake-up");
        }

        Assert.Equal("short,timed-out", other.ToDisplayString(other.Evaluate("out.sort().join()", cancellationToken: Ct)));
    }

    [Fact]
    public void TheHandlerIsNoPartOfTheRecording()
    {
        int calls = 0;
        void Configure(ScriptEngine e) => e.DefineGlobalFunction("work", 0, (_, _) => JsMarshal.FromTask(e.MainRealm, "work", () => Task.FromResult(1), (_, x) => JsValue.FromNumber(x)));
        void Subscribing(ScriptEngine e)
        {
            Configure(e);
            e.HostWorkReady += () => calls++;
        }

        byte[] Record(Action<ScriptEngine> configure)
        {
            var engine = new ScriptEngine(new ScriptEngineOptions { Configure = configure });
            engine.Evaluate("work().then(v => v + 1);", cancellationToken: Ct);
            engine.Dispatch(() => engine.Evaluate("1", cancellationToken: Ct));
            engine.RunUntilIdle(Ct);
            return engine.RecordLog.ToArray();
        }

        byte[] plain = Record(Configure);
        byte[] subscribed = Record(Subscribing);
        Assert.Equal(plain, subscribed);
        Assert.Equal(1, calls);

        ReplayResult replay = ScriptEngine.Replay(RecordLog.FromArray(subscribed), new ReplayOptions { Configure = Subscribing }, Ct);
        Assert.True(replay.Divergence is null, replay.Divergence);
        Assert.Equal(1, calls);
    }
}

public sealed class AsyncIteratorReturnTests
{
    // Web IDL 3.7.10.2: the asynchronous iterator prototype object's return function takes one argument.
    [Fact]
    public void ReturnHasLengthOne()
    {
        var engine = new ScriptEngine();
        engine.SetProperty(engine.Global, "ticks", JsMarshal.FromAsyncEnumerable(engine.MainRealm, "ticks", AsyncEnumerable.Empty<int>(), (_, x) => JsValue.FromNumber(x)));
        Assert.Equal(1, engine.Evaluate("ticks.return.length", cancellationToken: TestContext.Current.CancellationToken).AsNumber);
    }
}
