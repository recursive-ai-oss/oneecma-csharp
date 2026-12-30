namespace RecursiveAI.OneEcma.Jit.Opt;

// BYTECODE TO GRAPH.
//
// The stack machine is run symbolically: each local and operand holds the node that last made it, so copies and shuffles disappear.
// Every block that can be reached two ways starts with a phi for each local and operand; Passes.Simplify removes those that turn out
// to hold one value. A call site with one seen script target is inlined while it is built, by building the callee's blocks in place
// with the caller's state at the call behind them.
//
// An instruction is either modelled or the function is not optimized (the root) or not inlined (a callee); Supports decides that
// before anything is built, so building never has to be undone.

/// <summary>Builds the graph of one function from its bytecode and what was seen at its sites.</summary>
internal sealed class Builder
{
    // Inlining: instructions of one callee, and of all of them together.
    private const int MaxCalleeOps = 250;
    private const int MaxInlinedOps = 1_200;

    // The root: no function of much more than 500 instructions fits the limits the .NET JIT sets for one method (several times that
    // in IL), so a larger one is turned away before its graph is built.
    private const int MaxRootOps = 750;

    private readonly IFeedback _feedback;
    private readonly Graph _graph;
    private readonly int _stressEvery;
    private readonly Agent? _agent;
    private int _inlinedOps;

    // Leaves built into their caller (Leaves): the answer for each callee asked about.
    private const int MaxLeafOps = 40;
    private readonly Dictionary<FunctionCode, Analysis?> _leafAnswers = [];
    private bool _leaves;

    /// <summary>Levels below the root that calls are inlined to.</summary>
    private int _maxDepth;

    private Builder(FunctionCode root, IFeedback feedback, int stressEvery, Agent? agent)
    {
        (_feedback, _stressEvery, _agent) = (feedback, stressEvery, agent);
        _graph = new Graph(root);
    }

    /// <summary>The graph of <paramref name="code"/>, or null when it holds something the tier does not do.</summary>
    internal static Graph? Build(FunctionCode code, IFeedback feedback, int stressEvery = 0, Agent? agent = null, int maxInlineDepth = 0,
        bool inlineLeaves = false)
    {
        if (Shapeable(code, root: true) is not { } analysis)
        {
            return null;
        }

        var b = new Builder(code, feedback, stressEvery, agent) { _maxDepth = maxInlineDepth, _leaves = inlineLeaves };
        var f = new Function(b._graph.Root, analysis, analysis.FreeArity(), null);
        b._graph.Region = analysis.Region;
        Block entry = b._graph.NewBlock();
        b._graph.Blocks.Add(entry);
        Node callee = b.Add(entry, f, 0, IrOp.Callee, Rep.Tagged);
        callee.Type = TypeSet.Function;
        f.Context.Function = callee;
        f.Context.Receiver = f.This = b.Add(entry, f, 0, IrOp.Receiver, Rep.Tagged);
        var args = new Node[f.Arity];
        for (int i = 0; i < args.Length; i++)
        {
            args[i] = b.Add(entry, f, 0, IrOp.Param, Rep.Tagged);
            args[i].Imm = i;
        }

        f.Arguments = args;
        b.BuildBody(f, entry);
        return b._graph;
    }

    /// <summary>One function being built: the root or an inlined call.</summary>
    private sealed class Function(InlineContext context, Analysis analysis, int arity, FrameState? caller)
    {
        internal readonly InlineContext Context = context;
        internal readonly Analysis A = analysis;
        internal readonly int Arity = arity;

        /// <summary>The caller's state at the call; null for the root.</summary>
        internal readonly FrameState? Caller = caller;

        internal Node[] Arguments = [];
        internal Node This = null!;
        internal Node? Env;

        /// <summary>The function enters scopes of its own, so its environment is not the one it was made in.</summary>
        internal bool Scopes;

        /// <summary>How many scopes are entered at each instruction reached without a throw; -1 elsewhere.</summary>
        internal readonly int[] ScopeDepths = Depths(analysis);

        /// <summary>For a leaf: the state of the caller before its call, which every way out of the leaf is made with.</summary>
        internal FrameState? Restart;

        /// <summary>Where an inlined function returns from, and what.</summary>
        internal readonly List<(Block Block, Node Value, Node? Env)> Returns = [];
    }

    /// <summary>The values of locals and operands at one point.</summary>
    private sealed class State
    {
        internal required Node[] Locals;
        internal required List<Node> Stack;

        /// <summary>The current environment; null in a function that uses none.</summary>
        internal Node? Env;

        internal State Copy() => new() { Locals = [.. Locals], Stack = [.. Stack], Env = Env };

        internal Node Pop()
        {
            Node n = Stack[^1];
            Stack.RemoveAt(Stack.Count - 1);
            return n;
        }

        /// <summary>A guard's result stands for its input from here on.</summary>
        internal void Replace(Node from, Node to)
        {
            for (int i = 0; i < Locals.Length; i++)
            {
                if (Locals[i] == from)
                {
                    Locals[i] = to;
                }
            }

            for (int i = 0; i < Stack.Count; i++)
            {
                if (Stack[i] == from)
                {
                    Stack[i] = to;
                }
            }
        }
    }

    /// <summary>What was seen at a site; nothing where a guess made from it has failed before, so that it is not made again.</summary>
    private SiteFeedback At(FunctionCode code, int pc)
    {
        // An inlined callee may not have been asked about yet; guesses that failed in other code with its bytecode count for it too.
        if (code.Share is null)
        {
            _agent?.ShareOf(code);
        }

        return code.FailedGuesses?.Contains(pc) == true ? default : _feedback.At(code, pc);
    }

    // ---- what is modelled ----

    private static Analysis? Shapeable(FunctionCode code, bool root)
    {
        if (code.Pending is not null || code.Ops.Length > (root ? MaxRootOps : MaxCalleeOps) || Analysis.Of(code) is not { } a)
        {
            return null;
        }

        int arity = a.FreeArity();
        if (arity is < 0 or Analysis.SpanArity)
        {
            return null;
        }

        int[] depths = Depths(a);
        for (int pc = 0; pc < a.Ops.Length; pc++)
        {
            // Handlers are the interpreter's: only what runs without a throw is built. A callee with handlers is not inlined.
            if (depths[pc] >= 0 && (!Supports(code, a, pc) || (!root && a.Ops[pc].Op == Op.TryEnter)))
            {
                return null;
            }
        }

        return a;
    }

