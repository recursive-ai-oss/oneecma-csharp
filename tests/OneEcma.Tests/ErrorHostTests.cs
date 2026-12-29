using RecursiveAI.OneEcma.SourceMaps;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>Errors made by host code: specific types, platform error objects, stack capture, .NET stacks, async stitching across host tasks, mapped stacks and the string-compilation policy.</summary>
public sealed class ErrorHostTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Text(ScriptEngine e, JsValue v) => e.ToDisplayString(v);

    [Fact]
    public void AHostFunctionThrowsASpecificErrorType()
    {
        var engine = new ScriptEngine();
        JsRealm realm = engine.MainRealm;
        engine.DefineGlobalFunction("at", 1, (_, _) => throw realm.NewException("RangeError", "index out of range"));
        JsValue r = engine.Evaluate("try { at(1) } catch (e) { [e instanceof RangeError, e.name, e.message, e.stack.split('\\n')[0]].join('|') }", "t.js", Ct);
        Assert.Equal("true|RangeError|index out of range|RangeError: index out of range", Text(engine, r));
        JsException uncaught = Assert.Throws<JsException>(() => engine.Evaluate("at(1)", "u.js", Ct));
        Assert.Equal("RangeError", uncaught.Report!.Kind);
        Assert.Equal("index out of range", uncaught.Report.Headline);
    }

    [Fact]
    public void ADomExceptionStyleErrorHasANameCodeMessageAndAStackCapturedLikeANativeError()
    {
        var engine = new ScriptEngine();
        JsRealm realm = engine.MainRealm;
        JsObject errorProto = realm.Get(realm.Get(realm.Global, "Error").AsObject!, "prototype").AsObject!;
        JsObject proto = realm.NewObject(errorProto);
        realm.DefineAccessor(proto, "name", realm.NewFunction("get name", 0, (t, _) => realm.Get(t.AsObject!, "$name")), null, JsAttributes.Configurable);
        realm.DefineAccessor(proto, "code", realm.NewFunction("get code", 0, (t, _) => realm.Get(t.AsObject!, "$code")), null, JsAttributes.Configurable);
        engine.DefineGlobalFunction("abort", 0, (_, _) =>
        {
            JsObject e = realm.NewErrorObject(proto, "AbortError", "The operation was aborted.");
            realm.DefineData(e, "$name", JsValue.FromString("AbortError"), JsAttributes.Writable);
            realm.DefineData(e, "$code", JsValue.FromNumber(20), JsAttributes.Writable);
            return JsValue.FromObject(e);
        });
        JsValue r = engine.Evaluate("function work() { return abort() }\nconst e = work();\n[e instanceof Error, e.name, e.code, e.message, Object.keys(e).join(), e.stack].join('|')", "dom.js", Ct);
        string[] parts = Text(engine, r).Split('|');
        Assert.Equal(["true", "AbortError", "20", "The operation was aborted.", ""], parts[..5]);
        Assert.StartsWith("AbortError: The operation was aborted.\n    at work (dom.js:1:26)\n    at dom.js:2:11", parts[5]);

        JsException uncaught = Assert.Throws<JsException>(() => engine.Evaluate("throw abort()", "u.js", Ct));
        Assert.Equal("AbortError", uncaught.Report!.Kind);
        Assert.Equal("The operation was aborted.", uncaught.Report.Headline);
    }

    [Fact]
    public void CaptureStackReturnsTheCallingScriptFramesInV8FormatAndAsStructuredFrames()
    {
        var engine = new ScriptEngine();
        string? text = null;
        IReadOnlyList<StackFrameInfo>? frames = null;
        engine.DefineGlobalFunction("here", 0, (_, _) =>
        {
            CapturedTrace c = engine.CaptureStack();
            text = c.Text;
            frames = c.Frames;
            return JsValue.FromString(c.Format("Trace"));
        });
        JsValue r = engine.Evaluate("function inner() { return here() }\nfunction outer() { return inner() }\nouter()", "cap.js", Ct);
        Assert.Equal("    at inner (cap.js:1:27)\n    at outer (cap.js:2:27)\n    at cap.js:3:1", text);
        Assert.Equal("Trace\n" + text, Text(engine, r));
        Assert.Equal(["inner", "outer", ""], frames!.Select(f => f.Function));
        Assert.Equal(1, frames![0].Position.Line);
        Assert.Equal(string.Empty, engine.CaptureStack().Text);
        Assert.Empty(engine.CaptureStack(0).Frames);
    }

    [Fact]
    public async Task IsScriptRunningIsTrueWhileScriptIsOnTheStack()
    {
        var engine = new ScriptEngine();
        JsRealm realm = engine.MainRealm;
        var seen = new List<bool>();
        engine.DefineGlobalFunction("probe", 0, (_, _) =>
        {
            seen.Add(engine.IsScriptRunning);
            return default;
        });
        engine.DefineGlobalFunction("enter", 1, (_, args) =>
        {
            // An entry call from a host function: script has still led here.
            realm.Call(realm.Get(realm.Global, "probe"), default);
            seen.Add(engine.IsScriptRunning);
            return default;
        });

        Assert.False(engine.IsScriptRunning);
        engine.Evaluate("probe(); [1].map(() => probe()); (function () { enter(); })(); new Promise(r => globalThis.release = r).then(() => probe())", "t.js", Ct);
        Assert.Equal([true, true, true, true], seen);
        Assert.False(engine.IsScriptRunning);

        seen.Clear();
        realm.Call(realm.Get(realm.Global, "release"), default);
        Assert.Empty(seen);
        engine.RunJobs(Ct);
        Assert.Equal([true], seen);
        Assert.False(engine.IsScriptRunning);

        // A host function the host calls itself has no script under it.
        seen.Clear();
        realm.Call(realm.Get(realm.Global, "probe"), default);
        Assert.Equal([false], seen);

        Assert.Throws<JsException>(() => engine.Evaluate("function f() { throw new Error('no') } f()", "u.js", Ct));
        Assert.False(engine.IsScriptRunning);
        seen.Clear();
        realm.Call(realm.Get(realm.Global, "probe"), default);
        Assert.Equal([false], seen);

        // Idle, it answers any thread; while a call is on another thread it refuses.
        Assert.False(await Task.Run(() => engine.IsScriptRunning, Ct));
        engine.DefineGlobalFunction("elsewhere", 0, (_, _) =>
        {
            Exception? refused = null;
            var other = new Thread(() => refused = Record.Exception(() => _ = engine.IsScriptRunning));
            other.Start();
            other.Join();
            Assert.IsType<InvalidOperationException>(refused);
            return default;
        });
        engine.Evaluate("elsewhere()", "v.js", Ct);
    }

    [Fact]
    public void ADotNetExceptionKeepsItsStackInTheStackPropertyAndTheReport()
    {
        var engine = new ScriptEngine();
        engine.DefineGlobalFunction("boom", 0, (_, _) => ThrowDeep());
        JsValue r = engine.Evaluate("try { boom() } catch (e) { e.stack }", "net.js", Ct);
        string stack = Text(engine, r);
        string[] lines = stack.Split('\n');
        Assert.Equal("Error: InvalidOperationException: bad state", lines[0]);
        // The test's own namespace is the engine's, so its frames are filtered like the engine's; the host member stands for them.
        Assert.Equal(["Error: InvalidOperationException: bad state", "    at boom", "    at net.js:1:7"], lines);
        JsException e = Assert.Throws<JsException>(() => engine.Evaluate("boom()", "net2.js", Ct));
        Assert.Contains(e.Report!.Stack, f => f.IsHost && f.Function == "boom");
        Assert.Contains("boom", e.Report.ToString(), StringComparison.Ordinal);
    }

    private static JsValue ThrowDeep() => throw new InvalidOperationException("bad state");

    [Fact]
    public async Task ACallbackAfterAHostTaskIsStitchedToTheCallThatStartedIt()
    {
        var engine = new ScriptEngine();
        JsRealm realm = engine.MainRealm;
        engine.DefineGlobalFunction("later", 1, (_, a) =>
        {
            JsValue fn = a[0];
            return JsMarshal.FromTask(realm, "later", async () =>
            {
                await Task.Delay(2);
                return engine.Call(fn, JsValue.Undefined, []);
            }, (_, v) => v);
        });
        const string src = "async function main() {\n  try { await later(() => new Error('boom').stack); } catch (e) { return 'caught ' + e }\n  return await later(() => new Error('again').stack);\n}\nmain()";
        JsValue promise = engine.Evaluate(src, "async.js", Ct);
        string stack = Text(engine, await engine.AwaitAsync(promise, Ct));
        Assert.StartsWith("Error: again\n    at ", stack);
        Assert.Contains("\n    at async main (async.js:3:16)", stack);

        // The record log carries the context of the callback, so a replay builds the same frames.
        engine.Evaluate("main().then(s => { globalThis.out = s })", "after.js", Ct);
        await engine.RunUntilIdleAsync(Ct);
        ReplayResult r = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Trace = false }, Ct);
        Assert.Null(r.Divergence);
        Assert.Equal(Text(engine, engine.GetProperty(engine.Global, "out")), Text(r.Engine, r.Engine.GetProperty(r.Engine.Global, "out")));
    }

    [Fact]
    public async Task AReportOfAnErrorInATaskCallbackListsTheAsyncFrames()
    {
        var engine = new ScriptEngine();
        JsRealm realm = engine.MainRealm;
        engine.DefineGlobalFunction("later", 1, (_, a) =>
        {
            JsValue fn = a[0];
            return JsMarshal.FromTask(realm, "later", async () =>
            {
                await Task.Delay(2);
                return engine.Call(fn, JsValue.Undefined, []);
            }, (_, v) => v);
        });
        JsValue promise = engine.Evaluate("async function main() {\n  await later(() => { const o = undefined; return o.x; });\n}\nmain()", "rep.js", Ct);
        JsException e = await Assert.ThrowsAsync<JsException>(() => engine.AwaitAsync(promise, Ct));
        string report = e.Report!.ToString();
        Assert.Contains("async main", report, StringComparison.Ordinal);
        Assert.Contains(e.Report.Stack, f => f.IsAsync && f.Function == "main");
    }

    [Fact]
    public void AHostQueueCarriesTheContextWithCaptureAsyncContext()
    {
        var engine = new ScriptEngine();
        var queue = new Queue<(JsValue Fn, AsyncStackContext Ctx)>();
        engine.DefineGlobalFunction("enqueue", 1, (_, a) =>
        {
            queue.Enqueue((a[0], engine.CaptureAsyncContext()));
            return JsValue.Undefined;
        });
        engine.Evaluate("function schedule() { enqueue(() => { globalThis.stack = new Error('q').stack }) }\nschedule()", "queue.js", Ct);
        (JsValue fn, AsyncStackContext ctx) = queue.Dequeue();
        using (AsyncStackContext.Enter(ctx))
        {
            engine.Call(fn, JsValue.Undefined, [], Ct);
        }

        string stack = Text(engine, engine.GetProperty(engine.Global, "stack"));
        Assert.Contains("\n    at async schedule (queue.js:1:", stack);
        engine.Call(fn, JsValue.Undefined, [], Ct);
        Assert.DoesNotContain("async schedule", Text(engine, engine.GetProperty(engine.Global, "stack")));
    }

    [Fact]
    public void StackSourceMapsApplyOnlyWhenTheHostAsksAndDefaultStacksStayV8Identical()
    {
        const string map = "{\"version\":3,\"file\":\"gen.js\",\"sources\":[\"orig.ts\"],\"names\":[],\"mappings\":\"AAUI\"}";
        SourceMapParseResult parsed = SourceMap.Parse(map);
        Assert.NotNull(parsed.Map);
        var engine = new ScriptEngine();
        engine.DefineGlobalFunction("capture", 0, (_, _) => JsValue.FromString(engine.CaptureStack().Text));
        string plain = Text(engine, engine.Evaluate("new Error('x').stack", "gen.js", Ct));
        Assert.Equal("Error: x\n    at gen.js:1:1", plain);

        engine.UseStackSourceMaps(name => name == "gen.js" ? parsed.Map : null);
        Assert.Equal("Error: x\n    at orig.ts:11:5", Text(engine, engine.Evaluate("new Error('x').stack", "gen.js", Ct)));
        Assert.Equal("    at orig.ts:11:5", Text(engine, engine.Evaluate("capture()", "gen.js", Ct)));

        engine.UseStackSourceMaps(null);
        Assert.Equal(plain, Text(engine, engine.Evaluate("new Error('x').stack", "gen.js", Ct)));
    }

    private sealed class PolicyHost(string? policy) : DefaultHost
    {
        internal readonly List<CompileStringsRequest> Asked = [];

        public override string? EnsureCanCompileStrings(CompileStringsRequest request)
        {
            Asked.Add(request);
            return policy;
        }
    }

    [Fact]
    public void AHostCanRefuseToCompileStringsAndTheReportNamesThePolicy()
    {
        var host = new PolicyHost("script-src 'self'");
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host });
        foreach (string code in new[] { "eval('1')", "(0, eval)('1')", "new Function('return 1')", "Function('a', 'return a')", "(async function () {}).constructor('return 1')" })
        {
            JsException e = Assert.Throws<JsException>(() => engine.Evaluate(code, "csp.js", Ct));
            Assert.Equal("Code generation from strings disallowed for this context", e.Report!.Headline);
            Assert.Equal("EvalError", e.Report.Kind);
            Assert.Contains("script-src 'self'", e.Report.ToString());
            Assert.Equal("EvalError: Code generation from strings disallowed for this context", e.Message);
        }

        Assert.Equal(CompileStringsKind.DirectEval, host.Asked[0].Kind);
        Assert.Equal(CompileStringsKind.IndirectEval, host.Asked[1].Kind);
        Assert.Equal(CompileStringsKind.Function, host.Asked[2].Kind);
        Assert.Equal("return a", host.Asked[3].Body);
        Assert.Equal(["a"], host.Asked[3].Parameters);
        Assert.Equal(CompileStringsKind.AsyncFunction, host.Asked[4].Kind);
        Assert.Equal("1", host.Asked[0].Code);
        // The refusal is catchable like any EvalError, and a refusal replays.
        Assert.Equal("EvalError", Text(engine, engine.Evaluate("try { eval('1') } catch (e) { e.name }", "c.js", Ct)));
        ReplayResult r = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Trace = false }, Ct);
        Assert.Null(r.Divergence);
    }

    [Fact]
    public void AHostThatAllowsStringsIsAskedAndEvalStillWorks()
    {
        var host = new PolicyHost(null);
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host });
        Assert.Equal("3", Text(engine, engine.Evaluate("eval('1 + 2')", "ok.js", Ct)));
        Assert.Equal("5", Text(engine, engine.Evaluate("new Function('a', 'b', 'return a + b')(2, 3)", "ok.js", Ct)));
        Assert.Equal(2, host.Asked.Count);
        Assert.Equal(["a", "b"], host.Asked[1].Parameters);
        Assert.Equal("return a + b", host.Asked[1].Body);
    }

    private sealed class ThrowingPolicyHost : DefaultHost
    {
        internal ScriptEngine? Engine;

        public override string? EnsureCanCompileStrings(CompileStringsRequest request)
            => throw Engine!.MainRealm.NewException("TypeError", "This document requires 'TrustedScript' assignment.");
    }

    [Fact]
    public void AHostPolicyMayThrowItsOwnError()
    {
        var host = new ThrowingPolicyHost();
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host });
        host.Engine = engine;
        JsException e = Assert.Throws<JsException>(() => engine.Evaluate("eval('1')", "tt.js", Ct));
        Assert.Equal("This document requires 'TrustedScript' assignment.", e.Report!.Headline);
        Assert.Equal("TypeError", e.Report.Kind);
    }
}
