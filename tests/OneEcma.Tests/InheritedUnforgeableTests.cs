namespace RecursiveAI.OneEcma.Tests;

/// <summary>Web IDL 3.7.3: [LegacyUnforgeable] members of inherited interfaces are own properties of every instance.</summary>
public sealed class InheritedUnforgeableTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ScriptEngine Make() => new(new ScriptEngineOptions { Configure = Define });

    private static void Define(ScriptEngine e)
    {
        var eventBrand = new JsBrand("Event");
        var uiBrand = new JsBrand("UIEvent", eventBrand);
        var mouseBrand = new JsBrand("MouseEvent", uiBrand);
        {
            {
                JsRealm r = e.MainRealm;
                JsInterface ev = null!, ui = null!, mouse = null!;
                ev = r.DefineInterface(new JsInterfaceDefinition("Event", eventBrand) { Constructor = (_, nt) => JsValue.FromObject(ev.NewObject(new object(), nt)) });
                ev.Attribute("isTrusted", _ => JsValue.FromBoolean(false), null, JsExtendedAttributes.Unforgeable);
                ev.Attribute("type", _ => JsValue.FromString("t"));
                ui = r.DefineInterface(new JsInterfaceDefinition("UIEvent", uiBrand) { Parent = ev, Constructor = (_, nt) => JsValue.FromObject(ui.NewObject(new object(), nt)) });
                ui.Attribute("view", _ => JsValue.Null, null, JsExtendedAttributes.Unforgeable);
                mouse = r.DefineInterface(new JsInterfaceDefinition("MouseEvent", mouseBrand) { Parent = ui, Constructor = (_, nt) => JsValue.FromObject(mouse.NewObject(new object(), nt)) });
                mouse.Attribute("button", _ => JsValue.FromNumber(0), null, JsExtendedAttributes.Unforgeable);
            }
        }
    }

    [Fact]
    public void ADerivedInstanceOwnsTheUnforgeablesOfEveryAncestorBaseFirst()
    {
        ScriptEngine engine = Make();
        Assert.Equal("isTrusted", engine.ToDisplayString(engine.Evaluate("Object.getOwnPropertyNames(new Event('x')).join()", "t.js", Ct)));
        Assert.Equal("isTrusted,view", engine.ToDisplayString(engine.Evaluate("Object.getOwnPropertyNames(new UIEvent('x')).join()", "t.js", Ct)));
        Assert.Equal("isTrusted,view,button", engine.ToDisplayString(engine.Evaluate("Object.getOwnPropertyNames(new MouseEvent('x')).join()", "t.js", Ct)));
        Assert.Equal("false|false|0", engine.ToDisplayString(engine.Evaluate("const m = new MouseEvent('x'); [m.isTrusted, Object.getOwnPropertyDescriptor(m, 'isTrusted').configurable, m.button].join('|')", "t.js", Ct)));
        // The same getter function object is shared by all instances of the realm's interface.
        Assert.Equal("true", engine.ToDisplayString(engine.Evaluate("String(Object.getOwnPropertyDescriptor(new MouseEvent('a'), 'isTrusted').get === Object.getOwnPropertyDescriptor(new MouseEvent('b'), 'isTrusted').get)", "t.js", Ct)));
    }

    [Fact]
    public void ScriptCannotRedefineAnInheritedUnforgeable()
    {
        ScriptEngine engine = Make();
        Assert.Equal("TypeError", engine.ToDisplayString(engine.Evaluate("try { Object.defineProperty(new MouseEvent('x'), 'isTrusted', { value: 1 }); 'no' } catch (e) { e.constructor.name }", "t.js", Ct)));
    }

    [Fact]
    public void SuchAnObjectReplays()
    {
        ScriptEngine engine = Make();
        string recorded = engine.ToDisplayString(engine.Evaluate("const m = new MouseEvent('x'); Object.getOwnPropertyNames(m).join() + m.isTrusted", "t.js", Ct));
        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Trace = false, Configure = Define }, Ct);
        Assert.Null(r.Divergence);
        Assert.Equal(recorded, engine.ToDisplayString(r.Value));
        Assert.Equal("isTrusted,view,buttonfalse", recorded);
    }
}
