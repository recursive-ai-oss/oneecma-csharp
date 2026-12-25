using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>A released realm is not held by long-lived objects that its script used as weak keys or targets.</summary>
public sealed class ReleaseRealmWeakTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static bool Collected(WeakReference made)
    {
        for (int i = 0; i < 3 && made.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        return !made.IsAlive;
    }

    // Runs the script in a frame realm that sees the main global as `top`, then releases the frame.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference RunAndRelease(ScriptEngine engine, string script)
    {
        JsRealm frame = engine.CreateRealm();
        frame.DefineData(frame.Global, "top", JsValue.FromObject(engine.Global));
        frame.Evaluate("var big = new Array(1000).fill(0);" + script, "frame.js", Ct);
        var made = new WeakReference(frame.Get(frame.Global, "big").AsObject);
        engine.ReleaseRealm(frame);
        engine.RunUntilIdle(Ct);
        return made;
    }

    [Theory]
    [InlineData("var m = new WeakMap(); m.set(top, {});")]
    [InlineData("var m = new WeakMap(); m.set(top, m);")]
    [InlineData("var m = new WeakMap(), n = new WeakMap(); m.set(top, {}); n.set(top, { m }); m.set(top.Math, () => n);")]
    [InlineData("var m = new WeakMap(); m.set(top, {}); m.delete(top); m.set(top, {});")]
    [InlineData("var m = new (class M extends WeakMap {})([[top, {}]]);")]
    [InlineData("var m = new WeakMap(); m.set(Symbol.iterator, {}); m.set(Symbol('s'), {}); var s = top.sym = Symbol(); m.set(s, {});")]
    [InlineData("var m = new WeakMap(); m.getOrInsert(top, {}); m.getOrInsertComputed(top.Math, () => ({}));")]
    [InlineData("var s = new WeakSet(); s.add(top);")]
    [InlineData("var r = new WeakRef(top), x = r.deref();")]
    [InlineData("var f = new FinalizationRegistry(() => {}); f.register(top, {}, top); f.register({}, {});")]
    public void ALongLivedKeyDoesNotKeepAReleasedRealm(string script)
    {
        var engine = new ScriptEngine();
        Assert.True(Collected(RunAndRelease(engine, script)));
        GC.KeepAlive(engine);
    }

    [Theory]
    [InlineData(ExecutionMode.Fast)]
    [InlineData(ExecutionMode.Friendly)]
    public void AMapOfAReleasedRealmAnswersAsBeforeAndTakesNewKeys(ExecutionMode mode)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Mode = mode });
        engine.Evaluate("var a = {}, b = {}, gone = {}, later = {}, s = Symbol('s');", "page.js", Ct);
        JsRealm frame = engine.CreateRealm();
        frame.DefineData(frame.Global, "top", JsValue.FromObject(engine.Global));
        frame.Evaluate("""
            var m = new WeakMap([[top.a, 'a'], [top.b, undefined], [top.gone, 1], [top.s, 's'], [Symbol.iterator, 'i']]);
            var other = new WeakMap([[top.a, 'other']]), empty = new WeakMap();
            m.delete(top.gone);
            var make = () => new WeakMap([[top.a, 'made']]);
            """, "frame.js", Ct);
        engine.SetProperty(engine.Global, "f", JsValue.FromObject(frame.Global));
        engine.Evaluate("var m = f.m, other = f.other, empty = f.empty, make = f.make;", "page.js", Ct);
        string Read() => engine.Evaluate(
            "[a, b, gone, later, s, Symbol.iterator].map(k => m.has(k) + ':' + m.get(k)).join() + ';' + other.get(a) + ';' + empty.get(a)", "page.js", Ct).ToString();
        string before = Read();
        engine.ReleaseRealm(frame);
        Assert.Equal(before, Read());
        Assert.Equal("true:a,true:undefined,false:undefined,false:undefined,true:s,true:i;other;undefined", before);

        Assert.Equal("2,false,g,l,e,made,true,false", engine.Evaluate("""
            m.set(a, 2); const out = [m.get(a), (m.delete(b), m.has(b))];
            m.set(gone, 'g'); m.getOrInsert(later, 'l'); empty.set(a, 'e');
            out.push(m.get(gone), m.get(later), empty.get(a), make().get(a), m.delete(a), m.delete(a));
            out.join()
            """, "page.js", Ct).ToString());
        Assert.Equal("other", engine.Evaluate("other.get(a)", "page.js", Ct).ToString());

        if (mode == ExecutionMode.Friendly)
        {
            ReplayResult replay = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), cancellationToken: Ct);
            Assert.Null(replay.Divergence);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference SetTemporaryKey(ScriptEngine engine)
    {
        JsValue key = engine.Evaluate("(() => { const k = {}; kept.set(k, {}); return k; })()", "page.js", Ct);
        return new WeakReference(key.AsObject);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference SetKeyOfBothMaps(ScriptEngine engine, string use)
    {
        JsValue key = engine.Evaluate("(() => { const k = {}; live.set(k, { k }); " + use + "; return k; })()", "page.js", Ct);
        return new WeakReference(key.AsObject);
    }

    // The released realm's collection has had the key too: a live map's value, which refers to the key, must not be held through it.
    [Theory]
    [InlineData("new WeakMap()", "kept.set(k, 1)")]
    [InlineData("new WeakMap()", "kept.set(k, 1); kept.delete(k)")]
    [InlineData("new WeakSet()", "kept.add(k)")]
    public void AKeyAlsoInALiveMapStillDies(string collection, string use)
    {
        var engine = new ScriptEngine();
        engine.Evaluate("var live = new WeakMap();", "page.js", Ct);
        JsRealm frame = engine.CreateRealm();
        frame.Evaluate("var m = " + collection + ";", "frame.js", Ct);
        engine.SetProperty(engine.Global, "kept", frame.Get(frame.Global, "m"));
        engine.ReleaseRealm(frame);
        WeakReference key = SetKeyOfBothMaps(engine, use);
        engine.Evaluate("0", "page.js", Ct);
        Assert.True(Collected(key));
        GC.KeepAlive(engine);
    }

    // The same with the entries made before the release, so that the release itself moves them.
    [Fact]
    public void AKeyOfAMapMovedAtTheReleaseAndOfALiveMapStillDies()
    {
        var engine = new ScriptEngine();
        engine.Evaluate("var live = new WeakMap();", "page.js", Ct);
        JsRealm frame = engine.CreateRealm();
        frame.Evaluate("var m = new WeakMap();", "frame.js", Ct);
        engine.SetProperty(engine.Global, "kept", frame.Get(frame.Global, "m"));
        WeakReference key = SetKeyOfBothMaps(engine, "kept.set(k, 1)");
        engine.Evaluate("0", "page.js", Ct);
        engine.ReleaseRealm(frame);
        Assert.True(Collected(key));
        GC.KeepAlive(engine);
    }

    [Fact]
    public void AKeyOfAReleasedRealmsMapStillDies()
    {
        var engine = new ScriptEngine();
        JsRealm frame = engine.CreateRealm();
        frame.Evaluate("var m = new WeakMap();", "frame.js", Ct);
        engine.SetProperty(engine.Global, "kept", frame.Get(frame.Global, "m"));
        engine.ReleaseRealm(frame);
        WeakReference key = SetTemporaryKey(engine);
        engine.Evaluate("0", "page.js", Ct);
        Assert.True(Collected(key));
        GC.KeepAlive(engine);
    }
}