    /// <summary>Why <see cref="Build"/> gives nothing for a function.</summary>
    internal static string Refusal(FunctionCode code)
    {
        if (code.Ops.Length > MaxRootOps)
        {
            return "size";
        }

        if (Analysis.Of(code) is not { } a)
        {
            return "not compiled";
        }

        if (a.FreeArity() is < 0 or Analysis.SpanArity)
        {
            return "no frameless form of fixed arity";
        }

        for (int pc = 0; pc < a.Ops.Length; pc++)
        {
            if (a.Stack[pc] is not null && Depths(a)[pc] >= 0 && !Supports(code, a, pc))
            {
                return "instruction " + a.Ops[pc].Op;
            }
        }

        return "?";
    }

    /// <summary>The scopes entered at each instruction that is reached without a throw, and -1 at the others.</summary>
    private static int[] Depths(Analysis a)
    {
        var depths = new int[a.Ops.Length];
        Array.Fill(depths, -1);
        depths[0] = 0;
        var work = new Stack<int>();
        work.Push(0);
        while (work.Count > 0)
        {
            int pc = work.Pop();
            a.Next(pc, out int jump, out bool falls);
            int depth = depths[pc] + (a.Ops[pc].Op == Op.PushScope ? 1 : a.Ops[pc].Op == Op.PopScope ? -1 : 0);
            To(jump);
            To(falls ? pc + 1 : -1);

            void To(int next)
            {
                if (next >= 0 && depths[next] < 0)
                {
                    depths[next] = depth;
                    work.Push(next);
                }
            }
        }

        return depths;
    }

    /// <summary>
    /// Instructions whose nodes cannot throw, so no handler has to know where they are. The code generator refuses a method in which
    /// a node that can throw stands under a handler without its catch point.
    /// </summary>
    private static bool Harmless(FunctionCode code, Op op) => op switch
    {
        // An arrow's receiver is its maker's, which a derived constructor may not have set yet (ECMA-262 9.4.3 GetThisBinding).
        Op.LoadThis => code.Kind != FunctionKind.Arrow,
        _ => op is Op.Nop or Op.PushUndef or Op.PushNull or Op.PushTrue or Op.PushFalse or Op.PushInt or Op.PushConst
            or Op.Pop or Op.Dup or Op.Dup2 or Op.DupUnder or Op.Swap or Op.Rot3 or Op.Rot4 or Op.LoadLocal or Op.StoreLocal or Op.SetLocal or Op.LoadArg
            or Op.InitLocalTdz or Op.Jmp or Op.JmpIfFalse or Op.JmpIfTrue or Op.JmpIfFalseKeep or Op.JmpIfTrueKeep
            or Op.JmpIfNotNullishKeep or Op.JmpIfNotUndefKeep or Op.JmpNullishUndef or Op.JmpNullishUndef2 or Op.TryEnter
            or Op.TryLeave or Op.Not or Op.Typeof or Op.Return or Op.ReturnUndef,
    };

    private static bool Supports(FunctionCode code, Analysis a, int pc) => a.Ops[pc].Op switch
    {
        Op.Nop or Op.PushUndef or Op.PushNull or Op.PushTrue or Op.PushFalse or Op.PushInt or Op.PushConst or Op.Pop or Op.Dup
            or Op.Dup2 or Op.Swap or Op.Rot3 or Op.Rot4 or Op.DupUnder or Op.LoadLocal or Op.StoreLocal or Op.SetLocal
            or Op.InitLocalTdz or Op.ChargeEnv or Op.LoadSlot or Op.LoadSlotChecked or Op.StoreSlot or Op.InitSlot or Op.LoadArg
            or Op.GetProp or Op.GetMethod or Op.SetProp or Op.GetElem or Op.SetElem
            or Op.SetPropStrict or Op.SetElemStrict
            or Op.LoadGlobal or Op.NewObject or Op.NewArray or Op.ArrayPush or Op.DefineField
            or Op.Add or Op.Sub or Op.Mul or Op.Div or Op.Mod or Op.BitAnd or Op.BitOr or Op.BitXor or Op.Shl or Op.Shr or Op.UShr
            or Op.Eq or Op.Ne or Op.StrictEq or Op.StrictNe or Op.Lt or Op.Le or Op.Gt or Op.Ge
            or Op.Neg or Op.Plus or Op.Not or Op.BitNot or Op.Typeof or Op.ToNumeric or Op.Inc or Op.Dec
            or Op.Jmp or Op.JmpBack or Op.JmpIfFalse or Op.JmpIfTrue or Op.JmpIfFalseKeep or Op.JmpIfTrueKeep
            or Op.JmpIfNotNullishKeep or Op.JmpIfNotUndefKeep or Op.JmpNullishUndef or Op.JmpNullishUndef2 or Op.JmpIfStrictEq
            or Op.Return or Op.ReturnUndef or Op.Call or Op.New or Op.TryEnter or Op.TryLeave or Op.ForInStart or Op.ForInNext or Op.LoadThis => true,

        Op.StoreGlobal or Op.LoadLocalChecked or Op.StoreLocalChecked or Op.StoreSlotChecked or Op.PushScope or Op.PopScope or Op.CopyScope
            or Op.CheckObjectCoercibleDestructure or Op.GetElemMethod or Op.In or Op.DeleteProp or Op.DeleteElem
            or Op.Throw or Op.Rethrow or Op.ThrowError or Op.ThrowConstAssign or Op.ThrowConstAssignLocal => true,

        // Such a closure holds its maker's `this`, which the activation record does not keep for it.
        Op.MakeClosure => !code.Functions[a.Ops[pc].A].UsesOuterThis,

        _ => false,
    };

    // ---- blocks ----

    private Node Add(Block block, Function f, int pc, IrOp op, Rep rep, params Node[] inputs)
    {
        Node n = _graph.NewNode(op, rep, inputs);
        n.Context = f.Context;
        n.Pc = pc;
        n.State = f.Restart;
        block.Nodes.Add(n);
        return n;
    }

    private static void Connect(Block from, Block to)
    {
        from.Successors.Add(to);
        to.Predecessors.Add(from);
    }

    private static List<int> Leaders(Analysis a)
    {
        var leader = new bool[a.Ops.Length];
        leader[0] = true;
        for (int pc = 0; pc < a.Ops.Length; pc++)
        {
            if (a.Stack[pc] is null)
            {
                continue;
            }

            a.Next(pc, out int jump, out bool falls);
            if (jump >= 0)
            {
                leader[jump] = true;
            }

            if ((jump >= 0 || !falls) && pc + 1 < a.Ops.Length && a.Stack[pc + 1] is not null)
            {
                leader[pc + 1] = true;
            }
        }

        var list = new List<int>();
        for (int pc = 0; pc < leader.Length; pc++)
        {
            if (leader[pc])
            {
                list.Add(pc);
            }
        }

        return list;
    }

