namespace RecursiveAI.OneEcma.Tests;

/// <summary>What becomes of the promise jobs of a released realm, by default and when the host keeps them.</summary>
public sealed class ReleaseRealmJobTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class LoopHost : DefaultHost, IJsJobQueueHost
    {
        internal readonly List<HostJob> Jobs = [];

        public void EnqueuePromiseJob(HostJob job) => Jobs.Add(job);

        public void EnqueueFinalizationRegistryCleanupJob(HostJob job) => Jobs.Add(job);

        public override bool WantsWeakCollection() => false;
    }

    /// <summary>The three ways a page follows a promise of a frame it has removed.</summary>
    public static TheoryData<string, bool> Shapes => new()
    {
        // source, whether it continues without the host's say
        { "(async () => { await p; log.push('ran'); })();", false },
        { "new Promise(r => r(p)).then(() => log.push('ran'));", false },
        { "p.then(() => log.push('ran'));", true },
    };

    private static (ScriptEngine Engine, JsRealm Frame) Page(IJsHost? host = null, ExecutionMode mode = ExecutionMode.Fast, int compileAfter = 0)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Mode = mode, CompileThreshold = compileAfter, Host = host });
        engine.Evaluate("var log = [];", "page.js", Ct);
        JsRealm frame = engine.CreateRealm();
        engine.SetProperty(engine.Global, "p", frame.Evaluate("Promise.resolve(1)", "frame.js", Ct));
        return (engine, frame);
    }

    private static string Log(ScriptEngine engine) => engine.Evaluate("log.join()", "page.js", Ct).ToString();

    [Theory]
    [MemberData(nameof(Shapes))]
    public void TheEnginesQueueDropsThemUnlessTheHostKeepsThem(string source, bool continuesAnyway)
    {
        foreach (ReleasedRealmJobs jobs in new[] { ReleasedRealmJobs.Drop, ReleasedRealmJobs.RunPromiseJobs })
        {
            foreach (ExecutionMode mode in new[] { ExecutionMode.Fast, ExecutionMode.Friendly })
            {
                (ScriptEngine engine, JsRealm frame) = Page(mode: mode);
                engine.ReleaseRealm(frame, jobs);
                engine.Evaluate(source, "page.js", Ct);
                Assert.Equal(continuesAnyway || jobs == ReleasedRealmJobs.RunPromiseJobs ? "ran" : "", Log(engine));
            }
        }
    }

    [Theory]
    [MemberData(nameof(Shapes))]
    public void AHostQueueIsHandedTheKeptJobs(string source, bool continuesAnyway)
    {
        foreach ((ReleasedRealmJobs jobs, bool runIt) in new[] { (ReleasedRealmJobs.Drop, true), (ReleasedRealmJobs.RunPromiseJobs, true), (ReleasedRealmJobs.RunPromiseJobs, false) })
        {
            var host = new LoopHost();
            (ScriptEngine engine, JsRealm frame) = Page(host);
            engine.ReleaseRealm(frame, jobs);
            engine.Evaluate(source, "page.js", Ct);
            int ofFrame = 0;
            for (int i = 0; i < host.Jobs.Count; i++)
            {
                HostJob job = host.Jobs[i];
                Assert.False(job.IsDiscarded);
                bool released = job.FunctionRealm?.IsReleased == true;
                ofFrame += released ? 1 : 0;
                if (!released || runIt)
                {
                    job.Run(Ct);
                }
            }

            Assert.Equal(!continuesAnyway && jobs == ReleasedRealmJobs.RunPromiseJobs ? 1 : 0, ofFrame);
            Assert.Equal(continuesAnyway || (jobs == ReleasedRealmJobs.RunPromiseJobs && runIt) ? "ran" : "", Log(engine));
        }
    }

    [Theory]
    [InlineData(ReleasedRealmJobs.Drop, "")]
    [InlineData(ReleasedRealmJobs.RunPromiseJobs, "frame then,frame await,frame thenable,later")]
    public void JobsQueuedBeforeAndAfterTheReleaseFollowTheChoice(ReleasedRealmJobs jobs, string expected)
    {
        foreach (int compileAfter in new[] { 0, 1 })
        {
            (ScriptEngine engine, JsRealm frame) = Page(compileAfter: compileAfter);
            engine.DefineGlobalFunction("release", 0, (_, _) =>
            {
                engine.ReleaseRealm(frame, jobs);
                return JsValue.Undefined;
            });
            frame.DefineData(frame.Global, "log", engine.Evaluate("log", "page.js", Ct));
            frame.DefineData(frame.Global, "release", engine.Evaluate("release", "page.js", Ct));
            frame.Evaluate("""
                Promise.resolve().then(() => log.push('frame then'));
                (async () => { await null; log.push('frame await'); })();
                Promise.resolve({ then() { log.push('frame thenable'); } });
                function later() { Promise.resolve().then(() => log.push('later')); }
                globalThis.later = later;
                release();
                """, "frame.js", Ct);

            // A function of the released realm, called by the page after the caches of that realm were dropped.
            engine.Call(engine.GetProperty(frame.Global, "later"), default, [], Ct);
            engine.RunJobs(Ct);
            Assert.Equal(expected, Log(engine));
        }
    }

    [Fact]
    public void CleanupAndModuleLoadsAreDroppedEvenWhenPromiseJobsRun()
    {
        var host = new LoopHost();
        (ScriptEngine engine, JsRealm frame) = Page(host);
        frame.DefineData(frame.Global, "log", engine.Evaluate("log", "page.js", Ct));
        frame.Evaluate("Promise.resolve().then(() => log.push('frame'));", "frame.js", Ct);
        engine.ReleaseRealm(frame, ReleasedRealmJobs.RunPromiseJobs);
        HostJob job = Assert.Single(host.Jobs);
        Assert.False(job.IsDiscarded);
        Assert.Same(frame, job.FunctionRealm);
        job.Run(Ct);
        Assert.Equal("frame", Log(engine));
    }

    [Fact]
    public void AKeptJobStillEndsAtALimit()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { Fuel = 100_000 } });
        JsRealm frame = engine.CreateRealm();
        JsValue spin = frame.Evaluate("(function spin() { Promise.resolve().then(spin); })", "frame.js", Ct);
        engine.ReleaseRealm(frame, ReleasedRealmJobs.RunPromiseJobs);
        Assert.Throws<JsLimitException>(() =>
        {
            engine.Call(spin, default, [], Ct);
            engine.RunJobs(Ct);
        });
    }

    [Theory]
    [InlineData(false, "page,frame")]
    [InlineData(true, "page")]
    public void ACleanupJobQueuedBeforeTheReleaseDoesNotRun(bool release, string expected)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { InstallTest262Host = true });
        JsRealm frame = engine.CreateRealm();
        engine.DefineGlobalFunction("release", 0, (_, _) =>
        {
            engine.ReleaseRealm(frame, ReleasedRealmJobs.RunPromiseJobs);
            return JsValue.Undefined;
        });
        engine.Evaluate("var log = [], reg = new FinalizationRegistry(() => log.push('page'));", "page.js", Ct);
        frame.DefineData(frame.Global, "log", engine.Evaluate("log", "page.js", Ct));
        JsValue other = frame.Evaluate("var reg = new FinalizationRegistry(() => log.push('frame')); reg", "frame.js", Ct);
        engine.SetProperty(engine.Global, "other", other);
        engine.Evaluate("(function () { reg.register({}, 1); other.register({}, 2); })();", "page.js", Ct);
        engine.Evaluate(release ? "$262.gc(); release();" : "$262.gc();", "page.js", Ct);
        Assert.Equal(expected, Log(engine));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void AReplayKeepsTheJobsTheRunKept(bool hostQueue, bool trace)
    {
        static void Configure(ScriptEngine e)
        {
            var frames = new List<JsRealm>();
            e.DefineGlobalFunction("open", 0, (_, _) =>
            {
                frames.Add(e.CreateRealm());
                return JsValue.FromObject(frames[^1].Global);
            });
            e.DefineGlobalFunction("close", 0, (_, _) =>
            {
                e.ReleaseRealm(frames[^1], ReleasedRealmJobs.RunPromiseJobs);
                return JsValue.Undefined;
            });
        }

        var host = new LoopHost();
        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = Configure, Host = hostQueue ? host : null });
        engine.Evaluate("""
            var log = [], w = open(), p = w.eval('Promise.resolve(1)');
            w.log = log;
            w.eval("Promise.resolve().then(() => log.push('frame'))");
            close();
            (async () => { await p; log.push('awaited'); })();
            """, "page.js", Ct);
        for (int i = 0; i < host.Jobs.Count; i++)
        {
            host.Jobs[i].Run(Ct);
        }

        Assert.Equal("frame,awaited", Log(engine));
        var error = Assert.Throws<JsException>(() => engine.Evaluate("log.missing.deeper", "page.js", Ct));
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);

        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Trace = trace, Configure = Configure }, Ct);
        Assert.Null(r.Divergence);
        var replayed = Assert.IsType<JsException>(r.Exception);
        Assert.Equal(error.Message, replayed.Message);
        Assert.Equal("frame,awaited", r.Engine.Evaluate("log.join()", "page.js", Ct).ToString());
        if (trace)
        {
            Assert.Equal(error.Report!.ToString(), replayed.Report!.ToString());
        }
    }

    [Fact]
    public void TheFirstChoiceStandsAndAnUnknownOneIsRefused()
    {
        (ScriptEngine engine, JsRealm frame) = Page();
        Assert.Throws<ArgumentOutOfRangeException>(() => engine.ReleaseRealm(frame, (ReleasedRealmJobs)2));
        Assert.False(frame.IsReleased);
        engine.ReleaseRealm(frame);
        engine.ReleaseRealm(frame, ReleasedRealmJobs.RunPromiseJobs);
        engine.Evaluate("(async () => { await p; log.push('ran'); })();", "page.js", Ct);
        Assert.Equal("", Log(engine));
    }
}
