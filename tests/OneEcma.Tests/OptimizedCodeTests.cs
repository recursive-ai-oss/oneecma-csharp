using RecursiveAI.OneEcma.Jit.Opt;
using ExitState = RecursiveAI.OneEcma.Jit.Opt.FrameState;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>The optimizing tier's code generator, on graphs written by hand: each kind of node, and what each guard leaves with.</summary>
public class OptimizedCodeTests
{
    /// <summary>One function of one engine and a graph for it, with one method per thing tests do to a graph.</summary>
    private sealed class Method
    {
        private readonly ScriptEngine _engine;

        internal Method(string setup, int arity)
        {
            _engine = new ScriptEngine();
            _engine.Evaluate(setup, cancellationToken: TestContext.Current.CancellationToken);
            Value = _engine.Evaluate("f", cancellationToken: TestContext.Current.CancellationToken);
            Function = (ScriptFunction)Value.Ref!;
            Compile("f");
            Graph = new Graph(Function.Code);
            Block = NewBlock();
            Arity = arity;
            Args = [.. Enumerable.Range(0, arity).Select(i => Node(IrOp.Param, Rep.Tagged, imm: i))];
        }

        /// <summary>Bytecode is made at a function's first call.</summary>
        internal void Compile(string name) => Get("try { " + name + "() } catch (e) {}");

        internal int Arity { get; }

        internal JsValue Value { get; }

        internal ScriptFunction Function { get; }

        internal Graph Graph { get; }

        internal Block Block { get; set; }

        internal Node[] Args { get; }

        internal OptData? Data { get; private set; }

        internal JsValue Get(string source) => _engine.Evaluate(source, cancellationToken: TestContext.Current.CancellationToken);

        internal JsObject Object(string source) => (JsObject)Get(source).Ref!;

        internal Block NewBlock()
        {
            Block block = Graph.NewBlock();
            Graph.Blocks.Add(block);
            return block;
        }

        internal static void Link(Block from, Block to)
        {
            from.Successors.Add(to);
            to.Predecessors.Add(from);
        }

        internal Node Node(IrOp op, Rep rep, Node[]? inputs = null, int imm = 0, InlineContext? context = null)
        {
            Node node = Graph.NewNode(op, rep, inputs ?? []);
            node.Context = context ?? Graph.Root;
            node.Imm = imm;
            node.Effects = op is IrOp.Operator or IrOp.GetProp or IrOp.SetProp or IrOp.GetElem or IrOp.SetElem or IrOp.LoadGlobal or IrOp.Call
                or IrOp.Construct or IrOp.CallBuiltin ? Effects.CanThrow | Effects.CallsOut : Effects.None;
            Block.Nodes.Add(node);
            return node;
        }

        internal Node Constant(JsValue value)
        {
            Node node = Node(IrOp.Constant, value.IsNumber ? Rep.Float64 : Rep.Tagged);
            node.Value = value;
            return node;
        }

        internal ExitState State(int pc = 0, Node[]? stack = null) =>
            new(Graph.Root, pc, new Node?[Function.Code.NumLocals], stack ?? [], Args, null);

        internal Node Guard(IrOp op, Node[] inputs, TypeSet type = TypeSet.Any)
        {
            Node node = Node(op, Rep.Tagged, inputs);
            (node.Type, node.Imm) = (type, (int)type);
            // Leaving runs the function from its start, with an empty operand stack: compiled code takes the depth at a position
            // as fixed, so a value left over there would be read as something else.
            node.State = State();
            return node;
        }

        internal Node Shape(Node value, params Shape[] shapes)
        {
            Node node = Guard(IrOp.GuardShape, [value]);
            node.Shapes = shapes;
            return node;
        }

        internal Node Binary(IrOp op, Node a, Node b, Rep rep = Rep.Float64, Op code = Op.Nop)
        {
            Node node = Node(op, rep, [a, b]);
            node.BytecodeOp = code;
            return node;
        }

        internal Node Number(Node value) => Node(IrOp.Unbox, Rep.Float64, [Guard(IrOp.GuardType, [value], TypeSet.Number)]);

