namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Reads of what a host object has itself (a Window's globals, what script added to a node) and of names that are nowhere are as
/// common as reads of interface members: they allocate nothing, and follow the property when it changes.
/// </summary>
public sealed class HostObjectReadTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const int Reads = 2000;

    /// <summary>A realm whose global is a Window: an ordinary platform object of a [Global] interface.</summary>
    private static JsRealm Window(bool windowProxy)
    {
        var engine = new ScriptEngine();
        JsRealm realm = engine.CreateRealm(r =>
        {
            JsInterface window = r.DefineInterface(new JsInterfaceDefinition("Window", new JsBrand("Window")) { IsGlobal = true });
            return window.NewObject(new object());
        });
        JsInterface node = realm.DefineInterface(new JsInterfaceDefinition("Node", new JsBrand("Node")));
        node.Attribute("nodeType", _ => JsValue.FromNumber(1));
        realm.Global.Set("node", JsValue.FromObject(realm.NewFunction("node", 0, (_, _) => JsValue.FromObject(node.NewObject(new object())))), JsValue.FromObject(realm.Global));
        if (windowProxy)
        {
            realm.SetGlobalThisValue(realm.NewWindowProxy(realm.Global));
        }

        return realm;
    }

    private static long Allocated(JsRealm realm, string read)
    {
        // The loop itself is a function compiled once; only its second run is counted.
        realm.Evaluate("var n = node(); n.own = 1; Object.defineProperty(n, 'got', { get() { return 1; } });" +
            " Object.defineProperty(globalThis, 'mine', { get() { return 1; }, configurable: true }); var data = 1; var sink;" +
            $" function f() {{ for (var i = 0; i < {Reads}; i++) sink = {read}; }} f();", "setup.js", Ct);
        realm.Evaluate("f()", "warm.js", Ct);
        long before = GC.GetAllocatedBytesForCurrentThread();
        realm.Evaluate("f()", "run.js", Ct);
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    [Theory]
    [InlineData("n.own")]
    [InlineData("n.got")]
    [InlineData("n.absent")]
    [InlineData("n.toString")]
    [InlineData("data")]
    [InlineData("mine")]
    [InlineData("globalThis.data")]
    [InlineData("globalThis.mine")]
    public void AReadAllocatesNothing(string read)
    {
        foreach (bool windowProxy in new[] { false, true })
        {
            // Well under a byte a read: the few hundred bytes of one call into the engine remain.
            long bytes = Allocated(Window(windowProxy), read);
            Assert.True(bytes < Reads * 8, $"{read}, window proxy {windowProxy}: {bytes} bytes");
        }
    }

    [Fact]
    public void AReadFollowsAPropertyThatChanges()
    {
        foreach (bool windowProxy in new[] { false, true })
        {
            JsRealm realm = Window(windowProxy);
            string result = realm.Engine.ToDisplayString(realm.Evaluate(
                "var n = node(), out = []; function read() { out.push(n.nodeType, globalThis.x, typeof x); }" +
                " read(); Object.defineProperty(n, 'nodeType', { value: 7, configurable: true }); globalThis.x = 1; read();" +
                " Object.defineProperty(n, 'nodeType', { get() { return 8; }, configurable: true });" +
                " Object.defineProperty(globalThis, 'x', { get() { return 2; }, configurable: true }); read();" +
                " delete n.nodeType; delete globalThis.x; read(); out.join()", "t.js", Ct));
            Assert.Equal("1,,undefined,7,1,number,8,2,number,1,,undefined", result);
        }
    }
}