    /// <summary>The leaders in reverse postorder.</summary>
    private static List<int> Order(Analysis a, List<int> leaders)
    {
        var post = new List<int>(leaders.Count);
        var seen = new HashSet<int> { 0 };
        var work = new Stack<(int Leader, bool Done)>();
        work.Push((0, false));
        while (work.Count > 0)
        {
            (int start, bool done) = work.Pop();
            if (done)
            {
                post.Add(start);
                continue;
            }

            work.Push((start, true));
            int end = start;
            int jump;
            bool falls;
            while (true)
            {
                a.Next(end, out jump, out falls);
                if (jump >= 0 || !falls || leaders.BinarySearch(end + 1) >= 0)
                {
                    break;
                }

                end++;
            }

            if (jump >= 0 && seen.Add(jump))
            {
                work.Push((jump, false));
            }

            if (falls && seen.Add(end + 1))
            {
                work.Push((end + 1, false));
            }
        }

        post.Reverse();
        return post;
    }

    /// <summary>
    /// Builds the instructions of <paramref name="f"/> after what <paramref name="entry"/> holds. Returns with every block ended,
    /// an inlined function's returns listed in <see cref="Function.Returns"/> without a terminator.
    /// </summary>
    private void BuildBody(Function f, Block entry)
    {
        Analysis a = f.A;
        if (f.Env is null && Has(a, static op => op is Op.LoadSlot or Op.LoadSlotChecked or Op.StoreSlot or Op.StoreSlotChecked or Op.InitSlot
            or Op.PushScope or Op.PopScope or Op.CopyScope or Op.MakeClosure))
        {
            f.Env = Add(entry, f, 0, IrOp.FunctionEnv, Rep.Env, f.Context.Function!);
        }

        f.Scopes = Has(a, static op => op is Op.PushScope or Op.CopyScope);

        Node undefined = Constant(entry, f, 0, default, TypeSet.Undefined);
        var locals = new Node[f.Context.Code.NumLocals];
        Array.Fill(locals, undefined);

        List<int> leaders = Leaders(a);
        List<int> order = Order(a, leaders);
        var blocks = new Dictionary<int, Block>(order.Count);
        var states = new Dictionary<int, State>(order.Count);
        var exits = new Dictionary<Block, State[]>();
        foreach (int start in order)
        {
            blocks[start] = _graph.NewBlock();
        }

        // A phi per local and operand in every block: the entry's edge is one way in, so even the first may be a loop header.
        foreach (int start in order)
        {
            Block block = blocks[start];
            var state = new State { Locals = new Node[locals.Length], Stack = [] };
            for (int i = 0; i < locals.Length + a.Stack[start]!.Length; i++)
            {
                Node phi = _graph.NewNode(IrOp.Phi, Rep.Tagged);
                phi.Context = f.Context;
                phi.Pc = start;
                block.Phis.Add(phi);
                if (i < locals.Length)
                {
                    state.Locals[i] = phi;
                }
                else
                {
                    state.Stack.Add(phi);
                }
            }

            if (f.Env is not null)
            {
                Node phi = _graph.NewNode(IrOp.Phi, Rep.Env);
                (phi.Context, phi.Pc) = (f.Context, start);
                block.Phis.Add(phi);
                state.Env = phi;
            }

            states[start] = state;
        }

        Edge(entry, new State { Locals = locals, Stack = [], Env = f.Env }, blocks[0], exits);
        Add(entry, f, 0, IrOp.Jump, Rep.None);

        foreach (int start in order)
        {
            Block block = blocks[start];
            _graph.Blocks.Add(block);
            BuildBlock(f, block, states[start], start, leaders, blocks, exits);
        }

        // Phi inputs, in the order of the predecessors.
        foreach (int start in order)
        {
            Block block = blocks[start];
            var taken = new Dictionary<Block, int>();
            foreach (Block from in block.Predecessors)
            {
                // A block that goes to one place twice is listed twice, with a state for each.
                int nth = taken.GetValueOrDefault(from);
                taken[from] = nth + 1;
                State state = exits[from].Where((_, i) => from.Successors[i] == block).ElementAt(nth);
                for (int i = 0; i < block.Phis.Count; i++)
                {
                    int operand = i - state.Locals.Length;
                    block.Phis[i].Inputs.Add(operand < 0 ? state.Locals[i] : operand < state.Stack.Count ? state.Stack[operand] : state.Env!);
                }
            }
        }
    }

    private static void Edge(Block from, State state, Block to, Dictionary<Block, State[]> exits)
    {
        // Indexed like the successors.
        State[] list = exits.TryGetValue(from, out State[]? had) ? [.. had, state.Copy()] : [state.Copy()];
        exits[from] = list;
        Connect(from, to);
    }

    private static bool Has(Analysis a, Func<Op, bool> wanted)
    {
        for (int pc = 0; pc < a.Ops.Length; pc++)
        {
            if (a.Stack[pc] is not null && wanted(a.Ops[pc].Op))
            {
                return true;
            }
        }

        return false;
    }

    private Node Constant(Block block, Function f, int pc, JsValue value, TypeSet type)
    {
        Node n = Add(block, f, pc, IrOp.Constant, Rep.Tagged);
        n.Value = value;
        n.Type = type;
        return n;
    }

    internal static TypeSet TypeOf(JsValue v) => v.IsNumber ? TypeSet.Number
        : v.IsUndefined ? TypeSet.Undefined
        : v.IsNull ? TypeSet.Null
        : v.Ref is string or Rope ? TypeSet.String
        : v.Ref is JsObject ? TypeSet.AnyObject
        : v.Ref is System.Numerics.BigInteger ? TypeSet.BigInt
        : v.Ref is JsSymbol ? TypeSet.Symbol
        : v.IsBoolean ? TypeSet.Boolean
        : TypeSet.Any;

    // ---- instructions ----

