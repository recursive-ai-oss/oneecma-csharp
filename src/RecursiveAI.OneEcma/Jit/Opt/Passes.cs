namespace RecursiveAI.OneEcma.Jit.Opt;

/// <summary>The passes over a built graph, in the order they run.</summary>
internal static class Passes
{
    internal static void Run(Graph graph)
    {
        RemoveUnreachable(graph);
        RemoveTrivialPhis(graph);
        InferTypes(graph);
        RemoveProvenTypeGuards(graph);
        RemoveProvenInitialized(graph);
        SpecializeNumbers(graph);
        UnboxPhis(graph);
        SetEffects(graph);
        RemoveRedundantGuards(graph);
        RemoveDeadNodes(graph);
    }

    private static IEnumerable<Node> All(Graph graph) => graph.Blocks.SelectMany(b => b.Phis.Concat(b.Nodes));

    internal static void RemoveUnreachable(Graph graph)
    {
        var reached = new HashSet<Block> { graph.Blocks[0] };
        var work = new Stack<Block>(reached);
        while (work.Count > 0)
        {
            foreach (Block next in work.Pop().Successors)
            {
                if (reached.Add(next))
                {
                    work.Push(next);
                }
            }
        }

        foreach (Block block in reached)
        {
            for (int i = block.Predecessors.Count - 1; i >= 0; i--)
            {
                if (!reached.Contains(block.Predecessors[i]))
                {
                    block.Predecessors.RemoveAt(i);
                    foreach (Node phi in block.Phis)
                    {
                        phi.Inputs.RemoveAt(i);
                    }
                }
            }
        }

        graph.Blocks.RemoveAll(b => !reached.Contains(b));
    }

    // ---- replacing nodes ----

    private static Node Resolve(Dictionary<Node, Node> replaced, Node n)
    {
        while (replaced.TryGetValue(n, out Node? with))
        {
            n = with;
        }

        return n;
    }

    /// <summary>Puts each replaced node's substitute wherever it was used (inputs, frame states, inlined contexts) and takes it out.</summary>
    private static void Apply(Graph graph, Dictionary<Node, Node> replaced)
    {
        if (replaced.Count == 0)
        {
            return;
        }

        var states = new HashSet<FrameState>();
        var contexts = new HashSet<InlineContext>();
        foreach (Block block in graph.Blocks)
        {
            block.Phis.RemoveAll(replaced.ContainsKey);
            block.Nodes.RemoveAll(replaced.ContainsKey);
            foreach (Node n in block.Phis.Concat(block.Nodes))
            {
                for (int i = 0; i < n.Inputs.Count; i++)
                {
                    n.Inputs[i] = Resolve(replaced, n.Inputs[i]);
                }

                for (FrameState? s = n.State; s is not null && states.Add(s); s = s.Caller)
                {
                    for (int i = 0; i < s.Locals.Length; i++)
                    {
                        if (s.Locals[i] is { } local)
                        {
                            s.Locals[i] = Resolve(replaced, local);
                        }
                    }

                    for (int i = 0; i < s.Stack.Length; i++)
                    {
                        s.Stack[i] = Resolve(replaced, s.Stack[i]);
                    }

                    for (int i = 0; i < s.Args.Length; i++)
                    {
                        s.Args[i] = Resolve(replaced, s.Args[i]);
                    }

                    s.Env = s.Env is { } env ? Resolve(replaced, env) : null;
                }

                if (contexts.Add(n.Context))
                {
                    n.Context.Function = n.Context.Function is { } f ? Resolve(replaced, f) : null;
                    n.Context.Receiver = n.Context.Receiver is { } r ? Resolve(replaced, r) : null;
                }
            }
        }
    }

    internal static void RemoveTrivialPhis(Graph graph)
    {
        var replaced = new Dictionary<Node, Node>();
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (Node phi in graph.Blocks.SelectMany(b => b.Phis))
            {
                if (replaced.ContainsKey(phi))
                {
                    continue;
                }

                Node? only = null;
                bool one = true;
                foreach (Node input in phi.Inputs)
                {
                    Node value = Resolve(replaced, input);
                    if (value != phi && value != only)
                    {
                        one = only is null;
                        only = value;
                        if (!one)
                        {
                            break;
                        }
                    }
                }

                if (one && only is not null)
                {
                    replaced[phi] = only;
                    changed = true;
                }
            }
        }

