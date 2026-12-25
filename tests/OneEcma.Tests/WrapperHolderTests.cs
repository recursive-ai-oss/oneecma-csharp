using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma.Tests;

// An element that hands out a list referring back to it, as classList does.
[JsExport(HoldsWrappers = true)]
public partial class HeldElement
{
    private HeldList? _list;

    public HeldList List => _list ??= new HeldList(this);

    public int Id { get; set; }
}

[JsExport(HoldsWrappers = true)]
public partial class HeldList
{
    internal HeldList(HeldElement element) => Element = element;

    public HeldElement Element { get; }
}

[JsExport]
public partial class HeldDerived : HeldElement;

[JsExport]
public class UnheldBase;

[JsExport(HoldsWrappers = true)]
public partial class HeldUnderUnheld : UnheldBase
{
    public HeldUnderUnheld Copy() => (HeldUnderUnheld)MemberwiseClone();
}

[JsExport]
public class Unheld;

// Partial and no more: an app that only updates the package gets no field, so its copies keep nothing alive.
[JsExport(Kind = JsExportKind.Reference)]
public partial record PartialRecord(string Name);

[JsExport]
public partial class PartialClass
{
    public PartialClass Copy() => (PartialClass)MemberwiseClone();
}

[JsExport(Kind = JsExportKind.Reference, HoldsWrappers = true)]
public partial record HeldRecord(string Name);

public static partial class HolderContainer
{
    [JsExport(HoldsWrappers = true)]
    public partial class HeldNested;

    [JsExport]
    public class UnheldNested;
}

// Without the option: found through the realm's table.
[JsExport]
public class ChainElement
{
    private ChainList? _list;

    public ChainList List => _list ??= new ChainList(this);
}

[JsExport]
public class ChainList
{
    internal ChainList(ChainElement element) => Element = element;

    public ChainElement Element { get; }
}

// Written by hand, as a host that does not use [JsExport] would.
public sealed class HandHeld : IJsWrapperHolder
{
    private JsWrapperSlot _wrappers;

    ref JsWrapperSlot IJsWrapperHolder.WrapperSlot => ref _wrappers;
}

