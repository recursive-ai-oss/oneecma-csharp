using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>Runs alone: the release reaches every prepared source in the process, and other tests here look at what one kept.</summary>
[CollectionDefinition(nameof(ReleaseReparsedBodiesTests), DisableParallelization = true)]
public sealed class ReleaseReparsedBodiesDefinition;

[Collection(nameof(ReleaseReparsedBodiesTests))]
public sealed class ReleaseReparsedBodiesTests
{
    private const string Padding = "/* ............................................................................................................................ */";

    // Three functions that are left out of the tree of a prepared source; h has one inside that is left out too.
    private const string Three = $$"""
        function f(a) { {{Padding}} return a + 1; }
        function g(a) { {{Padding}} return a * 2; }
        function h(a) { {{Padding}} function inner(b) { {{Padding}} return b - 1; } return inner(a); }
        """;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static int Templates(PreparedSource prepared) => prepared.Parsed!.Shared!.Templates.Count();

    // The bytecode of the top-level functions that is kept for the engines that follow.
    private static int Kept(PreparedSource prepared) => prepared.Parsed!.Shared!.Templates.Sum(t => t.Functions.Count(f => f.Body is not null));

    private static string Run(ScriptEngine engine, string source) => engine.ToDisplayString(engine.Evaluate(source, cancellationToken: Ct));

    private static string Run(ScriptEngine engine, PreparedSource prepared) => engine.ToDisplayString(engine.Evaluate(prepared, Ct));

    // Runs the source twice, calling every function, so that its bytecode is shared.
    private static PreparedSource Called(PreparedSource prepared)
    {
        for (int i = 0; i < 2; i++)
        {
            var engine = new ScriptEngine();
            Run(engine, prepared);
            Run(engine, "[f(1), g(2), h(5)].join()");
        }

        return prepared;
    }

    [Fact]
    public void BytecodeIsKeptFromTheSecondEvaluation()
    {
        PreparedSource prepared = PreparedSource.Script(Three, "t.js", Ct);
        var first = new ScriptEngine();
        Run(first, prepared);
        Assert.Equal("2,4,4", Run(first, "[f(1), g(2), h(5)].join()"));
        Assert.Equal(0, Templates(prepared));

        var second = new ScriptEngine();
        Run(second, prepared);
        Assert.Equal("2,4", Run(second, "[f(1), g(2)].join()"));
        Assert.Equal(1, Templates(prepared));
        Assert.Equal(2, Kept(prepared));
    }

    [Fact]
    public void ReleasedBytecodeIsMadeAgainByTheNextEvaluationAndKept()
    {
        PreparedSource prepared = Called(PreparedSource.Script(Three, "t.js", Ct));
        var first = new ScriptEngine();
        Run(first, prepared);
        Assert.Equal("2,4", Run(first, "[f(1), g(2)].join()"));
        Assert.Equal(3, Kept(prepared));

        PreparedSource.ReleaseReparsedBodies();
        Assert.Equal(0, Templates(prepared));

        // Made from a template before the release, and first called after it.
        Assert.Equal("3,6,4", Run(first, "[f(2), g(3), h(5)].join()"));

        var second = new ScriptEngine();
        Run(second, prepared);
        Assert.Equal("2,4,4", Run(second, "[f(1), g(2), h(5)].join()"));
        Assert.Equal(1, Templates(prepared));
        Assert.Equal(3, Kept(prepared));
    }

    // A clock that stands still, so that two runs of one script write the same record log.
    private sealed class StillHost : DefaultHost
    {
        public StillHost()
            : base(1)
        {
        }

        public override double CurrentTimeMs() => 0;

        public override double MonotonicMs() => 0;
    }

