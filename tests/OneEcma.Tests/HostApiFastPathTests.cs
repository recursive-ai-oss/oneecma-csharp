namespace RecursiveAI.OneEcma.Tests;

/// <summary>The allocation-free paths of the public host API: argument arrays reused between calls, shared instance layouts, TryGetData.</summary>
public sealed class HostApiFastPathTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void CallAndConstructReuseArgumentArraysWithoutLeakingValues()
    {
        var engine = new ScriptEngine();
        JsRealm r = engine.MainRealm;
        engine.Evaluate("var seen = []; function keep() { seen.push(arguments.length + ':' + [...arguments].join()); return arguments[1]; } var P = class { constructor(a, b) { this.s = a + b; } }", "t.js", Ct);
        JsValue keep = r.Get(engine.Global, "keep");
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(i + 1, r.Call(keep, default, JsValue.FromNumber(i), JsValue.FromNumber(i + 1)).AsNumber);
        }

        Assert.True(r.Call(keep, default).IsUndefined);
        JsValue p = r.Construct(r.Get(engine.Global, "P"), JsValue.FromNumber(2), JsValue.FromNumber(3));
        Assert.Equal(5, r.Get(p.AsObject!, "s").AsNumber);
        Assert.Equal("2:0,1|2:1,2|2:2,3|0:", engine.ToDisplayString(engine.Evaluate("seen.join('|')", "t.js", Ct)));
    }

    [Fact]
    public void ARealmCallReenteredFromAHostFunctionKeepsItsArguments()
    {
        var engine = new ScriptEngine();
        JsRealm r = engine.MainRealm;
        engine.Evaluate("function add(a, b) { return a + b; }", "t.js", Ct);
        JsValue add = r.Get(engine.Global, "add");
        JsObject host = r.NewFunction("host", 2, (_, args) =>
        {
            // Same length as the outer call: the pooled array must not be shared while the outer call runs.
            JsValue inner = r.Call(add, default, JsValue.FromNumber(10), JsValue.FromNumber(20));
            return JsValue.FromNumber(args[0].AsNumber + args[1].AsNumber + inner.AsNumber);
        });
        Assert.Equal(1 + 2 + 30, r.Call(JsValue.FromObject(host), default, JsValue.FromNumber(1), JsValue.FromNumber(2)).AsNumber);
    }

    [Fact]
    public void InstancesShareALayoutButKeepOwnNonConfigurableProperties()
    {
        var engine = new ScriptEngine();
        JsRealm r = engine.MainRealm;
        var brand = new JsBrand("Thing");
        JsInterface thing = r.DefineInterface(new JsInterfaceDefinition("Thing", brand));
        thing.Attribute("isTrusted", _ => JsValue.True, null, JsExtendedAttributes.Unforgeable);
        thing.Operation("id", 0, (_, _) => JsValue.FromNumber(1), JsExtendedAttributes.Unforgeable);
        JsHostObject a = thing.NewObject(new object());
        JsHostObject b = thing.NewObject(new object());
        JsHostObject c = thing.NewObject(new object());
        Assert.Same(a.Shape, c.Shape);
        Assert.NotSame(a.Slots, c.Slots);
        r.DefineData(engine.Global, "a", JsValue.FromObject(a));
        r.DefineData(engine.Global, "b", JsValue.FromObject(b));
        Assert.Equal("isTrusted,id|false|false|true", engine.ToDisplayString(engine.Evaluate(
            "Object.getOwnPropertyNames(a).join() + '|' + Object.getOwnPropertyDescriptor(a, 'isTrusted').configurable + '|' + delete b.isTrusted + '|' + b.isTrusted", "t.js", Ct)));
        // An own property one instance gains does not show on the others.
        r.DefineData(a, "extra", JsValue.FromNumber(1));
        Assert.True(r.Get(c, "extra").IsUndefined);
    }

    [Fact]
    public void AMemberAddedAfterTheFirstInstanceStillAppears()
    {
        var engine = new ScriptEngine();
        JsRealm r = engine.MainRealm;
        JsInterface thing = r.DefineInterface(new JsInterfaceDefinition("Thing", new JsBrand("Thing")));
        thing.Attribute("one", _ => JsValue.True, null, JsExtendedAttributes.Unforgeable);
        thing.NewObject(new object());
        thing.Attribute("two", _ => JsValue.True, null, JsExtendedAttributes.Unforgeable);
        JsHostObject o = thing.NewObject(new object());
        Assert.Equal("one,two", string.Join(",", r.OwnKeys(o).Select(k => r.ToDisplayString(k))));
    }

    [Fact]
    public void TryGetDataReadsDataAndRefusesWhatWouldRunCode()
    {
        var engine = new ScriptEngine();
        JsRealm r = engine.MainRealm;
        engine.Evaluate("var o = { n: 5, get g() { return 1; } }; var child = Object.create(o); var px = new Proxy({ n: 1 }, {}); var arr = [7];", "t.js", Ct);
        JsObject child = r.Get(engine.Global, "child").AsObject!;
        Assert.True(r.TryGetData(child, "n", out JsValue v));
        Assert.Equal(5, v.AsNumber);
        Assert.True(r.TryGetData(child, "missing", out v));
        Assert.True(v.IsUndefined);
        Assert.False(r.TryGetData(child, "g", out _));
        Assert.False(r.TryGetData(r.Get(engine.Global, "px").AsObject!, "n", out _));
        Assert.True(r.TryGetData(r.Get(engine.Global, "arr").AsObject!, "0", out v));
        Assert.Equal(7, v.AsNumber);
        Assert.Throws<ArgumentNullException>(() => r.TryGetData(child, null!, out _));
    }
}