        Apply(graph, replaced);
    }

    // ---- types ----

    private const TypeSet Numeric = TypeSet.Number | TypeSet.BigInt;

    /// <summary>The types an operator, a phi or a guard can give, from those of its inputs: the least solution, so that loops keep what they keep.</summary>
    internal static void InferTypes(Graph graph)
    {
        Node[] derived = [.. All(graph).Where(n => n.Op is IrOp.Phi or IrOp.Operator or IrOp.GuardType or IrOp.GuardInitialized or IrOp.GuardShape or IrOp.GuardBuiltin)];
        foreach (Node n in derived)
        {
            n.Type = TypeSet.None;
        }

        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (Node n in derived)
            {
                TypeSet type = n.Op switch
                {
                    IrOp.Phi => n.Inputs.Aggregate(TypeSet.None, (t, i) => t | i.Type),
                    IrOp.GuardType => n.Inputs[0].Type & (TypeSet)n.Imm,
                    IrOp.GuardInitialized => n.Inputs[0].Type,
                    IrOp.GuardShape => n.Inputs[0].Type & TypeSet.AnyObject,
                    IrOp.GuardBuiltin => TypeSet.Function,
                    _ => Result(n),
                };
                if ((type | n.Type) != n.Type)
                {
                    n.Type |= type;
                    changed = true;
                }
            }
        }
    }

    /// <summary>
    /// Drops type guards of values that can only be what they test for. A loop's counter is such a value even when it goes through its
    /// own guard: the types are the least solution, and a guard passes on no more than its input has.
    /// </summary>
    internal static void RemoveProvenTypeGuards(Graph graph) =>
        Apply(graph, All(graph).Where(n => n.Op == IrOp.GuardType && (n.Inputs[0].Type & ~(TypeSet)n.Imm) == 0).ToDictionary(n => n, n => n.Inputs[0]));

    /// <summary>Drops initialization tests of values that no uninitialized binding can have reached.</summary>
    internal static void RemoveProvenInitialized(Graph graph)
    {
        var maybe = new HashSet<Node>(All(graph).Where(n => n.Op == IrOp.Constant && n.Value.IsTdz));
        bool changed = maybe.Count > 0;
        while (changed)
        {
            changed = false;
            foreach (Node phi in graph.Blocks.SelectMany(b => b.Phis))
            {
                changed |= phi.Inputs.Exists(maybe.Contains) && maybe.Add(phi);
            }
        }

        // A slot read for a checked store holds what the binding holds, which may be nothing yet. A test of a tested value stays:
        // the pass over repeated guards takes it.
        Apply(graph, All(graph).Where(n => n.Op == IrOp.GuardInitialized && !maybe.Contains(n.Inputs[0])
                && n.Inputs[0].Op is not (IrOp.LoadSlot or IrOp.GuardInitialized))
            .ToDictionary(n => n, n => n.Inputs[0]));
    }

    private static TypeSet Result(Node n)
    {
        TypeSet a = n.Inputs[0].Type;
        TypeSet b = n.Inputs.Count > 1 ? n.Inputs[1].Type : a;
        if (a == TypeSet.None || b == TypeSet.None)
        {
            return TypeSet.None;
        }

        bool numbers = a == TypeSet.Number && b == TypeSet.Number;
        return n.BytecodeOp switch
        {
            Op.Eq or Op.Ne or Op.StrictEq or Op.StrictNe or Op.Lt or Op.Le or Op.Gt or Op.Ge or Op.Not or Op.JmpIfStrictEq => TypeSet.Boolean,
            Op.Typeof => TypeSet.String,
            Op.In or Op.DeleteProp or Op.DeleteElem => TypeSet.Boolean,
            Op.Plus or Op.UShr => TypeSet.Number,
            Op.Add => numbers ? TypeSet.Number : Numeric | TypeSet.String,
            _ => numbers ? TypeSet.Number : Numeric,
        };
    }

    /// <summary>
    /// Arithmetic and comparisons of values known to be numbers are done on doubles. The operator's node becomes the value again (a
    /// <see cref="IrOp.Box"/> or <see cref="IrOp.BoxBit"/>), so its uses stay; an unboxing of a boxed double is that double.
    /// </summary>
    internal static void SpecializeNumbers(Graph graph)
    {
        var replaced = new Dictionary<Node, Node>();
        foreach (Block block in graph.Blocks)
        {
            for (int i = 0; i < block.Nodes.Count; i++)
            {
                Node n = block.Nodes[i];
                if (n.Op != IrOp.Operator || n.Inputs.Count is < 1 or > 2 || n.Inputs.Any(input => input.Type != TypeSet.Number))
                {
                    continue;
                }

                if (n.Inputs.Count == 1)
                {
                    // What a loop counter is stepped by. A number is its own numeric value, and a step of it is an addition.
                    if (n.BytecodeOp == Op.ToNumeric)
                    {
                        replaced[n] = n.Inputs[0];
                    }
                    else if (n.BytecodeOp is Op.Inc or Op.Dec)
                    {
                        Node one = Make(IrOp.Constant, Rep.Tagged);
                        (one.Value, one.Type) = (JsValue.FromNumber(1), TypeSet.Number);
                        Box(Make(n.BytecodeOp == Op.Inc ? IrOp.FAdd : IrOp.FSub, Rep.Float64, Unboxed(n.Inputs[0]), Unboxed(one)));
                    }

                    continue;
                }

                IrOp arithmetic = n.BytecodeOp switch { Op.Add => IrOp.FAdd, Op.Sub => IrOp.FSub, Op.Mul => IrOp.FMul, Op.Div => IrOp.FDiv, Op.Mod => IrOp.FMod, _ => IrOp.Operator };
                bool compare = n.BytecodeOp is Op.Eq or Op.Ne or Op.StrictEq or Op.StrictNe or Op.Lt or Op.Le or Op.Gt or Op.Ge or Op.JmpIfStrictEq;
                if (arithmetic == IrOp.Operator && !compare)
                {
                    continue;
                }

                Node a = Unboxed(n.Inputs[0]);
                Node b = Unboxed(n.Inputs[1]);
                Node result = Make(compare ? IrOp.FCompare : arithmetic, compare ? Rep.Bit : Rep.Float64, a, b);
                result.BytecodeOp = n.BytecodeOp;
                Box(result);

                void Box(Node value)
                {
                    n.Op = value.Rep == Rep.Bit ? IrOp.BoxBit : IrOp.Box;
                    n.Inputs.Clear();
                    n.Inputs.Add(value);
                }

                Node Unboxed(Node value) => value.Op == IrOp.Box ? value.Inputs[0] : Make(IrOp.Unbox, Rep.Float64, value);

                Node Make(IrOp op, Rep rep, params Node[] inputs)
                {
                    Node made = graph.NewNode(op, rep, inputs);
                    (made.Context, made.Pc) = (n.Context, n.Pc);
                    block.Nodes.Insert(i++, made);
                    return made;
                }
            }
        }

        // A branch on a comparison of numbers takes its bit; no boolean value is made to be tested.
        foreach (Node n in All(graph))
        {
            if (n is { Op: IrOp.ToBoolean, Imm: 0 } && n.Inputs[0].Op == IrOp.BoxBit)
            {
                replaced[n] = n.Inputs[0].Inputs[0];
            }
        }

        Apply(graph, replaced);
    }

    /// <summary>
    /// Keeps a number that is merged, a loop's counter or sum, as a double: the phi takes the double of each input, and arithmetic reads
    /// it as it is. Where the value is wanted tagged again, the backend makes it from the double, as of any other.
    /// </summary>
    internal static void UnboxPhis(Graph graph)
    {
        var numbers = new HashSet<Node>(graph.Blocks.SelectMany(b => b.Phis).Where(p => p.Rep == Rep.Tagged && p.Type == TypeSet.Number));
        if (numbers.Count == 0)
        {
            return;
        }

        // Only those that arithmetic touches, directly or through one another, gain by it.
        var wanted = new HashSet<Node>(numbers.Where(p => p.Inputs.Exists(i => i.Op == IrOp.Box)));
        wanted.UnionWith(All(graph).Where(n => n.Op == IrOp.Unbox).Select(n => n.Inputs[0]).Where(numbers.Contains));
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (Node phi in numbers)
            {
                foreach (Node input in phi.Inputs.Where(numbers.Contains))
                {
                    if (wanted.Contains(phi) != wanted.Contains(input))
                    {
                        changed = wanted.Add(phi) | wanted.Add(input);
                    }
                }
            }
        }

        foreach (Node phi in wanted)
        {
            phi.Rep = Rep.Float64;
            for (int i = 0; i < phi.Inputs.Count; i++)
            {
                if (phi.Inputs[i] is { Op: IrOp.Box } box)
                {
                    phi.Inputs[i] = box.Inputs[0];
                }
            }
        }

        Apply(graph, All(graph).Where(n => n.Op == IrOp.Unbox && wanted.Contains(n.Inputs[0])).ToDictionary(n => n, n => n.Inputs[0]));
    }

    // ---- effects ----

    private const TypeSet Primitive = TypeSet.Any & ~TypeSet.AnyObject;

    internal static void SetEffects(Graph graph)
    {
        foreach (Node n in All(graph))
        {
            n.Effects = n.Op switch
            {
                IrOp.LoadSlot or IrOp.LoadField => Effects.ReadsMemory,
                IrOp.LoadSlotChecked or IrOp.OuterThis => Effects.ReadsMemory | Effects.CanThrow,
                IrOp.StoreSlot or IrOp.StoreField => Effects.WritesMemory,
                IrOp.NewObject or IrOp.NewArray or IrOp.PushScope or IrOp.CopyScope or IrOp.MakeClosure or IrOp.Fuel or IrOp.Alloc or IrOp.EnterInline or IrOp.LeaveLeaf => Effects.CanThrow,
                IrOp.GetProp or IrOp.SetProp or IrOp.GetElem or IrOp.SetElem or IrOp.LoadGlobal or IrOp.StoreGlobal or IrOp.ForInStart or IrOp.ForInNext
                    or IrOp.Call or IrOp.Construct => Effects.CallsOut | Effects.CanThrow | Effects.ReadsMemory | Effects.WritesMemory,
                // These fill a literal that nothing else has seen yet: no fact about any other object changes.
                IrOp.ArrayPush or IrOp.DefineField => Effects.WritesMemory | Effects.CanThrow,
                IrOp.CallBuiltin => Of((NativeFunction)n.Value.Ref!),
                // An operator on an object may call its conversion methods; on primitives it can still throw (BigInt, Symbol) or bill.
                IrOp.Operator => n.BytecodeOp is Op.Not or Op.Typeof ? Effects.None
                    // These reach a proxy's traps, and a delete changes a shape.
                    : n.BytecodeOp is Op.In or Op.DeleteProp or Op.DeleteElem ? Effects.CallsOut | Effects.CanThrow | Effects.WritesMemory
                    : n.Inputs.All(i => (i.Type & ~Primitive) == 0) || n.BytecodeOp is Op.StrictEq or Op.StrictNe or Op.JmpIfStrictEq ? Effects.CanThrow
                    : Effects.CallsOut | Effects.CanThrow,
                IrOp.Constant or IrOp.Param or IrOp.Callee or IrOp.Receiver or IrOp.Phi or IrOp.FunctionEnv or IrOp.ParentEnv or IrOp.ToBoolean
                    or IrOp.GuardType or IrOp.GuardInitialized or IrOp.GuardShape or IrOp.GuardHolder or IrOp.GuardCallee or IrOp.GuardBuiltin or IrOp.GuardStress
                    or IrOp.Unbox or IrOp.Box or IrOp.FAdd or IrOp.FSub or IrOp.FMul or IrOp.FDiv or IrOp.FMod or IrOp.FNeg or IrOp.FCompare or IrOp.SameValue
                    or IrOp.BitNot or IrOp.BoxBit or IrOp.LeaveInline or IrOp.Jump or IrOp.Branch or IrOp.Return or IrOp.CatchPoint or IrOp.Deopt
                    or IrOp.Unreachable => Effects.None,
                // An operation that is not listed may do anything: its method then needs a catch point for it under a handler, and no
                // fact is kept across it. Listing it above or with fewer effects is a claim about its lowering.
                _ => Effects.Everything,
            };
        }

        static Effects Of(NativeFunction fn) => fn.Known is KnownBuiltin.IsArray or KnownBuiltin.ObjectIs or KnownBuiltin.MapGet or KnownBuiltin.MapHas
            ? Effects.CanThrow | Effects.ReadsMemory
            : Effects.Everything;
    }

    // ---- redundant guards ----

    private static bool IsGuard(IrOp op) => op is IrOp.GuardType or IrOp.GuardInitialized or IrOp.GuardShape or IrOp.GuardHolder or IrOp.GuardCallee or IrOp.GuardBuiltin or IrOp.GuardStress;

    /// <summary>What a passed guard says, about the value under any guards on it. Object is the holder for <see cref="IrOp.GuardHolder"/>.</summary>
    private readonly record struct Fact(IrOp Kind, object Subject, object Expected, int Imm);

    private static Fact FactOf(Node g)
    {
        Node? value = g.Inputs.Count > 0 ? g.Inputs[0] : null;
        while (value is not null && IsGuard(value.Op))
        {
            value = value.Inputs[0];
        }

        return g.Op switch
        {
            IrOp.GuardType => new Fact(g.Op, value!, g.Imm, 0),
            IrOp.GuardShape => new Fact(g.Op, value!, string.Join(',', g.Shapes!.Select(s => s.Id)), g.Imm),
            IrOp.GuardHolder => new Fact(g.Op, g.Value.Ref!, g.Shapes![0], 0),
            IrOp.GuardInitialized => new Fact(g.Op, value!, g.Op, 0),
            IrOp.GuardCallee => new Fact(g.Op, value!, g.Target!, 0),
            _ => new Fact(g.Op, value!, g.Value.Ref!, 0),
        };
    }

    // A value keeps its type and identity; what an object holds lasts until something runs that could change it.
    private static bool Lasting(Fact f) => f.Kind is IrOp.GuardType or IrOp.GuardInitialized or IrOp.GuardCallee or IrOp.GuardBuiltin;

    /// <summary>
    /// Forward over the blocks to a fixed point: a fact holds at a point when every way there passed its guard and nothing since could
    /// undo it. A guard of a fact that holds is dropped and its value used directly.
    /// </summary>
    internal static void RemoveRedundantGuards(Graph graph)
    {
        var outs = new Dictionary<Block, HashSet<Fact>>();
        HashSet<Fact> In(Block block)
        {
            HashSet<Fact>? facts = null;
            foreach (Block from in block.Predecessors)
            {
                // A predecessor not yet visited (a back edge on the first round) takes nothing away.
                if (outs.TryGetValue(from, out HashSet<Fact>? had))
                {
                    if (facts is null)
                    {
                        facts = [.. had];
                    }
                    else
                    {
                        facts.IntersectWith(had);
                    }
                }
            }

            return facts ?? [];
        }

        static void Step(HashSet<Fact> facts, Node n)
        {
            if (IsGuard(n.Op) && n.Op != IrOp.GuardStress)
            {
                facts.Add(FactOf(n));
            }
            else if ((n.Effects & Effects.CallsOut) != 0)
            {
                facts.RemoveWhere(f => !Lasting(f));
            }
        }

        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (Block block in graph.Blocks)
            {
                HashSet<Fact> facts = In(block);
                foreach (Node n in block.Nodes)
                {
                    Step(facts, n);
                }

                if (!outs.TryGetValue(block, out HashSet<Fact>? had) || !had.SetEquals(facts))
                {
                    outs[block] = facts;
                    changed = true;
                }
            }
        }

        var replaced = new Dictionary<Node, Node>();
        var dropped = new HashSet<Node>();
        foreach (Block block in graph.Blocks)
        {
            HashSet<Fact> facts = In(block);
            foreach (Node n in block.Nodes)
            {
                if (IsGuard(n.Op) && n.Op != IrOp.GuardStress && facts.Contains(FactOf(n)))
                {
                    if (n.Inputs.Count > 0)
                    {
                        replaced[n] = n.Inputs[0];
                    }
                    else
                    {
                        dropped.Add(n);
                    }
                }

                Step(facts, n);
            }
        }

        foreach (Block block in graph.Blocks)
        {
            block.Nodes.RemoveAll(dropped.Contains);
        }

        Apply(graph, replaced);
    }

    // ---- dead nodes ----

    internal static void RemoveDeadNodes(Graph graph)
    {
        var live = new HashSet<Node>();
        var work = new Stack<Node>();
        var states = new HashSet<FrameState>();

        void Keep(Node n)
        {
            if (live.Add(n))
            {
                work.Push(n);
            }
        }

        foreach (Block block in graph.Blocks)
        {
            foreach (Node n in block.Nodes)
            {
                if (n == block.Terminator || IsGuard(n.Op) || n.Op is IrOp.LeaveInline or IrOp.CatchPoint || (n.Effects & (Effects.CanThrow | Effects.CallsOut | Effects.WritesMemory)) != 0)
                {
                    Keep(n);
                }
            }
        }

        while (work.Count > 0)
        {
            Node n = work.Pop();
            foreach (Node input in n.Inputs)
            {
                Keep(input);
            }

            for (FrameState? s = n.State; s is not null && states.Add(s); s = s.Caller)
            {
                foreach (Node? v in s.Locals)
                {
                    if (v is not null)
                    {
                        Keep(v);
                    }
                }

                foreach (Node v in s.Stack)
                {
                    Keep(v);
                }

                foreach (Node v in s.Args)
                {
                    Keep(v);
                }

                if (s.Env is { } env)
                {
                    Keep(env);
                }
            }
        }

        foreach (Block block in graph.Blocks)
        {
            block.Phis.RemoveAll(n => !live.Contains(n));
            block.Nodes.RemoveAll(n => !live.Contains(n));
        }
    }
}
