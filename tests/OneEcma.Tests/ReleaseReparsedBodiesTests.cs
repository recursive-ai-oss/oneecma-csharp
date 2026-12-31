using System.Diagnostics;
using System.Runtime.CompilerServices;
using RecursiveAI.OneEcma.Syntax;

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

    private static LazyBody Body(PreparedSource prepared, int index)
        => ((FunctionDeclaration)prepared.Parsed!.Program.Body[index]).Function.Lazy!;

    private static string Run(ScriptEngine engine, string source) => engine.ToDisplayString(engine.Evaluate(source, cancellationToken: Ct));

    private static string Run(ScriptEngine engine, PreparedSource prepared) => engine.ToDisplayString(engine.Evaluate(prepared, Ct));

    // Calls every function once in an engine of its own: the parse after that is the one that is kept.
    private static PreparedSource Called(PreparedSource prepared)
    {
        var engine = new ScriptEngine();
        Run(engine, prepared);
        Run(engine, "[f(1), g(2), h(5)].join()");
        return prepared;
    }

    [Fact]
    public void ABodyIsKeptFromTheSecondTimeItIsParsedAgain()
    {
        PreparedSource prepared = PreparedSource.Script(Three, "t.js", Ct);
        var first = new ScriptEngine();
        Run(first, prepared);
        Assert.Equal("2,4,4", Run(first, "[f(1), g(2), h(5)].join()"));
        Assert.Null(Body(prepared, 0).Reparsed);
        Assert.Null(Body(prepared, 2).Reparsed);

        var second = new ScriptEngine();
        Run(second, prepared);
        Assert.Equal("2,4", Run(second, "[f(1), g(2)].join()"));
        Assert.NotNull(Body(prepared, 0).Reparsed);
        Assert.NotNull(Body(prepared, 1).Reparsed);
        Assert.Null(Body(prepared, 2).Reparsed);
    }

    [Fact]
    public void AReleasedBodyIsParsedAgainAtTheNextFirstCallAndKept()
    {
        PreparedSource prepared = Called(PreparedSource.Script(Three, "t.js", Ct));
        var first = new ScriptEngine();
        Run(first, prepared);
        Assert.Equal("2,4", Run(first, "[f(1), g(2)].join()"));
        Assert.NotNull(Body(prepared, 0).Reparsed);
        Assert.NotNull(Body(prepared, 1).Reparsed);

        PreparedSource.ReleaseReparsedBodies();
        Assert.Null(Body(prepared, 0).Reparsed);
        Assert.Null(Body(prepared, 1).Reparsed);

        // Compiled before the release, and first called after it.
        Assert.Equal("3,6,4", Run(first, "[f(2), g(3), h(5)].join()"));
        Assert.Null(Body(prepared, 0).Reparsed);
        Assert.NotNull(Body(prepared, 2).Reparsed);

        var second = new ScriptEngine();
        Run(second, prepared);
        Assert.Equal("2,4,4", Run(second, "[f(1), g(2), h(5)].join()"));
        Assert.NotNull(Body(prepared, 0).Reparsed);

        PreparedSource.ReleaseReparsedBodies();
        Assert.Null(Body(prepared, 0).Reparsed);
        Assert.Null(Body(prepared, 2).Reparsed);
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
    public void ReachesASourceTheHostDroppedAndTheNextFullCollectionFreesTheTree(bool blocking)
    {
        (ScriptEngine engine, WeakReference tree) = RunAndDrop();
        GC.Collect();
        Assert.True(tree.IsAlive);

        PreparedSource.ReleaseReparsedBodies();
        GC.Collect(2, GCCollectionMode.Forced, blocking);
        var waited = Stopwatch.StartNew();
        while (tree.IsAlive && waited.Elapsed < TimeSpan.FromSeconds(30))
        {
            Thread.Sleep(10);
        }

        Assert.False(tree.IsAlive);
        Assert.Equal("2,4,4", Run(engine, "[f(1), g(2), h(5)].join()"));
    }

    // Apart, so that no local of the test keeps the source or the tree.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (ScriptEngine, WeakReference) RunAndDrop()
    {
        PreparedSource prepared = Called(PreparedSource.Script(Three, "t.js", Ct));
        var engine = new ScriptEngine();
        Run(engine, prepared);
        Run(engine, "f(1)");
        return (engine, new WeakReference(Body(prepared, 0).Reparsed));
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

        Assert.All(kept, p => Assert.NotNull(Body(p, 0).Reparsed));
        PreparedSource.ReleaseReparsedBodies();
        Assert.All(kept, p => Assert.Null(Body(p, 0).Reparsed));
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
        PreparedSource prepared = PreparedSource.Script(Three + "f(1); started(); for (;;) {}", "t.js", Ct);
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
        Assert.Null(Body(prepared, 0).Reparsed);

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