        internal void Return(Node value) => Node(IrOp.Return, Rep.None, [value]);

        /// <summary>The site of the first <paramref name="op"/> in a function's bytecode.</summary>
        internal static (int Pc, int A, int B) Site(FunctionCode code, Op op)
        {
            Jit.Analysis analysis = Jit.Analysis.Of(code)!;
            int pc = Array.FindIndex(analysis.Ops, i => i.Op == op);
            Assert.True(pc >= 0, "no " + op);
            return (pc, analysis.Ops[pc].A, analysis.Ops[pc].B);
        }

        internal void Install()
        {
            var baseline = Arity switch
            {
                0 => (Delegate)new FreeCode0((_, _, _) => default),
                1 => new FreeCode1((_, _, _, _) => default),
                2 => new FreeCode2((_, _, _, _, _) => default),
                _ => new FreeCode3((_, _, _, _, _, _) => default),
            };
            Data = new OptData(Function.Code, baseline);
            Function.Code.Free = new Backend().Compile(Graph, Data);
            Assert.NotNull(Function.Code.Free);
        }

        /// <summary>A call through a built-in, which takes the frameless form where a call from the top of a script does not.</summary>
        internal JsValue Call(string args) => Get("Reflect.apply(f, undefined, [" + args + "])");

        /// <summary>A call that leaves the optimized method: what it returns, finished by the interpreter, and why it left.</summary>
        internal (JsValue Result, DeoptReason Reason) Leaves(string args)
        {
            int[] before = [.. Data!.Points.Select(p => p.Count)];
            int deopts = Data.Deopts;
            JsValue result = Call(args);
            Assert.Equal(deopts + 1, Data.Deopts);
            return (result, Data.Points.Where((p, i) => p.Count != before[i]).Single().Reason);
        }
    }

    [Fact]
    public void AMethodThatFailsOnAPoolThreadIsCounted()
    {
        var m = new Method("function f(a) { return a }", 1);

        // One operand short, which makes IL the runtime refuses.
        m.Node(IrOp.ArrayPush, Rep.None, [m.Args[0]]);
        m.Return(m.Args[0]);
        var backend = new Backend { Background = true };
        var data = new OptData(m.Function.Code, new FreeCode1((_, _, _, _) => default));
        Assert.Null(backend.Compile(m.Graph, data));

        Assert.True(SpinWait.SpinUntil(() => backend.BackgroundFailures == 1, TimeSpan.FromSeconds(30)));
        Assert.IsType<InvalidProgramException>(backend.BackgroundFailure);
    }

    [Fact]
    public void ArithmeticOnGuardedNumbers()
    {
        var m = new Method("function f(a, b) { return 'interpreted' }", 2);
        Node a = m.Number(m.Args[0]), b = m.Number(m.Args[1]);
        Node sum = m.Binary(IrOp.FAdd, a, m.Binary(IrOp.FMul, b, m.Constant(JsValue.FromNumber(10))));
        sum = m.Binary(IrOp.FSub, sum, m.Binary(IrOp.FDiv, b, m.Constant(JsValue.FromNumber(2))));
        sum = m.Binary(IrOp.FAdd, sum, m.Binary(IrOp.FMod, a, m.Constant(JsValue.FromNumber(2))));
        m.Return(m.Node(IrOp.FNeg, Rep.Float64, [sum]));
        m.Install();

        Assert.Equal(-(3 + 40 - 2 + 1), m.Call("3, 4").AsNumber);
        (JsValue result, DeoptReason reason) = m.Leaves("3, 'four'");
        Assert.Equal(("interpreted", DeoptReason.Type), (result.AsString, reason));
    }

    private static readonly string[] Pairs = ["1, 1", "1, 2", "2, 1"];

