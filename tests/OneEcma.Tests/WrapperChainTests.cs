using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Script can lead from one wrapper, through the host's own references, to the next host object. Collecting such a chain must stay cheap,
/// wrappers must stay the same objects while their host objects live, and objects the host drops must still be freed.
/// </summary>
// A full collection is process-wide: another test's chain would be timed with this one's.
[Collection(nameof(ManagedMemorySensitive))]
public sealed class WrapperChainTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // An element the host hands out, and a list object that refers back to it: the host's reference that script cannot see.
    private sealed class Element
    {
        public List? Classes;
    }

    private sealed class List(Element owner)
    {
        public Element Owner { get; } = owner;
    }

    private static ScriptEngine Bounded(bool on = true)
        => new(new ScriptEngineOptions { Limits = new EngineLimits { BoundWrapperChains = on } });

    private static ScriptEngine Page(Element first, List<WeakReference>? made = null, bool bounded = true)
    {
        var engine = Bounded(bounded);
        JsRealm r = engine.MainRealm;
        JsInterface element = r.DefineInterface(new JsInterfaceDefinition("Element", new JsBrand("Element")));
        JsInterface list = r.DefineInterface(new JsInterfaceDefinition("List", new JsBrand("List")));
        JsValue Wrap(Element e) => JsValue.FromObject(r.GetWrapper(e, () => element.NewObject(e)));
        element.Attribute("list", self =>
        {
            var e = (Element)self.Target;
            List l = e.Classes ??= new List(e);
            return JsValue.FromObject(r.GetWrapper(l, () => list.NewObject(l)));
        }, null);
        engine.DefineGlobalFunction("create", 0, (_, _) =>
        {
            var e = new Element();
            made?.Add(new WeakReference(e));
            return Wrap(e);
        });
        engine.DefineGlobalFunction("first", 0, (_, _) => Wrap(first));
        return engine;
    }

    // Each element is reached only through what script put on the one before it.
    [Theory]
    [InlineData("cur.next = e.list")]
    [InlineData("cur[Symbol()] = [e.list]")]
    [InlineData("Object.setPrototypeOf(cur, { next: e.list })")]
    [InlineData("new Stamp(cur, e.list)")]
    [InlineData("map.set(cur, e.list)")]
    [InlineData("var s = Symbol(); cur.key = s; map.set(s, e.list)")]
    [InlineData("var l = e.list; cur.get = () => l")]
    [InlineData("var o = Object.create(cur); o.x = 1; cur[Symbol()] = 0; map.set(cur, e.list)")]
    public void ALongChainThroughTheHostCollectsQuickly(string link)
    {
        var first = new Element();
        ScriptEngine engine = Page(first);
        engine.Evaluate(
            $$"""
            class Return { constructor(o) { return o; } }
            class Stamp extends Return { #next; constructor(o, v) { super(o); this.#next = v; } }
            var map = new WeakMap();
            (function () {
              for (let i = 0, cur = first(); i < 12000; i++) { const e = create(); {{link}}; cur = e; }
            })();
            """,
            "page.js",
            Ct);
        GC.Collect();

        var watch = Stopwatch.StartNew();
        GC.Collect();

        // Quadratic collection takes over half a minute at this length.
        Assert.True(watch.Elapsed.TotalSeconds < 8, "a full collection took " + watch.Elapsed);
        GC.KeepAlive(first);
        GC.KeepAlive(engine);
    }

    // Host objects made without an interface definition or an exported class.
    [Fact]
    public void ALongChainOfPlainHostObjectsCollectsQuickly()
    {
        var first = new Element();
        ScriptEngine engine = Bounded();
        JsRealm r = engine.MainRealm;
        JsObject prototype = r.NewObject();
        JsValue Wrap(object target) => JsValue.FromObject(r.TryGetWrapper(target, out JsHostObject? known) ? known : r.NewHostObject(target, prototype));
        r.DefineAccessor(prototype, "list", r.NewFunction("list", 0, (self, _) =>
        {
            var e = (Element)((JsHostObject)self.AsObject!).Target;
            return Wrap(e.Classes ??= new List(e));
        }), null);
        engine.DefineGlobalFunction("create", 0, (_, _) => Wrap(new Element()));
        engine.DefineGlobalFunction("first", 0, (_, _) => Wrap(first));
        engine.Evaluate("(function () { for (let i = 0, cur = first(); i < 12000; i++) { const e = create(); cur.next = e.list; cur = e; } })()", "page.js", Ct);
        GC.Collect();

        var watch = Stopwatch.StartNew();
        GC.Collect();

        Assert.True(watch.Elapsed.TotalSeconds < 8, "a full collection took " + watch.Elapsed);
        GC.KeepAlive(first);
        GC.KeepAlive(engine);
    }

    // Without the setting nothing is held: a dropped group goes at once, however its wrappers lead to each other.
    [Fact]
    public void WithoutTheSettingDroppedGroupsAreFreedAtOnce()
    {
        var made = new List<WeakReference>();
        ScriptEngine engine = Page(new Element(), made, bounded: false);
        Touch(engine, "(function () { for (let i = 0, last; i < 2000; i++) { const e = create(); e.data = {}; if (i) { e.previous = last; last.following = e; } last = e; } })()");
        for (int i = 0; i < 3 && Alive(made) > 0; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.Equal(0, Alive(made));
        GC.KeepAlive(engine);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheSettingDoesNotChangeARecordingOrItsReplay(bool on)
    {
        var target = new Element();
        Action<ScriptEngine> configure = engine =>
        {
            JsRealm r = engine.MainRealm;
            JsInterface element = r.DefineInterface(new JsInterfaceDefinition("Element", new JsBrand("Element")));
            engine.DefineGlobalFunction("wrap", 0, (_, _) => JsValue.FromObject(r.GetWrapper(target, () => element.NewObject(target))));
        };
        var live = new ScriptEngine(new ScriptEngineOptions { Configure = configure, Limits = new EngineLimits { BoundWrapperChains = on } });
        JsValue value = live.Evaluate("var a = wrap(); a.x = 1; [a === wrap(), wrap().x].join()", "page.js", Ct);

        ReplayResult replayed = ScriptEngine.Replay(
            live.RecordLog, new ReplayOptions { Configure = configure, Limits = new EngineLimits { BoundWrapperChains = !on } }, Ct);

        Assert.Null(replayed.Divergence);
        Assert.Equal("true,1", value.ToString());
        Assert.Equal(value.ToString(), replayed.Value.ToString());
    }

    [Fact]
    public void WrappersStayTheSameObjectsThroughManyCollections()
    {
        var first = new Element();
        ScriptEngine engine = Page(first);
        var hosts = new List<WeakReference>();
        engine.Evaluate("var all = []; for (let i = 0; i < 500; i++) { const e = create(); e.n = i; all.push(e); }", "page.js", Ct);
        for (int i = 0; i < 8; i++)
        {
            GC.Collect();

            // Any new wrapper lets the engine draw again.
            engine.Evaluate("create()", "page.js", Ct);
        }

        Assert.Equal("true", engine.Evaluate(
            "var ok = all.every((e, i) => e.n === i && e.list === e.list); String(ok)", "page.js", Ct).ToString());
        JsRealm r = engine.MainRealm;
        for (int i = 0; i < 500; i += 37)
        {
            var wrapper = (JsHostObject)engine.Evaluate("all[" + i + "]", "page.js", Ct).AsObject!;
            Assert.True(r.TryGetWrapper(wrapper.Target, out JsHostObject? known));
            Assert.Same(wrapper, known);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Touch(ScriptEngine engine, string script) => engine.Evaluate(script, "page.js", Ct);

    private static int Alive(List<WeakReference> made) => made.Count(m => m.IsAlive);

    [Theory]
    [InlineData("e.data = { n: 1 }", 0)]
    [InlineData("map.set(e, {})", 0)]
    [InlineData("", 0)]
    // Neighbours that lead to each other are collected by the run that is always weak.
    [InlineData("if (i % 8) { e.previous = last; last.following = e; } last = e", 0)]
    public void ObjectsTheHostDropsAreFreed(string change, int left)
    {
        var made = new List<WeakReference>();
        ScriptEngine engine = Page(new Element(), made);
        Touch(engine, "var map = new WeakMap(); (function () { for (let i = 0, last; i < 2000; i++) { const e = create(); " + change + "; } })()");

        for (int i = 0; i < 80 && Alive(made) > left; i++)
        {
            GC.Collect();
            Touch(engine, "create().x = 1");
            made.RemoveAt(made.Count - 1);
        }

        Assert.InRange(Alive(made), 0, left);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<WeakReference> WrapSharedAndDrop(Element shared)
    {
        var engine = Bounded();
        JsRealm r = engine.MainRealm;
        JsHostObject Make(Element e) => r.NewHostObject(e, r.NewObject());
        var others = new List<Element>();
        r.DefineData(engine.Global, "shared", JsValue.FromObject(Make(shared)));
        for (int i = 0; i < 300; i++)
        {
            var e = new Element();
            others.Add(e);
            r.Set(Make(e), "x", JsValue.FromNumber(i));
        }

        engine.Evaluate("shared.x = 1; Object.setPrototypeOf(shared, null)", "page.js", Ct);
        return [new WeakReference(engine), new WeakReference(engine.Global)];
    }

    // Without a prototype a wrapper made by NewHostObject leads nowhere; what the engine keeps on it must not either.
    [Fact]
    public void AWrapperWithoutAPrototypeDoesNotKeepADroppedEngine()
    {
        var shared = new Element();
        List<WeakReference> made = WrapSharedAndDrop(shared);
        for (int i = 0; i < 5 && Alive(made) > 0; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.Equal(0, Alive(made));
        GC.KeepAlive(shared);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<WeakReference> UseReleaseAndDrop(bool realmOnly, List<Element> kept)
    {
        var engine = Bounded();
        JsRealm r = realmOnly ? engine.CreateRealm() : engine.MainRealm;
        JsInterface element = r.DefineInterface(new JsInterfaceDefinition("Element", new JsBrand("Element")));
        var made = new List<WeakReference>();
        for (int i = 0; i < 500; i++)
        {
            var e = new Element();
            kept.Add(e);
            r.Set(element.NewObject(e), "x", JsValue.FromNumber(i));
        }

        made.Add(new WeakReference(r.Global));
        if (realmOnly)
        {
            engine.ReleaseRealm(r);
        }
        else
        {
            engine.ReleaseWrappers();
        }

        return made;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AReleaseLetsGoOfTheWrappersHeld(bool realmOnly)
    {
        var kept = new List<Element>();
        List<WeakReference> made = UseReleaseAndDrop(realmOnly, kept);
        for (int i = 0; i < 5 && Alive(made) > 0; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.Equal(0, Alive(made));
        GC.KeepAlive(kept);
    }
}