    private static FrameState StateAt(Function f, int pc, State s, int stackDepth)
    {
        var live = new Node?[s.Locals.Length];
        for (int l = 0; l < live.Length; l++)
        {
            live[l] = f.A.LiveIn(pc, l) ? s.Locals[l] : null;
        }

        // What a handler reads is read too, wherever in its reach the frame is made.
        List<DeoptHandler>? handlers = null;
        for (int t = f.Caller is null ? f.A.Region[pc] : -1; t >= 0; t = f.A.Region[t])
        {
            Instr set = f.A.Ops[t];
            (handlers ??= []).Insert(0, new DeoptHandler(set.A, f.Context.Code.NumLocals + f.A.Stack[t]!.Length - set.B, f.ScopeDepths[pc] - f.ScopeDepths[t]));
            for (int l = 0; l < live.Length; l++)
            {
                if (f.A.LiveIn(set.A, l))
                {
                    live[l] = s.Locals[l];
                }
            }
        }

        Node[] args = [];
        for (int i = 0; i < f.A.Ops.Length; i++)
        {
            if (f.A.Ops[i].Op == Op.LoadArg && f.A.Stack[i] is not null)
            {
                args = f.Arguments;
                break;
            }
        }

        return new FrameState(f.Context, pc, live, [.. s.Stack.Take(stackDepth)], args, f.Caller, f.Scopes ? s.Env : null) { Handlers = handlers?.ToArray() };
    }

    /// <summary>A guard before anything of the instruction at <paramref name="pc"/> was done; <paramref name="before"/> is the state there.</summary>
    private Node Guard(Block block, Function f, int pc, FrameState before, IrOp op, params Node[] inputs)
    {
        Node g = Add(block, f, pc, op, inputs.Length > 0 ? Rep.Tagged : Rep.None, inputs);
        g.State = f.Restart ?? before;
        if (inputs.Length > 0)
        {
            g.Type = inputs[0].Type;
        }

        return g;
    }

