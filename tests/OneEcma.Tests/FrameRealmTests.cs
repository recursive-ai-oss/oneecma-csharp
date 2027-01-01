namespace RecursiveAI.OneEcma.Tests;

/// <summary><see cref="StackFrameInfo.Realm"/> tells a host which of its realms the code of a frame belongs to.</summary>
public sealed class FrameRealmTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void Define(JsRealm realm, string name, JsValue value) => realm.Global.Set(name, value, JsValue.FromObject(realm.Global));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void FramesNameTheRealmOfTheirFunction(int compileAfter)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileThreshold = compileAfter });
        JsRealm isolated = engine.CreateRealm();
        var seen = new List<IReadOnlyList<StackFrameInfo>>();
        JsValue log = JsValue.FromObject(engine.MainRealm.NewFunction("log", 0, (_, _) =>
        {
            seen.Add(engine.CaptureStack().Frames);
            return JsValue.Undefined;
        }));
        Define(isolated, "log", log);
        Define(engine.MainRealm, "log", log);

        JsValue listener = isolated.Evaluate("(function listener() { [1].forEach(function each() { log(); }); })", "isolated.js", Ct);
        Define(engine.MainRealm, "listener", listener);
        for (int i = 0; i < 3; i++)
        {
            engine.Evaluate("function dispatch() { listener(); } dispatch();", "page.js", Ct);
        }

        foreach (IReadOnlyList<StackFrameInfo> frames in seen)
        {
            Assert.Equal(["each", "forEach", "listener", "dispatch", ""], frames.Select(f => f.Function));
            Assert.Equal([isolated, isolated, isolated, engine.MainRealm, engine.MainRealm], frames.Select(f => f.Realm));
        }

        Assert.Equal(3, seen.Count);
        engine.ReleaseRealm(isolated);
        Assert.Equal([null, null, null, engine.MainRealm, engine.MainRealm], seen[0].Select(f => f.Realm));
    }

    [Fact]
    public void ExceptionFramesNameRealmsAndReportFramesDoNot()
    {
        foreach (bool explain in new[] { true, false })
        {
            var engine = new ScriptEngine(new ScriptEngineOptions { ExplainErrors = explain });
            JsRealm other = engine.CreateRealm();
            JsException e = Assert.Throws<JsException>(() => other.Evaluate("function f() { null.x } f()", "a.js", Ct));
            Assert.All(e.Frames, f => Assert.Same(other, f.Realm));
            Assert.NotEmpty(e.Report!.Stack);
            Assert.All(e.Report.Stack, f => Assert.Null(f.Realm));
        }
    }

    [Fact]
    public void AHeldFrameDoesNotKeepAReleasedRealmAlive()
    {
        var engine = new ScriptEngine();
        (WeakReference realm, IReadOnlyList<StackFrameInfo> frames) = ThrowInAReleasedRealm(engine);
        for (int i = 0; i < 5 && realm.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(realm.IsAlive);
        Assert.All(frames, f => Assert.Null(f.Realm));
        GC.KeepAlive(engine);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static (WeakReference, IReadOnlyList<StackFrameInfo>) ThrowInAReleasedRealm(ScriptEngine engine)
    {
        JsRealm realm = engine.CreateRealm();
        var frames = new List<StackFrameInfo>();
        Define(realm, "capture", JsValue.FromObject(realm.NewFunction("capture", 0, (_, _) =>
        {
            frames.AddRange(engine.CaptureStack().Frames);
            return JsValue.Undefined;
        })));
        realm.Evaluate("capture()", "a.js", TestContext.Current.CancellationToken);
        engine.ReleaseRealm(realm);
        engine.Evaluate("0");
        return (new WeakReference(realm), frames);
    }
}
