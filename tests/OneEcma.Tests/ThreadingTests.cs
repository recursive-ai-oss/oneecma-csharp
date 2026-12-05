using System.Diagnostics;

namespace RecursiveAI.OneEcma.Tests;

public class ThreadingTests
{
    // Varied work in one script: Intl for three locales, RegExp, strings, collections, BigInt, Date, JSON, sorting, classes, generators, async.
    private static readonly string[] Workloads =
    [
        """
        const out = [];
        for (const loc of ['en-US', 'de', 'fr', 'es', 'pt-BR', 'en-GB']) {
          out.push(new Intl.NumberFormat(loc, { style: 'currency', currency: 'EUR' }).format(1234567.891));
          out.push(new Intl.DateTimeFormat(loc, { dateStyle: 'full', timeStyle: 'long', timeZone: 'America/Chicago' }).format(new Date(1.7e12)));
          out.push(new Intl.PluralRules(loc).select(3), new Intl.ListFormat(loc).format(['a', 'b', 'c']));
          out.push(['b', 'ä', 'a', 'z', 'é'].sort(new Intl.Collator(loc).compare).join(''));
          out.push(new Intl.RelativeTimeFormat(loc).format(-3, 'day'));
          out.push([...new Intl.Segmenter(loc, { granularity: 'word' }).segment('Hello, wörld! 你好')].length);
        }
        out.join('|')
        """,
        """
        let n = 0;
        const re = /(?<y>\d{4})-(?<m>\d{2})-(?<d>\d{2})|\b(\w+)@(\w+)\.com\b/gu;
        const text = Array.from({ length: 200 }, (_, i) => `2024-${String(i % 12 + 1).padStart(2, '0')}-15 user${i}@host${i}.com ñandú`).join('\n');
        for (const m of text.matchAll(re)) n += m[0].length;
        n + ':' + text.replace(/\p{L}+/gu, w => w.length).length + ':' + 'aaaaaaaaaaaaaaaaaaaa'.match(/^(a+)+$/)[0].length
        """,
        """
        const m = new Map(); const s = new Set();
        for (let i = 0; i < 3000; i++) { m.set('k' + (i * 7919 % 1000), i); s.add(i % 97); }
        const arr = [...m.entries()].sort((a, b) => b[1] - a[1] || (a[0] < b[0] ? -1 : 1)).slice(0, 5);
        JSON.stringify(arr) + s.size + JSON.stringify(JSON.parse(JSON.stringify({ a: [1, { b: 2 }], c: 'x' })))
        """,
        """
        let f = 1n; for (let i = 1n; i <= 60n; i++) f *= i;
        const d = new Date(Date.UTC(2020, 1, 29, 12));
        f.toString(36) + '|' + d.toISOString() + '|' + d.toLocaleString('de', { timeZone: 'Europe/Berlin' }) + '|' + (0.1 + 0.2) + '|' + (123.456).toFixed(1)
        """,
        """
        class A { #p = 1; static s = 2; get v() { return this.#p; } *gen() { yield 1; yield* [2, 3]; } }
        let t = 0; for (const x of new A().gen()) t += x;
        const r = []; Promise.resolve(5).then(v => r.push(v)).then(() => r.push('done'));
        const ta = new Float64Array([3, 1, 2]).sort(); const sab = new SharedArrayBuffer(8); Atomics.add(new Int32Array(sab), 0, 5);
        t + ':' + new A().v + ':' + A.s + ':' + Array.from(ta) + ':' + Atomics.load(new Int32Array(sab), 0) + ':' + [..."héllo wörld"].reverse().join('') + ':' + 'İ'.toLowerCase().length + ':' + 'straße'.toUpperCase()
        """,
    ];

    private static string RunWorkloads(int variant)
    {
        var results = new List<string>();
        using var cts = new CancellationTokenSource();
        for (int w = 0; w < Workloads.Length; w++)
        {
            var e = new ScriptEngine();
            JsValue v = e.Evaluate(Workloads[(w + variant) % Workloads.Length], cancellationToken: cts.Token);
            e.RunUntilIdle(cts.Token);
            results.Add((w + variant) % Workloads.Length + "=" + e.ToDisplayString(v));
        }

        results.Sort(StringComparer.Ordinal);
        return string.Join("\n", results);
    }

