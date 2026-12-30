using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma.Tests;

/// <summary><c>JsRealm.SetWrapperResolver</c>: wrappers the host keeps itself, found by the engine's lookups.</summary>
[Collection(nameof(ManagedMemorySensitive))] // other tests running beside them disturb the collection timings
public sealed class WrapperResolverTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly JsBrand NodeBrand = new("Node");

    private class Node
    {
        public Dictionary<JsRealm, JsHostObject> Wrappers { get; } = [];

        public Node Copy() => (Node)MemberwiseClone();
    }

    private sealed class HeldNode : Node, IJsWrapperHolder
    {
        private JsWrapperSlot _slot;

        ref JsWrapperSlot IJsWrapperHolder.WrapperSlot => ref _slot;
    }

    private static readonly JsHostType NodeType = new(typeof(Node), "Exported", r => r.NewObject());

    private static JsInterface Define(JsRealm realm) => realm.DefineInterface(new JsInterfaceDefinition("Node", NodeBrand));

    private static Func<object, JsHostObject?> Kept(JsRealm realm) =>
        target => target is Node node && node.Wrappers.TryGetValue(realm, out JsHostObject? wrapper) ? wrapper : null;

    private static JsHostObject Make(JsInterface iface, Node node) => node.Wrappers[iface.Realm] = iface.NewObject(node, null, remember: false);

    private static void AssertRefused(string what, JsRealm realm, object target)
    {
        var error = Assert.Throws<InvalidOperationException>(() => realm.TryGetWrapper(target, out _));
        Assert.Contains(what, error.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => realm.Wrap(target));
        Assert.Throws<InvalidOperationException>(() => realm.GetWrapper(target, () => throw new UnreachableException()));
    }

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
    public void EveryLookupFindsTheHostsWrapperAndTheRealmHasNoEntry()
    {
        var engine = new ScriptEngine();
        JsRealm realm = engine.MainRealm;
        realm.SetWrapperResolver(Kept(realm));
        JsInterface iface = Define(realm);
        var node = new Node();
        JsHostObject made = Make(iface, node);

        Assert.True(realm.TryGetWrapper(node, out JsHostObject? found));
        Assert.Same(made, found);
        Assert.Same(made, realm.Wrap(node).AsObject);
        Assert.Same(made, realm.GetWrapper(node, () => throw new UnreachableException()));
        Assert.False(realm.TryFindRemembered(node, out _));
    }

    [Fact]
    public void GetWrapperMakesOneOnceAndWrapOfAnExportedTypeFindsIt()
    {
        var engine = new ScriptEngine();
        JsRealm realm = engine.MainRealm;
        realm.SetWrapperResolver(Kept(realm));
        realm.Install(NodeType);
        JsInterface iface = Define(realm);
        var node = new Node();

        JsHostObject made = realm.GetWrapper(node, () => Make(iface, node));

        Assert.Same(made, realm.GetWrapper(node, () => throw new UnreachableException()));
        realm.DefineData(realm.Global, "a", realm.Wrap(node));
        realm.DefineData(realm.Global, "b", JsValue.FromObject(made));
        engine.Evaluate("a.expando = 1", "page.js", Ct);
        Assert.Equal("true,1", engine.Evaluate("[a === b, b.expando].join()", "page.js", Ct).ToString());
        Assert.False(realm.TryFindRemembered(node, out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WhatTheHostDoesNotKeepIsRememberedAsBefore(bool holder)
    {
        var engine = new ScriptEngine();
        JsRealm realm = engine.MainRealm;
        realm.SetWrapperResolver(Kept(realm));
        realm.Install(NodeType);
        Node node = holder ? new HeldNode() : new Node();

        JsObject first = realm.Wrap(node).AsObject!;

        Assert.Same(first, realm.Wrap(node).AsObject);
        Assert.True(realm.TryFindRemembered(node, out _));
    }

    [Fact]
    public void AnUnrememberedObjectMadeBeforeTheResolverDoesNotStopAnInstall()
    {
        var engine = new ScriptEngine();
        JsRealm realm = engine.MainRealm;
        JsInterface iface = Define(realm);
        var node = new Node();
        JsHostObject made = Make(iface, node);
        Assert.False(realm.TryGetWrapper(node, out _));
        Assert.Throws<InvalidOperationException>(() => realm.Install(NodeType));

        realm.SetWrapperResolver(Kept(realm));
        realm.Install(NodeType);

        Assert.Same(made, realm.Wrap(node).AsObject);
    }

    [Fact]
    public void TheResolverIsSetOnce()
    {
        var engine = new ScriptEngine();
        engine.MainRealm.SetWrapperResolver(_ => null);
        Assert.Throws<InvalidOperationException>(() => engine.MainRealm.SetWrapperResolver(_ => null));
        engine.ReleaseWrappers();
        Assert.Throws<InvalidOperationException>(() => engine.MainRealm.SetWrapperResolver(_ => null));
    }

    [Fact]
    public void AWrapperOfAnotherObjectIsRefused()
    {
        var engine = new ScriptEngine();
        JsRealm realm = engine.MainRealm;
        JsInterface iface = Define(realm);
        var node = new Node();
        JsHostObject made = Make(iface, node);
        Node copy = node.Copy();
        realm.SetWrapperResolver(_ => made);

        AssertRefused("another .NET object", realm, copy);
        Assert.Same(made, realm.Wrap(node).AsObject);
    }

    [Fact]
    public void AnObjectThatNoInterfaceMadeIsRefused()
    {
        var engine = new ScriptEngine();
        JsRealm realm = engine.MainRealm;
        var node = new Node();
        JsHostObject plain = engine.CreateRealm().NewHostObject(node, realm.NewObject());
        realm.SetWrapperResolver(_ => plain);

        AssertRefused("did not make", realm, node);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    public void AWrapperOfAnotherRealmIsRefusedUnlessTheHostShares(bool? shares)
    {
        var engine = new ScriptEngine();
        JsRealm main = engine.MainRealm;
        JsRealm other = engine.CreateRealm();
        var node = new Node();
        JsHostObject theirs = Make(Define(other), node);
        main.SetWrapperResolver(_ => theirs, shares is null ? null : _ => shares.Value);

        AssertRefused("another realm", main, node);
    }

    [Fact]
    public void ASharedRealmsWrapperIsHandedOutForThatRealmOnly()
    {
        var engine = new ScriptEngine();
        JsRealm main = engine.MainRealm;
        JsRealm shared = engine.CreateRealm();
        JsRealm stranger = engine.CreateRealm();
        var node = new Node();
        var foreign = new Node();
        JsHostObject theirs = Make(Define(shared), node);
        JsHostObject strangers = Make(Define(stranger), foreign);
        main.SetWrapperResolver(t => ((Node)t).Wrappers.Values.Single(), realm => ReferenceEquals(realm, shared));

        Assert.Same(theirs, main.Wrap(node).AsObject);
        AssertRefused("another realm", main, foreign);
        Assert.NotNull(strangers);
    }

    [Fact]
    public void AWrapperOfAnotherEngineIsRefusedWhateverTheHostSays()
    {
        var engine = new ScriptEngine();
        var node = new Node();
        JsHostObject theirs = Make(Define(new ScriptEngine().MainRealm), node);
        engine.MainRealm.SetWrapperResolver(_ => theirs, _ => true);

        AssertRefused("another engine", engine.MainRealm, node);
    }

    [Fact]
    public void AnExceptionOfTheResolverPassesToTheCaller()
    {
        var engine = new ScriptEngine();
        engine.MainRealm.SetWrapperResolver(_ => throw new FormatException("mine"));

        Assert.Throws<FormatException>(() => engine.MainRealm.TryGetWrapper(new Node(), out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AReleaseStopsTheAsking(bool wrappers)
    {
        var engine = new ScriptEngine();
        JsRealm realm = engine.CreateRealm();
        var node = new Node();
        Make(Define(realm), node);
        int asked = 0;
        realm.SetWrapperResolver(t =>
        {
            asked++;
            return Kept(realm)(t);
        });
        Assert.True(realm.TryGetWrapper(node, out _));

        if (wrappers)
        {
            engine.ReleaseWrappers();
        }
        else
        {
            engine.ReleaseRealm(realm);
        }

        Assert.False(realm.TryGetWrapper(node, out _));
        Assert.Equal(1, asked);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference Target, WeakReference Wrapper) WrapAndDropTheObject(JsRealm realm, JsInterface iface)
    {
        var node = new Node();
        JsHostObject made = Make(iface, node);
        Assert.Same(made, realm.Wrap(node).AsObject);
        return (new WeakReference(node), new WeakReference(made));
    }

    [Fact]
    public void TheEngineHoldsNothingOfAResolvedObject()
    {
        var engine = new ScriptEngine();
        JsRealm realm = engine.MainRealm;
        realm.SetWrapperResolver(Kept(realm));
        (WeakReference target, WeakReference wrapper) = WrapAndDropTheObject(realm, Define(realm));

        Assert.True(Collected(target, wrapper));
        GC.KeepAlive(engine);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference WrapInAFrameAndRelease(ScriptEngine engine, Node node)
    {
        JsRealm frame = engine.CreateRealm();
        frame.SetWrapperResolver(Kept(frame));
        Make(Define(frame), node);
        frame.DefineData(frame.Global, "target", frame.Wrap(node));
        frame.Evaluate("target.expando = 1", "f.js", Ct);
        var global = new WeakReference(frame.Global);
        engine.ReleaseRealm(frame);
        node.Wrappers.Remove(frame);
        return global;
    }

    [Fact]
    public void AReleasedRealmWithAResolverIsLetGo()
    {
        var engine = new ScriptEngine();
        var node = new Node();

        Assert.True(Collected(WrapInAFrameAndRelease(engine, node)));
        GC.KeepAlive(engine);
        GC.KeepAlive(node);
    }

    [Fact]
    public void AWrapperOfAReleasedRealmIsRefusedThoughTheHostShares()
    {
        var engine = new ScriptEngine();
        JsRealm other = engine.CreateRealm();
        var node = new Node();
        JsHostObject theirs = Make(Define(other), node);
        engine.MainRealm.SetWrapperResolver(_ => theirs, _ => true);
        Assert.Same(theirs, engine.MainRealm.Wrap(node).AsObject);

        engine.ReleaseRealm(other);

        AssertRefused("released realm", engine.MainRealm, node);
    }

    [Fact]
    public void APredicateThatReleasesTheHomeRealmGetsItsWrapperRefused()
    {
        var engine = new ScriptEngine();
        JsRealm other = engine.CreateRealm();
        var node = new Node();
        JsHostObject theirs = Make(Define(other), node);
        engine.MainRealm.SetWrapperResolver(_ => theirs, realm =>
        {
            engine.ReleaseRealm(realm);
            return true;
        });

        var error = Assert.Throws<InvalidOperationException>(() => engine.MainRealm.TryGetWrapper(node, out _));
        Assert.Contains("released realm", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AReleaseDuringTheCallDropsTheAnswer(bool wrappers)
    {
        var engine = new ScriptEngine();
        JsRealm realm = engine.CreateRealm();
        var node = new Node();
        JsHostObject made = Make(Define(realm), node);
        realm.SetWrapperResolver(_ =>
        {
            if (wrappers)
            {
                engine.ReleaseWrappers();
            }
            else
            {
                engine.ReleaseRealm(realm);
            }

            return made;
        });

        Assert.False(realm.TryGetWrapper(node, out _));
    }

    [Fact]
    public void ALookupFromInsideTheResolverThrowsAndTheNextOneWorks()
    {
        var engine = new ScriptEngine();
        JsRealm realm = engine.MainRealm;
        var node = new Node();
        JsHostObject made = Make(Define(realm), node);
        Action? again = null;
        realm.SetWrapperResolver(_ =>
        {
            again?.Invoke();
            return made;
        });

        foreach (Action lookup in new Action[] { () => realm.Wrap(node), () => realm.TryGetWrapper(node, out _), () => realm.GetWrapper(node, () => made) })
        {
            again = lookup;
            var error = Assert.Throws<InvalidOperationException>(() => realm.TryGetWrapper(node, out _));
            Assert.Contains("led back", error.Message, StringComparison.Ordinal);
            again = null;
            Assert.Same(made, realm.Wrap(node).AsObject);
        }
    }

    [Fact]
    public void AResolverMayAskAnotherRealm()
    {
        var engine = new ScriptEngine();
        JsRealm main = engine.MainRealm;
        JsRealm other = engine.CreateRealm();
        other.SetWrapperResolver(Kept(other));
        var node = new Node();
        JsHostObject theirs = Make(Define(other), node);
        main.SetWrapperResolver(t => other.TryGetWrapper(t, out JsHostObject? w) ? w : null, realm => ReferenceEquals(realm, other));

        Assert.Same(theirs, main.Wrap(node).AsObject);
    }

    [Fact]
    public void TheLookupsAreRefusedWhileAnotherThreadIsInside()
    {
        var engine = new ScriptEngine();
        JsRealm realm = engine.MainRealm;
        JsRealm second = engine.CreateRealm();
        var node = new Node();
        JsHostObject made = Make(Define(realm), node);
        realm.SetWrapperResolver(Kept(realm));
        var thrown = new List<Exception?>();
        engine.DefineGlobalFunction("elsewhere", 0, (_, _) =>
        {
            var thread = new Thread(() =>
            {
                thrown.Add(Record.Exception(() => realm.Wrap(node)));
                thrown.Add(Record.Exception(() => realm.TryGetWrapper(node, out JsHostObject? _)));
                thrown.Add(Record.Exception(() => realm.GetWrapper(node, () => made)));
                thrown.Add(Record.Exception(() => second.SetWrapperResolver(_ => null)));
            });
            thread.Start();
            thread.Join();
            return default;
        });

        engine.Evaluate("elsewhere()", "page.js", Ct);

        Assert.Equal(4, thrown.Count);
        Assert.All(thrown, e => Assert.Contains("another thread", Assert.IsType<InvalidOperationException>(e).Message, StringComparison.Ordinal));

        // An idle engine passes from any thread.
        JsObject? found = null;
        var idle = new Thread(() => found = realm.Wrap(node).AsObject);
        idle.Start();
        idle.Join();
        Assert.Same(made, found);
    }

    // As the table does: it hands out whatever NewObject made for the object, installed type or not.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheInterfaceIsNotComparedWithTheInstalledType(bool resolver)
    {
        var engine = new ScriptEngine();
        JsRealm realm = engine.MainRealm;
        if (resolver)
        {
            realm.SetWrapperResolver(Kept(realm));
        }

        realm.Install(NodeType);
        JsInterface unrelated = realm.DefineInterface(new JsInterfaceDefinition("Other", new JsBrand("Other")));
        var node = new Node();
        JsHostObject made = resolver ? Make(unrelated, node) : unrelated.NewObject(node);

        Assert.Same(made, realm.Wrap(node).AsObject);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AWrapperOfAnInterfaceThatAFailedDelegateDefinedIsNotServed(bool resolver)
    {
        var engine = new ScriptEngine();
        JsRealm realm = engine.MainRealm;
        if (resolver)
        {
            realm.SetWrapperResolver(Kept(realm));
        }

        var node = new Node();
        int calls = 0;
        realm.DefineDeferredData(realm.Global, "thing", JsAttributes.All, r =>
        {
            JsInterface iface = r.GetInterface(NodeBrand) ?? Define(r);
            JsHostObject wrapper = r.GetWrapper(node, () => resolver ? Make(iface, node) : iface.NewObject(node));
            r.DefineData(r.Global, "Current", JsValue.FromObject(iface.Constructor));
            return ++calls == 1 ? throw new FormatException("broken") : JsValue.FromObject(wrapper);
        });

        Assert.Equal("Error", engine.Evaluate("try { thing } catch (e) { e.name }", "page.js", Ct).ToString());
        Assert.False(realm.TryGetWrapper(node, out _));
        Assert.Equal("true", engine.Evaluate("String(thing instanceof Current)", "page.js", Ct).ToString());
        Assert.True(realm.TryGetWrapper(node, out _));
    }

    // The limit of the rollback: what the host stored for an interface that stays is the host's.
    [Fact]
    public void AWrapperTheHostStoredInAFailedDelegateIsStillServed()
    {
        var engine = new ScriptEngine();
        JsRealm realm = engine.MainRealm;
        realm.SetWrapperResolver(Kept(realm));
        JsInterface iface = Define(realm);
        var node = new Node();
        realm.DefineDeferredData(realm.Global, "thing", JsAttributes.All, _ =>
        {
            Make(iface, node);
            throw new FormatException("broken");
        });

        engine.Evaluate("try { thing } catch (e) { }", "page.js", Ct);

        Assert.True(realm.TryGetWrapper(node, out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AReplaySeesTheSameIdentities(bool resolver)
    {
        Action<ScriptEngine> configure = engine =>
        {
            JsRealm realm = engine.MainRealm;
            if (resolver)
            {
                realm.SetWrapperResolver(Kept(realm));
            }

            JsInterface iface = Define(realm);
            var early = new Node(); // built anew for every engine, the replay's included
            var late = new Node();
            JsHostObject Create(Node node) => resolver ? Make(iface, node) : iface.NewObject(node);
            Create(early);
            realm.DefineData(realm.Global, "early", realm.Wrap(early));
            realm.DefineData(realm.Global, "recorded", JsValue.FromObject(realm.NewFunction("recorded", 0, (_, _) => realm.Wrap(early))));
            realm.DefineData(realm.Global, "again", JsValue.FromObject(realm.NewFunction(
                "again", 0, (_, _) => JsValue.FromObject(realm.GetWrapper(late, () => Create(late))), runAgainInReplay: true)));
        };
        var live = new ScriptEngine(new ScriptEngineOptions { Configure = configure });

        JsValue value = live.Evaluate(
            "var a = again(); a.expando = 7; [recorded() === early, recorded() === recorded(), again() === a, again().expando].join()", "page.js", Ct);

        Assert.Equal("true,true,true,7", value.ToString());
        ReplayResult replayed = ScriptEngine.Replay(live.RecordLog, new ReplayOptions { Configure = configure }, Ct);
        Assert.Null(replayed.Divergence);
        Assert.Equal("true,true,true,7", replayed.Value.ToString());
    }

    [Fact]
    public void ALookupAfterReleaseWrappersMakesTheRunNotReplayable()
    {
        var engine = new ScriptEngine();
        engine.MainRealm.SetWrapperResolver(_ => null);
        engine.ReleaseWrappers();
        Assert.True(engine.RecordLog.IsReplayable);

        Assert.False(engine.MainRealm.TryGetWrapper(new Node(), out _));

        Assert.False(engine.RecordLog.IsReplayable);
    }
}