[Collection(nameof(ManagedMemorySensitive))] // other tests running beside them disturb the collection timings
public sealed class WrapperHolderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ScriptEngine Engine()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { ExplainErrors = false });
        JsExports.InstallAll(engine.MainRealm);
        return engine;
    }

    private static int Held(object target) => HeldWrappers.Count(Assert.IsAssignableFrom<IJsWrapperHolder>(target));

    private static bool Collected(params WeakReference[] made)
    {
        for (int i = 0; i < 8 && made.Any(m => m.IsAlive); i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        return made.All(m => !m.IsAlive);
    }

    [Fact]
    public void TheGeneratorAddsTheFieldWhereItCan()
    {
        object[] held = [new HeldElement(), new HeldDerived(), new HeldUnderUnheld(), new HeldRecord("a"), new HolderContainer.HeldNested()];
        Assert.All(held, o => Assert.IsAssignableFrom<IJsWrapperHolder>(o));
        object[] unheld = [new UnheldBase(), new Unheld(), new HolderContainer.UnheldNested(), new PartialRecord("a"), new PartialClass()];
        Assert.All(unheld, o => Assert.False(o is IJsWrapperHolder));
    }

    [Fact]
    public void EachRealmHasItsOwnWrapperAndTheSameOneAgain()
    {
        ScriptEngine engine = Engine();
        JsRealm other = engine.CreateRealm();
        JsExports.InstallAll(other);
        foreach (object target in new object[] { new HeldElement(), new HeldDerived(), new HeldUnderUnheld(), new HeldRecord("a"), new HolderContainer.HeldNested(), new Unheld() })
        {
            JsObject main = engine.MainRealm.Wrap(target).AsObject!;
            JsObject second = other.Wrap(target).AsObject!;
            Assert.NotSame(main, second);
            Assert.Same(main, engine.MainRealm.Wrap(target).AsObject);
            Assert.Same(second, other.Wrap(target).AsObject);
            if (target is IJsWrapperHolder)
            {
                Assert.Equal(2, Held(target));
            }
        }
    }

    [Fact]
    public void AWrapperMadeAnewReplacesTheOneHeld()
    {
        ScriptEngine engine = Engine();
        var target = new HandHeld();
        JsObject prototype = engine.MainRealm.NewObject();
        engine.MainRealm.NewHostObject(target, prototype);
        JsHostObject latest = engine.MainRealm.NewHostObject(target, prototype);
        Assert.Equal(1, Held(target));
        Assert.True(engine.MainRealm.TryGetWrapper(target, out JsHostObject? found));
        Assert.Same(latest, found);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference WrapInAFrameAndRelease(ScriptEngine engine, object target)
    {
        JsRealm frame = engine.CreateRealm();
        JsExports.InstallAll(frame);
        frame.DefineData(frame.Global, "target", frame.Wrap(target));
        frame.Evaluate("target.expando = 1", "f.js", Ct);
        var global = new WeakReference(frame.Global);
        engine.ReleaseRealm(frame);
        return global;
    }

    [Fact]
    public void AReleasedRealmIsLetGo()
    {
        ScriptEngine engine = Engine();
        var target = new HeldElement();
        JsObject main = engine.MainRealm.Wrap(target).AsObject!;
        Assert.True(Collected(WrapInAFrameAndRelease(engine, target)));
        Assert.Equal(1, Held(target));
        Assert.Same(main, engine.MainRealm.Wrap(target).AsObject);
        GC.KeepAlive(engine);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference WrapAndDrop(object target, bool release)
    {
        ScriptEngine engine = Engine();
        engine.MainRealm.DefineData(engine.MainRealm.Global, "target", engine.MainRealm.Wrap(target));
        engine.Evaluate("target.expando = {}", "d.js", Ct);
        if (release)
        {
            engine.ReleaseWrappers();
        }

        return new WeakReference(engine);
    }

    // As with any wrapped object that lives on: ReleaseWrappers is what lets the engine go.
    [Fact]
    public void ADroppedEngineThatReleasedItsWrappersIsCollected()
    {
        var target = new HeldElement();
        Assert.True(Collected(WrapAndDrop(target, release: true)));
        Assert.Equal(0, Held(target));
    }

    [Fact]
    public void ACopyOfAnObjectHasWrappersOfItsOwn()
    {
        ScriptEngine engine = Engine();
        var record = new HeldRecord("a");
        var plain = new HeldUnderUnheld();
        JsObject first = engine.MainRealm.Wrap(record).AsObject!;
        engine.MainRealm.Wrap(plain);
        HeldRecord copy = record with { };
        HeldUnderUnheld clone = plain.Copy();
        Assert.Equal(0, Held(copy));
        Assert.Equal(0, Held(clone));
        Assert.NotSame(first, engine.MainRealm.Wrap(copy).AsObject);
        engine.MainRealm.Wrap(clone);
        Assert.Equal((1, 1, 1, 1), (Held(record), Held(copy), Held(plain), Held(clone)));
        Assert.Same(first, engine.MainRealm.Wrap(record).AsObject);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (object Copy, WeakReference Engine) WrapCopyAndDrop(bool record)
    {
        ScriptEngine engine = Engine();
        var original = record ? (object)new PartialRecord("a") : new PartialClass();
        engine.MainRealm.DefineData(engine.MainRealm.Global, "target", engine.MainRealm.Wrap(original));
        engine.Evaluate("target.expando = new Array(1000).fill(1)", "d.js", Ct);
        object copy = original is PartialRecord r ? r with { } : ((PartialClass)original).Copy();
        return (copy, new WeakReference(engine));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ACopyOfAWrappedObjectDoesNotKeepADroppedEngine(bool record)
    {
        (object copy, WeakReference engine) = WrapCopyAndDrop(record);
        Assert.True(Collected(engine));
        GC.KeepAlive(copy);
    }

    // A wrapper without a prototype does not lead back to its realm, so nothing but the object's own field would keep it.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Engine, WeakReference Wrapper) StripAndDrop(HandHeld target)
    {
        var engine = new ScriptEngine();
        JsObject wrapper = engine.MainRealm.NewHostObject(target, engine.MainRealm.NewObject());
        engine.MainRealm.DefineData(engine.MainRealm.Global, "target", JsValue.FromObject(wrapper));
        engine.Evaluate("Object.setPrototypeOf(target, null); target.data = 'x'.repeat(100000)", "d.js", Ct);
        return (new WeakReference(engine), new WeakReference(wrapper));
    }

    [Fact]
    public void WrappersThatLostTheirPrototypeDoNotPileUpOnASharedObject()
    {
        var target = new HandHeld();
        var made = Enumerable.Range(0, 20).Select(_ => StripAndDrop(target)).ToList();
        Assert.True(Collected([.. made.Select(m => m.Engine)]));
        Assert.True(Collected([.. made.Select(m => m.Wrapper)]));
        Assert.Equal(0, Held(target));
    }

    // The same wrapper, still wanted: its realm is alive, so it stays.
    [Fact]
    public void AWrapperThatLostItsPrototypeStaysWhileItsRealmLives()
    {
        var engine = new ScriptEngine();
        var target = new HandHeld();
        JsObject wrapper = engine.MainRealm.NewHostObject(target, engine.MainRealm.NewObject());
        engine.MainRealm.DefineData(engine.MainRealm.Global, "target", JsValue.FromObject(wrapper));
        engine.Evaluate("Object.setPrototypeOf(target, null)", "d.js", Ct);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.Equal(1, Held(target));
        Assert.True(engine.MainRealm.TryGetWrapper(target, out JsHostObject? found));
        Assert.Same(wrapper, found);
    }

    [Fact]
    public void TheFieldDoesNotChangeHowRecordsCompare()
    {
        ScriptEngine engine = Engine();
        var wrapped = new HeldRecord("a");
        var other = new HeldRecord("a");
        int hash = wrapped.GetHashCode();
        engine.MainRealm.Wrap(wrapped);
        Assert.Equal(other, wrapped);
        Assert.Equal(hash, wrapped.GetHashCode());
        Assert.Equal(other.GetHashCode(), wrapped.GetHashCode());
        Assert.Equal("HeldRecord { Name = a }", wrapped.ToString());
    }

    [Fact]
    public void EnginesOnSeveralThreadsShareObjects()
    {
        HandHeld[] shared = [.. Enumerable.Range(0, 200).Select(_ => new HandHeld())];
        var failures = new System.Collections.Concurrent.ConcurrentQueue<string>();
        Thread[] threads = [.. Enumerable.Range(0, 4).Select(_ => new Thread(() =>
        {
            try
            {
                for (int round = 0; round < 50; round++)
                {
                    var engine = new ScriptEngine();
                    JsObject prototype = engine.MainRealm.NewObject();
                    JsObject[] made = [.. shared.Select(t => (JsObject)engine.MainRealm.NewHostObject(t, prototype))];
                    for (int i = 0; i < shared.Length; i++)
                    {
                        if (!engine.MainRealm.TryGetWrapper(shared[i], out JsHostObject? w) || !ReferenceEquals(w, made[i]))
                        {
                            failures.Enqueue("another wrapper");
                        }
                    }

                    engine.ReleaseWrappers();
                }
            }
            catch (Exception e)
            {
                failures.Enqueue(e.ToString());
            }
        }))];
        Array.ForEach(threads, t => t.Start());
        Array.ForEach(threads, t => t.Join());
        Assert.Empty(failures);
        Assert.All(shared, t => Assert.Equal(0, Held(t)));
    }

    private const int Released = 8_000;

    // Elements linked through their lists, as in the chain test below; `strip` then takes every wrapper's prototype away.
    private static void BuildChain(ScriptEngine engine, JsRealm realm, Func<object> element, bool strip)
    {
        realm.DefineData(realm.Global, "element", JsValue.FromObject(realm.NewFunction("element", 0, (_, _) => realm.Wrap(element()))));
        // A prototype is taken away before the object gets a property of its own, so that nothing of the realm stays on it.
        string bare = strip ? "Object.setPrototypeOf(x, null); Object.setPrototypeOf(list, null); " : "";
        realm.Evaluate("var h = element(); " + (strip ? "Object.setPrototypeOf(h, null); " : "") + "(function () { let c = h; for (let i = 0; i < " + Released.ToString(System.Globalization.CultureInfo.InvariantCulture) + "; i++) { const x = element(), list = x.list; " + bare + "c.next = list; c = x } })()", "c.js", Ct);
        GC.KeepAlive(engine);
    }

    // The longest of a few full collections, with finalizers running between them. An idle machine took over 10 s for one collection
    // while the entries of the chain were still in a table, and a few milliseconds without.
    private static void AssertCollectionsAreFast()
    {
        for (int i = 0; i < 3; i++)
        {
            var time = Stopwatch.StartNew();
            GC.Collect();
            Assert.True(time.Elapsed < TimeSpan.FromSeconds(8), $"full collection {i + 1} took {time.Elapsed}");
            GC.WaitForPendingFinalizers();
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void AChainCostsNothingOnceItsRealmIsReleased(bool holds, bool wholeEngine)
    {
        ScriptEngine engine = Engine();
        JsRealm realm = engine.CreateRealm();
        JsExports.InstallAll(realm);
        BuildChain(engine, realm, holds ? () => new HeldElement() : () => new ChainElement(), strip: false);
        if (wholeEngine)
        {
            engine.ReleaseWrappers();
        }
        else
        {
            engine.ReleaseRealm(realm);
        }

        AssertCollectionsAreFast();
        GC.KeepAlive(realm);
        GC.KeepAlive(engine);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (object First, WeakReference Engine) BuildStrippedChainAndDrop()
    {
        ScriptEngine engine = Engine();
        HeldElement? first = null;
        BuildChain(
            engine,
            engine.MainRealm,
            () =>
            {
                var made = new HeldElement();
                first ??= made;
                return made;
            },
            strip: true);
        return (first!, new WeakReference(engine));
    }

    [Fact]
    public void ADroppedEngineWhoseWrappersLostTheirPrototypesDoesNotStall()
    {
        // The host keeps the first element, from which the .NET references lead to all the others.
        (object first, WeakReference engine) = BuildStrippedChainAndDrop();
        AssertCollectionsAreFast();
        Assert.True(Collected(engine));
        GC.KeepAlive(first);
    }

    // 6,000 links through weak table entries alone took over 7 s for one full collection.
    [Theory]
    [InlineData(6_000)]
    [InlineData(50_000)]
    public void AFullCollectionOverAChainThroughNetReferencesIsFast(int links)
    {
        ScriptEngine engine = Engine();
        JsRealm realm = engine.MainRealm;
        engine.DefineGlobalFunction("element", 0, (_, _) => realm.Wrap(new HeldElement()));
        engine.Evaluate("var h = element(); (function () { let c = h; for (let i = 0; i < " + links.ToString(System.Globalization.CultureInfo.InvariantCulture) + "; i++) { const x = element(); c.next = x.list; c = x } })()", "c.js", Ct);
        var time = Stopwatch.StartNew();
        GC.Collect();
        Assert.True(time.Elapsed < TimeSpan.FromSeconds(5), $"a full collection took {time.Elapsed}");
        Assert.True(engine.Evaluate("h.next.element.list === h.next", "s.js", Ct).AsBoolean);
    }
}
