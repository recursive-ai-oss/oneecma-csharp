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
