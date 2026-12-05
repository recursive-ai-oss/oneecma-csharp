namespace RecursiveAI.OneEcma.Tests;

/// <summary>The order a host that implements a Window-like global relies on: factory, then interfaces, then built-ins on demand.</summary>
public sealed class HostGlobalOrderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly JsBrand EventTargetBrand = new("EventTarget");
    private static readonly JsBrand WindowBrand = new("Window", EventTargetBrand);

    /// <summary>The factory returns the Window; the bindings are defined inside it when <paramref name="inFactory"/>, else in WhenReady.</summary>
    private static ScriptEngine Make(bool inFactory, List<string>? order = null)
        => new(new ScriptEngineOptions
        {
            CreateGlobal = r =>
            {
                order?.Add("factory");
                JsInterface window = null!;
                void Bind()
                {
                    order?.Add("bind");
                    JsInterface et = r.DefineInterface(new JsInterfaceDefinition("EventTarget", EventTargetBrand) { Constructor = (_, _) => throw r.NewException("TypeError", "no") });
                    et.Operation("addEventListener", 2, (_, _) => default);
                    window = r.DefineInterface(new JsInterfaceDefinition("Window", WindowBrand) { Parent = et, IsGlobal = true });
                }

                if (inFactory)
                {
                    Bind();
                    return window.NewObject(new object());
                }

                // The interfaces cannot exist before the global does, so the Window is an ordinary object here and the bindings follow.
                JsObject shell = r.NewObject();
                r.WhenReady(Bind);
                return shell;
            },
        });

    private const string Chain = "[Object.getPrototypeOf(globalThis) === Window.prototype, Object.getPrototypeOf(Window.prototype) === EventTarget.prototype, Object.getPrototypeOf(EventTarget.prototype) === Object.prototype, typeof addEventListener].join()";

    [Fact]
    public void InterfacesDefinedInsideTheFactoryGiveTheWindowChainAndLazyBuiltIns()
    {
        var order = new List<string>();
        ScriptEngine engine = Make(true, order);
        Assert.Equal("true,true,true,function", engine.ToDisplayString(engine.Evaluate(Chain, "t.js", Ct)));
        Assert.Equal("function|3", engine.ToDisplayString(engine.Evaluate("typeof Map + '|' + [1, 2, 3].map(x => x).length", "t.js", Ct)));
        Assert.Equal(["factory", "bind"], order);
    }

    [Fact]
    public void BindingsDefinedInWhenReadyRunAfterTheFactoryReturns()
    {
        var order = new List<string>();
        ScriptEngine engine = Make(false, order);
        Assert.Equal(["factory", "bind"], order);
        Assert.Equal("function|function", engine.ToDisplayString(engine.Evaluate("typeof EventTarget + '|' + typeof Window", "t.js", Ct)));
        Assert.Equal("function", engine.ToDisplayString(engine.Evaluate("typeof Map", "t.js", Ct)));
    }

    [Fact]
    public void FunctionsAndConstructorsMadeInsideTheFactoryWork()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions
        {
            CreateGlobal = r =>
            {
                JsObject g = r.NewObject();
                r.DefineData(g, "hello", JsValue.FromObject(r.NewFunction("hello", 0, (_, _) => JsValue.FromString("hi"))));
                JsObject ctor = r.NewConstructor("Thing", 0, (_, nt) => JsValue.FromObject(r.NewObject(JsRealm.PrototypeFor(nt, r.NewObject()))), out _);
                r.DefineData(g, "Thing", JsValue.FromObject(ctor));
                return g;
            },
        });
        Assert.Equal("hi|object", engine.ToDisplayString(engine.Evaluate("hello() + '|' + typeof new Thing()", "t.js", Ct)));
    }

    [Fact]
    public void WhatNeedsTheBuiltInsFailsWithAClearErrorInsideTheFactory()
    {
        foreach (Action<JsRealm> use in new Action<JsRealm>[]
        {
            r => r.Get(r.NewObject(), "a"),
            r => r.Evaluate("1"),
            r => r.NewError("TypeError", "x"),
            r => r.WellKnownSymbol("iterator"),
            r => r.NewArrayBuffer(4),
            r => r.NewTypedArray(JsTypedArrayKind.Uint8Array, 4),
        })
        {
            InvalidOperationException e = Assert.Throws<InvalidOperationException>(() =>
                new ScriptEngine(new ScriptEngineOptions { CreateGlobal = r => { use(r); return r.NewObject(); } }));
            Assert.Contains("WhenReady", e.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TheSameBuiltInsAreUsableFromWhenReady()
    {
        JsObject? made = null;
        var engine = new ScriptEngine(new ScriptEngineOptions
        {
            CreateGlobal = r =>
            {
                JsObject g = r.NewObject();
                r.WhenReady(() => made = r.NewArrayBuffer(4));
                return g;
            },
        });
        Assert.NotNull(made);
        Assert.Equal(4, JsRealm.GetBufferByteLength(made!));
        Assert.NotNull(engine);
    }
}
