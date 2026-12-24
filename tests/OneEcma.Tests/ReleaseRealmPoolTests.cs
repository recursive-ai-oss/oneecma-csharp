using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>A released realm is not held by what the engine keeps for reuse: pooled frames, the last throw site, member caches.</summary>
public sealed class ReleaseRealmPoolTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ScriptEngine Make(ExecutionMode mode, int compileAfter)
        => new(new ScriptEngineOptions { Mode = mode, CompileThreshold = compileAfter });

    // Two plain calls leave a finished frame behind for the next one; the throw leaves the engine holding the function's code.
    private const string FrameScript = """
        var big = new Array(100000).fill(0);
        function f(fail) { if (fail) throw 1; return 2; }
        """;

    private static bool Collected(WeakReference[] made)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        return made.All(m => !m.IsAlive);
    }

    private static WeakReference[] Weakly(JsRealm frame)
        => [new WeakReference(frame), new WeakReference(frame.Global), new WeakReference(frame.Get(frame.Global, "big").AsObject)];

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] CallAndRelease(ScriptEngine engine, string caller)
    {
        JsRealm frame = engine.CreateRealm();
        frame.Evaluate(FrameScript, "frame.js", Ct);
        WeakReference[] made = Weakly(frame);
        JsValue use = engine.Evaluate(caller, "page.js", Ct);
        engine.Call(use, default, [frame.Get(frame.Global, "f")], Ct);
        // The reaction registered on the rejected promise is a queued job of the page, which holds f until it has run.
        engine.RunJobs(Ct);
        engine.ReleaseRealm(frame);
        return made;
    }

    [Theory]
    // The engine's own record of the last throw holds the code.
    [InlineData(ExecutionMode.Fast, 0, "(function (f) { f(false); try { f(true); } catch (e) { } f(false); })")]
    [InlineData(ExecutionMode.Friendly, 0, "(function (f) { f(false); try { f(true); } catch (e) { } f(false); })")]
    [InlineData(ExecutionMode.Fast, 1, "(function (f) { f(false); try { f(true); } catch (e) { } f(false); })")]
    // A promise of the realm that stays holds it too: it remembers where its rejection was thrown.
    [InlineData(ExecutionMode.Fast, 0, "(function (f) { var p = new Promise(() => f(true)); p.catch(() => {}); (globalThis.kept ??= []).push(p); f(false); })")]
    [InlineData(ExecutionMode.Friendly, 0, "(function (f) { var p = new Promise(() => f(true)); p.catch(() => {}); (globalThis.kept ??= []).push(p); f(false); })")]
    [InlineData(ExecutionMode.Fast, 1, "(function (f) { var p = new Promise(() => f(true)); p.catch(() => {}); (globalThis.kept ??= []).push(p); f(false); })")]
    public void PooledFramesDoNotKeepAReleasedRealm(ExecutionMode mode, int compileAfter, string caller)
    {
        ScriptEngine engine = Make(mode, compileAfter);
        WeakReference[] made = CallAndRelease(engine, caller);
        Assert.True(Collected(made));
        GC.KeepAlive(engine);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] ReleaseThenCall(ScriptEngine engine)
    {
        JsRealm frame = engine.CreateRealm();
        frame.Evaluate(FrameScript, "frame.js", Ct);
        WeakReference[] made = Weakly(frame);
        JsValue f = frame.Get(frame.Global, "f");
        engine.ReleaseRealm(frame);
        Assert.Equal(2, engine.Call(f, default, [JsValue.FromBoolean(false)], Ct).AsNumber);
        Assert.Throws<JsException>(() => engine.Call(f, default, [JsValue.FromBoolean(true)], Ct));
        Assert.Equal(2, engine.Call(f, default, [JsValue.FromBoolean(false)], Ct).AsNumber);
        return made;
    }

    [Theory]
    [InlineData(ExecutionMode.Fast, 0)]
    [InlineData(ExecutionMode.Friendly, 0)]
    [InlineData(ExecutionMode.Fast, 1)]
    public void CallsMadeAfterTheReleaseDoNotKeepTheRealmEither(ExecutionMode mode, int compileAfter)
    {
        ScriptEngine engine = Make(mode, compileAfter);
        WeakReference[] made = ReleaseThenCall(engine);
        Assert.True(Collected(made));
        GC.KeepAlive(engine);
    }

    [Theory]
    [InlineData(ExecutionMode.Fast, 0)]
    [InlineData(ExecutionMode.Friendly, 0)]
    [InlineData(ExecutionMode.Fast, 1)]
    public void FramesRunInTheirOwnRealmAcrossARelease(ExecutionMode mode, int compileAfter)
    {
        ScriptEngine engine = Make(mode, compileAfter);
        JsRealm frame = engine.CreateRealm();
        engine.SetProperty(frame.Global, "release", JsValue.FromObject(frame.NewFunction("release", 0, (_, _) =>
        {
            engine.ReleaseRealm(frame);
            return default;
        })));
        frame.Evaluate(
            """
            var name = 'frame';
            function own() { return this.name + [[] instanceof Array, Object.getPrototypeOf({}) === Object.prototype]; }
            function run(depth, stop) { if (depth === 0) { if (stop) release(); return own(); } return run(depth - 1, stop) + ';' + own(); }
            """,
            "frame.js",
            Ct);
        engine.SetProperty(engine.Global, "w", JsValue.FromObject(frame.Global));
        engine.Evaluate("var name = 'page'; var run = w.run;", "page.js", Ct);
        const string Expected = "frametrue,true;frametrue,true;frametrue,true";

        Assert.Equal(Expected, engine.Evaluate("run(2, false)", "page.js", Ct).ToString());
        Assert.Equal(Expected, engine.Evaluate("run(2, true)", "page.js", Ct).ToString());
        Assert.True(frame.IsReleased);
        Assert.Equal(Expected, engine.Evaluate("run(2, false)", "page.js", Ct).ToString());
        Assert.Equal(Expected, engine.Evaluate("run(2, false)", "page.js", Ct).ToString());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] ReadThroughAndRelease(ScriptEngine engine, JsInterface node)
    {
        JsRealm frame = engine.CreateRealm();
        engine.SetProperty(frame.Global, "proto", JsValue.FromObject(node.Prototype));
        frame.Evaluate("var big = new Array(100000).fill(0); function C() { } C.prototype = Object.create(proto); C.prototype.constructor = C;", "frame.js", Ct);
        WeakReference[] made = Weakly(frame);
        engine.SetProperty(engine.Global, "n", JsValue.FromObject(node.NewObject(new object(), frame.Get(frame.Global, "C").AsObject)));
        Assert.Equal("node", engine.Evaluate("var kind = Reflect.get(n, \"kind\"); n = null; kind", "page.js", Ct).ToString());
        Assert.Equal(1, node.Members.Count);
        engine.ReleaseRealm(frame);
        return made;
    }

    [Fact]
    public void MembersFoundOnPlatformPrototypesDoNotKeepAReleasedRealm()
    {
        ScriptEngine engine = Make(ExecutionMode.Fast, 0);
        JsInterface node = engine.MainRealm.DefineInterface(new JsInterfaceDefinition("Node", new JsBrand("Node")));
        node.Attribute("kind", _ => JsValue.FromString("node"));
        WeakReference[] made = ReadThroughAndRelease(engine, node);
        Assert.True(Collected(made));
        GC.KeepAlive(engine);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] UseAfterRelease(ScriptEngine engine)
    {
        JsRealm frame = engine.CreateRealm();
        frame.Evaluate("var big = new Array(100000).fill(0); var o = {};", "frame.js", Ct);
        WeakReference[] made = Weakly(frame);
        JsValue o = frame.Get(frame.Global, "o");
        engine.ReleaseRealm(frame);
        Assert.Equal("function", engine.Call(engine.Evaluate("(o => typeof o.toString)", "page.js", Ct), default, [o], Ct).ToString());
        return made;
    }

    // What surviving code remembers about a released realm's objects after the release goes when the engine next releases a realm.
    [Theory]
    [InlineData(ExecutionMode.Fast, 0)]
    [InlineData(ExecutionMode.Friendly, 0)]
    [InlineData(ExecutionMode.Fast, 1)]
    public void TheNextReleaseDropsWhatWasCachedSinceTheLast(ExecutionMode mode, int compileAfter)
    {
        ScriptEngine engine = Make(mode, compileAfter);
        WeakReference[] made = UseAfterRelease(engine);
        engine.ReleaseRealm(engine.CreateRealm());
        Assert.True(Collected(made));
        GC.KeepAlive(engine);
    }
}