    private void BuildBlock(Function f, Block block, State s, int start, List<int> leaders, Dictionary<int, Block> blocks, Dictionary<Block, State[]> exits)
    {
        Analysis a = f.A;
        FunctionCode code = f.Context.Code;
        for (int pc = start; ; pc++)
        {
            if (pc != start && leaders.BinarySearch(pc) >= 0)
            {
                Add(block, f, pc - 1, IrOp.Jump, Rep.None);
                Edge(block, s, blocks[pc], exits);
                return;
            }

            Instr ins = a.Ops[pc];
            if (_stressEvery > 0 && ins.Op is Op.GetProp or Op.GetMethod or Op.SetProp or Op.SetPropStrict or Op.GetElem or Op.SetElem or Op.SetElemStrict or Op.Call or Op.New or Op.Add or Op.LoadGlobal)
            {
                Guard(block, f, pc, StateAt(f, pc, s, s.Stack.Count), IrOp.GuardStress);
            }

            if (f.Caller is null && f.A.Region[pc] >= 0 && !Harmless(code, ins.Op))
            {
                Add(block, f, pc, IrOp.CatchPoint, Rep.None).State = StateAt(f, pc, s, s.Stack.Count);
            }

            switch (ins.Op)
            {
                case Op.Nop:
                case Op.TryEnter:
                case Op.TryLeave:
                    break;
                case Op.PushUndef:
                    s.Stack.Add(Constant(block, f, pc, default, TypeSet.Undefined));
                    break;
                case Op.PushNull:
                    s.Stack.Add(Constant(block, f, pc, JsValue.Null, TypeSet.Null));
                    break;
                case Op.PushTrue:
                case Op.PushFalse:
                    s.Stack.Add(Constant(block, f, pc, JsValue.FromBoolean(ins.Op == Op.PushTrue), TypeSet.Boolean));
                    break;
                case Op.PushInt:
                    s.Stack.Add(Constant(block, f, pc, JsValue.FromNumber(ins.A), TypeSet.Number));
                    break;
                case Op.PushConst:
                    s.Stack.Add(Constant(block, f, pc, code.Consts[ins.A], TypeOf(code.Consts[ins.A])));
                    break;
                case Op.Pop:
                    s.Pop();
                    break;
                case Op.Dup:
                    s.Stack.Add(s.Stack[^1]);
                    break;
                case Op.Dup2:
                    s.Stack.Add(s.Stack[^2]);
                    s.Stack.Add(s.Stack[^2]);
                    break;
                case Op.DupUnder:
                    s.Stack.Add(s.Stack[^2]);
                    break;
                case Op.Swap:
                    (s.Stack[^1], s.Stack[^2]) = (s.Stack[^2], s.Stack[^1]);
                    break;
                case Op.Rot3:
                case Op.Rot4:
                    {
                        int from = s.Stack.Count - (ins.Op == Op.Rot3 ? 3 : 4);
                        Node bottom = s.Stack[from];
                        s.Stack.RemoveAt(from);
                        s.Stack.Add(bottom);
                        break;
                    }

                case Op.LoadLocal:
                    s.Stack.Add(s.Locals[ins.A]);
                    break;
                case Op.StoreLocal:
                    s.Locals[ins.A] = s.Pop();
                    break;
                case Op.SetLocal:
                    s.Locals[ins.A] = s.Stack[^1];
                    break;
                case Op.InitLocalTdz:
                    s.Locals[ins.A] = Constant(block, f, pc, JsValue.Tdz, TypeSet.Any);
                    break;
                case Op.ChargeEnv:
                    Add(block, f, pc, IrOp.Alloc, Rep.None).Imm = ins.A;
                    break;
                case Op.LoadArg:
                    s.Stack.Add(ins.A < f.Arguments.Length ? f.Arguments[ins.A] : Constant(block, f, pc, default, TypeSet.Undefined));
                    break;
                case Op.LoadThis:
                    // An arrow's receiver is its maker's, and it may not be there yet.
                    s.Stack.Add(code.Kind == FunctionKind.Arrow ? Add(block, f, pc, IrOp.OuterThis, Rep.Tagged, f.Context.Function!) : f.This);
                    break;

                case Op.LoadLocalChecked:
                    Initialized(block, f, pc, s, s.Locals[ins.A]);
                    s.Stack.Add(s.Locals[ins.A]);
                    break;
                case Op.StoreLocalChecked:
                    Initialized(block, f, pc, s, s.Locals[ins.A]);
                    s.Locals[ins.A] = s.Pop();
                    break;
                case Op.StoreSlotChecked:
                    {
                        Node env = Scope(block, f, s, pc, ins.A);
                        Node old = Add(block, f, pc, IrOp.LoadSlot, Rep.Tagged, env);
                        old.Imm = ins.B;
                        Guard(block, f, pc, StateAt(f, pc, s, s.Stack.Count), IrOp.GuardInitialized, old);
                        Add(block, f, pc, IrOp.StoreSlot, Rep.None, env, s.Pop()).Imm = ins.B;
                        break;
                    }

                case Op.PushScope:
                case Op.CopyScope:
                    {
                        Node n = Add(block, f, pc, ins.Op == Op.PushScope ? IrOp.PushScope : IrOp.CopyScope, Rep.Env, s.Env!);
                        n.Imm = ins.A;
                        s.Env = n;
                        break;
                    }

                case Op.CheckObjectCoercibleDestructure:
                    {
                        // The interpreter throws the error, with the names it takes from the instruction.
                        Node g = Guard(block, f, pc, StateAt(f, pc, s, s.Stack.Count), IrOp.GuardType, s.Stack[^1]);
                        g.Imm = (int)(TypeSet.Any & ~(TypeSet.Undefined | TypeSet.Null));
                        s.Replace(s.Stack[^1], g);
                        break;
                    }

                case Op.PopScope:
                    s.Env = Scope(block, f, s, pc, 1);
                    break;
                case Op.ForInStart:
                    s.Stack.Add(Generic(block, f, pc, IrOp.ForInStart, s.Pop()));
                    break;
                case Op.ForInNext:
                    {
                        Node key = Generic(block, f, pc, IrOp.ForInNext, s.Stack[^1]);

                        // Past the last key the walk has been given up and its operand, popped next, is nothing.
                        State done = s.Copy();
                        done.Stack[^1] = Constant(block, f, pc, default, TypeSet.Undefined);
                        s.Stack.Add(key);
                        Branch(block, f, pc, key, 3, whenTrue: true, done, s, blocks[ins.A], blocks[pc + 1], exits);
                        return;
                    }

                case Op.MakeClosure:
                    s.Stack.Add(Generic(block, f, pc, IrOp.MakeClosure, s.Env!, f.Context.Function!));
                    break;
                case Op.StoreGlobal:
                    Generic(block, f, pc, IrOp.StoreGlobal, s.Pop()).Rep = Rep.None;
                    break;
                case Op.GetElemMethod:
                    {
                        Node key = s.Pop();
                        Node target = s.Pop();
                        s.Stack.Add(Generic(block, f, pc, IrOp.GetElem, target, key));
                        s.Stack.Add(target);
                        break;
                    }

                case Op.In:
                case Op.DeleteElem:
                    {
                        Node y = s.Pop();
                        s.Stack.Add(Generic(block, f, pc, IrOp.Operator, s.Pop(), y));
                        break;
                    }

                case Op.Throw:
                case Op.Rethrow:
                case Op.ThrowError:
                case Op.ThrowConstAssign:
                case Op.ThrowConstAssignLocal:
                    // Throwing is the interpreter's: it has the site, the stack and the handlers of the frames made on the way out.
                    Add(block, f, pc, IrOp.Deopt, Rep.None).State = f.Restart ?? StateAt(f, pc, s, s.Stack.Count);
                    return;

                case Op.LoadSlot:
                case Op.LoadSlotChecked:
                    {
                        Node n = Add(block, f, pc, ins.Op == Op.LoadSlot ? IrOp.LoadSlot : IrOp.LoadSlotChecked, Rep.Tagged, Scope(block, f, s, pc, ins.A));
                        n.Imm = ins.B;
                        s.Stack.Add(n);
                        break;
                    }

                case Op.StoreSlot:
                case Op.InitSlot:
                    {
                        Node env = Scope(block, f, s, pc, ins.A);
                        Add(block, f, pc, IrOp.StoreSlot, Rep.None, env, s.Pop()).Imm = ins.B;
                        break;
                    }

                case Op.GetProp:
                    s.Stack.Add(GetProperty(block, f, pc, s));
                    break;
                case Op.GetMethod:
                    {
                        // The guard's result stands for the receiver from here on, in the operand too.
                        Node value = GetProperty(block, f, pc, s, out Node receiver);
                        s.Stack.Add(value);
                        s.Stack.Add(receiver);
                        break;
                    }

                case Op.SetProp:
                case Op.SetPropStrict:
                    SetProperty(block, f, pc, s);
                    break;
                case Op.GetElem:
                    {
                        Node key = s.Pop();
                        s.Stack.Add(Generic(block, f, pc, IrOp.GetElem, s.Pop(), key));
                        break;
                    }

                case Op.SetElem:
                case Op.SetElemStrict:
                    {
                        Node value = s.Pop();
                        Node key = s.Pop();
                        Node target = s.Pop();
                        Add(block, f, pc, IrOp.SetElem, Rep.None, target, key, value).BytecodeOp = ins.Op;
                        s.Stack.Add(value);
                        break;
                    }

                case Op.LoadGlobal:
                    s.Stack.Add(Generic(block, f, pc, IrOp.LoadGlobal));
                    break;
                case Op.NewObject:
                case Op.NewArray:
                    {
                        Node n = Generic(block, f, pc, ins.Op == Op.NewObject ? IrOp.NewObject : IrOp.NewArray);
                        n.Type = ins.Op == Op.NewObject ? TypeSet.Object : TypeSet.Array;
                        s.Stack.Add(n);
                        break;
                    }

                case Op.ArrayPush:
                case Op.DefineField:
                    {
                        Node value = s.Pop();
                        Node n = Add(block, f, pc, ins.Op == Op.ArrayPush ? IrOp.ArrayPush : IrOp.DefineField, Rep.None, s.Stack[^1], value);
                        (n.Imm, n.Imm2, n.BytecodeOp) = (ins.A, ins.B, ins.Op);
                        break;
                    }

                case Op.Add:
                case Op.Sub:
                case Op.Mul:
                case Op.Div:
                case Op.Mod:
                case Op.BitAnd:
                case Op.BitOr:
                case Op.BitXor:
                case Op.Shl:
                case Op.Shr:
                case Op.UShr:
                case Op.Eq:
                case Op.Ne:
                case Op.StrictEq:
                case Op.StrictNe:
                case Op.Lt:
                case Op.Le:
                case Op.Gt:
                case Op.Ge:
                    s.Stack.Add(Binary(block, f, pc, s));
                    break;
                case Op.Neg:
                case Op.Plus:
                case Op.Not:
                case Op.BitNot:
                case Op.Typeof:
                case Op.DeleteProp:
                case Op.ToNumeric:
                case Op.Inc:
                case Op.Dec:
                    {
                        Node x = s.Pop();
                        s.Stack.Add(Generic(block, f, pc, IrOp.Operator, x));
                        break;
                    }

                case Op.Call:
                    block = Call(block, f, pc, s);
                    break;
                case Op.New:
                    {
                        var inputs = new Node[ins.A + 1];
                        for (int i = inputs.Length - 1; i >= 0; i--)
                        {
                            inputs[i] = s.Pop();
                        }

                        // As for a call: what lies below it.
                        FrameState at = StateAt(f, pc, s, s.Stack.Count);
                        Node n = Generic(block, f, pc, IrOp.Construct, inputs);
                        n.State = at;
                        s.Stack.Add(n);
                        break;
                    }

                case Op.Jmp:
                case Op.JmpBack:
                    if (ins.Op == Op.JmpBack)
                    {
                        Add(block, f, pc, IrOp.Fuel, Rep.None);
                        blocks[ins.A].IsLoopHeader = true;
                    }

                    Add(block, f, pc, IrOp.Jump, Rep.None);
                    Edge(block, s, blocks[ins.A], exits);
                    return;

                case Op.Return:
                case Op.ReturnUndef:
                    {
                        Node value = ins.Op == Op.Return ? s.Pop() : Constant(block, f, pc, default, TypeSet.Undefined);
                        if (f.Context.Parent is null)
                        {
                            Node done = Add(block, f, pc, IrOp.Return, Rep.None, value);
                            if (f.Scopes)
                            {
                                done.Inputs.Add(s.Env!);
                            }
                        }
                        else
                        {
                            f.Returns.Add((block, value, f.Scopes ? s.Env : null));
                        }

                        return;
                    }

                case Op.JmpIfFalse:
                case Op.JmpIfTrue:
                    {
                        Node c = s.Pop();
                        Branch(block, f, pc, c, 0, whenTrue: ins.Op == Op.JmpIfTrue, s, s, blocks[ins.A], blocks[pc + 1], exits);
                        return;
                    }

                case Op.JmpIfFalseKeep:
                case Op.JmpIfTrueKeep:
                case Op.JmpIfNotNullishKeep:
                case Op.JmpIfNotUndefKeep:
                    {
                        State fall = s.Copy();
                        Node c = fall.Pop();
                        int test = ins.Op == Op.JmpIfNotNullishKeep ? 1 : ins.Op == Op.JmpIfNotUndefKeep ? 2 : 0;
                        Branch(block, f, pc, c, test, whenTrue: ins.Op == Op.JmpIfTrueKeep, s, fall, blocks[ins.A], blocks[pc + 1], exits);
                        return;
                    }

                case Op.JmpNullishUndef:
                case Op.JmpNullishUndef2:
                    {
                        // On the jump the value (and with 2 the receiver above it) becomes one undefined.
                        int at = ins.Op == Op.JmpNullishUndef ? 1 : 2;
                        Node tested = s.Stack[^at];
                        State jump = s.Copy();
                        jump.Stack.RemoveRange(jump.Stack.Count - at, at);
                        jump.Stack.Add(Constant(block, f, pc, default, TypeSet.Undefined));
                        Branch(block, f, pc, tested, 1, whenTrue: false, jump, s, blocks[ins.A], blocks[pc + 1], exits);
                        return;
                    }

                case Op.JmpIfStrictEq:
                    {
                        Node y = s.Pop();
                        Node x = s.Pop();
                        Node equal = Generic(block, f, pc, IrOp.Operator, x, y);
                        Branch(block, f, pc, equal, 0, whenTrue: true, s, s, blocks[ins.A], blocks[pc + 1], exits);
                        return;
                    }

                default:
                    throw new InvalidOperationException("Unsupported instruction passed Supports: " + ins.Op);
            }
        }
    }

