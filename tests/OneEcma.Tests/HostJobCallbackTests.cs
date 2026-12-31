namespace RecursiveAI.OneEcma.Tests;

/// <summary>The function a host that owns the job queue is told a job calls.</summary>
public sealed class HostJobCallbackTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class LoopHost : DefaultHost, IJsJobQueueHost
    {
        internal readonly List<HostJob> Jobs = [];
        internal readonly List<JsObject> Made = [];

        public void EnqueuePromiseJob(HostJob job) => Jobs.Add(job);

        public void EnqueueFinalizationRegistryCleanupJob(HostJob job) => Jobs.Add(job);

        public object? MakeJobCallback(JsObject callback, JsRealm realm)
        {
            Made.Add(callback);
            return null;
        }

        public override bool WantsWeakCollection() => false;
    }

    private static (ScriptEngine Engine, LoopHost Host) Page(int compileAfter = 0)
    {
        var host = new LoopHost();
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host, CompileThreshold = compileAfter });
        engine.Evaluate("var log = [];", "page.js", Ct);
        return (engine, host);
    }

    private static JsObject Object(ScriptEngine engine, string expression) => (JsObject)engine.Evaluate(expression, "page.js", Ct).AsObject!;

    [Fact]
    public void AThenJobOfAReleasedRealmIsToldApartFromItsAwaitResumption()
    {
        foreach (int compileAfter in new[] { 0, 1 })
        {
            (ScriptEngine engine, LoopHost host) = Page(compileAfter);
            JsRealm frame = engine.CreateRealm();
            JsValue then = frame.Evaluate("Promise.prototype.then", "frame.js", Ct);
            engine.SetProperty(engine.Global, "p", frame.Evaluate("Promise.resolve(1)", "frame.js", Ct));
            frame.Evaluate("(async () => { await 0; })()", "frame.js", Ct);
            engine.ReleaseRealm(frame, ReleasedRealmJobs.RunPromiseJobs);
            engine.Evaluate("(async () => { await p; log.push('ran'); })();", "page.js", Ct);

            HostJob[] ofFrame = [.. host.Jobs.Where(j => j.FunctionRealm == frame)];
            Assert.Equal(2, ofFrame.Length);
            Assert.Null(ofFrame[0].Callback);
            Assert.Same(then.AsObject, ofFrame[1].Callback);

            // The host runs the then job and what follows of the page, and refuses the resumption.
            for (int i = 0; i < host.Jobs.Count; i++)
            {
                HostJob job = host.Jobs[i];
                if (job.FunctionRealm?.IsReleased != true || ReferenceEquals(job.Callback, then.AsObject))
                {
                    job.Run(Ct);
                }
            }

            Assert.Equal("ran", engine.Evaluate("log.join()", "page.js", Ct).ToString());
        }
    }

    [Theory]
    [InlineData("Promise.resolve(1).then(f)", "f")]
    [InlineData("Promise.reject(1).catch(g)", "g")]
    [InlineData("Promise.resolve(1).then(f, g)", "f")]
    [InlineData("Promise.reject(1).then(f, g)", "g")]
    [InlineData("var b = f.bind(null); Promise.resolve(1).then(b)", "b")]
    [InlineData("var x = new Proxy(f, {}); Promise.resolve(1).then(x)", "x")]
    [InlineData("var r = Proxy.revocable(f, {}); Promise.resolve(1).then(r.proxy); r.revoke()", "r.proxy")]
    [InlineData("var t = { then: f }; new Promise(done => done(t))", "f")]
    [InlineData("var a = Promise.resolve(1); new Promise(done => done(a))", "Promise.prototype.then")]
    public void AReactionAndAThenableJobNameTheirFunction(string source, string expected)
    {
        (ScriptEngine engine, LoopHost host) = Page();
        engine.Evaluate("function f() {} function g() {}", "page.js", Ct);
        engine.Evaluate(source, "page.js", Ct);
        HostJob job = Assert.Single(host.Jobs);
        Assert.Same(Object(engine, expected), job.Callback);
        Assert.Contains(job.Callback, host.Made);
    }

    [Theory]
    [InlineData("Promise.resolve(1).then()")]
    [InlineData("Promise.resolve(1).then(undefined, g)")]
    [InlineData("Promise.reject(1).then(f)")]
    [InlineData("(async () => { await 0; })()")]
    [InlineData("(async () => { await Promise.resolve(1); })()")]
    [InlineData("(async () => { await Promise.reject(1); })()")]
    public void AJobThatCallsNoFunctionOfScriptHasNone(string source)
    {
        (ScriptEngine engine, LoopHost host) = Page();
        engine.Evaluate("function f() {} function g() {}", "page.js", Ct);
        engine.Evaluate(source, "page.js", Ct);
        Assert.Null(Assert.Single(host.Jobs).Callback);
    }

    [Fact]
    public void AResolvingFunctionAsAHandlerIsNamedToo()
    {
        (ScriptEngine engine, LoopHost host) = Page();
        engine.Evaluate("var done; var a = new Promise(r => { done = r; }); new Promise(r => r(a)); done(1);", "page.js", Ct);
        HostJob follow = Assert.Single(host.Jobs);
        follow.Run(Ct);

        // The reaction then() added runs the resolving function the then job passed.
        HostJob reaction = host.Jobs[1];
        Assert.Contains(reaction.Callback, host.Made);
    }

    [Fact]
    public void ACleanUpJobHasNone()
    {
        var host = new LoopHost();
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host, InstallTest262Host = true });
        engine.Evaluate("var reg = new FinalizationRegistry(() => {}); (function () { reg.register({}, 1); })(); $262.gc();", "page.js", Ct);
        HostJob job = Assert.Single(host.Jobs);
        Assert.Equal(HostJobKind.FinalizationCleanup, job.Kind);
        Assert.Null(job.Callback);
    }

    [Fact]
    public void TheHostsOwnReactionHasNone()
    {
        (ScriptEngine engine, LoopHost host) = Page();
        engine.MainRealm.AsPromise(engine.Evaluate("Promise.resolve(1)", "page.js", Ct))!.OnSettled((_, _) => { });
        Assert.Null(Assert.Single(host.Jobs).Callback);
    }

    [Fact]
    public void ReadingItRunsNoScript()
    {
        (ScriptEngine engine, LoopHost host) = Page();
        engine.Evaluate("""
            var trap = new Proxy({}, { get(_, name) { log.push(name); } });
            var x = new Proxy(function () {}, trap);
            Promise.resolve(1).then(x);
            var y = new Proxy(function () {}, trap);
            new Promise(done => done({ then: y }));
            log.length = 0;
            """, "page.js", Ct);
        Assert.Equal(2, host.Jobs.Count);
        foreach (HostJob job in host.Jobs)
        {
            Assert.NotNull(job.Callback);
        }

        Assert.Equal("", engine.Evaluate("log.join()", "page.js", Ct).ToString());
    }

    [Fact]
    public void ARunThatPassesTheFunctionBackReplays()
    {
        static void Session(ScriptEngine engine, LoopHost? host)
        {
            engine.Evaluate("var t = { then(done) { done(2); } }; new Promise(r => r(t)).then(v => { globalThis.got = v; });", "page.js", Ct);
            if (host is not null)
            {
                JsValue then = JsValue.FromObject(host.Jobs[0].Callback!);
                Assert.Equal("function", engine.MainRealm.Call(engine.Evaluate("(x => typeof x)", "page.js", Ct), default, then).ToString());
                for (int i = 0; i < host.Jobs.Count; i++)
                {
                    host.Jobs[i].Run(Ct);
                }
            }
        }

        (ScriptEngine engine, LoopHost host) = Page();
        Session(engine, host);
        Assert.Equal("2", engine.Evaluate("got", "page.js", Ct).ToString());
        ReplayResult replay = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions(), Ct);
        Assert.Equal("2", replay.Value.ToString());
    }
}
