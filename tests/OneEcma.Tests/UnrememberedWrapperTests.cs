using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>Platform objects the host keeps itself: <c>NewObject(target, newTarget, remember: false)</c>.</summary>
public sealed class UnrememberedWrapperTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly JsBrand NodeBrand = new("Node");

    private class Node
    {
        public JsHostObject? Wrapper;
    }

    private sealed class Leaf : Node;

    private static readonly JsHostType NodeType = new(typeof(Node), "Exported", r => r.NewObject());

    private static JsInterface Define(JsRealm realm) => realm.DefineInterface(new JsInterfaceDefinition("Node", NodeBrand));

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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheHostsObjectKeepsItsIdentity(bool remember)
    {
        var engine = new ScriptEngine();
        JsRealm realm = engine.MainRealm;
        JsInterface iface = Define(realm);
        var node = new Node();
        engine.DefineGlobalFunction("node", 0, (_, _) => JsValue.FromObject(node.Wrapper ??= iface.NewObject(node, null, remember)));

        JsValue result = engine.Evaluate("var a = node(); a.expando = 1; [a === node(), node().expando, a instanceof Node].join()", "page.js", Ct);

        Assert.Equal("true,1,true", result.ToString());
        Assert.True(iface.TryGetTarget(JsValue.FromObject(node.Wrapper!), out Node? target) && target == node);
        Assert.Equal(remember, realm.TryGetWrapper(node, out _));
        JsHostObject got = realm.GetWrapper(node, () => iface.NewObject(node, null, remember));
        Assert.Equal(remember, ReferenceEquals(got, node.Wrapper));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EachRealmHasItsOwnObject(bool remember)
    {
        var engine = new ScriptEngine();
        JsRealm frame = engine.CreateRealm();
        var node = new Node();

        JsHostObject main = Define(engine.MainRealm).NewObject(node, null, remember);
        JsHostObject other = Define(frame).NewObject(node, null, remember);

        Assert.NotSame(main, other);
        Assert.NotSame(engine.MainRealm.GetPrototypeOf(main), frame.GetPrototypeOf(other));
        Assert.Equal(remember, frame.TryGetWrapper(node, out JsHostObject? found) && found == other);
        Assert.Equal(remember, engine.MainRealm.TryGetWrapper(node, out found) && found == main);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] MakeAndRelease(ScriptEngine engine, Node node, bool remember)
    {
        JsRealm frame = engine.CreateRealm();
        JsHostObject held = Define(frame).NewObject(node, null, remember);
        node.Wrapper = held;
        engine.ReleaseRealm(frame);
        Assert.False(frame.TryGetWrapper(node, out _));
        Assert.Same(held, node.Wrapper);
        node.Wrapper = null; // the host's part of releasing a realm
        return [new WeakReference(frame), new WeakReference(held)];
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AReleasedRealmGoesOnceTheHostDropsItsObject(bool remember)
    {
        var engine = new ScriptEngine();
        var node = new Node();

        Assert.True(Collected(MakeAndRelease(engine, node, remember)));
        GC.KeepAlive(node);
        GC.KeepAlive(engine);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Make(JsInterface iface, Node node, bool remember) => new(iface.NewObject(node, null, remember));

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] MakeNodeAndDrop(JsInterface iface, bool remember)
    {
        var node = new Node();
        node.Wrapper = iface.NewObject(node, null, remember);
        return [new WeakReference(node), new WeakReference(node.Wrapper)];
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnreachableTargetsAndObjectsAreCollected(bool remember)
    {
        var engine = new ScriptEngine();
        JsInterface iface = Define(engine.MainRealm);
        Assert.True(Collected(MakeNodeAndDrop(iface, remember)));

        // The table keeps a wrapper for as long as its target lives; without it, nothing in the engine does.
        var node = new Node();
        Assert.Equal(!remember, Collected(Make(iface, node, remember)));
        GC.KeepAlive(node);
        GC.KeepAlive(engine);
    }

    [Fact]
    public void ExportedTypesAndUnrememberedObjectsDoNotMix()
    {
        var installedFirst = new ScriptEngine();
        installedFirst.MainRealm.Install(NodeType);
        JsInterface iface = Define(installedFirst.MainRealm);
        var error = Assert.Throws<InvalidOperationException>(() => iface.NewObject(new Leaf(), null, remember: false));
        Assert.Contains("remember: true", error.Message, StringComparison.Ordinal);
        Assert.NotNull(iface.NewObject(new Leaf()));

        var madeFirst = new ScriptEngine();
        JsInterface other = Define(madeFirst.MainRealm);
        other.NewObject(new Leaf(), null, remember: false);
        other.NewObject(new Node(), null, remember: false);
        other.NewObject(new Leaf(), null, remember: false);
        Assert.Throws<InvalidOperationException>(() => madeFirst.MainRealm.Install(NodeType));
        Assert.False(madeFirst.MainRealm.IsInstalled(NodeType));

        // Another realm is not affected.
        madeFirst.CreateRealm().Install(NodeType);
    }

    [Fact]
    public void ReplayAndReportsWorkWithObjectsKeptPerRealm()
    {
        Action<ScriptEngine> configure = engine =>
        {
            JsInterface iface = Define(engine.MainRealm);
            var node = new Node(); // built anew for every engine, the replay's included
            iface.Operation("self", 0, (_, _) => JsValue.FromObject(node.Wrapper!));
            node.Wrapper = iface.NewObject(node, null, remember: false);
            engine.MainRealm.DefineData(engine.Global, "n", JsValue.FromObject(node.Wrapper));
        };
        var live = new ScriptEngine(new ScriptEngineOptions { Configure = configure });
        JsValue value = live.Evaluate("n.self() === n", "page.js", Ct);
        Assert.Equal("true", value.ToString());

        ReplayResult replayed = ScriptEngine.Replay(live.RecordLog, new ReplayOptions { Configure = configure }, Ct);
        Assert.Null(replayed.Divergence);
        Assert.Equal("true", replayed.Value.ToString());

        var error = Assert.Throws<JsException>(() => live.Evaluate("n.self().missing.x", "page.js", Ct));
        Assert.DoesNotContain(error.Report!.Notes, n => n.Contains("explanation unavailable", StringComparison.Ordinal));
    }

    [Fact]
    public void MakingAnUnrememberedObjectAfterReleaseWrappersKeepsTheRunReplayable()
    {
        var engine = new ScriptEngine();
        JsInterface iface = Define(engine.MainRealm);
        engine.ReleaseWrappers();

        iface.NewObject(new Node(), null, remember: false);

        Assert.True(engine.RecordLog.IsReplayable);
    }
}
