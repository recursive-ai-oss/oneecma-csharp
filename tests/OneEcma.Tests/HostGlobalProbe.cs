namespace RecursiveAI.OneEcma.Tests;

public sealed class HostGlobalProbe
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Try(string name, Func<JsRealm, JsObject> factory, string script = "1+1")
    {
        try
        {
            var engine = new ScriptEngine(new ScriptEngineOptions { CreateGlobal = r => factory(r) });
            return name + ": ok " + engine.ToDisplayString(engine.Evaluate(script, "t.js", Ct));
        }
        catch (Exception e)
        {
            return name + ": " + e.GetType().Name + " " + e.Message.Split('\n')[0];
        }
    }

    [Fact]
    public void Probe()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(Try("newfunction", r => { r.NewFunction("f", 0, (_, _) => default); return r.NewObject(); }));
        sb.AppendLine(Try("newconstructor", r => { r.NewConstructor("C", 0, (_, _) => default, out _); return r.NewObject(); }));
        sb.AppendLine(Try("iface", r =>
        {
            JsInterface i = r.DefineInterface(new JsInterfaceDefinition("EventTarget", new JsBrand("EventTarget")) { Constructor = (_, nt) => default });
            i.Operation("x", 0, (_, _) => default);
            return r.NewObject();
        }, "typeof EventTarget"));
        sb.AppendLine(Try("global", r => { _ = r.Global; return r.NewObject(); }));
        sb.AppendLine(Try("get", r => { r.Get(r.NewObject(), "a"); return r.NewObject(); }));
        sb.AppendLine(Try("evaluate", r => { r.Evaluate("1"); return r.NewObject(); }));
        sb.AppendLine(Try("newerror", r => { r.NewError("TypeError", "x"); return r.NewObject(); }));
        sb.AppendLine(Try("newarray", r => { r.NewArray([]); return r.NewObject(); }));
        sb.AppendLine(Try("map", r => { r.Construct(JsValue.Undefined); return r.NewObject(); }));
        sb.AppendLine(Try("maplike", r =>
        {
            JsInterface i = r.DefineInterface(new JsInterfaceDefinition("M", new JsBrand("M")));
            i.NewBackingMap();
            return r.NewObject();
        }));
        sb.AppendLine(Try("symbol", r => { r.WellKnownSymbol("iterator"); return r.NewObject(); }));
        sb.AppendLine(Try("arraybuffer", r => { r.NewArrayBuffer(4); return r.NewObject(); }));
        sb.AppendLine(Try("typedarray", r => { r.NewTypedArray(JsTypedArrayKind.Uint8Array, 4); return r.NewObject(); }));
        sb.AppendLine(Try("windowproto", r =>
        {
            JsInterface et = r.DefineInterface(new JsInterfaceDefinition("EventTarget", new JsBrand("EventTarget")) { Constructor = (_, nt) => default });
            JsInterface w = r.DefineInterface(new JsInterfaceDefinition("Window", new JsBrand("Window")) { Parent = et, IsGlobal = true });
            return w.NewObject(new object());
        }, "[Object.getPrototypeOf(globalThis) === Window.prototype, Object.getPrototypeOf(Window.prototype) === EventTarget.prototype, Object.getPrototypeOf(EventTarget.prototype) === Object.prototype, typeof Map].join()"));
        Assert.Equal("", sb.ToString());
    }
}
