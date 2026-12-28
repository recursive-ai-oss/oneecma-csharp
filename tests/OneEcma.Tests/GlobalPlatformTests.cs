namespace RecursiveAI.OneEcma.Tests;

/// <summary>What Web IDL asks of a <c>[Global]</c> object and of platform errors.</summary>
public sealed class GlobalPlatformTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Named : JsLegacyPlatformHandler
    {
        public override bool SupportsNamed => true;

        public override bool TryGetNamed(JsHostObject self, string name, out JsValue value)
        {
            value = JsValue.Undefined;
            return false;
        }

        public override void GetSupportedNames(JsHostObject self, List<string> names)
        {
        }
    }

    private static string Run(ScriptEngine engine, string source) => engine.ToDisplayString(engine.Evaluate(source, "t.js", Ct));

    [Fact]
    public void FixedPrototypeCannotBeExchanged()
    {
        var engine = new ScriptEngine();
        engine.Evaluate("globalThis.base = {}; globalThis.o = Object.create(base);", "t.js", Ct);
        engine.MainRealm.SetImmutablePrototype(engine.Evaluate("o", "t.js", Ct).AsObject!);

        Assert.Equal("TypeError,TypeError,false,true,true,1", Run(engine, """
            var r = [];
            try { Object.setPrototypeOf(o, {}); r.push('set'); } catch (e) { r.push(e.name); }
            try { o.__proto__ = null; r.push('set'); } catch (e) { r.push(e.name); }
            r.push(Reflect.setPrototypeOf(o, null), Reflect.setPrototypeOf(o, base), Object.getPrototypeOf(o) === base);
            o.x = 1;
            r.push(o.x);
            r.join();
            """));
    }

    [Fact]
    public void ErrorDataInterfaceInstancesAreErrors()
    {
        var engine = new ScriptEngine();
        JsRealm realm = engine.MainRealm;
        JsInterface error = realm.DefineInterface(new JsInterfaceDefinition("DOMException", new JsBrand("DOMException")) { HasErrorData = true });
        JsInterface derived = realm.DefineInterface(new JsInterfaceDefinition("QuotaExceededError", new JsBrand("QuotaExceededError", error.Brand)) { Parent = error });
        JsInterface other = realm.DefineInterface(new JsInterfaceDefinition("Other", new JsBrand("Other")));
        engine.DefineGlobalFunction("make", 0, (_, _) => JsValue.FromObject(realm.NewArray(
        [
            JsValue.FromObject(error.NewObject(new object())),
            JsValue.FromObject(derived.NewObject(new object())),
            JsValue.FromObject(other.NewObject(new object())),
        ])));

        Assert.Equal("true,true,false,false", Run(engine, "[...make().map(e => Error.isError(e)), Error.isError(new Proxy(make()[0], {}))].join()"));
    }

    [Fact]
    public void GlobalInterfaceClassStringAndNullThisSetter()
    {
        var brand = new JsBrand("Window");
        var engine = new ScriptEngine(new ScriptEngineOptions
        {
            CreateGlobal = realm =>
            {
                JsInterface window = realm.DefineInterface(new JsInterfaceDefinition("Window", brand) { IsGlobal = true, LegacyHandler = new Named() });
                window.Attribute("origin", _ => JsValue.FromString("a"), null, JsExtendedAttributes.Replaceable);
                return window.NewObject(new object());
            },
        });

        Assert.Equal("[object WindowProperties],false,false,true", Run(engine, """
            var p = Object.getPrototypeOf(Object.getPrototypeOf(globalThis));
            var d = Object.getOwnPropertyDescriptor(p, Symbol.toStringTag);
            [Object.prototype.toString.call(p), d.writable, d.enumerable, d.configurable].join();
            """));
        Assert.Equal("b,c", Run(engine, """
            var set = Object.getOwnPropertyDescriptor(globalThis, 'origin').set;
            set.call(null, 'b');
            var first = origin;
            (() => { set('c'); })();
            [first, origin].join();
            """));
    }
}