    [Theory]
    [InlineData(ExecutionMode.Fast, 0)]
    [InlineData(ExecutionMode.Fast, 1)]
    [InlineData(ExecutionMode.Friendly, 0)]
    public void TheRecordLogAndTheBillsAreThoseOfARunWithoutIt(ExecutionMode mode, int compileAfter)
    {
        // The release happens in the middle of the run, between first calls, and again between entries.
        const string Source = $$"""
            const tag = s => s;
            function site() { {{Padding}} return tag`a${1}b`; }
            function make(n) { {{Padding}} function add(x) { {{Padding}} return x + n; } return add; }
            function fail() { {{Padding}} return new Error('t').stack; }
            const before = [site() === site(), make(1)(2)];
            drop();
            [before, site() === site(), make(3)(4), fail()].join()
            """;
        (string, byte[], long, long) Once(bool release)
        {
            PreparedSource prepared = PreparedSource.Script(Source, "b.js", Ct);
            var engine = new ScriptEngine(new ScriptEngineOptions
            {
                Mode = mode,
                CompileThreshold = compileAfter,
                Host = new StillHost(),
                Configure = e => e.MainRealm.DefineData(e.MainRealm.Global, "drop", JsValue.FromObject(e.MainRealm.NewFunction("drop", 0, (_, _) =>
                {
                    if (release)
                    {
                        PreparedSource.ReleaseReparsedBodies();
                    }

                    return JsValue.Undefined;
                }))),
            });
            string value = Run(engine, prepared);
            if (release)
            {
                PreparedSource.ReleaseReparsedBodies();
            }

            value += Run(engine, "[make(5)(6), fail(), site() === site()].join()");
            return (value, engine.RecordLog.ToArray(), engine.AgentInternal.Fuel, engine.AgentInternal.Allocated);
        }

        (string value, byte[] log, long fuel, long allocated) = Once(release: false);
        (string released, byte[] releasedLog, long releasedFuel, long releasedAllocated) = Once(release: true);
        Assert.Equal(value, released);
        Assert.Equal(log, releasedLog);
        Assert.Equal(fuel, releasedFuel);
        Assert.Equal(allocated, releasedAllocated);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheNextFullCollectionFreesTheReleasedBytecode(bool blocking)
    {
        (ScriptEngine engine, PreparedSource prepared, WeakReference bytecode) = RunAndKeep();
        GC.Collect();
        Assert.True(bytecode.IsAlive);

        PreparedSource.ReleaseReparsedBodies();
        GC.Collect(2, GCCollectionMode.Forced, blocking);
        Gone(bytecode);
        Assert.Equal("2,4,4", Run(engine, "[f(1), g(2), h(5)].join()"));
        GC.KeepAlive(prepared);
    }

    [Fact]
    public void ADroppedSourceKeepsNoBytecodeAlive()
    {
        (ScriptEngine engine, WeakReference bytecode) = RunAndDrop();
        GC.Collect();
        Gone(bytecode);
        Assert.Equal("2,4,4", Run(engine, "[f(1), g(2), h(5)].join()"));
    }

    private static void Gone(WeakReference reference)
    {
        var waited = Stopwatch.StartNew();
        while (reference.IsAlive && waited.Elapsed < TimeSpan.FromSeconds(30))
        {
            Thread.Sleep(10);
        }

        Assert.False(reference.IsAlive);
    }

    // Apart, so that no local of a test keeps the source or a template. The weak reference is to the shared bytecode of f, which
    // the engine has taken over.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (ScriptEngine, PreparedSource, WeakReference) RunAndKeep()
    {
        PreparedSource prepared = Called(PreparedSource.Script(Three, "t.js", Ct));
        var engine = new ScriptEngine();
        Run(engine, prepared);
        Run(engine, "f(1)");
        return (engine, prepared, new WeakReference(prepared.Parsed!.Shared!.Templates.Single().Functions[0].Body));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (ScriptEngine, WeakReference) RunAndDrop()
    {
        (ScriptEngine engine, _, WeakReference bytecode) = RunAndKeep();
        return (engine, bytecode);
    }

    [Fact]
    public void SourcesStayListedWhileOthersComeAndGo()
    {
        List<PreparedSource> kept = [];
        for (int round = 0; round < 4; round++)
        {
            for (int i = 0; i < 300; i++)
            {
                PreparedSource prepared = PreparedSource.Script(Three, "t.js", Ct);
                if (i % 7 == 0)
                {
                    kept.Add(prepared);
                }
            }

            GC.Collect();
        }

        var engine = new ScriptEngine();
        foreach (PreparedSource prepared in kept)
        {
            Called(prepared);
            Run(engine, prepared);
            Run(engine, "f(1)");
        }

        Assert.All(kept, p => Assert.Equal(1, Templates(p)));
        PreparedSource.ReleaseReparsedBodies();
        Assert.All(kept, p => Assert.Equal(0, Templates(p)));
    }

    [Fact]
    public void AllocatesNothing()
    {
        var engine = new ScriptEngine();
        List<PreparedSource> kept = [];
        for (int i = 0; i < 500; i++)
        {
            kept.Add(Called(PreparedSource.Script(Three, "t.js", Ct)));
            Run(engine, kept[^1]);
            Run(engine, "f(1)");
        }

        for (int call = 0; call < 3; call++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            PreparedSource.ReleaseReparsedBodies();
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        GC.KeepAlive(kept);
    }

    [Fact]
    public async Task DoesNotWaitForARunningScript()
    {
        PreparedSource prepared = Called(PreparedSource.Script(Three + "f(1); if (globalThis.started) { started(); for (;;) {} }", "t.js", Ct));
        Assert.Equal(1, Templates(prepared));
        using var started = new ManualResetEventSlim();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { Fuel = long.MaxValue, WallClockMs = 300_000 } });
        engine.MainRealm.DefineData(engine.MainRealm.Global, "started", JsValue.FromObject(engine.MainRealm.NewFunction("started", 0, (_, _) =>
        {
            started.Set();
            return JsValue.Undefined;
        })));
        Task busy = Task.Run(() => engine.Evaluate(prepared, stop.Token), Ct);
        Assert.True(started.Wait(TimeSpan.FromSeconds(30), Ct));

        var taken = Stopwatch.StartNew();
        PreparedSource.ReleaseReparsedBodies();
        Assert.True(taken.Elapsed < TimeSpan.FromSeconds(10));
        Assert.False(busy.IsCompleted);
        Assert.Equal(0, Templates(prepared));

        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => busy);
    }