    [Theory]
    [InlineData((int)Op.Lt, "010")]
    [InlineData((int)Op.Le, "110")]
    [InlineData((int)Op.Gt, "001")]
    [InlineData((int)Op.Ge, "101")]
    [InlineData((int)Op.StrictEq, "100")]
    [InlineData((int)Op.StrictNe, "011")]
    public void ComparisonsOfDoubles(int code, string expected)
    {
        var op = (Op)code;
        var m = new Method("function f(a, b) { return 0 }", 2);
        m.Return(m.Node(IrOp.BoxBit, Rep.Tagged, [m.Binary(IrOp.FCompare, m.Number(m.Args[0]), m.Number(m.Args[1]), Rep.Bit, op)]));
        m.Install();

        foreach ((string args, char want) in Pairs.Zip(expected))
        {
            Assert.Equal(want == '1', m.Call(args).AsBoolean);
        }

        Assert.Equal(op == Op.StrictNe, m.Call("NaN, 1").AsBoolean);
    }

    [Fact]
    public void FieldsOfGuardedShapesAndOfAPrototype()
    {
        var m = new Method("var proto = { y: 'y' }; var o = Object.create(proto); o.x = 'x'; var p = { z: 0, x: 'px' }; function f(o) { return 0 }", 1);
        JsObject o = m.Object("o"), proto = m.Object("proto"), p = m.Object("p");
        Node guarded = m.Shape(m.Args[0], o.Shape);
        Node x = m.Node(IrOp.LoadField, Rep.Tagged, [guarded], o.Shape.Lookup("x", out _));
        Node holder = m.Guard(IrOp.GuardHolder, []);
        holder.Value = JsValue.FromObject(proto);
        holder.Shapes = [proto.Shape];
        Node holderValue = m.Constant(JsValue.FromObject(proto));
        Node y = m.Node(IrOp.LoadField, Rep.Tagged, [holderValue], proto.Shape.Lookup("y", out _));
        m.Return(m.Binary(IrOp.Operator, x, y, Rep.Tagged, Op.Add));
        m.Install();

        Assert.Equal("xy", m.Call("o").AsString);
        Assert.Equal(DeoptReason.Shape, m.Leaves("p").Reason);
        Assert.Equal(DeoptReason.Shape, m.Leaves("1").Reason);
        // A changed prototype fails the guard for every receiver, so the method goes at its first exit instead of being counted.
        int counted = m.Data!.Deopts;
        m.Get("proto.more = 1");
        Assert.Equal(0, m.Call("o").AsNumber);
        Assert.Same(m.Data.Baseline, m.Function.Code.Free);
        Assert.Equal(counted, m.Data.Deopts);
    }

    [Fact]
    public void AGuardOfSeveralShapes()
    {
        var m = new Method("var a = { x: 1 }, b = { x: 2, y: 0 }, c = { y: 0, x: 3 }; function f(o) { return 0 }", 1);
        Node guarded = m.Shape(m.Args[0], m.Object("a").Shape, m.Object("b").Shape);
        m.Return(m.Node(IrOp.LoadField, Rep.Tagged, [guarded], 0));
        m.Install();

        Assert.Equal(1, m.Call("a").AsNumber);
        Assert.Equal(2, m.Call("b").AsNumber);
        m.Leaves("c");
    }

    [Fact]
    public void AStoreLeavesForAnObjectWhoseWritesAreNotPlain()
    {
        var m = new Method("var o = { x: 1 }; function f(o, v) { o.x = v; return o.x }", 2);
        JsObject o = m.Object("o");
        Node guarded = m.Shape(m.Args[0], o.Shape);
        guarded.Imm = 1;
        m.Node(IrOp.StoreField, Rep.None, [guarded, m.Args[1]]);
        m.Return(m.Args[1]);
        m.Install();

        m.Call("o, 'new'");
        Assert.Equal("new", m.Get("o.x").AsString);
        o.Guarded = true;
        (JsValue result, DeoptReason reason) = m.Leaves("o, 'newer'");
        Assert.Equal(("newer", DeoptReason.Shape), (result.AsString, reason));
    }

