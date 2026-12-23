using RecursiveAI.OneEcma.Diagnostics;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>Runs alone: the default policy reads process-wide managed memory, which tests running in parallel would move.</summary>
[CollectionDefinition(nameof(ManagedMemorySensitive), DisableParallelization = true)]
public sealed class ManagedMemorySensitive;

/// <summary>The host's policy for weak-reference collection points: when it asks for one, what dies, and that a replay reaches the same points.</summary>
[Collection(nameof(ManagedMemorySensitive))]
public class WeakCollectionPolicyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class EagerHost : DefaultHost
    {
        internal int Questions;
        internal bool Answer = true;

        public override bool WantsWeakCollection()
        {
            Questions++;
            return Answer;
        }
    }

    private sealed class SmallGrowthHost : DefaultHost
    {
        protected override long WeakCollectionGrowthBytes => 1 << 20;
    }

    private const string Make = "globalThis.r = (function () { return new WeakRef({ a: 1 }); })(); globalThis.held = {}; globalThis.k = new WeakRef(held);";

    [Fact]
    public void WithoutAPolicyTargetsLiveUntilAScriptAsks()
    {
        var host = new EagerHost { Answer = false };
        var e = new ScriptEngine(new ScriptEngineOptions { Host = host });
        e.Evaluate(Make, "a.js", Ct);
        e.Evaluate("void 0", "b.js", Ct);
        Assert.Equal("true", e.ToDisplayString(e.Evaluate("r.deref() !== undefined", "c.js", Ct)));
        Assert.True(host.Questions > 0);
    }

    [Fact]
    public void AHostThatAsksCollectsAfterTheJobsDrainAndKeepsReachableTargets()
    {
        var e = new ScriptEngine(new ScriptEngineOptions { Host = new EagerHost() });
        e.Evaluate(Make, "a.js", Ct);
        e.RunJobs(Ct);
        GC.Collect(); // a point collects the young generations only, which can leave a target that a dead older object names
        Assert.Equal("true,true", e.ToDisplayString(e.Evaluate("[r.deref() === undefined, k.deref() === held].join()", "c.js", Ct)));
    }

    [Fact]
    public void NoQuestionIsAskedBeforeAnyWeakTargetExists()
    {
        var host = new EagerHost();
        var e = new ScriptEngine(new ScriptEngineOptions { Host = host });
        e.Evaluate("Promise.resolve(1).then(() => 2)", "a.js", Ct);
        e.RunJobs(Ct);
        Assert.Equal(0, host.Questions);
    }

    [Fact]
    public void ARegistryCallbackRunsAfterAPolicyCollectionPoint()
    {
        var e = new ScriptEngine(new ScriptEngineOptions { Host = new EagerHost() });
        e.Evaluate("""
            globalThis.log = [];
            globalThis.reg = new FinalizationRegistry((v) => log.push('cleaned ' + v));
            (function () { reg.register({}, 'x'); })();
            """, "a.js", Ct);
        e.RunJobs(Ct);
        if (e.ToDisplayString(e.Evaluate("log.join()", "b.js", Ct)).Length == 0)
        {
            // A point collects the young generations only, and an older object that is dead too can still name the target there. A
            // collection of the whole heap must free it, and the point after that must run the callback.
            GC.Collect();
            e.Evaluate("void 0", "c.js", Ct);
            e.RunJobs(Ct);
        }

        Assert.Equal("cleaned x", e.ToDisplayString(e.Evaluate("log.join()", "d.js", Ct)));
    }

    [Fact]
    public void ReplayReachesTheSameCollectionPoints()
    {
        var e = new ScriptEngine(new ScriptEngineOptions { Host = new EagerHost() });
        e.Evaluate(Make, "a.js", Ct);
        e.RunJobs(Ct);
        GC.Collect(); // a point collects the young generations only, which can leave a target that a dead older object names
        string original = e.ToDisplayString(e.Evaluate("[r.deref() === undefined, k.deref() === held].join()", "c.js", Ct));
        Assert.Equal("true,true", original);
        Assert.True(e.RecordLog.IsReplayable);

        ReplayResult rep = ScriptEngine.Replay(e.RecordLog, new ReplayOptions { Trace = false }, Ct);
        Assert.Null(rep.Divergence);
        Assert.Equal(original, rep.Engine.ToDisplayString(rep.Value));

        // The log also survives serialization, and a run whose policy said no replays without a collection point.
        ReplayResult again = ScriptEngine.Replay(RecordLog.FromArray(e.RecordLog.ToArray()), new ReplayOptions { Trace = false }, Ct);
        Assert.Null(again.Divergence);
        Assert.Equal(original, again.Engine.ToDisplayString(again.Value));

        var quiet = new ScriptEngine(new ScriptEngineOptions { Host = new EagerHost { Answer = false } });
        quiet.Evaluate(Make, "a.js", Ct);
        quiet.RunJobs(Ct);
        string q = quiet.ToDisplayString(quiet.Evaluate("[r.deref() === undefined, k.deref() === held].join()", "c.js", Ct));
        ReplayResult qr = ScriptEngine.Replay(quiet.RecordLog, new ReplayOptions { Trace = false }, Ct);
        Assert.Null(qr.Divergence);
        Assert.Equal("false,true", q);
        Assert.Equal(q, qr.Engine.ToDisplayString(qr.Value));
    }

    [Fact]
    public void ACollectionPointNextToAScriptRequestedOneReplays()
    {
        var e = new ScriptEngine(new ScriptEngineOptions { Host = new EagerHost(), InstallTest262Host = true });
        e.Evaluate(Make + " $262.gc();", "a.js", Ct);
        e.Evaluate("$262.gc(); globalThis.s = new WeakRef({});", "b.js", Ct);
        e.RunJobs(Ct);
        string original = e.ToDisplayString(e.Evaluate("[r.deref() === undefined, s.deref() === undefined].join()", "c.js", Ct));
        ReplayResult rep = ScriptEngine.Replay(e.RecordLog, new ReplayOptions { Trace = false, InstallTest262Host = true }, Ct);
        Assert.Null(rep.Divergence);
        Assert.Equal(original, rep.Engine.ToDisplayString(rep.Value));
    }

    // Two collections move what is alive into the oldest generation, as time under load does.
    private static void Age()
    {
        GC.Collect();
        GC.Collect();
    }

    [Fact]
    public void AnOldTargetDiesWithinABoundedAmountOfAllocationAndTheRunReplays()
    {
        var e = new ScriptEngine(new ScriptEngineOptions { Host = new EagerHost() });
        e.Evaluate("globalThis.first = new WeakRef({});", "a.js", Ct); // gives the engine its first weak target
        e.Evaluate("globalThis.log = []; globalThis.reg = new FinalizationRegistry((v) => log.push(v));"
            + "(function () { globalThis.held = { a: 1 }; globalThis.old = new WeakRef(held); reg.register(held, 'gone'); })();", "b.js", Ct);
        Age();
        e.Evaluate("held = null; globalThis.young = (function () { return new WeakRef({}); })();", "c.js", Ct);

        // A point that follows little allocation looks at young targets only.
        Assert.Equal("true,false", e.ToDisplayString(e.Evaluate("[young.deref() === undefined, old.deref() === undefined].join()", "d.js", Ct)));

        int points = 0;
        while (e.ToDisplayString(e.Evaluate("log.length", "e.js", Ct)) == "0")
        {
            Assert.True(points++ < 4096, "the old target was not released");
            GC.KeepAlive(new byte[1 << 20]);
        }

        string original = e.ToDisplayString(e.Evaluate("[old.deref() === undefined, log.join()].join()", "f.js", Ct));
        Assert.Equal("true,gone", original);
        ReplayResult rep = ScriptEngine.Replay(RecordLog.FromArray(e.RecordLog.ToArray()), new ReplayOptions { Trace = false }, Ct);
        Assert.Null(rep.Divergence);
        Assert.Equal(original, rep.Engine.ToDisplayString(rep.Value));
    }

    [Fact]
    public void ADerefThatFindsItsTargetReclaimedIsReplayedAtThatCall()
    {
        var e = new ScriptEngine(new ScriptEngineOptions { Host = new EagerHost() });
        e.Evaluate("globalThis.held = { a: 1 }; globalThis.r = new WeakRef(held);", "a.js", Ct);
        Age();
        const string Look = "[r.deref() !== undefined, r.deref() !== undefined].join()";
        Assert.Equal("true,true", e.ToDisplayString(e.Evaluate(Look, "b.js", Ct)));
        // The point after this entry collects the young generations only, so the old target is still there when it ends.
        e.Evaluate("held = null", "c.js", Ct);
        // A collection of the runtime's own, between two entry calls.
        GC.Collect();
        Assert.Equal("false,false", e.ToDisplayString(e.Evaluate(Look, "d.js", Ct)));

        var log = RecordLog.FromArray(e.RecordLog.ToArray());
        ReplayResult rep = ScriptEngine.Replay(log, new ReplayOptions { Trace = false }, Ct);
        Assert.Null(rep.Divergence);
        Assert.Equal("false,false", rep.Engine.ToDisplayString(rep.Value));
    }

    [Fact]
    public void APointNeverCollectsTheWholeHeapWhileTheThreadsWait()
    {
        var e = new ScriptEngine(new ScriptEngineOptions { Host = new EagerHost() });
        e.Evaluate("globalThis.held = []; globalThis.refs = [];", "a.js", Ct);
        int before = GC.CollectionCount(GC.MaxGeneration);
        for (int i = 0; i < 40; i++)
        {
            e.Evaluate("held.push({}); refs.push(new WeakRef(held[held.length - 1])); refs.push(new WeakRef({}));", "b.js", Ct);
        }

        // The runtime may collect the whole heap on its own meanwhile, but not once for every point.
        Assert.True(GC.CollectionCount(GC.MaxGeneration) - before < 10);
    }

    [Fact]
    public void APointWithNothingLeftToFindDoesNotCollect()
    {
        var e = new ScriptEngine(new ScriptEngineOptions { Host = new EagerHost() });
        e.Evaluate("globalThis.r = new WeakRef({});", "a.js", Ct);
        e.Evaluate("void 0", "b.js", Ct);
        int before = GC.CollectionCount(0);
        for (int i = 0; i < 50; i++)
        {
            e.Evaluate("void 0", "c.js", Ct);
        }

        // The runtime may collect on its own meanwhile, but not once for every point.
        Assert.True(GC.CollectionCount(0) - before < 25);
    }

    [Fact]
    public void TheDefaultHostAsksOnlyAfterEnoughAllocation()
    {
        var host = new SmallGrowthHost();
        Assert.False(host.WantsWeakCollection());
        Assert.False(host.WantsWeakCollection());
        byte[] ballast = new byte[8 << 20];
        Assert.True(host.WantsWeakCollection());
        // After a yes the next question measures from the level then reached.
        Assert.False(host.WantsWeakCollection());
        GC.KeepAlive(ballast);
    }
}
