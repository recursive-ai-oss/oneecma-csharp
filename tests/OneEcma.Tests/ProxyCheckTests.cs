namespace RecursiveAI.OneEcma.Tests;

/// <summary>Telling a Proxy exotic object (ECMA-262 10.5) from other objects, which a host does without running script.</summary>
public sealed class ProxyCheckTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static JsObject Object(ScriptEngine engine, string source) => engine.Evaluate(source, "t.js", Ct).AsObject!;

    private static void AssertProxy(JsObject value, bool revoked = false)
    {
        Assert.True(value.IsProxy);
        Assert.Equal(revoked, value.IsRevokedProxy);
    }

    private static void AssertNoProxy(JsObject value)
    {
        Assert.False(value.IsProxy);
        Assert.False(value.IsRevokedProxy);
    }

    [Theory]
    [InlineData("new Proxy({}, {})")]
    [InlineData("new Proxy([], {})")]
    [InlineData("new Proxy(function () {}, {})")]
    [InlineData("new Proxy(class {}, {})")]
    [InlineData("new Proxy(new Proxy({}, {}), {})")]
    [InlineData("Proxy.revocable({}, {}).proxy")]
    public void AProxyIsOne(string source) => AssertProxy(Object(new ScriptEngine(), source));

    [Theory]
    [InlineData("var r = Proxy.revocable({}, {}); r.revoke(); r.proxy")]
    [InlineData("var r = Proxy.revocable(function () {}, {}); r.revoke(); r.revoke(); r.proxy")]
    public void ARevokedProxyIsStillOne(string source) => AssertProxy(Object(new ScriptEngine(), source), revoked: true);

    [Fact]
    public void RevocationShowsOnAProxyAlreadyHeld()
    {
        var engine = new ScriptEngine();
        JsObject proxy = Object(engine, "var r = Proxy.revocable({}, {}); r.proxy");
        AssertProxy(proxy);

        engine.Evaluate("r.revoke()", "t.js", Ct);

        AssertProxy(proxy, revoked: true);
    }

    [Fact]
    public void AProxyOfARevokedProxyIsNotItselfRevoked() =>
        AssertProxy(Object(new ScriptEngine(), "var r = Proxy.revocable({}, {}); var o = new Proxy(r.proxy, {}); r.revoke(); o"));

    [Theory]
    [InlineData("({})")]
    [InlineData("[]")]
    [InlineData("(function () {})")]
    [InlineData("Proxy")]
    [InlineData("Proxy.revocable({}, {})")]
    [InlineData("Object.create(new Proxy({}, {}))")]
    [InlineData("(function () {}).bind.call(new Proxy(function () {}, {}))")]
    [InlineData("globalThis")]
    public void OtherObjectsAreNot(string source) => AssertNoProxy(Object(new ScriptEngine(), source));

    [Fact]
    public void AProxyFromAnotherRealmIsOne()
    {
        var engine = new ScriptEngine();
        JsRealm frame = engine.CreateRealm();
        engine.SetProperty(engine.Global, "f", JsValue.FromObject(frame.Global));

        AssertProxy(Object(engine, "new f.Proxy({}, {})"));
    }

    [Fact]
    public void AWindowProxyIsNotAProxyExoticObject()
    {
        var engine = new ScriptEngine();
        JsRealm frame = engine.CreateRealm();
        JsObject window = engine.MainRealm.NewWindowProxy(frame.Global);
        AssertNoProxy(window);

        engine.MainRealm.GuardWindowProxy(window, _ => throw new InvalidOperationException("the guard was asked"));
        AssertNoProxy(window);

        engine.SetProperty(engine.Global, "w", JsValue.FromObject(window));
        AssertProxy(Object(engine, "new Proxy(w, {})"));
    }

    [Fact]
    public void NoTrapIsCalled()
    {
        var engine = new ScriptEngine();
        JsObject proxy = Object(engine, """
            var asked = 0;
            var fail = () => { asked++; throw new Error("trap"); };
            // The handler is a proxy too, so that even looking a trap up would throw.
            new Proxy(function () {}, new Proxy({}, { get: fail, getOwnPropertyDescriptor: fail, getPrototypeOf: fail, has: fail }));
            """);
        JsObject trapped = Object(engine, """
            var handler = {};
            for (var name of ["getPrototypeOf", "setPrototypeOf", "isExtensible", "preventExtensions", "getOwnPropertyDescriptor",
                              "defineProperty", "has", "get", "set", "deleteProperty", "ownKeys", "apply", "construct"]) handler[name] = fail;
            new Proxy(function () {}, handler);
            """);

        AssertProxy(proxy);
        AssertProxy(trapped);

        Assert.Equal(0, engine.Evaluate("asked", "t.js", Ct).AsNumber);
    }
}
