namespace RecursiveAI.OneEcma.Jit.Opt;

/// <summary>
/// Which local of the method each value of a graph is kept in. Values that are never live at the same time share one: the .NET JIT
/// stops compiling helpers into a method, and keeping values in registers, once the method has a few hundred locals, and a local
/// per value passes that in any function of some size.
/// </summary>
internal sealed class LocalPlan
{
    private readonly int[] _colors;

    private LocalPlan(int[] colors) => _colors = colors;

    /// <summary>The number of the local of a value among those of its representation; values with equal numbers are never live together.</summary>
    internal int this[Node node] => _colors[node.Id];

    /// <summary>
    /// <paramref name="resolve"/> gives the node whose value a node stands for, and <paramref name="held"/> says whether that one is
    /// kept in a local at all.
    /// </summary>
    internal static LocalPlan Of(Graph graph, Func<Node, Node> resolve, Func<Node, bool> held)
    {
        int count = graph.NodeCount;
        int words = (count + 63) / 64;
        var interferes = new ulong[count][];
        var values = new Node?[count];
        var pinned = new bool[count];
        var liveIn = new Dictionary<Block, ulong[]>();
        foreach (Block block in graph.Blocks)
        {
            liveIn[block] = new ulong[words];
        }

        var live = new ulong[words];
        for (bool changed = true; changed;)
        {
            changed = false;
            for (int i = graph.Blocks.Count - 1; i >= 0; i--)
            {
                Walk(graph.Blocks[i], record: false);
                ulong[] into = liveIn[graph.Blocks[i]];
                for (int w = 0; w < words; w++)
                {
                    changed |= (into[w] | live[w]) != into[w];
                    into[w] |= live[w];
                }
            }
        }

        foreach (Block block in graph.Blocks)
        {
            Walk(block, record: true);
        }

        // Greedy, in the order of the numbers. A value a handler reads has a local of its own: it is read after whatever threw.
        var colors = new int[count];
        Array.Fill(colors, -1);
        int own = count;
        var used = new HashSet<int>();
        for (int id = 0; id < count; id++)
        {
            if (values[id] is not { } value)
            {
                continue;
            }

            if (pinned[id])
            {
                colors[id] = own++;
                continue;
            }

            used.Clear();
            if (interferes[id] is { } others)
            {
                for (int other = 0; other < count; other++)
                {
                    if ((others[other >> 6] & (1UL << other)) != 0 && colors[other] >= 0 && values[other]!.Rep == value.Rep)
                    {
                        used.Add(colors[other]);
                    }
                }
            }

            int color = 0;
            while (used.Contains(color))
            {
                color++;
            }

            colors[id] = color;
        }

        return new LocalPlan(colors);

        // The values live into a block, from what its successors want; with `record`, also which values are live together.
        void Walk(Block block, bool record)
        {
            Array.Clear(live);
            foreach (Block next in block.Successors)
            {
                ulong[] into = liveIn[next];
                for (int w = 0; w < words; w++)
                {
                    live[w] |= into[w];
                }

                for (int p = 0; p < next.Predecessors.Count; p++)
                {
                    if (next.Predecessors[p] != block)
                    {
                        continue;
                    }

                    foreach (Node phi in next.Phis)
                    {
                        if (phi.Rep != Rep.None)
                        {
                            Use(phi.Inputs[p]);
                        }
                    }
                }
            }

            for (int i = block.Nodes.Count - 1; i >= 0; i--)
            {
                Node node = block.Nodes[i];
                bool defines = node.Rep != Rep.None && resolve(node) == node && held(node);
                if (defines)
                {
                    values[node.Id] = node;

                    // The result may be stored while the operands and the state are still to be read (a call that leaves).
                    Uses(node);
                    if (record)
                    {
                        Define(node);
                    }

                    live[node.Id >> 6] &= ~(1UL << node.Id);
                }

                Uses(node);
                if (record && node.Op == IrOp.CatchPoint)
                {
                    foreach (Node? value in node.State!.Values())
                    {
                        if (value is not null)
                        {
                            pinned[resolve(value).Id] = true;
                        }
                    }
                }
            }

            foreach (Node phi in block.Phis)
            {
                if (phi.Rep != Rep.None && resolve(phi) == phi)
                {
                    values[phi.Id] = phi;
                    live[phi.Id >> 6] |= 1UL << phi.Id;
                }
            }

            foreach (Node phi in block.Phis)
            {
                if (phi.Rep != Rep.None && resolve(phi) == phi)
                {
                    if (record)
                    {
                        Define(phi);
                    }
                }
            }

            foreach (Node phi in block.Phis)
            {
                live[phi.Id >> 6] &= ~(1UL << phi.Id);
            }
        }

        void Define(Node node)
        {
            ulong[] mine = interferes[node.Id] ??= new ulong[words];
            for (int w = 0; w < words; w++)
            {
                for (ulong bits = live[w]; bits != 0; bits &= bits - 1)
                {
                    int other = (w * 64) + System.Numerics.BitOperations.TrailingZeroCount(bits);
                    if (other != node.Id)
                    {
                        mine[other >> 6] |= 1UL << other;
                        (interferes[other] ??= new ulong[words])[node.Id >> 6] |= 1UL << node.Id;
                    }
                }
            }
        }

        void Uses(Node node)
        {
            foreach (Node input in node.Inputs)
            {
                Use(input);
            }

            if (node.State is { } state)
            {
                foreach (Node? value in state.Values())
                {
                    if (value is not null)
                    {
                        Use(value);
                    }
                }
            }

            // An inlined function's object is read by whatever in it asks for its own function.
            for (InlineContext? context = node.Context; context?.Parent is not null; context = context.Parent)
            {
                if (context.Function is { } function)
                {
                    Use(function);
                }
            }
        }

        void Use(Node input)
        {
            Node value = resolve(input);
            if (value.Rep != Rep.None && held(value))
            {
                live[value.Id >> 6] |= 1UL << value.Id;
            }
        }
    }
}