    [Fact]
    public async Task MayBeCalledUnderALockOfTheHostWhileOthersPrepareAndRun()
    {
        var hostLock = new Lock();
        using var done = new CancellationTokenSource();
        PreparedSource shared = PreparedSource.Script(Three, "s.js", Ct);
        Task[] runners = Enumerable.Range(0, 4).Select(_ => Task.Run(
            () =>
            {
                for (int i = 0; i < 150; i++)
                {
                    PreparedSource own = PreparedSource.Script(Three, "t.js", Ct);
                    foreach (PreparedSource prepared in new[] { shared, own })
                    {
                        var engine = new ScriptEngine();
                        engine.MainRealm.DefineData(engine.MainRealm.Global, "locked", JsValue.FromObject(engine.MainRealm.NewFunction("locked", 0, (_, _) =>
                        {
                            lock (hostLock)
                            {
                                return JsValue.Undefined;
                            }
                        })));
                        Run(engine, prepared);
                        Assert.Equal("2,4,4", Run(engine, "locked(); [f(1), g(2), h(5)].join()"));
                    }
                }
            },
            Ct)).ToArray();
        Task<long> releasing = Task.Run(
            () =>
            {
                long allocated = 0;
                while (!done.IsCancellationRequested)
                {
                    lock (hostLock)
                    {
                        long before = GC.GetAllocatedBytesForCurrentThread();
                        PreparedSource.ReleaseReparsedBodies();
                        allocated += GC.GetAllocatedBytesForCurrentThread() - before;
                    }

                    Thread.Yield();
                }

                return allocated;
            },
            Ct);

        await Task.WhenAll(runners).WaitAsync(TimeSpan.FromMinutes(2), Ct);
        await done.CancelAsync();
        Assert.Equal(0, await releasing);
    }
}
