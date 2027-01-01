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
        // Only the last run is counted: by then the loop has every compiled form it gets, so that making one is not counted.
        realm.Evaluate("var n = node(); n.own = 1; Object.defineProperty(n, 'got', { get() { return 1; } });" +
            " Object.defineProperty(globalThis, 'mine', { get() { return 1; }, configurable: true }); var data = 1; var sink;" +
            $" function f() {{ for (var i = 0; i < {Reads}; i++) sink = {read}; }} f();", "setup.js", Ct);
        for (int i = 0; i < 8; i++)
        {
            realm.Evaluate("f()", "warm.js", Ct);
        }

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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASiteThatReadGlobalPropertiesSeesEachNewDefinition(bool windowProxy)
    {
        JsRealm realm = Window(windowProxy);
        realm.Evaluate(
            "var me = this; function define(d) { Object.defineProperty(me, 'x', Object.assign({ configurable: true, enumerable: true }, d)); }" +
            " function read() { return String([x, me.x, globalThis.x]); }", "setup.js", Ct);
        string Read(string change) => realm.Engine.ToDisplayString(realm.Evaluate(change + "; read(); read()", "t.js", Ct));

        Assert.Equal("1,1,1", Read("define({ value: 1, writable: true })"));
        Assert.Equal("2,2,2", Read("x = 2"));
        Assert.Equal("3,3,3", Read("define({ get() { return 3 } })"));
        Assert.Equal("4,4,4", Read("define({ get() { return 4 } })"));
        Assert.Equal(",,", Read("define({ get: undefined, set(v) {} })"));
        Assert.Equal("5,5,5", Read("define({ value: 5 })"));
        Assert.Equal("6,5,5", Read("let x = 6"));
    }

    [Fact]
    public void ASiteReadsEachObjectsOwnAccessor()
    {
        JsRealm realm = Window(windowProxy: false);
        string result = realm.Engine.ToDisplayString(realm.Evaluate(
            "var nodes = [1, 2, 3].map(i => Object.defineProperty(node(), 'own', { get() { return i }, configurable: true }));" +
            " var out = []; function read() { for (var n of nodes) out.push(n.own); } read(); read();" +
            " Object.defineProperty(nodes[1], 'own', { value: 9 }); read(); delete nodes[0].own; read(); out.join('')", "t.js", Ct));
        Assert.Equal("123123193" + "93", result.Replace("undefined", string.Empty, StringComparison.Ordinal));
    }

    private sealed class Counted(List<string> asked, bool overrideBuiltIns) : JsLegacyPlatformHandler
    {
        public override bool SupportsNamed => true;

        public override bool OverrideBuiltIns => overrideBuiltIns;

        public override bool TryGetNamed(JsHostObject self, string name, out JsValue value)
        {
            asked.Add(name);
            value = JsValue.FromString("named");
            return name is "k" or "size";
        }

        public override void GetSupportedNames(JsHostObject self, List<string> list) => list.AddRange(["k", "size"]);
    }

    [Theory]
    [InlineData(false, "1,true,false,function,7|named,true,value,k|size", "k,k,k,k,absent")]
    [InlineData(true, "named,true,true,function,7|named,true,value,k,size|size", "size,size,size,toString,k,k,k,k,size,absent")]
    public void TheNamedGetterIsNotCalledForANameThatIsPlainlyHidden(bool overrideBuiltIns, string expected, string calls)
    {
        List<string> asked = [];
        var engine = new ScriptEngine();
        JsRealm realm = engine.MainRealm;
        JsInterface list = realm.DefineInterface(new JsInterfaceDefinition("List", new JsBrand("List")) { LegacyHandler = new Counted(asked, overrideBuiltIns) });
        list.Attribute("size", _ => JsValue.FromNumber(1));
        JsHostObject made = list.NewObject(new object());
        engine.DefineGlobalFunction("list", 0, (_, _) => JsValue.FromObject(made));
        engine.Evaluate("var l = list(); l.own = 7;", cancellationToken: Ct);
        asked.Clear();
        string result = engine.ToDisplayString(engine.Evaluate(
            """
            var out = [l.size, 'size' in l, Object.getOwnPropertyDescriptor(l, 'size') !== undefined, typeof l.toString, l.own].join();
            out += '|' + [l.k, 'k' in l, Object.getOwnPropertyDescriptor(l, 'k') && 'value', Object.keys(l).filter(n => n !== 'own')].join();
            l.absent;
            out + '|size'
            """,
            cancellationToken: Ct));
        Assert.Equal(expected, result);
        Assert.Equal(calls, string.Join(',', asked));
    }

    private sealed class Names(HashSet<string> names, bool overrideBuiltIns) : JsLegacyPlatformHandler
    {
        public override bool SupportsNamed => true;

        public override bool OverrideBuiltIns => overrideBuiltIns;

        public override bool TryGetNamed(JsHostObject self, string name, out JsValue value)
        {
            value = JsValue.FromString("named");
            return names.Contains(name);
        }

        public override void GetSupportedNames(JsHostObject self, List<string> list) => list.AddRange(names);
    }

    [Theory]
    [InlineData(false, "1,1,2,2,2")]
    [InlineData(true, "1,1,2,named,2")]
    public void AMemberOfAnObjectWithNamesFollowsTheNamesAndThePrototype(bool overrideBuiltIns, string expected)
    {
        var names = new HashSet<string>();
        var engine = new ScriptEngine();
        JsRealm realm = engine.MainRealm;
        JsInterface list = realm.DefineInterface(new JsInterfaceDefinition("List", new JsBrand("List")) { LegacyHandler = new Names(names, overrideBuiltIns) });
        list.Attribute("size", _ => JsValue.FromNumber(1));
        JsHostObject made = list.NewObject(new object());
        engine.DefineGlobalFunction("list", 0, (_, _) => JsValue.FromObject(made));
        engine.DefineGlobalFunction("name", 1, (_, a) =>
        {
            bool changed = a[0].AsNumber == 1 ? names.Add("size") : names.Remove("size");
            Assert.True(changed);
            return default;
        });
        string result = engine.ToDisplayString(engine.Evaluate(
            "var l = list(), out = []; function read() { out.push(l.size); } read(); read();" +
            " Object.defineProperty(Object.getPrototypeOf(l), 'size', { get() { return 2 }, configurable: true }); read();" +
            " name(1); read(); name(0); read(); out.join()", "t.js", Ct));
        Assert.Equal(expected, result);
    }
}
