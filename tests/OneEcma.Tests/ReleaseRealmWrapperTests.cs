using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>.NET objects and process-wide values that outlive a realm or an engine must not keep it alive.</summary>
public sealed class ReleaseRealmWrapperTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Service;

    private static readonly JsHostType ServiceType = new(typeof(Service), "Service", r => r.NewObject());

    private static bool Collected(params WeakReference[] made)
    {
        for (int i = 0; i < 5 && made.Any(m => m.IsAlive); i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        return made.All(m => !m.IsAlive);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] WrapAndRelease(ScriptEngine engine, object target, object platform)
    {
        JsRealm frame = engine.CreateRealm();
        frame.Install(ServiceType);
        frame.DefineData(frame.Global, "s", frame.Wrap(target));
        frame.Evaluate("s.expando = 1;", "frame.js", Ct);

        // Platform objects of an interface are remembered by another path.
        JsInterface node = frame.DefineInterface(new JsInterfaceDefinition("Node", new JsBrand("Node")));
        frame.DefineData(frame.Global, "n", JsValue.FromObject(node.NewObject(platform)));
        Assert.True(frame.TryGetWrapper(platform, out _));

        engine.ReleaseRealm(frame);
        return [new WeakReference(frame), new WeakReference(frame.Global)];
    }

    [Fact]
    public void AWrappedObjectThatOutlivesAReleasedRealmDoesNotKeepIt()
    {
        var engine = new ScriptEngine();
        var target = new Service();
        var platform = new Service();
        WeakReference[] released = WrapAndRelease(engine, target, platform);

        Assert.True(Collected(released));
        GC.KeepAlive(target);
        GC.KeepAlive(platform);
        GC.KeepAlive(engine);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] UseAndDrop(string script)
    {
        var engine = new ScriptEngine();
        engine.Evaluate(script, "page.js", Ct);
        return [new WeakReference(engine), new WeakReference(engine.Global)];
    }

    [Theory]
    [InlineData("1")]
    [InlineData("var m = new WeakMap(); m.set(Symbol.iterator, {});")]
    [InlineData("var m = new WeakMap(); m.set(Symbol.asyncIterator, m);")]
    public void ADroppedEngineIsCollected(string script) => Assert.True(Collected(UseAndDrop(script)));

    [Fact]
    public void WrappersAlreadyHeldKeepWorkingAfterTheRelease()
    {
        var engine = new ScriptEngine();
        JsRealm frame = engine.CreateRealm();
        frame.Install(ServiceType);
        var target = new Service();
        JsValue held = frame.Wrap(target);
        Assert.Same(held.AsObject, frame.Wrap(target).AsObject);
        frame.DefineData(frame.Global, "s", held);
        frame.Evaluate("s.expando = 1;", "frame.js", Ct);

        engine.ReleaseRealm(frame);

        Assert.Equal(1, frame.Get(held.AsObject!, "expando").AsNumber);
        JsValue next = frame.Wrap(target);
        Assert.NotSame(held.AsObject, next.AsObject);
        Assert.NotSame(next.AsObject, frame.Wrap(target).AsObject);
        JsHostObject made = frame.NewHostObject(target, frame.NewObject());
        Assert.NotSame(made, frame.Wrap(target).AsObject);
        Assert.False(frame.TryGetWrapper(target, out _));
        int created = 0;
        JsHostObject Create()
        {
            created++;
            return frame.NewHostObject(target, frame.NewObject());
        }

        Assert.NotSame(frame.GetWrapper(target, Create), frame.GetWrapper(target, Create));
        Assert.Equal(2, created);
    }

    [Fact]
    public void AReplayForgetsTheSameWrappersAsTheRecording()
    {
        var target = new Service();
        Action<ScriptEngine> configure = engine =>
        {
            JsRealm frame = engine.CreateRealm();
            frame.Install(ServiceType);
            engine.DefineGlobalFunction("wrap", 0, (_, _) => frame.Wrap(target));
            engine.DefineGlobalFunction("release", 0, (_, _) =>
            {
                engine.ReleaseRealm(frame);
                return JsValue.Undefined;
            });
        };
        var live = new ScriptEngine(new ScriptEngineOptions { Configure = configure });
        JsValue value = live.Evaluate("var a = wrap(), b = wrap(); release(); var c = wrap(), d = wrap(); [a === b, b === c, c === d].join()", "page.js", Ct);
        Assert.Equal("true,false,false", value.ToString());

        ReplayResult replayed = ScriptEngine.Replay(live.RecordLog, new ReplayOptions { Configure = configure }, Ct);

        Assert.Null(replayed.Divergence);
        Assert.Equal(value.ToString(), replayed.Value.ToString());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] WrapFailAndDrop(Service target)
    {
        var made = new List<WeakReference>();
        var engine = new ScriptEngine(new ScriptEngineOptions
        {
            Configure = e =>
            {
                made.Add(new WeakReference(e));
                e.MainRealm.Install(ServiceType);
                e.MainRealm.DefineData(e.Global, "s", e.MainRealm.Wrap(target));
            },
        });
        var error = Assert.Throws<JsException>(() => engine.Evaluate("s.missing.x", "page.js", Ct));
        Assert.DoesNotContain(error.Report!.Notes, n => n.Contains("explanation unavailable", StringComparison.Ordinal));
        engine.ReleaseWrappers();
        Assert.True(made.Count > 1); // the engine that explained the error ran the same setup
        return [.. made];
    }

    [Fact]
    public void ReleaseWrappersLetsADroppedEngineGo()
    {
        var target = new Service();
        Assert.True(Collected(WrapFailAndDrop(target)));
        GC.KeepAlive(target);
    }

    [Fact]
    public void WrappingAfterReleaseWrappersEndsReplay()
    {
        var engine = new ScriptEngine();
        engine.MainRealm.Install(ServiceType);
        var target = new Service();
        JsValue held = engine.MainRealm.Wrap(target);

        engine.ReleaseWrappers();
        Assert.True(engine.RecordLog.IsReplayable);

        Assert.NotSame(held.AsObject, engine.MainRealm.Wrap(target).AsObject);
        Assert.False(engine.RecordLog.IsReplayable);
    }

    [Fact]
    public void WeakCollectionsTakeWellKnownSymbols()
    {
        var engine = new ScriptEngine();
        JsValue result = engine.Evaluate(
            """
            var k = Symbol.iterator, m = new WeakMap([[k, 1]]), s = new WeakSet([k]);
            var got = [m.has(k), m.get(k), m.getOrInsert(k, 2), m.getOrInsert(Symbol.match, 3), m.getOrInsertComputed(Symbol.split, () => 4)];
            m.set(k, 5);
            got.push(m.get(k), m.delete(k), m.has(k), m.delete(k), m.get(k), s.has(k), s.delete(k), s.has(k));
            got.join()
            """,
            "page.js",
            Ct);
        Assert.Equal("true,1,1,3,4,5,true,false,false,,true,true,false", result.ToString());
    }

    // The wording of Node 24 for each way a class can be called without new.
    [Theory]
    [InlineData("(class {})()", "Class constructors")]
    [InlineData("(class { constructor() {} })()", "Class constructors")]
    [InlineData("(class extends Object {})()", "Class constructors")]
    [InlineData("[class {}].map(x => x())", "Class constructors")]
    [InlineData("Reflect.apply(class {}, null, [])", "Class constructors")]
    [InlineData("({ ['k' + 1]: class {} }).k1()", "Class constructors")]
    [InlineData("({ '': class {} })['']()", "Class constructors")]
    [InlineData("class H { static ['a' + 'b'] = class {} } H.ab()", "Class constructors")]
    [InlineData("var A = class {}; A()", "Class constructor A")]
    [InlineData("var o = { 2: class {} }; o[2]()", "Class constructor 2")]
    [InlineData("class F { static x = class {} } F.x()", "Class constructor x")]
    [InlineData("var [a = class {}] = []; a()", "Class constructor a")]
    [InlineData("class C { static name = 'zz' } C()", "Class constructor C")]
    [InlineData("class G { #p = class {}; q() { this.#p() } } new G().q()", "Class constructor #p")]
    public void AClassCalledWithoutNewIsNamedAsNodeNamesIt(string script, string subject)
    {
        var error = Assert.Throws<JsException>(() => new ScriptEngine().Evaluate(script, "page.js", Ct));
        Assert.Equal(subject + " cannot be invoked without 'new'", error.Report!.Headline);
        Assert.NotEmpty(error.Report.Help);
    }
}
