using RecursiveAI.OneEcma.Jit.Opt;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>The shape of the graphs the optimizing tier builds: what is guarded, inlined, specialized and removed.</summary>
public class OptimizerGraphTests
{
    /// <summary>The interpreter's caches, plus the script function every call site is said to have called.</summary>
    private sealed class Seen(FunctionCode? callee, bool numbers) : IFeedback
    {
        public SiteFeedback At(FunctionCode code, int pc)
        {
            SiteFeedback seen = CacheFeedback.Instance.At(code, pc);
            if (callee is not null && code.Ops[pc].Op == Op.Call)
            {
                seen.Ran = true;
                seen.Targets = [new SeenTarget(callee, null, 1)];
            }

            if (numbers && !seen.Ran)
            {
                (seen.Ran, seen.Left, seen.Right) = (true, TypeSet.Number, TypeSet.Number);
            }

            return seen;
        }
    }

    /// <summary>Runs <paramref name="script"/>, whose value is an array of the function to build and one it calls, and builds the first.</summary>
    private static Graph Build(string script, bool inline = false, bool numbers = false)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = false });
        var made = Assert.IsType<JsArray>(engine.Evaluate(script, cancellationToken: TestContext.Current.CancellationToken).Ref);
        var root = Assert.IsType<ScriptFunction>(made.Get(new PropertyKey("0"), JsValue.FromObject(made)).Ref);
        var callee = made.Get(new PropertyKey("1"), JsValue.FromObject(made)).Ref as ScriptFunction;
        Graph graph = Assert.IsType<Graph>(Builder.Build(root.Code, new Seen(inline ? callee!.Code : null, numbers), maxInlineDepth: 3));
        Passes.Run(graph);
        Check(graph);
        return graph;
    }

    [Fact]
    public void AnOperationNothingClassifiesMayDoAnything()
    {
        Graph graph = Build("(function () { function f() { return 1; } return [f, f]; })()");
        Node unknown = graph.NewNode((IrOp)byte.MaxValue, Rep.Tagged);
        unknown.Effects = Effects.None;
        graph.Blocks[0].Nodes.Insert(0, unknown);
        Passes.SetEffects(graph);
        Assert.Equal(Effects.Everything, unknown.Effects);
        Assert.True(unknown.Observable);
    }

    /// <summary>What a code generator relies on: every value used is in the graph, every block ends once, phis match the edges.</summary>
    private static void Check(Graph graph)
    {
        var nodes = graph.Blocks.SelectMany(b => b.Phis.Concat(b.Nodes)).ToHashSet();
        foreach (Block block in graph.Blocks)
        {
            Assert.Contains(block.Terminator.Op, new[] { IrOp.Jump, IrOp.Branch, IrOp.Return, IrOp.Deopt, IrOp.Unreachable });
            Assert.Single(block.Nodes, n => n.Op is IrOp.Jump or IrOp.Branch or IrOp.Return or IrOp.Deopt or IrOp.Unreachable);
            Assert.All(block.Phis, phi => Assert.Equal(block.Predecessors.Count, phi.Inputs.Count));
            foreach (Node n in block.Phis.Concat(block.Nodes))
            {
                Assert.All(n.Inputs, i => Assert.Contains(i, nodes));
                if (n.State is { } state)
                {
                    Assert.All(state.Values().OfType<Node>(), v => Assert.Contains(v, nodes));
                }
            }
        }
    }

    private static int Count(Graph graph, IrOp op) => graph.Blocks.SelectMany(b => b.Nodes).Count(n => n.Op == op);

    [Fact]
    public void ReadsOfOneObjectShareOneShapeGuard()
    {
        Graph graph = Build("function f(o) { return [o.a, o.b]; } f({ a: 1, b: 2 }); [f]");

        Assert.Equal(1, Count(graph, IrOp.GuardShape));
        Assert.Equal(2, Count(graph, IrOp.LoadField));
        Assert.Equal(0, Count(graph, IrOp.GetProp));
    }

    [Fact]
    public void ACallMakesTheNextReadGuardAgain()
    {
        Graph graph = Build("function f(o, g) { var x = o.a; g(); return [x, o.a]; } f({ a: 1 }, function () {}); [f]");

        Assert.Equal(2, Count(graph, IrOp.GuardShape));
        Assert.Equal(1, Count(graph, IrOp.Call));
    }

    [Fact]
    public void AReadInALoopThatCallsIsGuardedInside()
    {
        Graph graph = Build("function f(o, g) { var t = o.a; for (var i = 0; i < 3; i++) { t = o.a; g(); } return t; } f({ a: 1 }, function () {}); [f]");

        Assert.Equal(2, Count(graph, IrOp.GuardShape));
    }

    [Fact]
    public void AWriteIsGuardedAsAWrite()
    {
        Graph graph = Build("function f(o) { var x = o.a; o.a = x; return x; } f({ a: 1 }); f({ a: 2 }); [f]");

        // The read's guard does not stand in for the write's, which also asks whether the object takes writes directly.
        Assert.Equal([0, 1], graph.Blocks.SelectMany(b => b.Nodes).Where(n => n.Op == IrOp.GuardShape).Select(n => n.Imm).Order());
        Assert.Equal(1, Count(graph, IrOp.StoreField));
    }

    [Fact]
    public void AMethodOfAPrototypeGuardsTheHolderToo()
    {
        Graph graph = Build("function C() { } C.prototype.m = function () { }; function f(o) { return o.m; } f(new C()); [f]");

        Assert.Equal(1, Count(graph, IrOp.GuardShape));
        Assert.Equal(1, Count(graph, IrOp.GuardHolder));
        Assert.Equal(1, Count(graph, IrOp.LoadField));
    }

    [Fact]
    public void NumbersInALoopAreAddedAsDoubles()
    {
        Graph graph = Build("function f(n) { var t = 0; for (var i = 0; i < n; i++) t = t + i; return t; } f(3); [f]", numbers: true);

        Assert.Equal(2, Count(graph, IrOp.FAdd) + graph.Blocks.SelectMany(b => b.Nodes).Count(n => n.Op == IrOp.Operator && n.BytecodeOp == Op.Inc));
        Assert.Equal(1, Count(graph, IrOp.FCompare));
        Assert.Equal(1, Count(graph, IrOp.Fuel));

        // Only the parameter needs a test: the counter and the total are numbers by the way they are made.
        Assert.Equal(1, Count(graph, IrOp.GuardType));
    }

    [Fact]
    public void ASeenCalleeIsInlinedBehindItsGuard()
    {
        Graph graph = Build("function add(a, b) { return a.x + b; } function f(o) { return add(o, 1); } f({ x: 1 }); [f, add]", inline: true);

        Assert.Equal(1, graph.MaxInlineDepth);
        Assert.Equal(1, Count(graph, IrOp.GuardCallee));
        Assert.Equal(1, Count(graph, IrOp.EnterInline));
        Assert.Equal(1, Count(graph, IrOp.LeaveInline));
        Assert.Equal(0, Count(graph, IrOp.Call));

        // A failed guard inside gives back both functions, the caller at its call.
        Node guard = graph.Blocks.SelectMany(b => b.Nodes).Single(n => n.Op == IrOp.GuardShape);
        DeoptPoint point = DeoptPoint.Of(DeoptReason.Shape, guard.State!);
        Assert.Equal(2, point.Frames.Length);
        Assert.Equal(Op.Call, point.Frames[0].Code.Ops[point.Frames[0].Pc].Op);
    }

    [Fact]
    public void ARecursiveCallIsNotInlinedIntoItself()
    {
        Graph graph = Build("function f(n) { return n ? f(n - 1) : 0; } f(1); [f, f]", inline: true);

        Assert.Equal(0, graph.MaxInlineDepth);
        Assert.Equal(1, Count(graph, IrOp.Call));
    }

    [Fact]
    public void ATryIsBuiltWithoutItsHandler()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = false });
        var f = Assert.IsType<ScriptFunction>(engine.Evaluate("function f(a) { try { return a.x; } catch (e) { return 2; } } f({}); f", cancellationToken: TestContext.Current.CancellationToken).Ref);

        Graph graph = Assert.IsType<Graph>(Builder.Build(f.Code, CacheFeedback.Instance, maxInlineDepth: 3));
        Assert.Equal(1, Count(graph, IrOp.CatchPoint));
        Assert.Equal(1, Count(graph, IrOp.Return));
    }

    [Fact]
    public void AStringIsNotGuessedToBeANumberBesideOne()
    {
        Graph graph = Build("function f(a) { return 'x' + a; } f(1); [f]", numbers: true);

        Assert.Equal(0, Count(graph, IrOp.GuardType));
    }

    /// <summary>Keeps the graphs it is handed and replaces nothing.</summary>
    private sealed class Capture : IBackend
    {
        internal readonly List<Graph> Graphs = [];

        public Delegate? Compile(Graph graph, OptData data)
        {
            Graphs.Add(graph);
            return null;
        }
    }

    private static List<Graph> Considered(string script)
    {
        var capture = new Capture();
        OptSettings.ForThisThread = new OptSettings { LoopsOnly = false, Backend = capture, Threshold = 50, MaxInlineDepth = 3, InlineLeaves = false };
        try
        {
            var engine = new ScriptEngine(new ScriptEngineOptions { CompileThreshold = 100, HotThreshold = 1 });
            engine.Evaluate(script, cancellationToken: TestContext.Current.CancellationToken);
        }
        finally
        {
            OptSettings.ForThisThread = null;
        }

        return capture.Graphs;
    }

    [Fact]
    public void AHotFunctionIsBuiltWithWhatItsOwnRunsRecorded()
    {
        List<Graph> graphs = Considered("function add(a, b) { return a.x + b; } function f(o, i) { return add(o, i); } var o = { x: 1 }; for (var i = 0; i < 1000; i++) f(o, i);");

        Graph f = Assert.Single(graphs, g => g.Root.Code.Name == "f");
        Assert.Equal(1, Count(f, IrOp.EnterInline));
        Assert.Equal(1, Count(f, IrOp.LoadField));
        Assert.Equal(1, Count(f, IrOp.FAdd));
        Check(f);
    }

    [Fact]
    public void AGuessThatFailedIsNotMadeAgain()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = false });
        var f = Assert.IsType<ScriptFunction>(engine.Evaluate("function f(o) { return o.a; } f({ a: 1 }); f", cancellationToken: TestContext.Current.CancellationToken).Ref);
        f.Code.FailedGuesses = [.. Enumerable.Range(0, f.Code.Ops.Length)];

        Graph graph = Assert.IsType<Graph>(Builder.Build(f.Code, CacheFeedback.Instance, maxInlineDepth: 3));

        Assert.Equal(0, Count(graph, IrOp.GuardShape));
        Assert.Equal(1, Count(graph, IrOp.GetProp));
    }

    private const string Counter = "function f(n) { const k = 2; let t = 0; for (let i = 0; i < n; i++) { t += [1].map(() => i * k)[0]; } return t; } f(3); [f]";

    [Fact]
    public void ScopesAndClosuresAreModelledAndNeedNoInitializationTest()
    {
        Graph graph = Build(Counter);

        Assert.Equal(1, Count(graph, IrOp.MakeClosure));
        Assert.True(Count(graph, IrOp.PushScope) >= 1);
        Assert.True(Count(graph, IrOp.CopyScope) >= 1);

        // Only the stores into captured bindings test what the slot holds.
        Assert.All(graph.Blocks.SelectMany(b => b.Nodes).Where(n => n.Op == IrOp.GuardInitialized), n => Assert.Equal(IrOp.LoadSlot, n.Inputs[0].Op));
        Assert.All(graph.Blocks.SelectMany(b => b.Nodes).Where(n => n.Op == IrOp.Return), n => Assert.Equal(2, n.Inputs.Count));
    }

    [Fact]
    public void AThrowLeavesForTheInterpreter()
    {
        Graph graph = Build("function f(a) { if (a) throw new Error(a); return 1; } f(0); [f]");

        Assert.Equal(1, Count(graph, IrOp.Deopt));
        Assert.Equal(1, Count(graph, IrOp.Return));
    }

    [Fact]
    public void ABindingReadBeforeItsDeclarationKeepsItsTest()
    {
        Graph graph = Build("function f(a) { if (a) { x = 1; } let x = 2; return x; } f(0); [f]");

        Assert.Equal(1, Count(graph, IrOp.GuardInitialized));
    }
}
