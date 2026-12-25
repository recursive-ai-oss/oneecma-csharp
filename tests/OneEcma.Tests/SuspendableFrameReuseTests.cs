namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// The frames and scopes of completed generators and async functions are reused for later calls. These scripts end, abandon,
/// re-enter and fail suspended calls, or keep something of them, and then make many more calls that would show a frame that was
/// handed out too early.
/// </summary>
public class SuspendableFrameReuseTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Churn = """
        function* cg(a) { var b = a + 1; { let c = b; yield c; } return b; }
        async function ca(a) { var b = a + 1; { let c = await b; return c; } }
        async function* cag(a) { var b = a + 1; yield b; yield await b; }
        function churn() { for (var i = 0; i < 100; i++) { for (const x of cg(i)) {} ca(i); const g = cag(i); g.next(); g.next(); g.next(); } }
        """;

    private static string Run(int compileAfter, string source)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = compileAfter > 0, CompileThreshold = compileAfter });
        engine.Evaluate(Churn + "var out = [];" + source, "t.js", Ct);
        engine.RunJobs(Ct);
        return engine.ToDisplayString(engine.Evaluate("out.join()", "out.js", Ct));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void AHalfFinishedGeneratorKeepsItsFrame(int compileAfter) => Assert.Equal("1,10,2,20,3,30", Run(compileAfter, """
        function* g(x) { var y = yield x; var z = yield y + 1; return z + 0; }
        churn();
        for (var i = 0; i < 100; i++) g(i).next();
        var a = g(1), b = g(10);
        out.push(a.next().value, b.next().value); churn();
        out.push(a.next(1).value, b.next(19).value); churn();
        out.push(a.next(3).value, b.next(30).value);
        """));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void ReturnAndThrowEndASuspendedGenerator(int compileAfter) => Assert.Equal(
        "1,f,true,7,undefined,true,true,1,caught x,false,9,true,undefined,true,x,true,,5,true,undefined,true,1,2,false,8,true",
        Run(compileAfter, """
        function* g() { try { yield 1; } finally { out.push('f'); } }
        function* h() { try { yield 1; } catch (e) { yield 'caught ' + e; } return 9; }
        function* k() { try { yield 1; } finally { yield 2; } }
        function show(r) { out.push(String(r.value), r.done); }
        var a = g(); out.push(a.next().value); var r = a.return(7); out.push(r.done, r.value); churn(); show(a.next());
        var b = h(); b.next(); r = b.throw('x'); churn(); out.splice(out.length, 0, true, 1, r.value, r.done); show(b.next()); show(b.next());
        var c = g(); try { c.throw('x'); } catch (e) { out.push(e); } churn(); show({ value: c.next().done, done: c.next().value });
        var d = g(); r = d.return(5); churn(); out.push(r.value, r.done); show(d.next());
        var e = k(); out.push(e.next().value); r = e.return(8); out.push(r.value, r.done); churn(); show(e.next());
        """));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void ARunningGeneratorCannotBeEntered(int compileAfter) => Assert.Equal(
        "TypeError: Generator is already running,TypeError: Generator is already running,1,true",
        Run(compileAfter, """
        var it;
        function* g() { for (const m of ['next', 'return']) { try { it[m](); } catch (e) { out.push(String(e)); } } churn(); yield 1; }
        it = g(); out.push(it.next().value, it.next().done);
        """));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void AnAsyncGeneratorAnswersItsQueueInOrder(int compileAfter) => Assert.Equal(
        "1:false,2:false,3:true,undefined:true,9:true,threw z,inner undefined true",
        Run(compileAfter, """
        async function* g() { yield 1; churn(); yield await 2; return 3; }
        const show = r => out.push(r.value + ':' + r.done);
        const a = g();
        a.next().then(show); a.next().then(show); a.next().then(show); a.next().then(show); a.return(9).then(show);
        a.throw('z').catch(e => out.push('threw ' + e));
        // The result of the last step has a then getter that asks the finished generator again.
        const b = (async function* () {})();
        Object.defineProperty(Object.prototype, 'then', { configurable: true, get() {
            if (this.done === true && this.value === 'q') { delete Object.prototype.then; churn(); b.next().then(r => out.push('inner ' + r.value + ' ' + r.done)); }
            return undefined;
        } });
        (async () => { for (let i = 0; i < 20; i++) await 0; b.return('q'); })();
        """));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void ClosuresAndArgumentsOutliveTheCall(int compileAfter) => Assert.Equal(
        "11,a,21,b,31,3,41,c",
        Run(compileAfter, """
        function* g(x) { var y = x + 1; yield () => y; return arguments; }
        async function f(x) { await 0; let y = x + 1; return [() => y, arguments]; }
        var a = g(10), get = a.next().value, args = a.next().value; a = g('zz'); a.next();
        churn();
        var b = g('b'); b.next(); var bargs = b.next().value;
        out.push(get(), 'a', 0, bargs[0]);
        out.length = 0;
        out.push(get(), 'a');
        f(20).then(([get, args]) => { churn(); out.push(get(), bargs[0], 31, 3); });
        f(40).then(([get, args]) => { churn(); out.push(get(), 'c'); });
        """));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void AFailedCallLeavesLaterCallsAlone(int compileAfter) => Assert.Equal(
        "Error: 0,Error: 1,true,2,3",
        Run(compileAfter, """
        function* g(n) { let v = n; yield v; throw new Error(v); }
        async function f(n) { let v = n; await 0; if (n < 2) { throw new Error(v); } return v; }
        var a = g(0); a.next(); try { a.next(); } catch (e) { out.push(String(e)); } churn();
        (async () => {
            try { await f(1); } catch (e) { out.push(String(e)); }
            out.push(a.next().done);
            const r = await Promise.all([f(2), f(3)]); out.push(...r);
        })();
        """));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void AsyncStacksNameOnlyTheCallsThatAreWaiting(int compileAfter)
    {
        string script = """
            async function leaf(fail) { await 0; if (fail) { out.push(new Error('x').stack.replace(/\n\s+/g, ' ')); } }
            async function first() { await leaf(false); await new Promise(() => {}); }
            async function second() { await leaf(true); }
            var p = leaf(false);
            async function waits() { await p; await new Promise(() => {}); }
            waits(); first();
            (async () => { for (let i = 0; i < 20; i++) await 0; churn(); second(); })();
            """;
        string stack = Run(compileAfter, script);
        Assert.Matches(@"^Error: x at leaf \([^)]*\) at async second \([^)]*\)$", stack);
    }

    // PromiseResolve can throw, from a constructor getter; Await then throws there and then, with no job in between. The expected
    // order is what Node prints for the same script.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void AwaitOfAPromiseThatCannotBeResolvedThrowsAtOnce(int compileAfter) => Assert.Equal(
        "a,f,y,t1,after,unhandled,inner-next,t2,outer TypeError,t3,inner caught ret,t4,t5,value r,undefined true,t6,t7,undefined true,t8",
        Run(compileAfter, """
        const bad = why => { const p = Promise.resolve(1); Object.defineProperty(p, 'constructor', { get() { throw why; } }); return p; };
        let q = Promise.resolve(); for (let i = 1; i < 9; i++) q = q.then(() => out.push('t' + i));
        (async () => { try { await bad('a'); } catch (e) { out.push(e); } finally { out.push('f'); } await 0; out.push('after'); })();
        (async () => { await bad('unhandled'); })().catch(e => out.push(e));
        (async function* () { try { yield bad('y'); } catch (e) { out.push(e); } })().next();
        async function* inner() { try { yield 1; yield 2; } catch (e) { out.push('inner caught ' + e); return 'r'; } }
        const d = (async function* () { const v = yield* inner(); out.push('value ' + v); })();
        d.next().then(() => d.return(bad('ret'))).then(r => out.push(r.value + ' ' + r.done), e => out.push('rejected ' + e));
        const bare = { [Symbol.asyncIterator]() { return this; }, next() { return { value: 1, done: false }; } };
        const d2 = (async function* () { try { yield* bare; } catch (e) { out.push('outer ' + e.constructor.name); } })();
        d2.next().then(() => d2.return(bad('ret2'))).then(r => out.push(r.value + ' ' + r.done), e => out.push('rejected ' + e));
        const nx = { [Symbol.asyncIterator]() { return this; }, next() { return bad('inner-next'); } };
        (async function* () { yield* nx; })().next().catch(e => out.push(e));
        """));

    // Logs written before an await could throw at once, with what their runs gave. They replay as recorded.
    private const string OldAwaitLog =
            "T0VSTAIBlgR2YXIgb3V0ID0gW107IGNvbnN0IHAgPSBQcm9taXNlLnJlc29sdmUoMSk7IE9iamVjdC5kZWZpbmVQcm9wZXJ0eShwLCAnY29uc3RydWN0b3In" +
            "LCB7IGdldCgpIHsgdGhyb3cgJ2MnOyB9IH0pOyBsZXQgcSA9IFByb21pc2UucmVzb2x2ZSgpOyBmb3IgKGxldCBpID0gMTsgaSA8IDQ7IGkrKykgcSA9IHEu" +
            "dGhlbigoKSA9PiBvdXQucHVzaCgndCcgKyBpKSk7IChhc3luYyAoKSA9PiB7IHRyeSB7IGF3YWl0IHA7IH0gY2F0Y2ggKGUpIHsgb3V0LnB1c2goZSk7IH0g" +
            "fSkoKTsMb2xkLmpzDgABFG91dC5qb2luKCkMb3V0LmpzDgA=";

    [Fact]
    public void AnOlderRecordingOfAnAwaitThatThrowsReplaysAsRecorded() => Assert.Equal("t1,c,t2,t3", Replayed(Convert.FromBase64String(OldAwaitLog)));

    [Fact]
    public void ARecordingOfAnAwaitThatThrowsReplaysInTheSameOrder()
    {
        var engine = new ScriptEngine();
        engine.Evaluate(
            "var out = []; const p = Promise.resolve(1); Object.defineProperty(p, 'constructor', { get() { throw 'c'; } }); let q = Promise.resolve(); for (let i = 1; i < 4; i++) q = q.then(() => out.push('t' + i)); (async () => { try { await p; } catch (e) { out.push(e); } })();",
            "new.js", Ct);
        string ran = engine.ToDisplayString(engine.Evaluate("out.join()", "out.js", Ct));
        Assert.Equal("c,t1,t2,t3", ran);
        Assert.Equal(ran, Replayed(engine.RecordLog.ToArray()));
    }

    // yield* starts with next(), whatever the body was resumed with before it. The expected output is what Node prints.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void YieldStarAfterAHandledResumptionStartsWithNext(int compileAfter) => Assert.Equal(
        "sync,2,3,finally,4,false,async,2,3,thrown,5,ctor,2,3",
        Run(compileAfter, """
        const tail = [2, 3];
        function* g() { try { yield 1; } catch {} yield* tail; }
        const i = g(); i.next(); out.push('sync', i.throw(0).value, i.next().value);
        function* h() { try { yield 1; } finally { yield* [4]; } }
        const j = h(); j.next(); const r = j.return(9); out.push('finally', r.value, r.done);
        async function* ag() { try { await Promise.reject(1); } catch {} yield* tail; }
        async function* t() { try { yield 1; } catch {} yield* [5]; }
        const bad = Promise.resolve(); Object.defineProperty(bad, 'constructor', { get() { throw 'c'; } });
        async function* c() { try { await bad; } catch {} yield* tail; }
        (async () => {
            out.push('async'); for await (const v of ag()) out.push(v);
            const k = t(); await k.next(); out.push('thrown', (await k.throw(0)).value);
            out.push('ctor'); for await (const v of c()) out.push(v);
        })();
        """));

    // A log written when such a yield* went on with the earlier resumption, with what its run gave.
    private const string OldYieldStarLog =
            "T0VSTAIB7AR2YXIgb3V0ID0gW107IGZ1bmN0aW9uKiBnKCkgeyB0cnkgeyB5aWVsZCAxIH0gY2F0Y2gge30geWllbGQqIFsyLCAzXSB9IGNvbnN0IGkgPSBn" +
            "KCk7IGkubmV4dCgpOyB0cnkgeyBvdXQucHVzaChpLnRocm93KDApLnZhbHVlKTsgfSBjYXRjaCAoZSkgeyBvdXQucHVzaChlLmNvbnN0cnVjdG9yLm5hbWUp" +
            "OyB9IGZ1bmN0aW9uKiBoKCkgeyB0cnkgeyB5aWVsZCAxIH0gZmluYWxseSB7IHlpZWxkKiBbNCwgNV0gfSB9IGNvbnN0IGogPSBoKCk7IGoubmV4dCgpOyBj" +
            "b25zdCByID0gai5yZXR1cm4oOSk7IG91dC5wdXNoKHIudmFsdWUsIHIuZG9uZSk7DG9sZC5qcw4AARRvdXQuam9pbigpDG91dC5qcw4A";

    [Fact]
    public void AnOlderRecordingOfYieldStarAfterAThrowReplaysAsRecorded() => Assert.Equal("TypeError,,true", Replayed(Convert.FromBase64String(OldYieldStarLog)));

    [Fact]
    public void ARecordingOfYieldStarAfterAThrowReplaysAsItRan()
    {
        var engine = new ScriptEngine();
        engine.Evaluate(
            "var out = []; function* g() { try { yield 1 } catch {} yield* [2, 3] } const i = g(); i.next(); try { out.push(i.throw(0).value); } catch (e) { out.push(e.constructor.name); } function* h() { try { yield 1 } finally { yield* [4, 5] } } const j = h(); j.next(); const r = j.return(9); out.push(r.value, r.done);",
            "new.js", Ct);
        string ran = engine.ToDisplayString(engine.Evaluate("out.join()", "out.js", Ct));
        Assert.Equal("2,4,false", ran);
        Assert.Equal(ran, Replayed(engine.RecordLog.ToArray()));
    }

    private class HookHost : InMemoryModuleHost
    {
        internal Action? OnNextJob;

        public override void JobEnqueued() => Fire();

        protected void Fire()
        {
            Action? action = OnNextJob;
            OnNextJob = null;
            action?.Invoke();
        }
    }

    private sealed class QueueHookHost : HookHost, IJsJobQueueHost
    {
        internal readonly Queue<HostJob> Jobs = new();

        public void EnqueuePromiseJob(HostJob job)
        {
            Jobs.Enqueue(job);
            Fire();
        }

        public void EnqueueFinalizationRegistryCleanupJob(HostJob job) => Jobs.Enqueue(job);
    }

    // Runs the script, in which arm() makes the hook for the next queued job throw what script can catch.
    private static string RunWithThrowingHook(bool hostQueue, string source)
    {
        HookHost host = hostQueue ? new QueueHookHost() : new HookHost();
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host });
        engine.MainRealm.DefineData(engine.MainRealm.Global, "arm", JsValue.FromObject(engine.MainRealm.NewFunction("arm", 0, (_, _) =>
        {
            host.OnNextJob = () => throw new JsException(JsValue.FromString("hook"));
            return default;
        })), JsAttributes.Method);
        engine.Evaluate("var out = [];" + source, "t.js", Ct);
        if (host is QueueHookHost queue)
        {
            while (queue.Jobs.TryDequeue(out HostJob? job))
            {
                job.Run(Ct);
            }
        }

        return engine.ToDisplayString(engine.Evaluate("out.join()", "out.js", Ct));
    }

    [Theory]
    [InlineData(false, "'secret'")]
    [InlineData(false, "Promise.resolve('secret')")]
    [InlineData(true, "'secret'")]
    [InlineData(true, "Promise.resolve('secret')")]
    public void AJobLeftByAThrowingHookResumesNoLaterCall(bool hostQueue, string value) => Assert.Equal("caught hook", RunWithThrowingHook(hostQueue, $$"""
        async function f(v) { try { return await v; } catch (e) { return 'caught ' + e; } }
        const first = {{value}}, never = new Promise(() => {});
        arm();
        const a = f(first), b = f(never);
        a.then(v => out.push(v)); b.then(v => out.push('second got ' + v));
        """));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHookThatThrowsAsYieldStarAwaitsAReturnValueThrowsInTheGenerator(bool hostQueue) => Assert.Equal(
        "caught hook,after false",
        RunWithThrowingHook(hostQueue, """
            const inner = { [Symbol.asyncIterator]() { return this; }, next() { return { value: 1, done: false }; } };
            async function* g() { try { yield* inner; } catch (e) { out.push('caught ' + e); } yield 'after'; }
            const it = g();
            it.next().then(() => { arm(); it.return(5).then(r => out.push(r.value + ' ' + r.done)); });
            """));

    // The hook does its work for every job queued, so each await of the script is one of those times.
    [Theory]
    [InlineData("RunJobs")]
    [InlineData("Evaluate")]
    [InlineData("Call")]
    public void TheHookThatAnnouncesAJobMayRunScript(string action)
    {
        var host = new HookHost();
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host });
        engine.Evaluate("var out = [], hooked = 0; function hook() { hooked++; }", "t.js", Ct);
        JsValue hook = engine.Evaluate("hook", "t.js", Ct);
        bool inHook = false;
        void Act()
        {
            if (!inHook)
            {
                inHook = true;
                switch (action)
                {
                    case "RunJobs": engine.RunJobs(Ct); hook = engine.Evaluate("hook", "t.js", Ct); engine.Call(hook, default, [], Ct); break;
                    case "Evaluate": engine.Evaluate("hook()", "hook.js", Ct); break;
                    default: engine.Call(hook, default, [], Ct); break;
                }

                inHook = false;
            }

            host.OnNextJob = Act;
        }

        host.OnNextJob = Act;
        engine.Evaluate(
            """
            async function leaf(v) { const x = await v; return await Promise.resolve(x); }
            async function main(k) { let s = 0; for (let i = 0; i < 3; i++) { s += await leaf(i); } out.push(k + ':' + s); }
            main('a'); main('b'); out.push('caller');
            Promise.resolve().then(() => out.push('then'));
            """,
            "t.js",
            Ct);
        engine.RunJobs(Ct);
        Assert.StartsWith("caller,", engine.ToDisplayString(engine.Evaluate("out.join()", "out.js", Ct)), StringComparison.Ordinal);
        Assert.Equal("a:3,b:3,caller,then", engine.ToDisplayString(engine.Evaluate("out.sort().join()", "out.js", Ct)));
        Assert.Equal("true", engine.ToDisplayString(engine.Evaluate("hooked > 0", "out.js", Ct)));
    }

    [Fact]
    public void AModuleTheHookEvaluatesLoadsAndDoesNotResumeTheAwaitingFunction()
    {
        var host = new HookHost();
        host.Add("m", "export const v = 1;");
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host });
        engine.Evaluate("var out = []; async function f(k) { await 0; out.push(k); }", "t.js", Ct);
        host.OnNextJob = () => engine.EvaluateModule("m", Ct);
        engine.Evaluate("f(1); f(2);", "t.js", Ct);
        Assert.Equal("1,2", engine.ToDisplayString(engine.Evaluate("out.join()", "out.js", Ct)));
    }

    // The module needs function resumptions of its own to finish; only the awaiting caller's has to wait.
    [Fact]
    public void AModuleTheHookEvaluatesMayAwaitFunctionsThatAwait()
    {
        var host = new HookHost();
        host.Add("m", "async function f() { await 0; return 'f'; } async function* g() { await 0; yield 'g'; } out.push(await f()); for await (const v of g()) out.push(v);");
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host });
        engine.Evaluate("var out = []; async function o() { await 0; out.push('o'); }", "t.js", Ct);
        host.OnNextJob = () => engine.EvaluateModule("m", Ct);
        engine.Evaluate("o(); out.push('after');", "t.js", Ct);
        Assert.Equal("f,g,after,o", engine.ToDisplayString(engine.Evaluate("out.join()", "out.js", Ct)));
    }

    [Theory]
    [InlineData("await 0; for (;;) {}")]
    [InlineData("stop(); await 0;")]
    public void ALimitInAModuleTheHookEvaluatesLosesNoHeldResumption(string module)
    {
        var host = new HookHost();
        host.Add("bad", module);
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host, Limits = new EngineLimits { Fuel = 2000 } });
        engine.MainRealm.DefineData(engine.MainRealm.Global, "stop", JsValue.FromObject(engine.MainRealm.NewFunction("stop", 0, (_, _) =>
        {
            engine.Interrupt();
            return default;
        })), JsAttributes.Method);
        engine.Evaluate("var out = []; async function f(k) { await 0; out.push(k); }", "t.js", Ct);
        bool limited = false;

        // The third await is the one whose job the hook is told about, so its function is the one held back.
        void Third() => host.OnNextJob = () => host.OnNextJob = () => host.OnNextJob = () =>
        {
            try
            {
                engine.RunWithBudget(() => engine.EvaluateModule("bad", Ct));
            }
            catch (JsLimitException)
            {
                limited = true;
            }
        };
        Third();
        engine.RunWithBudget(() => engine.Evaluate("f(1); f(2); f(3);", "t.js", Ct));
        string ran = "";
        engine.RunWithBudget(() =>
        {
            engine.RunJobs(Ct);
            ran = engine.ToDisplayString(engine.Evaluate("out.join()", "out.js", Ct));
        });
        Assert.True(limited);
        Assert.Equal("1,2,3", ran);
    }

    private static string Replayed(byte[] log)
    {
        ReplayResult replay = ScriptEngine.Replay(RecordLog.FromArray(log), new ReplayOptions(), Ct);
        Assert.Null(replay.Divergence);
        return replay.Engine.ToDisplayString(replay.Value);
    }

    [Theory]
    [InlineData(150_000)]
    [InlineData(400_000)]
    [InlineData(1_000_000)]
    public void AReplayThatReusesNothingStopsAtTheSameAllocation(long bytes)
    {
        const string source = """
            function* g(a) { { let b = a; yield b; } }
            async function f(a) { { let b = a; await b; } }
            async function main() { for (let i = 0; ; i++) { for (const x of g(i)) {} await f(i); } }
            main();
            """;
        var limits = new EngineLimits { MaxAllocatedBytes = bytes };
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = limits });
        var first = Assert.Throws<JsLimitException>(() =>
        {
            engine.Evaluate(source, "t.js", Ct);
            engine.RunJobs(Ct);
        });
        ReplayResult replay = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Limits = limits }, Ct);
        Assert.Null(replay.Divergence);
        Assert.Equal(first.Kind, replay.Limit?.Kind);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void CompletedAndDroppedCallsHoldNothingAlive(int compileAfter)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = compileAfter > 0, CompileThreshold = compileAfter });
        List<WeakReference> seen = [];
        List<string> names = [];
        engine.MainRealm.DefineData(engine.MainRealm.Global, "watch", JsValue.FromObject(engine.MainRealm.NewFunction("watch", 1, (_, a) =>
        {
            seen.Add(new WeakReference(a[0].Ref));
            names.Add(a[1].ToString()!);
            return default;
        })), JsAttributes.Method);
        Evaluate(engine, """
            function* g(x) { var a = x, b = [x, x]; { let c = x; watch(c, site); yield c; } return b.length; }
            async function f(x) { var a = x, b = [x, x]; { let c = x; watch(c, site); await c; } return b.length; }
            async function* ag(x) { var a = x; watch(a, site); yield 1; }
            // Settled and long-lived: it was awaited by a call whose frame is then used by one that waits for good.
            var settled = Promise.resolve(1), later, pending = new Promise(r => later = r), keptGenerator;
            async function waits(p, x) { var held = x; if (x) { watch(x, site); } await p; if (x) { await new Promise(() => {}); } return held; }
            var site;
            function run() {
                for (var i = 0; i < 5; i++) {
                    site = 'gdone'; for (const v of g({ i })) {}
                    site = 'ghalf'; g({ i }).next();
                    site = 'greturn'; g({ i }).return(1);
                    site = 'async'; f({ i });
                    site = 'asyncgen'; const q = ag({ i }); q.next(); q.next();
                }
                waits(pending, 0); waits(settled, 0);
            }
            run(); later(); run();
            """);
        engine.RunJobs(Ct);
        Evaluate(engine, "site = 'pending'; waits(new Promise(() => {}), { last: true }); site = 'settled'; waits(settled, { last: true });");
        engine.RunJobs(Ct);
        Collect();
        Assert.Equal("", string.Join(",", names.Where((_, i) => seen[i].IsAlive)));
        GC.KeepAlive(engine);
    }

    private static void Collect()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void Evaluate(ScriptEngine engine, string source) => engine.Evaluate(source, "t.js", Ct);
}