    [Fact]
    public void ManyEnginesOnManyThreadsGiveTheSerialResults()
    {
        int threads = Math.Clamp(Environment.ProcessorCount * 2, 8, 48);

        // The first parallel round also races the lazy loading of the shared locale and Unicode tables.
        var cold = new string[threads];
        RunParallel(threads, i => cold[i] = RunWorkloads(i % Workloads.Length));

        var expected = new string[Workloads.Length];
        for (int v = 0; v < Workloads.Length; v++)
        {
            expected[v] = RunWorkloads(v);
        }

        for (int round = 0; round < 3; round++)
        {
            var got = new string[threads];
            RunParallel(threads, i => got[i] = RunWorkloads(i % Workloads.Length));
            for (int i = 0; i < threads; i++)
            {
                Assert.Equal(expected[i % Workloads.Length], got[i]);
            }
        }

        for (int i = 0; i < threads; i++)
        {
            Assert.Equal(expected[i % Workloads.Length], cold[i]);
        }
    }

    private static void RunParallel(int threads, Action<int> work)
    {
        using var barrier = new Barrier(threads);
        var errors = new List<Exception>();
        var list = new List<Thread>();
        for (int i = 0; i < threads; i++)
        {
            int index = i;
            var t = new Thread(() =>
            {
                try
                {
                    barrier.SignalAndWait();
                    work(index);
                }
                catch (Exception e)
                {
                    lock (errors)
                    {
                        errors.Add(e);
                    }
                }
            }, 16 << 20);
            list.Add(t);
            t.Start();
        }

        foreach (Thread t in list)
        {
            t.Join();
        }

        Assert.True(errors.Count == 0, errors.Count == 0 ? string.Empty : errors[0].ToString());
    }

    [Fact]
    public void AnIdleEngineCanBeEnteredFromAnotherThread()
    {
        var engine = new ScriptEngine();
        Assert.Equal("2", engine.ToDisplayString(engine.Evaluate("1 + 1", cancellationToken: TestContext.Current.CancellationToken)));
        string? other = null;
        var t = new Thread(() => other = engine.ToDisplayString(engine.Evaluate("6 * 7", cancellationToken: CancellationToken.None)));
        t.Start();
        t.Join();
        Assert.Equal("42", other);

        // And back again: no thread owns an idle engine.
        Assert.Equal("3", engine.ToDisplayString(engine.Evaluate("1 + 2", cancellationToken: TestContext.Current.CancellationToken)));
        engine.Rebind();
    }

    [Fact]
    public void EnteringWhileAnotherThreadRunsScriptIsRefused()
    {
        var engine = new ScriptEngine();
        using var inside = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        engine.DefineGlobalFunction("hold", 0, (_, _) =>
        {
            inside.Set();
            Assert.True(release.Wait(TimeSpan.FromSeconds(30), CancellationToken.None));
            return JsValue.True;
        });
        string? result = null;
        var runner = new Thread(() => result = engine.ToDisplayString(engine.Evaluate("hold()", cancellationToken: CancellationToken.None)));
        runner.Start();
        Assert.True(inside.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        try
        {
            InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => engine.Evaluate("1", cancellationToken: CancellationToken.None));
            Assert.Contains("in use on another thread", ex.Message, StringComparison.Ordinal);
            Assert.Throws<InvalidOperationException>(() => engine.GetProperty(engine.Global, "x"));
            Assert.Throws<InvalidOperationException>(engine.Rebind);
        }
        finally
        {
            release.Set();
            runner.Join();
        }

        Assert.Equal("true", result);
        Assert.Equal("2", engine.ToDisplayString(engine.Evaluate("1 + 1", cancellationToken: TestContext.Current.CancellationToken)));
    }