    [Fact]
    public void ALoopWithPhisBillsEachTurn()
    {
        var m = new Method("function f(n) { return 0 }", 1);
        Node n = m.Number(m.Args[0]);
        Node zero = m.Constant(JsValue.FromNumber(0)), one = m.Constant(JsValue.FromNumber(1));
        Block entry = m.Block, head = m.NewBlock(), body = m.NewBlock(), exit = m.NewBlock();
        m.Node(IrOp.Jump, Rep.None);
        Method.Link(entry, head);
        head.IsLoopHeader = true;
        Node i = m.Graph.NewNode(IrOp.Phi, Rep.Float64), a = m.Graph.NewNode(IrOp.Phi, Rep.Float64), b = m.Graph.NewNode(IrOp.Phi, Rep.Float64);
        head.Phis.AddRange([i, a, b]);
        m.Block = head;
        m.Node(IrOp.Branch, Rep.None, [m.Binary(IrOp.FCompare, i, n, Rep.Bit, Op.Lt)]);
        Method.Link(head, body);
        Method.Link(head, exit);
        m.Block = body;
        m.Node(IrOp.Fuel, Rep.None);
        Node next = m.Binary(IrOp.FAdd, i, one);
        m.Node(IrOp.Jump, Rep.None);
        Method.Link(body, head);
        i.Inputs.AddRange([zero, next]);

        // a and b change places every turn: all phis are read before any is written.
        a.Inputs.AddRange([zero, b]);
        b.Inputs.AddRange([one, a]);
        m.Block = exit;
        m.Return(m.Binary(IrOp.FAdd, m.Binary(IrOp.FMul, i, m.Constant(JsValue.FromNumber(10))), a));
        m.Install();

        Assert.Equal(31, m.Call("3").AsNumber);
        Assert.Equal(20, m.Call("2").AsNumber);
    }

    [Fact]
    public void GenericOperationsAndCalls()
    {
        var m = new Method(
            "function twice(x) { return x + x } var seen; function f(o, k) { seen = o.name; o[k] = o.name; return twice(o[k]) }", 2);
        FunctionCode code = m.Function.Code;
        Node o = m.Args[0], k = m.Args[1];
        (int pc, int name, int cache) = Method.Site(code, Op.GetProp);
        Node get = m.Node(IrOp.GetProp, Rep.Tagged, [o], name);
        (get.Imm2, get.Pc, get.BytecodeOp) = (cache, pc, Op.GetProp);
        m.Node(IrOp.SetElem, Rep.None, [o, k, get]);
        Node read = m.Node(IrOp.GetElem, Rep.Tagged, [o, k]);
        Node array = m.Node(IrOp.NewArray, Rep.Tagged, imm: 2);
        m.Node(IrOp.ArrayPush, Rep.None, [array, read]);
        Node call = m.Node(IrOp.Call, Rep.Tagged, [m.Constant(m.Get("twice")), m.Constant(JsValue.Undefined), m.Node(IrOp.GetElem, Rep.Tagged, [array, m.Constant(JsValue.FromNumber(0))])]);
        call.State = m.State();
        Node type = m.Node(IrOp.Operator, Rep.Tagged, [call]);
        type.BytecodeOp = Op.Typeof;
        m.Return(m.Binary(IrOp.Operator, call, type, Rep.Tagged, Op.Add));
        m.Install();

        Assert.Equal("ababstring", m.Call("{ name: 'ab' }, 'k'").AsString);
    }

    [Fact]
    public void ABuiltinAfterItsGuard()
    {
        var m = new Method("function f(x) { return Math.abs(x) }", 1);
        JsValue abs = m.Get("Math.abs");
        Node guard = m.Guard(IrOp.GuardBuiltin, [m.Args[0]]);
        guard.Value = abs;
        Node call = m.Node(IrOp.CallBuiltin, Rep.Tagged, [guard, m.Constant(JsValue.Undefined), m.Constant(JsValue.FromNumber(-3))]);
        call.Value = abs;
        m.Return(call);
        m.Install();

        Assert.Equal(3, m.Call("Math.abs").AsNumber);
        Assert.Equal(DeoptReason.Builtin, m.Leaves("Math.floor").Reason);
    }