    /// <summary>
    /// Ends <paramref name="block"/> on a test of <paramref name="value"/> (0: truthiness, 1: nullish, 2: undefined). For truthiness the
    /// jump is taken when it is <paramref name="whenTrue"/>; the nullish and undefined jumps say which way by their instruction.
    /// </summary>
    private void Branch(Block block, Function f, int pc, Node value, int test, bool whenTrue, State jumped, State fell, Block jump, Block fall, Dictionary<Block, State[]> exits)
    {
        Node bit = Add(block, f, pc, IrOp.ToBoolean, Rep.Bit, value);
        bit.Imm = test;
        Add(block, f, pc, IrOp.Branch, Rep.None, bit);

        // Successor 0 is where the bit is 1. For test 1 and 2 the bit says "is nullish" / "is undefined"; for test 3, "is past the last key".
        bool jumpOnOne = test is 0 or 3 ? whenTrue : f.A.Ops[pc].Op is Op.JmpNullishUndef or Op.JmpNullishUndef2;
        Edge(block, jumpOnOne ? jumped : fell, jumpOnOne ? jump : fall, exits);
        Edge(block, jumpOnOne ? fell : jumped, jumpOnOne ? fall : jump, exits);
    }

    /// <summary>A test that a checked local holds a value; where it cannot be uninitialized the test is removed (Passes).</summary>
    private void Initialized(Block block, Function f, int pc, State s, Node value) =>
        s.Replace(value, Guard(block, f, pc, StateAt(f, pc, s, s.Stack.Count), IrOp.GuardInitialized, value));

    private Node Scope(Block block, Function f, State s, int pc, int hops)
    {
        if (hops == 0)
        {
            return s.Env!;
        }

        Node n = Add(block, f, pc, IrOp.ParentEnv, Rep.Env, s.Env!);
        n.Imm = hops;
        return n;
    }

    /// <summary>A node that does what the instruction does, with its operands A and B.</summary>
    private Node Generic(Block block, Function f, int pc, IrOp op, params Node[] inputs)
    {
        Instr ins = f.A.Ops[pc];
        Node n = Add(block, f, pc, op, Rep.Tagged, inputs);
        (n.Imm, n.Imm2, n.BytecodeOp) = (ins.A, ins.B, ins.Op);
        return n;
    }

    private Node Binary(Block block, Function f, int pc, State s)
    {
        FrameState before = StateAt(f, pc, s, s.Stack.Count);
        Node y = s.Pop();
        Node x = s.Pop();
        SiteFeedback seen = At(f.Context.Code, pc);

        // Speculate on numbers where only numbers were seen; a type already known needs no guard.
        // Not where one operand can never be a number: the test of the other would only be a guess about a concatenation.
        if (seen.Ran && seen.Left == TypeSet.Number && seen.Right == TypeSet.Number && !seen.Megamorphic
            && (x.Type & TypeSet.Number) != 0 && (y.Type & TypeSet.Number) != 0)
        {
            x = Number(x);
            y = Number(y);
        }

        return Generic(block, f, pc, IrOp.Operator, x, y);

        Node Number(Node value)
        {
            if (value.Type == TypeSet.Number)
            {
                return value;
            }

            Node g = Guard(block, f, pc, before, IrOp.GuardType, value);
            (g.Type, g.Imm) = (TypeSet.Number, (int)TypeSet.Number);
            s.Replace(value, g);
            return g;
        }
    }

