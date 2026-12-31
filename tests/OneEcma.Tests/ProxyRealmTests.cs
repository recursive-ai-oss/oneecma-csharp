using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>The realm a proxy was made in, which a host needs when it calls a revoked proxy as a callback.</summary>
public sealed class ProxyRealmTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A second realm seen as "f" from the first.
    private static (ScriptEngine Engine, JsRealm Frame) Page()
    {
        var engine = new ScriptEngine();
        JsRealm frame = engine.CreateRealm();
        engine.SetProperty(engine.Global, "f", JsValue.FromObject(frame.Global));
        return (engine, frame);
    }

    private static JsObject Object(ScriptEngine engine, string source) => engine.Evaluate(source, "t.js", Ct).AsObject!;

    private static void AssertTypeErrorOf(ScriptEngine engine, JsRealm realm, JsException error)
    {
        JsValue constructor = engine.MainRealm.Get(realm.Global, "TypeError");
        Assert.Same(constructor.AsObject, engine.MainRealm.Get(error.Value.AsObject!, "constructor").AsObject);
    }

    [Theory]
    [InlineData("var r = f.Proxy.revocable(function(){}, {}); r.revoke(); r.proxy")]
    [InlineData("var r = f.Proxy.revocable.call(null, () => {}, {}); r.revoke(); r.proxy")]
    public void ARevokedCallableProxyIsCalledInItsOwnRealm(string source)
    {
        (ScriptEngine engine, JsRealm frame) = Page();
        JsObject proxy = Object(engine, source);

        Assert.Throws<JsException>(() => engine.MainRealm.RealmOf(proxy));
        JsRealm made = engine.MainRealm.RealmOfProxy(proxy)!;
        Assert.Same(frame, made);
        var error = Assert.Throws<JsException>(() => made.Call(JsValue.FromObject(proxy), JsValue.Undefined));
        AssertTypeErrorOf(engine, frame, error);
    }

    [Fact]
    public void ARevokedCallbackObjectIsReadInItsOwnRealm()
    {
        (ScriptEngine engine, JsRealm frame) = Page();
        JsObject proxy = Object(engine, "var r = f.Proxy.revocable({ acceptNode() {} }, {}); r.revoke(); r.proxy");
        JsCallback filter = JsCallbacks.ToInterface(engine.MainRealm, JsValue.FromObject(proxy), "acceptNode", "createTreeWalker", "", "filter")!;

        Assert.False(JsRealm.IsCallable(filter.Value));
        JsRealm made = engine.MainRealm.RealmOfProxy(filter.ScriptObject)!;
        Assert.Same(frame, made);
        var error = Assert.Throws<JsException>(() => made.Get(filter.ScriptObject, filter.OperationName!));
        AssertTypeErrorOf(engine, frame, error);
    }

    [Fact]
    public void ALiveProxyKeepsTheFunctionRealmOfItsTarget()
    {
        (ScriptEngine engine, JsRealm frame) = Page();
        JsObject proxy = Object(engine, "new f.Proxy(function () { return 1; }, {})");

        Assert.Same(engine.MainRealm, engine.MainRealm.RealmOf(proxy));
        Assert.Same(frame, engine.MainRealm.RealmOfProxy(proxy));
        Assert.Equal(1, engine.MainRealm.Call(JsValue.FromObject(proxy), JsValue.Undefined).AsNumber);
    }

    [Fact]
    public void AProxyOfARevokedProxyNamesItsOwnRealm()
    {
        (ScriptEngine engine, JsRealm frame) = Page();
        JsObject outer = Object(engine, "var r = Proxy.revocable(function(){}, {}); var o = new f.Proxy(r.proxy, {}); r.revoke(); o");

        Assert.Throws<JsException>(() => engine.MainRealm.RealmOf(outer));
        Assert.Same(frame, engine.MainRealm.RealmOfProxy(outer));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Realm, WeakReference Global) RevokeAndRelease(ScriptEngine engine)
    {
        JsRealm frame = engine.CreateRealm();
        engine.SetProperty(engine.Global, "f", JsValue.FromObject(frame.Global));
        engine.Evaluate("var r = f.Proxy.revocable(function(){}, {}); r.revoke(); kept.push(r.proxy); r = f = undefined;", "t.js", Ct);
        Assert.NotNull(engine.MainRealm.RealmOfProxy(Object(engine, "kept[kept.length - 1]")));
        engine.ReleaseRealm(frame);
        return (new WeakReference(frame), new WeakReference(frame.Global));
    }

    [Theory]
    [InlineData(ExecutionMode.Fast)]
    [InlineData(ExecutionMode.Friendly)]
    public void ARevokedProxyDoesNotKeepAReleasedRealm(ExecutionMode mode)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Mode = mode });
        engine.Evaluate("var kept = [];", "t.js", Ct);
        var made = Enumerable.Range(0, 8).Select(_ => RevokeAndRelease(engine)).ToList();
        engine.Evaluate("0", "t.js", Ct);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.Equal(0, made.Count(m => m.Realm.IsAlive || m.Global.IsAlive));
        Assert.Null(engine.MainRealm.RealmOfProxy(Object(engine, "kept[0]")));
    }

    [Fact]
    public void InsideAHostFunctionTheCurrentRealmIsThatOfTheRunningFunction()
    {
        (ScriptEngine engine, JsRealm frame) = Page();
        JsValue apply = frame.Evaluate("Reflect.apply", "f.js", Ct);
        JsValue get = frame.Evaluate("Reflect.get", "f.js", Ct);
        JsValue arguments = frame.Evaluate("[]", "f.js", Ct);
        JsObject proxy = Object(engine, "var r = f.Proxy.revocable(function(){}, {}); r.revoke(); r.proxy");
        var errors = new List<JsException>();
        engine.DefineGlobalFunction("host", 0, (_, _) =>
        {
            JsValue callee = JsValue.FromObject(proxy);
            errors.Add(Assert.Throws<JsException>(() => frame.Call(callee, JsValue.Undefined)));
            errors.Add(Assert.Throws<JsException>(() => frame.Get(proxy, "handleEvent")));
            errors.Add(Assert.Throws<JsException>(() => frame.Call(apply, JsValue.Undefined, callee, JsValue.Undefined, arguments)));
            errors.Add(Assert.Throws<JsException>(() => frame.Call(get, JsValue.Undefined, callee, JsValue.FromString("handleEvent"))));
            return JsValue.Undefined;
        });
        engine.Evaluate("host()", "t.js", Ct);

        Assert.Equal(4, errors.Count);
        AssertTypeErrorOf(engine, engine.MainRealm, errors[0]);
        AssertTypeErrorOf(engine, engine.MainRealm, errors[1]);
        AssertTypeErrorOf(engine, frame, errors[2]);
        AssertTypeErrorOf(engine, frame, errors[3]);
    }

    [Theory]
    [InlineData("({})")]
    [InlineData("(function(){})")]
    [InlineData("new Proxy(function(){}, {}).bind(null)")]
    public void OtherObjectsHaveNoProxyRealm(string source)
    {
        (ScriptEngine engine, _) = Page();
        Assert.Null(engine.MainRealm.RealmOfProxy(Object(engine, source)));
    }
}
