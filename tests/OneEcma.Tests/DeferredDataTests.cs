namespace RecursiveAI.OneEcma.Tests;

/// <summary>Data properties whose values the host makes when script first needs them.</summary>
public class DeferredDataTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ScriptEngine Engine(Action<ScriptEngine> configure, bool compiled, EngineLimits? limits = null)
        => new(new ScriptEngineOptions { Configure = configure, CompileHotCode = compiled, CompileThreshold = compiled ? 1 : 0, Limits = limits ?? new EngineLimits() });

    private static string Run(ScriptEngine engine, string script) => engine.ToDisplayString(engine.Evaluate(script, "t.js", Ct));

    private sealed class Counter
    {
        internal int Calls;

        internal Func<JsRealm, JsValue> Value(string value) => _ =>
        {
            Calls++;
            return JsValue.FromString(value);
        };
    }

    private static (ScriptEngine Engine, Counter Made) Three(bool compiled, JsAttributes attributes = JsAttributes.All)
    {
        var made = new Counter();
        ScriptEngine engine = Engine(e =>
        {
            JsRealm r = e.MainRealm;
            JsObject box = r.NewObject();
            r.DefineData(box, "first", JsValue.FromNumber(1));
            r.DefineDeferredData(box, "lazy", attributes, made.Value("L"));
            r.DefineData(box, "last", JsValue.FromNumber(3));
            r.DefineData(e.Global, "box", JsValue.FromObject(box));
            r.DefineDeferredData(e.Global, "Lazy", attributes, made.Value("G"));
        }, compiled);
        return (engine, made);
    }

    [Theory]
    [InlineData("'lazy' in box && 'Lazy' in globalThis", "true")]
    [InlineData("box.hasOwnProperty('lazy') && Object.hasOwn(globalThis, 'Lazy') && box.propertyIsEnumerable('lazy')", "true")]
    [InlineData("Object.keys(box).join() + ';' + Reflect.ownKeys(box).join() + ';' + Object.getOwnPropertyNames(globalThis).includes('Lazy')", "first,lazy,last;first,lazy,last;true")]
    [InlineData("const k = []; for (const n in box) k.push(n); k.join()", "first,lazy,last")]
    [InlineData("Object.defineProperty(box, 'lazy', { enumerable: false }); Object.keys(box) + ';' + ('lazy' in box)", "first,last;true")]
    [InlineData("Object.defineProperty(box, 'lazy', { writable: false }); Object.freeze(box); Object.isFrozen(box) && Object.isSealed(box)", "true")]
    [InlineData("Object.seal(box); Object.isFrozen(box) + ',' + Object.isSealed(box) + ',' + delete box.lazy", "false,true,false")]
    [InlineData("new Proxy(box, {}).hasOwnProperty === Object.prototype.hasOwnProperty && 'lazy' in new Proxy(box, {})", "true")]
    [InlineData("var Lazy; typeof box", "object")]
    [InlineData("const p = new Proxy(box, { has: () => false, set: () => true, deleteProperty: () => true, defineProperty: () => true }); ['lazy' in p, Reflect.set(p, 'lazy', 1), delete p.lazy, Reflect.defineProperty(p, 'lazy', { value: 1 })].join()", "false,true,true,true")]
    [InlineData("'use strict'; box.lazy = 'w'; Lazy = 'x'; box.lazy + Lazy", "wx")]
    [InlineData("box.lazy = 'w'; globalThis.Lazy = 'x'; box.lazy + Lazy", "wx")]
    [InlineData("function set(o, v) { o.lazy = v; } set({ lazy: 0 }, 1); set({ lazy: 0 }, 2); set(box, 'w'); box.lazy", "w")]
    [InlineData("delete box.lazy; delete globalThis.Lazy; box.lazy + ',' + typeof Lazy", "undefined,undefined")]
    [InlineData("function Lazy() {} typeof Lazy", "function")]
    [InlineData("Object.defineProperty(box, 'lazy', { value: 'd' }); box.lazy", "d")]
    [InlineData("Object.defineProperty(box, 'lazy', { get: () => 'g' }); box.lazy", "g")]
    public void WhatNeverLooksAtTheValueDoesNotMakeIt(string script, string expected)
    {
        foreach (bool compiled in new[] { false, true })
        {
            (ScriptEngine engine, Counter made) = Three(compiled);
            Assert.Equal(expected, Run(engine, script));
            Assert.Equal(0, made.Calls);
        }
    }

    [Theory]
    [InlineData("Object.keys({ ...box }).join()", "first,last")]
    [InlineData("Object.keys(Object.assign({}, box)).join()", "first,last")]
    [InlineData("const { first, ...rest } = box; Object.keys(rest).join()", "last")]
    [InlineData("JSON.stringify(box)", "{\"first\":1,\"last\":3}")]
    [InlineData("JSON.stringify(structuredCopy(box))", "{\"first\":1,\"last\":3}")]
    public void CopyingEnumerablePropertiesLeavesTheOthersUnmade(string script, string expected)
    {
        (ScriptEngine engine, Counter made) = Three(false, JsAttributes.Writable | JsAttributes.Configurable);
        engine.DefineGlobalFunction("structuredCopy", 1, (_, a) => engine.Deserialize(engine.Serialize(a[0])));
        Assert.Equal(expected, Run(engine, script));
        Assert.Equal(0, made.Calls);
    }

    // The log numbers what a host function receives, and the objects in it; that is not a read.
    [Fact]
    public void PassingAnObjectToAHostFunctionMakesNothing()
    {
        (ScriptEngine engine, Counter made) = Three(false);
        engine.DefineGlobalFunction("host", 1, (_, _) => default);
        Run(engine, "host(box); host(globalThis); 1");
        Assert.Equal(0, made.Calls);
    }

    [Theory]
    [InlineData("box.lazy", "L")]
    [InlineData("Lazy", "G")]
    [InlineData("typeof Lazy", "string")]
    [InlineData("globalThis.Lazy", "G")]
    [InlineData("Object.create(box).lazy", "L")]
    [InlineData("Object.create(Object.create(box)).lazy", "L")]
    [InlineData("function read(o) { return o.lazy; } read({ lazy: 1 }); read({ lazy: 2 }); read(box) + read(box)", "LL")]
    [InlineData("function read(o) { return o.lazy; } const c = Object.create(box); read(c) + read(c) + read(box) + read(c)", "LLLL")]
    [InlineData("function f() { return Lazy; } let s = ''; for (let i = 0; i < 4; i++) s += f(); s", "GGGG")]
    [InlineData("const d = Object.getOwnPropertyDescriptor(box, 'lazy'); [d.value, d.writable, d.enumerable, d.configurable, 'get' in d].join()", "L,true,true,true,false")]
    [InlineData("const { first, lazy } = box; lazy + box.lazy", "LL")]
    [InlineData("JSON.stringify(box)", "{\"first\":1,\"lazy\":\"L\",\"last\":3}")]
    [InlineData("Object.values(box).join()", "1,L,3")]
    [InlineData("Object.freeze(box); box.lazy + Object.isFrozen(box)", "Ltrue")]
    [InlineData("Object.freeze(box); Object.defineProperty(box, 'lazy', { value: 'L' }); box.lazy", "L")]
    public void TheFirstReadMakesTheValueOnce(string script, string expected)
    {
        foreach (bool compiled in new[] { false, true })
        {
            (ScriptEngine engine, Counter made) = Three(compiled);
            Assert.Equal(expected, Run(engine, script));
            Assert.Equal(1, made.Calls);
        }
    }

    [Theory]
    [InlineData("new Lasy()", "Lazy")]
    [InlineData("Lasy.x", "Lazy")]
    [InlineData("Lasy()", "Lazy")]
    [InlineData("box.lzay.x", "box.lazy")]
    [InlineData("box.lazzy()", "box.lazy")]
    [InlineData("globalThis.Lasy.x", "globalThis.Lazy")]
    public void DidYouMeanNamesAValueThatIsNotMade(string script, string expected)
    {
        (ScriptEngine engine, Counter made) = Three(false);
        var e = Assert.Throws<JsException>(() => Run(engine, script));
        Assert.Contains("did you mean `" + expected + "`?", Diagnostics.DiagnosticRenderer.Render(e.Report!), StringComparison.Ordinal);
        Assert.Equal(0, made.Calls);
    }

    [Fact]
    public void TryGetDataDoesNotRunTheDelegate()
    {
        (ScriptEngine engine, Counter made) = Three(false);
        Assert.False(engine.MainRealm.TryGetData(engine.Global, "Lazy", out _));
        Assert.Equal(0, made.Calls);
    }

    [Fact]
    public void AttributesAreKeptAndCheckedAsForData()
    {
        (ScriptEngine engine, Counter made) = Three(false, JsAttributes.None);
        Assert.Equal("true|TypeError|false|false", Run(engine,
            "const t = (f) => { try { f(); return 'ok'; } catch (e) { return e.name; } };"
            + "['lazy' in box, t(() => { 'use strict'; box.lazy = 1; }), delete box.lazy, Reflect.defineProperty(box, 'lazy', { writable: true })].join('|')"));
        Assert.Equal(0, made.Calls);
        Assert.Equal("false|true", Run(engine, "[Reflect.defineProperty(box, 'lazy', { value: 'other' }), Reflect.defineProperty(box, 'lazy', { value: 'L' })].join('|')"));
        Assert.Equal(1, made.Calls);
    }

    [Fact]
    public void ReadingTheValueFromItsOwnDelegateIsATypeError()
    {
        ScriptEngine engine = Engine(e => e.MainRealm.DefineDeferredData(e.Global, "self", JsAttributes.All, r => r.Get(r.Global, "self")), false);
        Assert.Equal("TypeError", Run(engine, "try { self } catch (e) { e.name }"));
        Assert.Equal("TypeError", Run(engine, "try { self } catch (e) { e.name }"));
    }

    [Fact]
    public void AFailedDelegateRunsAgainAtTheNextRead()
    {
        int calls = 0;
        ScriptEngine engine = Engine(e => e.MainRealm.DefineDeferredData(e.Global, "once", JsAttributes.All,
            _ => ++calls == 1 ? throw new InvalidOperationException("not yet") : JsValue.FromNumber(calls)), false);
        Assert.Equal("Error: InvalidOperationException: not yet", Run(engine, "try { once } catch (e) { String(e) }"));
        Assert.Equal("2,2", Run(engine, "[once, once].join()"));
    }

    // ---- interfaces with a parent chain, built as the host API guide shows ------------------------------------

    private sealed class Dom
    {
        private static readonly (string Name, string? Parent)[] All = [("EventTarget", null), ("Node", "EventTarget"), ("Element", "Node")];
        private readonly Dictionary<string, JsBrand> _brands = All.ToDictionary(i => i.Name, i => new JsBrand(i.Name));
        private readonly Dictionary<JsRealm, JsObject> _holders = [];
        internal readonly List<string> Built = [];

        /// <summary>Runs after an interface's members were added; a test fails a build here.</summary>
        internal Action<JsRealm, string>? AfterMembers;

        internal JsBrand Brand(string name) => _brands[name];

        internal void Install(JsRealm realm)
        {
            JsObject holder = realm.NewObject();
            _holders[realm] = holder;
            foreach ((string name, string? parent) in All)
            {
                realm.DefineDeferredData(holder, name, JsAttributes.All, r => Build(r, name, parent));
                realm.DefineDeferredData(realm.GlobalThisValue, name, JsAttributes.Writable | JsAttributes.Configurable, r => r.Get(_holders[r], name));
            }
        }

        internal JsInterface Interface(JsRealm realm, string name)
        {
            if (realm.GetInterface(Brand(name)) is { } built)
            {
                return built;
            }

            realm.Get(_holders[realm], name);
            return realm.GetInterface(Brand(name))!;
        }

        private JsValue Build(JsRealm r, string name, string? parent)
        {
            if (r.GetInterface(Brand(name)) is { } made)
            {
                return JsValue.FromObject(made.Constructor);
            }

            JsInterface iface = r.DefineInterface(new JsInterfaceDefinition(name, Brand(name))
            {
                ExposeOnGlobal = false,
                Parent = parent is null ? null : Interface(r, parent),
            });
            iface.Operation("is" + name, 0, (_, _) => JsValue.True);
            AfterMembers?.Invoke(r, name);
            Built.Add(name);
            return JsValue.FromObject(iface.Constructor);
        }
    }

    private static (ScriptEngine Engine, Dom Dom) Page(bool compiled, EngineLimits? limits = null)
    {
        var dom = new Dom();
        ScriptEngine engine = Engine(e =>
        {
            dom.Built.Clear();
            dom.Install(e.MainRealm);
            e.DefineGlobalFunction("element", 0, (_, _) => JsValue.FromObject(dom.Interface(e.MainRealm, "Element").NewObject(new object())));
        }, compiled, limits);
        return (engine, dom);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnInterfaceBuildsItsParentsAndDotNetReachesOneThatScriptNeverNamed(bool compiled)
    {
        (ScriptEngine engine, Dom dom) = Page(compiled);
        Assert.Equal("Element,EventTarget,Node", Run(engine, "Object.keys(globalThis).concat(Object.getOwnPropertyNames(globalThis)).filter(n => /^(EventTarget|Node|Element)$/.test(n)).sort().join()"));
        Assert.Empty(dom.Built);
        Assert.Equal("function,true", Run(engine, "[typeof Node, Object.getPrototypeOf(Node) === EventTarget].join()"));
        Assert.Equal(["EventTarget", "Node"], dom.Built);
        Assert.Equal("true,true,true", Run(engine, "const e = element(); [e.isElement(), e instanceof Node, Element.prototype === Object.getPrototypeOf(e)].join()"));
        Assert.Equal(["EventTarget", "Node", "Element"], dom.Built);
    }

    [Fact]
    public void DotNetReachesAnInterfaceThatScriptReplaced()
    {
        (ScriptEngine engine, _) = Page(false);
        Assert.Equal("true,1", Run(engine, "globalThis.Element = 1; [element().isElement(), Element].join()"));
    }

    [Fact]
    public void AFailedBuildLeavesNothingBehind()
    {
        (ScriptEngine engine, Dom dom) = Page(false);
        bool fail = true;
        dom.AfterMembers = (_, name) =>
        {
            if (fail && name == "Element")
            {
                throw new InvalidOperationException("broken");
            }
        };
        Assert.Equal("Error", Run(engine, "try { Element } catch (e) { e.name }"));
        foreach (string name in new[] { "EventTarget", "Node", "Element" })
        {
            Assert.Null(engine.MainRealm.GetInterface(dom.Brand(name)));
        }

        fail = false;
        Assert.Equal("true,true", Run(engine, "[element() instanceof Element, Object.getPrototypeOf(Element) === Node].join()"));
    }

    [Fact]
    public void ANamespaceOfAFailedDelegateCanBeDefinedAgain()
    {
        int calls = 0;
        ScriptEngine engine = Engine(e => e.MainRealm.DefineDeferredData(e.Global, "ns", JsAttributes.All, r =>
        {
            JsNamespace ns = r.DefineNamespace("NS", exposeOnGlobal: false);
            return ++calls == 1 ? throw new InvalidOperationException("broken") : JsValue.FromObject(ns.ScriptObject);
        }), false);
        Assert.Equal("Error", Run(engine, "try { ns } catch (e) { e.name }"));
        Assert.Null(engine.MainRealm.GetNamespace("NS"));
        Assert.Equal("[object NS]", Run(engine, "String(ns)"));
    }

    private sealed class Thing;

    private sealed class Holding : IJsWrapperHolder
    {
        private JsWrapperSlot _slot;

        public ref JsWrapperSlot WrapperSlot => ref _slot;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AWrapperRememberedByAFailedDelegateIsForgotten(bool holds)
    {
        object thing = holds ? new Holding() : new Thing();
        var brand = new JsBrand("N");
        int calls = 0;
        ScriptEngine engine = Engine(e =>
        {
            e.MainRealm.DefineDeferredData(e.Global, "N", JsAttributes.All, r =>
                JsValue.FromObject(r.DefineInterface(new JsInterfaceDefinition("N", brand) { ExposeOnGlobal = false }).Constructor));
            e.MainRealm.DefineDeferredData(e.Global, "thing", JsAttributes.All, r =>
            {
                r.Get(r.Global, "N");
                JsHostObject wrapper = r.GetInterface(brand)!.NewObject(thing);
                return ++calls == 1 ? throw new InvalidOperationException("broken") : JsValue.FromObject(wrapper);
            });
        }, false);
        Assert.Equal("Error", Run(engine, "try { thing } catch (e) { e.name }"));
        Assert.False(engine.MainRealm.TryGetWrapper(thing, out _));
        Assert.Equal("true", Run(engine, "String(thing instanceof N)"));
    }

    [Fact]
    public void ALimitInsideABuildLeavesNothingBehind()
    {
        (ScriptEngine engine, Dom dom) = Page(false);
        bool fail = true;
        dom.AfterMembers = (r, name) =>
        {
            if (fail && name == "Node")
            {
                r.Engine.ChargeMemory(1L << 40);
            }
        };
        var e = Assert.Throws<JsLimitException>(() => engine.RunWithBudget(() => { engine.Evaluate("Node", "t.js", Ct); }, freshAllocation: true));
        Assert.Equal(LimitKind.Memory, e.Kind);
        Assert.Null(engine.MainRealm.GetInterface(dom.Brand("Node")));
        Assert.Null(engine.MainRealm.GetInterface(dom.Brand("EventTarget")));
        fail = false;
        Assert.Equal("function", engine.ToDisplayString(engine.RunWithBudget(() => engine.Evaluate("typeof Node", "t.js", Ct), freshAllocation: true)));
    }

    [Fact]
    public void WhatDotNetCausesWhileNoScriptRunsIsNotCounted()
    {
        var limits = new EngineLimits { MaxAllocatedBytes = 1 << 20 };
        ScriptEngine engine = Engine(e => e.MainRealm.DefineDeferredData(e.Global, "big", JsAttributes.All, r =>
        {
            r.Engine.ChargeMemory(2 << 20);
            return JsValue.FromNumber(1);
        }), false, limits);
        Assert.Equal(1, engine.MainRealm.Get(engine.Global, "big").AsNumber);
        Assert.Equal("1", Run(engine, "[big].join()"));

        ScriptEngine second = Engine(e => e.MainRealm.DefineDeferredData(e.Global, "big", JsAttributes.All, r =>
        {
            r.Engine.ChargeMemory(2 << 20);
            return JsValue.FromNumber(1);
        }), false, limits);
        Assert.Equal(LimitKind.Memory, Assert.Throws<JsLimitException>(() => Run(second, "big")).Kind);
    }

    [Fact]
    public void AConstructorInAnotherRealmFindsAnInterfaceThatIsNotBuiltThere()
    {
        var dom = new Dom();
        var engine = new ScriptEngine();
        dom.Install(engine.MainRealm);
        JsRealm other = engine.CreateRealm();
        dom.Install(other);
        JsInterface element = dom.Interface(engine.MainRealm, "Element");
        var newTarget = (JsObject)other.Evaluate("(function () {}).bind()", cancellationToken: Ct).AsObject!;
        dom.Interface(engine.MainRealm.RealmOf(newTarget), "Element");
        Assert.Same(other.GetInterface(dom.Brand("Element"))!.Prototype, element.PrototypeFor(newTarget));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARunReplaysToTheSameReport(bool compiled)
    {
        var dom = new Dom();
        void Configure(ScriptEngine e)
        {
            dom.Install(e.MainRealm);
            e.DefineGlobalFunction("element", 0, (_, _) => JsValue.FromObject(dom.Interface(e.MainRealm, "Element").NewObject(new object())));
            e.DefineGlobalFunction("peek", 0, (_, _) => JsValue.FromString(e.MainRealm.Get(e.Global, "Node").IsObject.ToString()));
            e.MainRealm.DefineDeferredData(e.Global, "roll", JsAttributes.All, r => r.Evaluate("Math.random()"));
        }

        ScriptEngine engine = Engine(Configure, compiled);
        var error = Assert.Throws<JsException>(() => engine.Evaluate("const kind = peek(); const r = roll; const e = element(); e.isElement(); e.nothing.at(r + kind);", "t.js", Ct));
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);
        foreach (bool trace in new[] { false, true })
        {
            ReplayResult replay = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Configure = Configure, Trace = trace }, Ct);
            Assert.Null(replay.Divergence);
            Assert.Equal(error.Report!.Headline, replay.Report!.Headline);
            if (trace)
            {
                Assert.Equal(Diagnostics.DiagnosticRenderer.Render(error.Report), Diagnostics.DiagnosticRenderer.Render(replay.Report));
            }
        }
    }

    // .NET reads through an object the log does not name, between entry calls and inside a host function a replay does not run.
    [Theory]
    [InlineData("buffer", false)]
    [InlineData("buffer", true)]
    [InlineData("random", false)]
    [InlineData("random", true)]
    public void AValueDotNetCausedReplays(string kind, bool inHostFunction)
    {
        JsObject? holder = null;
        var limits = new EngineLimits { MaxAllocatedBytes = 3 << 20 };
        void Configure(ScriptEngine e)
        {
            holder = e.MainRealm.NewObject();
            e.MainRealm.DefineDeferredData(holder, "v", JsAttributes.All, r => r.Evaluate(kind == "buffer" ? "new Uint8Array(2 << 20).length" : "Math.random()"));
            JsObject kept = holder;
            e.DefineGlobalFunction("poke", 0, (_, _) =>
            {
                e.MainRealm.Get(kept, "v");
                return JsValue.FromNumber(1);
            });
        }

        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = Configure, Limits = limits });
        engine.Evaluate("1", "a.js", Ct);
        if (!inHostFunction)
        {
            engine.MainRealm.Get(holder!, "v");
        }

        string script = (inHostFunction ? "poke();" : string.Empty) + "const x = Math.random(); new Uint8Array(1 << 19); missing(x)";
        string? recorded = null;
        try
        {
            engine.Evaluate(script, "b.js", Ct);
        }
        catch (JsException e)
        {
            recorded = Diagnostics.DiagnosticRenderer.Render(e.Report!);
        }
        catch (JsLimitException e)
        {
            recorded = e.Message;
        }

        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);
        Assert.DoesNotContain("explanation unavailable", recorded, StringComparison.Ordinal);
        foreach (bool trace in new[] { false, true })
        {
            ReplayResult replay = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Configure = Configure, Limits = limits, Trace = trace }, Ct);
            Assert.Null(replay.Divergence);
            string replayed = replay.Limit is { } limit ? limit.Message : Diagnostics.DiagnosticRenderer.Render(replay.Report!);
            if (trace)
            {
                Assert.Equal(recorded, replayed);
            }
        }
    }

    [Fact]
    public void ADefinitionThatAReplayWouldMissSaysSo()
    {
        var engine = new ScriptEngine();
        engine.MainRealm.DefineDeferredData(engine.Global, "late", JsAttributes.All, _ => JsValue.True);
        Assert.False(engine.RecordLog.IsReplayable);
        Assert.Equal("true", Run(engine, "String(late)"));
    }

    [Fact]
    public void RealmsMadeByAFactoryAndWindowProxiesHoldDeferredProperties()
    {
        var engine = new ScriptEngine();
        var made = new Counter();
        JsRealm realm = engine.CreateRealm(r =>
        {
            JsObject window = r.DefineInterface(new JsInterfaceDefinition("Window", new JsBrand("Window")) { IsGlobal = true }).NewObject(new object());
            r.DefineDeferredData(window, "Lazy", JsAttributes.All, made.Value("W"));
            return window;
        });
        JsObject proxy = realm.NewWindowProxy(realm.Global);
        realm.SetGlobalThisValue(proxy);
        Assert.Equal("true,true", engine.ToDisplayString(realm.Evaluate("['Lazy' in this, this.hasOwnProperty('Lazy')].join()", cancellationToken: Ct)));
        realm.DefineDeferredData(proxy, "Other", JsAttributes.All, made.Value("O"));
        Assert.Equal(0, made.Calls);
        Assert.Equal("W,O,W", engine.ToDisplayString(realm.Evaluate("[Lazy, this.Other, Object.getOwnPropertyDescriptor(this, 'Lazy').value].join()", cancellationToken: Ct)));
        Assert.Equal(2, made.Calls);
    }
}