    /// <summary>The one property every seen shape has in the same place, or null when the site is to be done the general way.</summary>
    private static SeenProperty? Same(in SiteFeedback seen, out Shape[] shapes)
    {
        shapes = [];
        if (!seen.Ran || seen.Megamorphic || seen.Properties is not { Length: > 0 } all)
        {
            return null;
        }

        // A hit on a prototype that has changed since says nothing any more: a guard made from it would fail at once. The cache
        // refills only for the receivers that come again, so such hits stay beside good ones.
        SeenProperty[] list = [.. all.Where(p => p.Holder is null || ReferenceEquals(p.Holder.Shape, p.HolderShape))];
        if (list.Length == 0)
        {
            return null;
        }

        SeenProperty first = list[0];
        foreach (SeenProperty p in list)
        {
            if (p.Slot != first.Slot || p.Holder != first.Holder || !ReferenceEquals(p.HolderShape, first.HolderShape))
            {
                return null;
            }

            // A dictionary receiver can take the name as its own without changing its Shape object.
            if (p.Holder is not null && p.Receiver.IsDictionary)
            {
                return null;
            }
        }

        shapes = [.. list.Select(p => p.Receiver).Distinct()];
        return first;
    }

    private Node GetProperty(Block block, Function f, int pc, State s) => GetProperty(block, f, pc, s, out _);

    private Node GetProperty(Block block, Function f, int pc, State s, out Node receiver)
    {
        FrameState before = StateAt(f, pc, s, s.Stack.Count);
        receiver = s.Pop();
        if (Same(At(f.Context.Code, pc), out Shape[] shapes) is not { } property)
        {
            return Generic(block, f, pc, IrOp.GetProp, receiver);
        }

        Node guarded = Guard(block, f, pc, before, IrOp.GuardShape, receiver);
        guarded.Shapes = shapes;
        guarded.Type &= TypeSet.AnyObject;
        s.Replace(receiver, guarded);
        receiver = guarded;
        Node holder = guarded;
        if (property.Holder is { } prototype)
        {
            Node g = Guard(block, f, pc, before, IrOp.GuardHolder);
            g.Value = JsValue.FromObject(prototype);
            g.Shapes = [property.HolderShape!];
            holder = Constant(block, f, pc, g.Value, TypeSet.AnyObject);
        }

        Node value = Add(block, f, pc, IrOp.LoadField, Rep.Tagged, holder);
        value.Imm = property.Slot;
        return value;
    }

    private void SetProperty(Block block, Function f, int pc, State s)
    {
        FrameState before = StateAt(f, pc, s, s.Stack.Count);
        Node value = s.Pop();
        Node target = s.Pop();
        if (Same(At(f.Context.Code, pc), out Shape[] shapes) is { Holder: null } property)
        {
            Node guarded = Guard(block, f, pc, before, IrOp.GuardShape, target);
            guarded.Shapes = shapes;
            guarded.Imm = 1;
            guarded.Type &= TypeSet.AnyObject;
            s.Replace(target, guarded);
            Add(block, f, pc, IrOp.StoreField, Rep.None, guarded, value).Imm = property.Slot;
        }
        else
        {
            Node n = Add(block, f, pc, IrOp.SetProp, Rep.None, target, value);
            Instr ins = f.A.Ops[pc];
            (n.Imm, n.Imm2, n.BytecodeOp) = (ins.A, ins.B, ins.Op);
        }

        s.Stack.Add(value);
    }

    // ---- calls ----

    /// <summary>Returns the block the code after the call goes in.</summary>
    private Block Call(Block block, Function f, int pc, State s)
    {
        int argc = f.A.Ops[pc].A;
        FrameState before = StateAt(f, pc, s, s.Stack.Count);
        var inputs = new Node[argc + 2];
        for (int i = inputs.Length - 1; i >= 0; i--)
        {
            inputs[i] = s.Pop();
        }

        // The state a caller's frame keeps during the call: what lies below the function, receiver and arguments.
        FrameState during = StateAt(f, pc, s, s.Stack.Count);
        SiteFeedback seen = At(f.Context.Code, pc);
        if (seen.Ran && !seen.Megamorphic && seen.Targets is [var target])
        {
            if (CallThrough(block, f, pc, before, inputs, target, seen.Forwarded) is { } through)
            {
                through.State = during;
                s.Stack.Add(through);
                return block;
            }

            if (target.Builtin is { } builtin && Builtins.ShortForms.Takes(builtin.Known, argc))
            {
                Node g = Guard(block, f, pc, before, IrOp.GuardBuiltin, inputs[0]);
                g.Value = JsValue.FromObject(builtin);
                inputs[0] = g;
                Node n = Add(block, f, pc, IrOp.CallBuiltin, Rep.Tagged, inputs);
                n.Value = g.Value;
                n.State = during;
                s.Stack.Add(n);
                return block;
            }

            if (target.Code is { } small && Leaf(f, small) is { } leaf)
            {
                Node g = Guard(block, f, pc, before, IrOp.GuardCallee, inputs[0]);
                g.Target = small;
                g.Type = TypeSet.Function;
                inputs[0] = g;
                return InlineLeaf(block, f, pc, s, small, leaf, inputs, before);
            }

            if (target.Code is { } callee && Inlinee(f, callee) is { } analysis)
            {
                Node g = Guard(block, f, pc, before, IrOp.GuardCallee, inputs[0]);
                g.Target = callee;
                g.Type = TypeSet.Function;
                inputs[0] = g;
                return Inline(block, f, pc, s, callee, analysis, inputs, during);
            }
        }

        Node call = Add(block, f, pc, IrOp.Call, Rep.Tagged, inputs);
        (call.Imm, call.Imm2, call.BytecodeOp) = (argc, f.A.Ops[pc].B, Op.Call);
        call.State = during;
        s.Stack.Add(call);
        return block;
    }

