namespace RecursiveAI.OneEcma.Tests;

/// <summary>Platform attributes whose functions are made when something first needs them.</summary>
public class LazyAttributeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] Names = ["a", "b", "c"];

    private sealed class Box
    {
        internal readonly Dictionary<string, JsValue> Values = [];
    }

    /// <summary>What the host's factory was asked for, and what it does when asked.</summary>
    private sealed class Host
    {
        internal readonly List<string> Made = [];
        internal bool Fail;

        internal (JsPlatformGetter, JsPlatformSetter?) Make(int i)
        {
            if (Fail)
            {
                Fail = false;
                throw new InvalidOperationException("not yet");
            }

            string name = Names[i];
            Made.Add(name);
            return (Get(name), name == "c" ? null : Set(name));
        }

        internal static JsPlatformGetter Get(string name) => o => ((Box)o.Target).Values.GetValueOrDefault(name, JsValue.FromString(name));

        internal static JsPlatformSetter Set(string name) => (o, v) => ((Box)o.Target).Values[name] = v;
    }

    /// <summary>Interface Thing with attributes a, b and the read-only c, defined as a list or one by one; things x and y and prototype p.</summary>
    private static (ScriptEngine Engine, Host Host) Things(
        bool list, bool compiled = false, JsExtendedAttributes flags = JsExtendedAttributes.None)
    {
        var host = new Host();
        var engine = new ScriptEngine(new ScriptEngineOptions
        {
            CompileHotCode = compiled,
            CompileThreshold = compiled ? 1 : 0,
            Configure = e => Define(e.MainRealm, host, list, flags),
        });
        return (engine, host);
    }

    private static void Define(JsRealm r, Host host, bool list, JsExtendedAttributes flags)
    {
        JsInterface thing = r.DefineInterface(new JsInterfaceDefinition("Thing", new JsBrand("Thing")));
        if (list)
        {
            thing.Attributes(Names, host.Make, flags);
        }
        else
        {
            foreach (string n in Names)
            {
                thing.Attribute(n, Host.Get(n), n == "c" ? null : Host.Set(n), flags);
            }
        }

        r.DefineData(r.Global, "x", JsValue.FromObject(thing.NewObject(new Box())));
        r.DefineData(r.Global, "y", JsValue.FromObject(thing.NewObject(new Box())));
        r.DefineData(r.Global, "p", JsValue.FromObject(thing.Prototype));
    }

    private static string Run(ScriptEngine engine, string script) => engine.ToDisplayString(engine.Evaluate(script, "t.js", Ct));

    [Theory]
    [InlineData("'a' in x && 'b' in p && Object.hasOwn(p, 'c') && p.propertyIsEnumerable('a')", "true")]
    [InlineData("Reflect.ownKeys(p).map(String).join()", "constructor,a,b,c,Symbol(Symbol.toStringTag)")]
    [InlineData("const k = []; for (const n in x) k.push(n); k.join()", "a,b,c")]
    [InlineData("delete p.a && !('a' in x)", "true")]
    [InlineData("Object.defineProperty(p, 'a', { value: 1 }); x.a", "1")]
    [InlineData("Object.defineProperty(p, 'a', { get: () => 2, set: undefined }); x.a", "2")]
    [InlineData("Object.defineProperty(p, 'a', { enumerable: false }); Object.keys(p).join()", "b,c")]
    [InlineData("Object.freeze(p); Object.isFrozen(p) + ',' + delete p.a", "true,false")]
    public void WhatNeedsNoFunctionMakesNone(string script, string expected)
    {
        foreach (bool list in new[] { false, true })
        {
            (ScriptEngine engine, Host host) = Things(list);
            Assert.Equal(expected, Run(engine, script));
            Assert.Empty(host.Made);
        }
    }

    [Theory]
    [InlineData("x.a + x.b + x.c + y.a", "abca")]
    [InlineData("x.a = 1; x.b = 2; x.c = 3; x.a + x.b + x.c", "3c")]
    [InlineData("'use strict'; try { x.c = 1 } catch (e) { e.message }", "Cannot set property c of #<Thing> which has only a getter")]
    [InlineData("function f(o) { o.a = o.a + '!'; return o.a; } f(x); f(x); f(y)", "a!")]
    [InlineData("function f(o) { return o.b; } var s = ''; for (var i = 0; i < 5; i++) s += f(x) + f(y); s.length", "10")]
    [InlineData("const d = Object.getOwnPropertyDescriptor(p, 'a'); [d.get.name, d.set.name, d.get.length, d.set.length, d.enumerable, d.configurable].join()", "get a,set a,0,1,true,true")]
    [InlineData("const d = Object.getOwnPropertyDescriptor(p, 'c'); [d.get.name, d.set].join()", "get c,")]
    [InlineData("const g = () => Object.getOwnPropertyDescriptor(p, 'b'); x.b; g().get === g().get && g().set === g().set", "true")]
    [InlineData("p.__lookupGetter__('a').name + ',' + p.__lookupSetter__('b').name", "get a,set b")]
    [InlineData("String(Object.getOwnPropertyDescriptor(p, 'a').get)", "function get a() { [native code] }")]
    [InlineData("Object.getPrototypeOf(Object.getOwnPropertyDescriptor(p, 'a').get) === Function.prototype", "true")]
    [InlineData("try { p.a } catch (e) { e.message }", "Illegal invocation")]
    [InlineData("try { p.a = 1 } catch (e) { e.message }", "Illegal invocation")]
    [InlineData("Object.defineProperty(p, 'a', { get: () => 'g' }); x.a = 'w'; x.a + ',' + typeof Object.getOwnPropertyDescriptor(p, 'a').set", "g,function")]
    [InlineData("Object.defineProperty(p, 'a', { set: undefined }); x.a", "a")]
    [InlineData("p.__defineGetter__('a', () => 'g'); typeof Object.getOwnPropertyDescriptor(p, 'a').set", "function")]
    [InlineData("Object.freeze(p); const g = Object.getOwnPropertyDescriptor(p, 'a').get; [x.a, Reflect.defineProperty(p, 'a', { get: g }), Reflect.defineProperty(p, 'a', { get: () => 1 })].join()", "a,true,false")]
    [InlineData("Object.freeze(p); try { new Proxy(p, { get: () => undefined }).a } catch (e) { e.name }", "undefined")]
    public void BothWaysGiveTheSame(string script, string expected)
    {
        foreach (bool list in new[] { false, true })
        {
            foreach (bool compiled in new[] { false, true })
            {
                Assert.Equal(expected, Run(Things(list, compiled).Engine, script));
            }
        }
    }

    // The trap answers once: a second call would give nothing.
    [Theory]
    [InlineData("get", "{ get a() {} }", "get a")]
    [InlineData("set", "{ set a(v) {} }", "set a")]
    public void LookingUpAnAccessorThroughAProxyCallsItsTrapOnce(string which, string target, string expected)
    {
        string method = which == "get" ? "__lookupGetter__" : "__lookupSetter__";
        string trap = "var n = 0; const trap = { getOwnPropertyDescriptor: (t, k) => n++ ? undefined : Reflect.getOwnPropertyDescriptor(t, k) };";
        foreach (string holder in new[] { "new Proxy(" + target + ", trap)", "Object.create(new Proxy(" + target + ", trap))" })
        {
            Assert.Equal(expected + ",1", Run(Things(false).Engine, trap + "const f = " + holder + "." + method + "('a'); f.name + ',' + n"));
        }

        // An attribute that is not made yet, behind a proxy further up the chain.
        foreach (bool list in new[] { false, true })
        {
            Assert.Equal(which + " a,1", Run(Things(list).Engine, trap + "const f = Object.create(new Proxy(p, trap))." + method + "('a'); f.name + ',' + n"));
        }
    }

    [Fact]
    public void TheFactoryRunsOncePerNameAndOnlyForThoseUsed()
    {
        (ScriptEngine engine, Host host) = Things(true);
        Assert.Equal("aab", Run(engine, "x.a; y.a; x.a = 'a'; Object.getOwnPropertyDescriptor(p, 'a'); x.b = 'b'; x.a + y.a + x.b"));
        Assert.Equal(["a", "b"], host.Made);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnforgeableAttributesShareTheirFunctionsBetweenInstances(bool list)
    {
        const string Script = """
            const own = o => Object.getOwnPropertyDescriptor(o, 'a');
            const before = Object.keys(y).join() + ('b' in y);
            x.b = 'w';
            [before, own(x).get === own(y).get, own(x).set === own(y).set, own(x).configurable, x.b, y.b, delete x.a].join()
            """;
        (ScriptEngine engine, Host host) = Things(list, flags: JsExtendedAttributes.Unforgeable);
        Assert.Equal("a,b,ctrue,true,true,false,w,b,false", Run(engine, Script));
        Assert.Equal(list ? ["b", "a"] : [], host.Made);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AttributesOfAGlobalInterface(bool list)
    {
        var host = new Host();
        var engine = new ScriptEngine(new ScriptEngineOptions
        {
            CreateGlobal = r =>
            {
                JsInterface window = r.DefineInterface(new JsInterfaceDefinition("Window", new JsBrand("Window")) { IsGlobal = true });
                if (list)
                {
                    window.Attributes(Names, host.Make);
                }
                else
                {
                    foreach (string n in Names)
                    {
                        window.Attribute(n, Host.Get(n), Host.Set(n));
                    }
                }

                return window.NewObject(new Box());
            },
        });
        Assert.Equal("true", Run(engine, "'a' in globalThis && Object.keys(globalThis).includes('b')"));
        Assert.Empty(host.Made);
        Assert.Equal("a,1,1,2,2", Run(engine, "function f() { return a; } var s = [f()]; a = 1; s.push(f(), globalThis.a); s.push((globalThis.a = 2, a), f()); s.join()"));
    }

    [Fact]
    public void AFactoryThatThrowsLeavesNothingBehind()
    {
        (ScriptEngine engine, Host host) = Things(true);
        host.Fail = true;
        Assert.Equal("System.InvalidOperationException", Run(engine, "try { x.a } catch (e) { e.dotnetType }"));
        Assert.Equal("a", Run(engine, "x.a"));
        host.Fail = true;
        Assert.Equal("System.InvalidOperationException", Run(engine, "try { x.b = 1 } catch (e) { e.dotnetType }"));
        Assert.Equal("1", Run(engine, "x.b = 1; x.b"));
    }

    [Fact]
    public void AtTheStackEndTheFunctionsAreMadeWholeOrNotAtAll()
    {
        (ScriptEngine engine, Host host) = Things(true);
        const string Script = """
            let got;
            function down() { try { down(); } catch (e) { try { got ??= x.a; } catch (f) { throw f; } } }
            down();
            got + x.a + typeof Object.getOwnPropertyDescriptor(p, 'a').set
            """;
        Assert.Equal("aafunction", Run(engine, Script));
        Assert.Equal(["a"], host.Made);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MakingIsNotBilled(bool list)
    {
        // The definitions are billed, so what is left for the script does not depend on how many functions it causes to be made.
        const string Script = "var n = 0; try { for (;;) { new Array(100).fill(0); n++; } } finally { globalThis.n = n; }";
        const string Touch = "for (const k in p) Object.getOwnPropertyDescriptor(p, k); ";
        static int Count(bool list, string script)
        {
            var host = new Host();
            var engine = new ScriptEngine(new ScriptEngineOptions
            {
                Limits = new EngineLimits { MaxAllocatedBytes = 1 << 20, Fuel = 5_000_000 },
                Configure = e => Define(e.MainRealm, host, list, JsExtendedAttributes.None),
            });
            Assert.Throws<JsLimitException>(() => engine.Evaluate(script, "t.js", Ct));
            return (int)engine.Global.Get("n").AsNumber;
        }

        Assert.InRange(Count(list, Touch + Script), Count(list, Script) - 2, Count(list, Script));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARunThatMakesFunctionsReplays(bool list)
    {
        var host = new Host();
        void Configure(ScriptEngine e) => Define(e.MainRealm, host, list, JsExtendedAttributes.None);
        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = Configure });
        const string Script = "x.a = 5; var o = Object.getOwnPropertyDescriptor(p, 'b'); [x.a, x.b, o.get.call(y)].join()";
        string recorded = Run(engine, Script);
        Assert.Equal("5,b,b", recorded);
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);
        ReplayResult replay = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Configure = Configure }, Ct);
        Assert.Null(replay.Divergence);
        Assert.Null(replay.Exception);
        Assert.Equal(recorded, replay.Engine.ToDisplayString(replay.Value));
    }

    [Fact]
    public void ALegacyFactoryFunctionCanLeaveTheGlobalToTheHost()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions
        {
            Configure = e =>
            {
                JsRealm r = e.MainRealm;
                JsInterface image = r.DefineInterface(new JsInterfaceDefinition("HTMLImageElement", new JsBrand("HTMLImageElement")));
                r.DefineDeferredData(r.Global, "Image", JsAttributes.Writable | JsAttributes.Configurable, _ => JsValue.FromObject(
                    image.LegacyFactoryFunction("Image", 0, (_, nt) => JsValue.FromObject(image.NewObject(new object(), nt)), exposeOnGlobal: false)));
            },
        });
        Assert.Equal("true", Run(engine, "new Image() instanceof HTMLImageElement && Image === Image && !Object.keys(globalThis).includes('Image')"));
    }
}