    /// <summary>A context whose continuations always run on a new thread, the way a multi-threaded context may resume a caller on another pool thread.</summary>
    private sealed class HoppingContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
        {
            var t = new Thread(() =>
            {
                SetSynchronizationContext(this);
                d(state);
            });
            t.Start();
        }
    }

    [Fact]
    public async Task ACallerResumedOnAnotherThreadAfterAnAsyncApiCanUseTheEngine()
    {
        var engine = new ScriptEngine();
        var done = new TaskCompletionSource<(Thread Before, Thread After, string Value)>(TaskCreationOptions.RunContinuationsAsynchronously);
        new HoppingContext().Post(async _ =>
        {
            try
            {
                HostOperation op = engine.StartHostOperation();
                _ = Task.Run(async () =>
                {
                    await Task.Delay(50);
                    op.Complete();
                });
                // Thread objects, not ids: an exited thread's managed id can be handed to the next thread.
                Thread before = Thread.CurrentThread;
                await engine.RunUntilIdleAsync();

                // The pump may finish without suspending; Yield makes the hop to another thread certain.
                await Task.Yield();
                Thread after = Thread.CurrentThread;

                // A synchronous call on whatever thread the caller resumed on.
                JsValue v = engine.Evaluate("6 * 7", cancellationToken: CancellationToken.None);
                done.SetResult((before, after, engine.ToDisplayString(v)));
            }
            catch (Exception e)
            {
                done.SetException(e);
            }
        }, null);
        (Thread before, Thread after, string value) = await done.Task.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        Assert.NotSame(before, after);
        Assert.Equal("42", value);
    }

    [Fact]
    public void TerminateStopsARunningScriptFromAnotherThread()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { Fuel = long.MaxValue / 2, WallClockMs = 0 } });
        var started = new ManualResetEventSlim();
        engine.DefineGlobalFunction("started", 0, (_, _) =>
        {
            started.Set();
            return default;
        });
        var sw = Stopwatch.StartNew();
        var killer = new Thread(() =>
        {
            started.Wait();
            Thread.Sleep(50);
            engine.Terminate();
        });
        killer.Start();
        JsLimitException ex = Assert.Throws<JsLimitException>(() => engine.Evaluate("started(); try { for (;;) {} } catch (e) { 'caught' }", cancellationToken: TestContext.Current.CancellationToken));
        killer.Join();
        started.Dispose();
        Assert.Equal(LimitKind.Terminated, ex.Kind);
        Assert.Contains("terminated by the host", ex.Message, StringComparison.Ordinal);
        Assert.NotNull(ex.Report);
        Assert.True(sw.ElapsedMilliseconds < 5000);
        Assert.True(engine.IsTerminated);

        // The engine stays terminated, and every later call says so.
        Assert.Equal(LimitKind.Terminated, Assert.Throws<JsLimitException>(() => engine.Evaluate("1", cancellationToken: TestContext.Current.CancellationToken)).Kind);
    }

    [Fact]
    public void InterruptEndsOneRunAndTheEngineKeepsWorking()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { Fuel = long.MaxValue / 2 } });
        var started = new ManualResetEventSlim();
        engine.DefineGlobalFunction("started", 0, (_, _) =>
        {
            started.Set();
            return default;
        });
        var killer = new Thread(() =>
        {
            started.Wait();
            engine.Interrupt();
        });
        killer.Start();
        Assert.Equal(LimitKind.Terminated, Assert.Throws<JsLimitException>(() => engine.Evaluate("started(); while (true) {}", cancellationToken: TestContext.Current.CancellationToken)).Kind);
        killer.Join();
        started.Dispose();
        Assert.False(engine.IsTerminated);
        Assert.Equal("3", engine.ToDisplayString(engine.Evaluate("1 + 2", cancellationToken: TestContext.Current.CancellationToken)));
    }

    [Fact]
    public void AtomicsWaitAndNotifyWorkAcrossEngines()
    {
        var main = new ScriptEngine();
        main.Evaluate("globalThis.sab = new SharedArrayBuffer(16); globalThis.i32 = new Int32Array(sab);", cancellationToken: TestContext.Current.CancellationToken);
        SerializedValue shared = main.Serialize(main.Global.Get("sab"));
        string? result = null;
        var ready = new ManualResetEventSlim();
        var worker = new Thread(() =>
        {
            var e = new ScriptEngine();
            e.SetProperty(e.Global, "sab", e.Deserialize(shared));
            e.DefineGlobalFunction("ready", 0, (_, _) =>
            {
                ready.Set();
                return default;
            });
            JsValue v = e.Evaluate("const a = new Int32Array(sab); ready(); Atomics.wait(a, 0, 0, 10000)", cancellationToken: CancellationToken.None);
            result = e.ToDisplayString(v);
        });
        worker.Start();
        ready.Wait(TestContext.Current.CancellationToken);
        Thread.Sleep(100);
        int woken = 0;
        for (int i = 0; i < 100 && woken == 0; i++)
        {
            woken = (int)main.Evaluate("Atomics.notify(i32, 0, 1)", cancellationToken: TestContext.Current.CancellationToken).AsNumber;
            Thread.Sleep(20);
        }

        worker.Join();
        ready.Dispose();
        Assert.Equal(1, woken);
        Assert.Equal("ok", result);
    }

    [Fact]
    public void AtomicsWaitTimesOutInRealTimeOnASharedBlock()
    {
        var main = new ScriptEngine();
        var other = new ScriptEngine();
        other.SetProperty(other.Global, "sab", other.Deserialize(main.Serialize(main.Evaluate("new SharedArrayBuffer(8)", cancellationToken: TestContext.Current.CancellationToken))));
        var sw = Stopwatch.StartNew();
        JsValue v = other.Evaluate("Atomics.wait(new Int32Array(sab), 0, 0, 120)", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("timed-out", other.ToDisplayString(v));
        Assert.True(sw.ElapsedMilliseconds >= 110, "waited " + sw.ElapsedMilliseconds);
    }

    [Fact]
    public void WaitAsyncIsResolvedByAnotherEnginesNotifyThroughTheEventLoop()
    {
        var main = new ScriptEngine();
        main.Evaluate("globalThis.sab = new SharedArrayBuffer(8); globalThis.i32 = new Int32Array(sab); globalThis.log = [];", cancellationToken: TestContext.Current.CancellationToken);
        SerializedValue shared = main.Serialize(main.Global.Get("sab"));
        var notifier = new Thread(() =>
        {
            var e = new ScriptEngine();
            e.SetProperty(e.Global, "sab", e.Deserialize(shared));
            e.Evaluate("const a = new Int32Array(sab); let n = 0; for (let i = 0; i < 2000 && n === 0; i++) { n = Atomics.notify(a, 0); for (let j = 0; j < 20000; j++); }", cancellationToken: CancellationToken.None);
        });
        main.Evaluate("const r = Atomics.waitAsync(i32, 0, 0, 20000); log.push(r.async); r.value.then(v => log.push(v));", cancellationToken: TestContext.Current.CancellationToken);
        notifier.Start();

        // The loop waits for the waiter (a host operation) and settles it when the other engine notifies.
        main.RunUntilIdle(TestContext.Current.CancellationToken);
        notifier.Join();
        Assert.Equal("true,ok", main.ToDisplayString(main.Evaluate("log.join()", cancellationToken: TestContext.Current.CancellationToken)));
    }

    [Fact]
    public void WaitAsyncTimesOutOnTheHostClockOnASharedBlock()
    {
        var main = new ScriptEngine();
        var other = new ScriptEngine();
        other.SetProperty(other.Global, "sab", other.Deserialize(main.Serialize(main.Evaluate("new SharedArrayBuffer(8)", cancellationToken: TestContext.Current.CancellationToken))));
        other.Evaluate("globalThis.out = []; Atomics.waitAsync(new Int32Array(sab), 0, 0, 60).value.then(v => out.push(v));", cancellationToken: TestContext.Current.CancellationToken);
        var sw = Stopwatch.StartNew();
        other.RunUntilIdle(TestContext.Current.CancellationToken);
        Assert.Equal("timed-out", other.ToDisplayString(other.Evaluate("out.join()", cancellationToken: TestContext.Current.CancellationToken)));
        Assert.True(sw.ElapsedMilliseconds >= 50);
    }

    [Fact]
    public void TerminateWakesABlockedWait()
    {
        var main = new ScriptEngine();
        var other = new ScriptEngine();
        other.SetProperty(other.Global, "sab", other.Deserialize(main.Serialize(main.Evaluate("new SharedArrayBuffer(8)", cancellationToken: TestContext.Current.CancellationToken))));
        LimitKind? kind = null;
        var ready = new ManualResetEventSlim();
        other.DefineGlobalFunction("ready", 0, (_, _) =>
        {
            ready.Set();
            return default;
        });
        var t = new Thread(() =>
        {
            other.Rebind();
            try
            {
                other.Evaluate("ready(); Atomics.wait(new Int32Array(sab), 0, 0)", cancellationToken: CancellationToken.None);
            }
            catch (JsLimitException e)
            {
                kind = e.Kind;
            }
        });
        t.Start();
        ready.Wait(TestContext.Current.CancellationToken);
        Thread.Sleep(50);
        var sw = Stopwatch.StartNew();
        other.Terminate();
        t.Join();
        ready.Dispose();
        Assert.Equal(LimitKind.Terminated, kind);
        Assert.True(sw.ElapsedMilliseconds < 2000);

        // A terminated engine is no longer a waiter: nobody is left to wake.
        Assert.Equal("0", main.ToDisplayString(main.Evaluate("Atomics.notify(new Int32Array(sab = new SharedArrayBuffer(8)), 0)", cancellationToken: TestContext.Current.CancellationToken)));
    }

    [Fact]
    public void AMessageDeliveredToAWorkerReplaysWithoutTheSender()
    {
        var sender = new ScriptEngine();
        SerializedValue msg = sender.Serialize(sender.Evaluate("({ id: 7, items: [{ price: 2 }, { price: 3 }], when: new Date(0) })", cancellationToken: TestContext.Current.CancellationToken));
        var worker = new ScriptEngine();
        JsValue handler = default;
        worker.DefineGlobalFunction("onmessage", 1, (_, a) =>
        {
            handler = a[0];
            return default;
        });
        worker.Evaluate("onmessage(m => m.items.reduce((s, i) => s + i.price, 0) * m.id);", cancellationToken: TestContext.Current.CancellationToken);
        JsValue result = worker.Call(handler, default, [worker.Deserialize(msg)], TestContext.Current.CancellationToken);
        Assert.Equal("35", worker.ToDisplayString(result));
        Assert.True(worker.RecordLog.IsReplayable, worker.RecordLog.NotReplayableReason);
    }

    [Fact]
    public void ADeliveredMessageIsDataInTheWorkersLog()
    {
        var sender = new ScriptEngine();
        SerializedValue msg = sender.Serialize(sender.Evaluate("({ id: 7, when: new Date(86400000), tags: new Set(['a', 'b']), items: [{ price: 2 }, { price: 3 }] })", cancellationToken: TestContext.Current.CancellationToken));
        var worker = new ScriptEngine();
        JsValue handler = default;
        worker.DefineGlobalFunction("onmessage", 1, (_, a) =>
        {
            handler = a[0];
            return default;
        });
        worker.DefineGlobalFunction("emit", 1, (_, _) => default);
        worker.Evaluate("onmessage(m => { emit(m.items.reduce((s, i) => s + i.price, 0) * m.id + m.when.getTime() + m.tags.size); return m.tags.has('b'); });", cancellationToken: TestContext.Current.CancellationToken);
        JsValue got = worker.Call(handler, default, [worker.Deserialize(msg)], TestContext.Current.CancellationToken);
        Assert.True(got.AsBoolean);
        Assert.True(worker.RecordLog.IsReplayable, worker.RecordLog.NotReplayableReason);

        // The worker replays alone: the sender is not needed to reproduce what the worker did with the message.
        ReplayResult replay = ScriptEngine.Replay(worker.RecordLog, new ReplayOptions { Configure = e =>
        {
            e.DefineGlobalFunction("onmessage", 1, (_, _) => default);
            e.DefineGlobalFunction("emit", 1, (_, _) => default);
        } }, TestContext.Current.CancellationToken);
        Assert.Null(replay.Divergence);
    }
}