    /// <summary>
    /// <c>f.call(...)</c> of a built-in with a short form, made directly. Only where the compiled form of this function does the same
    /// (<see cref="GuessKind.CallOfBuiltin"/>): a short form that declines asks that form's plan whether it was called through
    /// <c>call</c>, which counts one level of nesting (<see cref="Vm.Jit.CalledThrough"/>).
    /// </summary>
    private Node? CallThrough(Block block, Function f, int pc, FrameState before, Node[] inputs, SeenTarget target, SeenTarget? forwarded)
    {
        if (target.Builtin is not { } call || forwarded?.Builtin is not { } function || inputs.Length < 3
            || f.Context.Code.GuessPlan is not { } plan || !plan.At(pc, out int cell, out _) || plan.KindOf(cell) != GuessKind.CallOfBuiltin
            || (KnownBuiltin)plan.ConstantOf(cell + 1) != function.Known || function.Known == KnownBuiltin.CharCodeAt
            || !Builtins.ShortForms.Takes(function.Known, inputs.Length - 3) || !ReferenceEquals(call.Realm, _agent?.Realm))
        {
            return null;
        }

        Node outer = Guard(block, f, pc, before, IrOp.GuardBuiltin, inputs[0]);
        outer.Value = JsValue.FromObject(call);
        inputs[0] = outer;
        Node inner = Guard(block, f, pc, before, IrOp.GuardBuiltin, inputs[1]);
        inner.Value = JsValue.FromObject(function);
        inputs[1] = inner;
        Node n = Add(block, f, pc, IrOp.CallBuiltin, Rep.Tagged, inputs);
        n.Value = inner.Value;
        n.Imm = 1;
        return n;
    }

    private Analysis? Inlinee(Function f, FunctionCode callee)
    {
        if (f.Context.Depth >= _maxDepth || _inlinedOps + callee.Ops.Length > MaxInlinedOps)
        {
            return null;
        }

        for (InlineContext? c = f.Context; c is not null; c = c.Parent)
        {
            if (c.Code == callee)
            {
                return null;
            }
        }

        return Shapeable(callee, root: false);
    }

    /// <summary>
    /// How <paramref name="callee"/> is analyzed where a call of it can be replaced by its body (see <see cref="Leaves"/>), else null.
    /// It is built on its own first, so that nothing is added to the caller's graph for a callee that turns out not to be one.
    /// </summary>
    private Analysis? Leaf(Function f, FunctionCode callee)
    {
        if (!_leaves || _inlinedOps + callee.Ops.Length > MaxInlinedOps)
        {
            return null;
        }

        if (!_leafAnswers.TryGetValue(callee, out Analysis? answer))
        {
            if (callee.Ops.Length <= MaxLeafOps && Shapeable(callee, root: false) is { } a
                && (callee.Strict || callee.Kind == FunctionKind.Arrow || !a.ReadsThis())
                && Build(callee, _feedback, 0, _agent) is { } alone)
            {
                Passes.Run(alone);
                answer = Leaves.Allows(alone) ? a : null;
            }

            _leafAnswers[callee] = answer;
        }

        return answer;
    }

    // The body of a leaf in place of its call. There is no activation: every way out of the body is one out of the caller before the
    // call, which the interpreter then makes, and what a call bills is billed where the body returns.
    private Block InlineLeaf(Block block, Function f, int pc, State s, FunctionCode callee, Analysis analysis, Node[] inputs, FrameState before)
    {
        _inlinedOps += callee.Ops.Length;
        _graph.Leaves++;
        var context = new InlineContext(callee, f.Context, pc) { Leaf = true, Function = inputs[0], Receiver = inputs[1] };
        var inner = new Function(context, analysis, analysis.FreeArity(), null) { Restart = before, This = inputs[1] };
        var args = new Node[inner.Arity];
        for (int i = 0; i < args.Length; i++)
        {
            args[i] = i + 2 < inputs.Length ? inputs[i + 2] : Constant(block, inner, 0, default, TypeSet.Undefined);
        }

        inner.Arguments = args;
        BuildBody(inner, block);

        Block after = _graph.NewBlock();
        _graph.Blocks.Add(after);
        var phi = _graph.NewNode(IrOp.Phi, Rep.Tagged);
        (phi.Context, phi.Pc, phi.Type) = (f.Context, pc, TypeSet.None);
        after.Phis.Add(phi);
        foreach ((Block from, Node value, _) in inner.Returns)
        {
            Node leave = Add(from, inner, value.Pc, IrOp.LeaveLeaf, Rep.None, inputs[0], inputs[1]);
            leave.State = null;
            Add(from, inner, value.Pc, IrOp.Jump, Rep.None).State = null;
            Connect(from, after);
            phi.Inputs.Add(value);
            phi.Type |= value.Type;
        }

        if (inner.Returns.Count == 0)
        {
            phi.Type = TypeSet.Any;
        }

        s.Stack.Add(phi);
        return after;
    }

    private Block Inline(Block block, Function f, int pc, State s, FunctionCode callee, Analysis analysis, Node[] inputs, FrameState during)
    {
        _inlinedOps += callee.Ops.Length;
        var context = new InlineContext(callee, f.Context, pc);
        _graph.MaxInlineDepth = Math.Max(_graph.MaxInlineDepth, context.Depth);
        var inner = new Function(context, analysis, analysis.FreeArity(), during);
        context.Function = inputs[0];
        context.Receiver = inputs[1];

        Node enter = _graph.NewNode(IrOp.EnterInline, Rep.Tagged, inputs[0], inputs[1]);
        (enter.Context, enter.Pc, enter.State) = (context, 0, during);
        block.Nodes.Add(enter);
        inner.This = enter;

        var args = new Node[inner.Arity];
        for (int i = 0; i < args.Length; i++)
        {
            args[i] = i + 2 < inputs.Length ? inputs[i + 2] : Constant(block, inner, 0, default, TypeSet.Undefined);
        }

        inner.Arguments = args;
        BuildBody(inner, block);

        Block after = _graph.NewBlock();
        _graph.Blocks.Add(after);
        var phi = _graph.NewNode(IrOp.Phi, Rep.Tagged);
        (phi.Context, phi.Pc, phi.Type) = (f.Context, pc, TypeSet.None);
        after.Phis.Add(phi);
        foreach ((Block from, Node value, Node? env) in inner.Returns)
        {
            Node leave = Add(from, inner, value.Pc, IrOp.LeaveInline, Rep.None);
            if (env is not null)
            {
                leave.Inputs.Add(env);
            }

            Add(from, inner, value.Pc, IrOp.Jump, Rep.None);
            Connect(from, after);
            phi.Inputs.Add(value);
            phi.Type |= value.Type;
        }

        if (inner.Returns.Count == 0)
        {
            // A callee that only throws or loops: what follows is not reached, and is built to keep the graph well formed.
            phi.Type = TypeSet.Any;
        }

        s.Stack.Add(phi);
        return after;
    }
}