    [Theory]
    [InlineData("1", "2", "3")]
    [InlineData("'a'", "2", "a2")]
    public void AnInlinedCallReturnsWhatTheCallWould(string a, string b, string expected)
    {
        var m = Inlined("function add(a, b) { return a + b } function f(g, a, b) { return g(a, b) }", out _);
        Assert.Equal(expected, m.Get($"String(Reflect.apply(f, undefined, [add, {a}, {b}]))").AsString);
        (JsValue result, DeoptReason reason) = m.Leaves("function () { return 'other' }, 1, 2");
        Assert.Equal(("other", DeoptReason.Callee), (result.AsString, reason));
    }

    [Fact]
    public void AnErrorInAnInlinedCallHasTheStackOfTheCall()
    {
        const string source = "function add(a, b) { return a.p + b } function f(g, a, b) { return g(a, b) }";
        var plain = new ScriptEngine();
        plain.Evaluate(source, cancellationToken: TestContext.Current.CancellationToken);
        const string probe = "try { Reflect.apply(f, undefined, [add, null, 1]) } catch (e) { e.stack }";
        string expected = plain.Evaluate(probe, cancellationToken: TestContext.Current.CancellationToken).AsString;

        var m = Inlined(source, out _);
        Assert.Equal(expected, m.Get(probe).AsString);
        Assert.Equal(expected, m.Get(probe).AsString);
    }

    /// <summary>f(g, a, b) with g, an <c>add(a, b)</c> of one operator, inlined.</summary>
    private static Method Inlined(string source, out ScriptFunction add)
    {
        var m = new Method(source, 3);
        add = (ScriptFunction)m.Get("add").Ref!;
        m.Compile("add");
        (int callPc, _, _) = Method.Site(m.Function.Code, Op.Call);
        var context = new InlineContext(add.Code, m.Graph.Root, callPc) { Function = m.Args[0] };
        m.Graph.MaxInlineDepth = 1;
        Node guard = m.Guard(IrOp.GuardCallee, [m.Args[0]]);
        guard.Target = add.Code;
        Node enter = m.Node(IrOp.EnterInline, Rep.None, [m.Args[0], m.Constant(JsValue.Undefined)], context: context);
        enter.State = m.State(callPc);
        Node left = m.Args[1];
        if (source.Contains("a.p", StringComparison.Ordinal))
        {
            (int pc, int name, int cache) = Method.Site(add.Code, Op.GetProp);
            left = m.Node(IrOp.GetProp, Rep.Tagged, [left], name, context);
            (left.Imm2, left.Pc, left.BytecodeOp) = (cache, pc, Op.GetProp);
        }

        Node sum = m.Node(IrOp.Operator, Rep.Tagged, [left, m.Args[2]], context: context);
        sum.BytecodeOp = Op.Add;
        sum.Pc = Method.Site(add.Code, Op.Add).Pc;
        m.Node(IrOp.LeaveInline, Rep.None, context: context);
        m.Return(sum);
        m.Install();
        return m;
    }

    [Fact]
    public void EnvironmentsGlobalsAndAStressGuard()
    {
        var m = new Method("var g = 'g'; var f = (function () { var c = 'c'; return function () { c; return g } })()", 0);
        Node callee = m.Node(IrOp.Callee, Rep.Tagged);
        Node env = m.Node(IrOp.FunctionEnv, Rep.Env, [callee]);
        Node c = m.Node(IrOp.LoadSlot, Rep.Tagged, [env]);
        (int pc, int name, int cache) = Method.Site(m.Function.Code, Op.LoadGlobal);
        Node g = m.Node(IrOp.LoadGlobal, Rep.Tagged, imm: name);
        (g.Imm2, g.Pc) = (cache, pc);
        Node stress = m.Node(IrOp.GuardStress, Rep.None);
        stress.State = m.State();
        m.Return(m.Binary(IrOp.Operator, c, g, Rep.Tagged, Op.Add));
        m.Install();

        Assert.Equal("cg", m.Call("").AsString);
    }
}
