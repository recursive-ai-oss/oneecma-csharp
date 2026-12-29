using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Reflection.Emit;

namespace RecursiveAI.OneEcma.Jit.Opt;

// FROM THE GRAPH TO IL.
//
// The method has the frameless form's signature, with the OptData as the unused first argument that form has: (data, agent, function,
// this, parameters...). Its prologue, returns and calls are that form's (Translator.FreeBody), so whoever calls it cannot tell them
// apart. Every value node has a local of its representation; constants and parameters are loaded where they are used. Blocks are
// written in the graph's order and phis are moved on the edges. What a guard fails to goes to a stub after the code, which stores the
// values of the frame state and leaves.

/// <summary>The optimizing tier's code generator.</summary>
internal sealed class Backend : IBackend
{
    // Methods by what they are made of, shared by the engines of the process: a page's next frame runs the same scripts again and binds
    // what was compiled for the last one. A null method is one the JIT would not optimize.
    private const int Capacity = 1024;

    private static readonly ConcurrentDictionary<IlCode, Lazy<DynamicMethod?>> Methods = new();

    /// <summary>Methods assembled by the process so far.</summary>
    internal static int Assembled;

    /// <summary>Whether a method not compiled yet is compiled on a pool thread; null: as the engine compiles.</summary>
    internal bool? Background;

    // A method that fails on a pool thread has nobody to throw to, and the code goes on as it was: without these, invalid IL would
    // never be seen.
    private int _failures;

    /// <summary>Methods of this backend that failed to compile on a pool thread.</summary>
    internal int BackgroundFailures => Volatile.Read(ref _failures);

    /// <summary>The last of those failures.</summary>
    internal Exception? BackgroundFailure { get; private set; }

    [RequiresDynamicCode("Emits IL.")]
    public Delegate? Compile(Graph graph, OptData data)
    {
        IlCode written;
        try
        {
            written = new Emission(graph, data).Write();
        }
        catch (Unsupported)
        {
            return null;
        }

        if (Methods.Count >= Capacity)
        {
            Methods.Clear();
        }

        string name = "js:" + graph.Root.Code.Name + "~optimized";
        Lazy<DynamicMethod?> method = Methods.GetOrAdd(written, code => new Lazy<DynamicMethod?>(() => Assemble(code, name)));
        Type type = data.Baseline.GetType();
        if (method.IsValueCreated || !(Background ?? Agent.CurrentOrNull?.CompileInBackground ?? false))
        {
            return method.Value?.CreateDelegate(type, data);
        }

        // Nothing of the engine is touched off its thread: the IL is written down, and the data is complete.
        data.Pending = true;
        int epoch = data.Code.OptEpoch;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                if (method.Value?.CreateDelegate(type, data) is { } compiled)
                {
                    System.Runtime.CompilerServices.RuntimeHelpers.PrepareDelegate(compiled);

                    // Only over the form it was made to replace, and not after a discard: what it guesses at may belong to a released realm.
                    lock (data.Code)
                    {
                        if (data.Code.OptEpoch == epoch)
                        {
                            Interlocked.CompareExchange(ref data.Code.Free, compiled, data.Baseline);
                        }
                    }
                }
            }
            // As for the compiled tier (CodeCache.Request): the code keeps what it has.
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                BackgroundFailure = e;
                Interlocked.Increment(ref _failures);
            }
        });
        return null;
    }

    [RequiresDynamicCode("Emits IL.")]
    private static DynamicMethod? Assemble(IlCode code, string name)
    {
        Profiling.UniqueName(ref name);
        Interlocked.Increment(ref Assembled);
        return code.Assemble(name);
    }

    /// <summary>The graph holds something there is no IL for yet.</summary>
    private sealed class Unsupported : Exception;

    [RequiresDynamicCode("Emits IL.")]
    private sealed class Emission
    {
        private const BindingFlags Members = BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        private static readonly FieldInfo DataConstants = typeof(OptData).GetField("Constants", Members)!;
        private static readonly FieldInfo FunctionCodeOf = typeof(ScriptFunction).GetField("Code", Members)!;
        private static readonly FieldInfo FunctionEnvOf = typeof(ScriptFunction).GetField("Env", Members)!;
        private static readonly FieldInfo FunctionRealm = typeof(JsFunction).GetField("Realm", Members)!;
        private static readonly FieldInfo AgentRealm = typeof(Agent).GetField("Realm", Members)!;
        private static readonly FieldInfo AgentFuel = typeof(Agent).GetField("Fuel", Members)!;
        private static readonly FieldInfo AgentAlarm = typeof(Agent).GetField("Alarm", Members)!;
        private static readonly FieldInfo ActPc = typeof(Act).GetField("Pc", Members)!;
        private static readonly FieldInfo EnvParent = typeof(Env).GetField("Parent", Members)!;
        private static readonly FieldInfo ObjectShape = typeof(JsObject).GetField("Shape", Members)!;
        private static readonly MethodInfo AlarmRung = typeof(Alarm).GetProperty("Rung", Members)!.GetMethod!;
        private static readonly MethodInfo SlowWrite = typeof(JsObject).GetProperty("SlowWrite", Members)!.GetMethod!;
        private static readonly MethodInfo Alloc = typeof(Agent).GetMethod("Alloc", Members)!;
        private static readonly MethodInfo CopyValue = typeof(JsValue).GetMethod("Copy", Members)!;

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, MethodInfo> Helpers = new();

        private readonly Graph _graph;
        private readonly OptData _data;
        private readonly int _arity;
        private readonly IlCode _il;
        private readonly Lowering _low;

        private readonly Var?[] _values;
        private readonly Dictionary<Block, Target> _labels = [];
        private readonly Dictionary<InlineContext, Var> _acts = [];
        private readonly Dictionary<InlineContext, Var> _codes = [];
        private readonly List<object> _constants = [];
        private readonly List<DeoptPoint> _points = [];

        // The exits, written after the code.
        private readonly List<(Target Target, int Point, FrameState State, bool AtCall)> _exits = [];
        private readonly List<(int Pc, int Point, FrameState State)> _catches = [];

        // Where a value's object is at hand, typed: the guards that put it there, by the value and the block.
        private readonly Dictionary<Node, List<(Block Block, Var Object)>> _objects = [];
        private readonly Dictionary<Block, Block> _dominators = [];

        private Block _block = null!;

        internal Emission(Graph graph, OptData data)
        {
            _graph = graph;
            _data = data;
            _arity = Array.IndexOf(Vm.Jit.FreeTypes, data.Baseline.GetType());
            if (_arity < 0 || _arity > Analysis.MaxFreeArity)
            {
                throw new Unsupported();
            }

            _il = new IlCode(_arity);
            _low = new Lowering(_il);
            _values = new Var?[graph.NodeCount];
        }

        internal IlCode Write()
        {
            Dominators();
            foreach (Block block in _graph.Blocks)
            {
                _labels[block] = _il.DefineLabel();
            }

            Target noRoom = _il.DefineLabel();
            Prologue(noRoom);

            // With handlers, all of the method after its prologue is in one try block: where it was is read from the root's record.
            bool catches = _graph.Blocks.Any(b => b.Nodes.Any(n => n.Op == IrOp.CatchPoint));
            Var? result = null, caught = null;
            Target ret = default, handle = default;
            if (catches)
            {
                (result, caught, ret, handle) = (_il.DeclareLocal(typeof(JsValue)), _il.DeclareLocal(typeof(JsException)), _il.DefineLabel(), _il.DefineLabel());
                _il.BeginTry(result, ret);
            }

            for (int i = 0; i < _graph.Blocks.Count; i++)
            {
                _block = _graph.Blocks[i];
                _il.MarkLabel(_labels[_block]);
                Block? next = i + 1 < _graph.Blocks.Count ? _graph.Blocks[i + 1] : null;
                foreach (Node node in _block.Nodes)
                {
                    Emit(node, next);
                }
            }

            // The exits made so far are inside the try block with what jumps to them.
            foreach ((Target label, int point, FrameState state, bool atCall) in _exits)
            {
                Exit(label, point, state, atCall);
            }

            if (catches)
            {
                _il.BeginCatch(typeof(JsException));
                _il.Emit(OpCodes.Stloc, caught!);
                _il.Emit(OpCodes.Leave, handle);
                _il.EndTry();
                _il.MarkLabel(ret);
                _il.Emit(OpCodes.Ldloc, result!);
                _il.Emit(OpCodes.Ret);
                Catches(handle, caught!);
            }

            NoRoom(noRoom);

            _data.Constants = [.. _constants];
            _data.Points = [.. _points];
            return _il;
        }

        // ---- the frame of the method ----

        private void Prologue(Target noRoom)
        {
            FunctionCode code = _graph.Root.Code;
            _il.Emit(OpCodes.Ldarg_1);
            _il.Emit(OpCodes.Ldarg_2);
            Call(nameof(Vm.Jit.FreeCharge));
            if (!code.Strict && code.Kind != FunctionKind.Arrow)
            {
                _il.Emit(OpCodes.Ldarg_2);
                _il.Emit(OpCodes.Ldarg_3);
                Call(ReadsThis(code) ? nameof(Vm.Jit.FreeSloppyThis) : nameof(Vm.Jit.FreeSloppyUnread));
                _il.Emit(OpCodes.Starg_S, (byte)3);
            }

            // About what the method takes of the host stack: a value is 16 bytes and the JIT keeps some twice.
            int frame = Agent.FrameMargin + (_graph.NodeCount * 32);
            _il.Emit(OpCodes.Ldarg_1);
            _il.Emit(OpCodes.Ldarg_2);
            if (frame - Agent.FrameMargin > Agent.FreeFrameBytes)
            {
                _il.Emit(OpCodes.Ldc_I4, frame);
                Call(nameof(Vm.Jit.OptimizedRoomLarge));
            }
            else if (_graph.MaxInlineDepth > 0)
            {
                // Inlined levels take no frame of their own, so the test every eighth level would let real ones go unchecked.
                Call(nameof(Vm.Jit.OptimizedRoom));
            }
            else
            {
                Call(Agent.CompiledMargin(code) - Agent.FrameMargin <= Agent.FreeFrameBytes ? nameof(Vm.Jit.FreeRoom) : nameof(Vm.Jit.FreeRoomLarge));
            }

            _il.Emit(OpCodes.Brfalse, noRoom);
            _il.Emit(OpCodes.Ldarg_1);
            _il.Emit(OpCodes.Ldarg_2);
            _il.Emit(OpCodes.Ldarg_3);
            Call(nameof(Vm.Jit.FreeRecord));
            Var act = _il.DeclareLocal(typeof(Act));
            _il.Emit(OpCodes.Stloc, act);
            _acts[_graph.Root] = act;

            // The code of every function that has a part in the method, for names and caches.
            foreach (Block block in _graph.Blocks)
            {
                foreach (Node node in block.Nodes)
                {
                    if (node.Context is { } context && !_codes.ContainsKey(context))
                    {
                        Var local = _il.DeclareLocal(typeof(FunctionCode));
                        if (context.Parent is null)
                        {
                            _il.Emit(OpCodes.Ldarg_2);
                            _il.Emit(OpCodes.Ldfld, FunctionCodeOf);
                        }
                        else
                        {
                            Constant(context.Code, typeof(FunctionCode));
                        }

                        _il.Emit(OpCodes.Stloc, local);
                        _codes[context] = local;
                    }
                }
            }
        }

        private static bool ReadsThis(FunctionCode code) => Analysis.Of(code) is not { } a || a.ReadsThis();

        private void NoRoom(Target label)
        {
            _il.MarkLabel(label);
            _il.Emit(OpCodes.Ldarg_1);
            _il.Emit(OpCodes.Ldarg_2);
            _il.Emit(OpCodes.Ldarg_3);
            _il.Emit(OpCodes.Ldc_I4, _arity);
            Call(nameof(Vm.Jit.FreeNoRoom));
            Var stack = _il.DeclareLocal(typeof(JsValue[]));
            _il.Emit(OpCodes.Stloc, stack);
            for (int i = 0; i < _arity; i++)
            {
                _il.Emit(OpCodes.Ldloc, stack);
                _il.Emit(OpCodes.Ldc_I4, i);
                _il.Emit(OpCodes.Ldarg_S, (byte)(4 + i));
                Call(nameof(Vm.Jit.Store));
            }

            Call(nameof(Vm.Jit.Exit));
            _il.Emit(OpCodes.Ret);
        }

        /// <summary>A label to leave from to <paramref name="state"/>.</summary>
        private Target Bail(DeoptReason reason, FrameState? state, bool atCall = false)
        {
            if (state is null)
            {
                throw new Unsupported();
            }

            Target label = _il.DefineLabel();
            _exits.Add((label, _points.Count, state, atCall));
            _points.Add(DeoptPoint.Of(reason, state));
            return label;
        }

        private Target Bail(DeoptReason reason, Node node) => Bail(reason, node.State);

        private void Exit(Target label, int point, FrameState state, bool atCall)
        {
            _il.MarkLabel(label);
            Values(point, state);
            Call(atCall ? nameof(Vm.Jit.LeaveAtCall) : nameof(Vm.Jit.Deoptimize));
            Call(nameof(Vm.Jit.Exit));
            _il.Emit(OpCodes.Ret);
        }

        // The first arguments of a way out: the agent, the data, the point and the values of its state.
        private void Values(int point, FrameState state)
        {
            Node?[] values = [.. state.Values()];
            _il.Emit(OpCodes.Ldarg_1);
            _il.Emit(OpCodes.Ldarg_0);
            _il.Emit(OpCodes.Ldc_I4, point);
            _il.Emit(OpCodes.Ldc_I4, values.Length);
            _il.Emit(OpCodes.Newarr, typeof(JsValue));
            for (int i = 0; i < values.Length; i++)
            {
                if (values[i] is { } value)
                {
                    _il.Emit(OpCodes.Dup);
                    _il.Emit(OpCodes.Ldc_I4, i);
                    Push(value, Rep.Tagged);
                    _il.Emit(OpCodes.Stelem, typeof(JsValue));
                }
            }
        }

        // Outside the try block, so that what no handler covers is thrown on with none of .NET's dispatch below it.
        private void Catches(Target handle, Var caught)
        {
            _il.MarkLabel(handle);
            Var point = _il.DeclareLocal(typeof(int));
            Var thrown = _il.DeclareLocal(typeof(JsValue));
            _il.Emit(OpCodes.Ldloc, caught);
            _il.Emit(OpCodes.Ldarg_0);
            _il.Emit(OpCodes.Ldloc, _acts[_graph.Root]);
            Call(nameof(Vm.Jit.CatchPointOf));
            _il.Emit(OpCodes.Stloc, point);
            _il.Emit(OpCodes.Ldloc, caught);
            _il.Emit(OpCodes.Ldarg_1);
            _il.Emit(OpCodes.Ldloc, _acts[_graph.Root]);
            Call(nameof(Vm.Jit.FreeCatch));
            _il.Emit(OpCodes.Stloc, thrown);

            var ways = new List<(Target Label, int Point, FrameState State)>();
            foreach ((int pc, int index, FrameState state) in _catches)
            {
                Target label = _il.DefineLabel();
                ways.Add((label, index, state));
                _il.Emit(OpCodes.Ldloc, point);
                _il.Emit(OpCodes.Ldc_I4, index);
                _il.Emit(OpCodes.Beq, label);
            }

            // Not reached: every point the lookup gives is among these.
            _il.Emit(OpCodes.Ldnull);
            _il.Emit(OpCodes.Throw);
            foreach ((Target label, int index, FrameState state) in ways)
            {
                _il.MarkLabel(label);
                Values(index, state);
                _il.Emit(OpCodes.Ldloc, thrown);
                Call(nameof(Vm.Jit.CatchInInterpreter));
                Call(nameof(Vm.Jit.Exit));
                _il.Emit(OpCodes.Ret);
            }
        }

        // ---- values ----

        /// <summary>A guard that makes no new value stands for its input.</summary>
        private static Node Resolve(Node node)
        {
            while (node.Op is IrOp.GuardType or IrOp.GuardInitialized or IrOp.GuardShape or IrOp.GuardCallee or IrOp.GuardBuiltin && node.Rep is Rep.None or Rep.Tagged
                && node.Inputs[0].Rep == Rep.Tagged)
            {
                node = node.Inputs[0];
            }

            return node;
        }

        private Var Local(Node node, Type type) => _values[node.Id] ??= _il.DeclareLocal(type);

        private static Type TypeOfRep(Rep rep) => rep switch
        {
            Rep.Tagged => typeof(JsValue),
            Rep.Float64 => typeof(double),
            Rep.Bit => typeof(int),
            Rep.Env => typeof(Env),
            _ => throw new Unsupported(),
        };

        /// <summary>Puts the value of <paramref name="node"/> on the IL stack as <paramref name="rep"/>.</summary>
        private void Push(Node node, Rep rep)
        {
            node = Resolve(node);
            Rep has = node.Rep;
            switch (node.Op)
            {
                case IrOp.Constant:
                    JsValue value = node.Value;
                    if (rep == Rep.Float64 && value.IsNumber)
                    {
                        _il.Emit(OpCodes.Ldc_R8, value.Num);
                        return;
                    }

                    PushConstant(value);
                    has = Rep.Tagged;
                    break;
                case IrOp.Param:
                    if (node.Imm < _arity)
                    {
                        _il.Emit(OpCodes.Ldarg_S, (byte)(4 + node.Imm));
                    }
                    else
                    {
                        Call(nameof(Vm.Jit.Undefined));
                    }

                    has = Rep.Tagged;
                    break;
                case IrOp.Callee:
                    _il.Emit(OpCodes.Ldarg_2);
                    Call(nameof(Vm.Jit.OfObject));
                    has = Rep.Tagged;
                    break;
                case IrOp.Receiver:
                    _il.Emit(OpCodes.Ldarg_3);
                    has = Rep.Tagged;
                    break;
                default:
                    // A value is defined before it is used; blocks are written in reverse postorder, and a phi's local exists from its first edge.
                    _il.Emit(OpCodes.Ldloc, Local(node, TypeOfRep(node.Rep)));
                    break;
            }

            Convert(has, rep);
        }

        private void Convert(Rep from, Rep to)
        {
            if (from == to)
            {
                return;
            }

            Call((from, to) switch
            {
                (Rep.Tagged, Rep.Float64) => nameof(Vm.Jit.Num),
                (Rep.Float64, Rep.Tagged) => nameof(Vm.Jit.Box),
                (Rep.Env, Rep.Tagged) => nameof(Vm.Jit.EnvValue),
                (Rep.Bit, Rep.Tagged) => nameof(Vm.Jit.BooleanOfBit),
                (Rep.Tagged, Rep.Bit) => nameof(Vm.Jit.Truthy),
                (Rep.Float64, Rep.Bit) => nameof(Vm.Jit.TruthyNumber),
                _ => throw new Unsupported(),
            });
        }

        private void PushConstant(JsValue value)
        {
            if (value.IsUndefined)
            {
                Call(nameof(Vm.Jit.Undefined));
            }
            else if (value.IsNumber)
            {
                _il.Emit(OpCodes.Ldc_R8, value.Num);
                Call(nameof(Vm.Jit.Box));
            }
            else if (value.IsTdz)
            {
                Call(nameof(Vm.Jit.Tdz));
            }
            else if (value.IsNull)
            {
                Call(nameof(Vm.Jit.Null));
            }
            else if (value.IsBoolean)
            {
                _il.Emit(OpCodes.Ldc_I4, value.AsBoolean ? 1 : 0);
                Call(nameof(Vm.Jit.BooleanOfBit));
            }
            else
            {
                Constant(value, typeof(JsValue));
            }
        }

        /// <summary>
        /// An object the method refers to, by its number in <see cref="OptData.Constants"/>. Every use has a number of its own, so that the
        /// numbers follow from the graph alone and not from which of the objects happen to be the same one.
        /// </summary>
        private void Constant(object constant, Type type)
        {
            int index = _constants.Count;
            _constants.Add(constant);
            _il.Emit(OpCodes.Ldarg_0);
            _il.Emit(OpCodes.Ldfld, DataConstants);
            _il.Emit(OpCodes.Ldc_I4, index);
            _il.Emit(OpCodes.Ldelem_Ref);
            if (type != typeof(object))
            {
                _il.Emit(type.IsValueType ? OpCodes.Unbox_Any : OpCodes.Castclass, type);
            }
        }

        /// <summary>A local that holds <paramref name="node"/> as a value: its own, or a copy made now.</summary>
        private Var Held(Node node)
        {
            node = Resolve(node);
            if (node.Rep == Rep.Tagged && node.Op is not (IrOp.Constant or IrOp.Param or IrOp.Callee or IrOp.Receiver))
            {
                return Local(node, typeof(JsValue));
            }

            Var copy = _il.DeclareLocal(typeof(JsValue));
            Push(node, Rep.Tagged);
            _il.Emit(OpCodes.Stloc, copy);
            return copy;
        }

        private void Set(Node node, Rep made)
        {
            if (node.Rep == Rep.None)
            {
                _il.Emit(OpCodes.Pop);
                return;
            }

            Convert(made, node.Rep);
            _il.Emit(OpCodes.Stloc, Local(node, TypeOfRep(node.Rep)));
        }

        // ---- objects with a type ----

        private void Dominators()
        {
            // Cooper, Harvey and Kennedy: intersect the predecessors' chains until nothing changes. Blocks are in reverse postorder.
            var order = new Dictionary<Block, int>();
            for (int i = 0; i < _graph.Blocks.Count; i++)
            {
                order[_graph.Blocks[i]] = i;
            }

            _dominators[_graph.Blocks[0]] = _graph.Blocks[0];
            for (bool changed = true; changed;)
            {
                changed = false;
                foreach (Block block in _graph.Blocks.Skip(1))
                {
                    Block? idom = null;
                    foreach (Block p in block.Predecessors)
                    {
                        if (!_dominators.ContainsKey(p))
                        {
                            continue;
                        }

                        if (idom is null)
                        {
                            idom = p;
                            continue;
                        }

                        Block other = p;
                        while (idom != other)
                        {
                            while (order[idom] > order[other])
                            {
                                idom = _dominators[idom];
                            }

                            while (order[other] > order[idom])
                            {
                                other = _dominators[other];
                            }
                        }
                    }

                    if (idom is not null && (!_dominators.TryGetValue(block, out Block? was) || was != idom))
                    {
                        _dominators[block] = idom;
                        changed = true;
                    }
                }
            }
        }

        private bool Dominates(Block a, Block b)
        {
            while (a != b && _dominators[b] != b)
            {
                b = _dominators[b];
            }

            return a == b;
        }

        private void Keep(Node value, Var obj)
        {
            if (!_objects.TryGetValue(Resolve(value), out var list))
            {
                _objects[Resolve(value)] = list = [];
            }

            list.Add((_block, obj));
        }

        /// <summary>
        /// The object of <paramref name="value"/> in a local of type JsObject. A guard on every way here has put it in one; without
        /// that it is cast here, so that no missing guard can make another kind of value pass for an object.
        /// </summary>
        private Var ObjectIn(Node value)
        {
            if (_objects.TryGetValue(Resolve(value), out var list))
            {
                foreach ((Block block, Var obj) in list)
                {
                    if (Dominates(block, _block))
                    {
                        return obj;
                    }
                }
            }

            Var local = _il.DeclareLocal(typeof(JsObject));
            _low.Reference(Held(value));
            _il.Emit(OpCodes.Castclass, typeof(JsObject));
            _il.Emit(OpCodes.Stloc, local);
            return local;
        }

        // ---- helpers ----

        private static MethodInfo Helper(string name) => Helpers.GetOrAdd(name, static n => typeof(Vm.Jit).GetMethod(n, Members) ?? throw new InvalidOperationException("internal error: no helper " + n));

        private void Call(string name) => _il.Emit(OpCodes.Call, Helper(name));

        private void Position(Node node)
        {
            if (node.Observable)
            {
                _il.Emit(OpCodes.Ldloc, _acts[node.Context]);
                _il.Emit(OpCodes.Ldc_I4, node.Pc);
                _il.Emit(OpCodes.Stfld, ActPc);
            }
        }

        private void Code(Node node) => _il.Emit(OpCodes.Ldloc, _codes[node.Context]);

        /// <summary>The function object of the node's context: the root's, or the one an inlined call was made to.</summary>
        private void Function(Node node)
        {
            if (node.Context.Parent is null)
            {
                _il.Emit(OpCodes.Ldarg_2);
                return;
            }

            _low.Reference(Held(node.Context.Function ?? throw new Unsupported()));
            _il.Emit(OpCodes.Castclass, typeof(ScriptFunction));
        }

        private void PushAll(Node node, int from = 0)
        {
            for (int i = from; i < node.Inputs.Count; i++)
            {
                Push(node.Inputs[i], Rep.Tagged);
            }
        }

        // ---- nodes ----

        private void Emit(Node node, Block? next)
        {
            switch (node.Op)
            {
                case IrOp.Constant or IrOp.Param or IrOp.Callee or IrOp.Receiver or IrOp.Phi:
                    break;

                case IrOp.FunctionEnv:
                    _low.Reference(Held(node.Inputs[0]));
                    _il.Emit(OpCodes.Castclass, typeof(ScriptFunction));
                    _il.Emit(OpCodes.Ldfld, FunctionEnvOf);
                    Set(node, Rep.Env);
                    break;
                case IrOp.ParentEnv:
                    Push(node.Inputs[0], Rep.Env);
                    for (int i = 0; i < node.Imm; i++)
                    {
                        _il.Emit(OpCodes.Ldfld, EnvParent);
                    }

                    Set(node, Rep.Env);
                    break;
                case IrOp.LoadSlot or IrOp.LoadSlotChecked:
                    Position(node);
                    Push(node.Inputs[0], Rep.Env);
                    _il.Emit(OpCodes.Ldc_I4, 0);
                    _il.Emit(OpCodes.Ldc_I4, node.Imm);
                    Call(node.Op == IrOp.LoadSlot ? nameof(Vm.Jit.FreeLoadSlot) : nameof(Vm.Jit.FreeLoadSlotChecked));
                    Set(node, Rep.Tagged);
                    break;
                case IrOp.StoreSlot:
                    Push(node.Inputs[0], Rep.Env);
                    _il.Emit(OpCodes.Ldc_I4, 0);
                    _il.Emit(OpCodes.Ldc_I4, node.Imm);
                    Push(node.Inputs[1], Rep.Tagged);
                    Call(nameof(Vm.Jit.FreeStoreSlot));
                    break;

                case IrOp.PushScope:
                    Position(node);
                    Push(node.Inputs[0], Rep.Env);
                    Code(node);
                    _il.Emit(OpCodes.Ldc_I4, node.Imm);
                    Call(nameof(Vm.Jit.FreePushScope));
                    Set(node, Rep.Env);
                    break;
                case IrOp.CopyScope:
                    Position(node);
                    Push(node.Inputs[0], Rep.Env);
                    Call(nameof(Vm.Jit.FreeCopyScope));
                    Set(node, Rep.Env);
                    break;
                case IrOp.MakeClosure:
                    {
                        // None that uses its maker's `this`: no receiver and no context to share.
                        Position(node);
                        Var maker = _il.DeclareLocal(typeof(ScriptFunction));
                        _low.Reference(Held(node.Inputs[1]));
                        _il.Emit(OpCodes.Castclass, typeof(ScriptFunction));
                        _il.Emit(OpCodes.Stloc, maker);
                        _il.Emit(OpCodes.Ldloc, maker);
                        Push(node.Inputs[0], Rep.Env);
                        Code(node);
                        _il.Emit(OpCodes.Ldc_I4, node.Imm);
                        Call(nameof(Vm.Jit.Undefined));
                        _il.Emit(OpCodes.Ldloca, _il.DeclareLocal(typeof(ThisContext)));
                        Call(nameof(Vm.Jit.FreeClosure));
                        Set(node, Rep.Tagged);
                        break;
                    }

                case IrOp.StoreGlobal:
                    Position(node);
                    Function(node);
                    Code(node);
                    _il.Emit(OpCodes.Ldc_I4, node.Imm);
                    Push(node.Inputs[0], Rep.Tagged);
                    _il.Emit(OpCodes.Ldc_I4, node.Imm2);
                    Call(nameof(Vm.Jit.FreeStoreGlobal));
                    break;
                case IrOp.GuardInitialized:
                    {
                        Target bail = Bail(DeoptReason.Unseen, node);
                        _low.ValueBitsOf(Held(node.Inputs[0]));
                        _il.Emit(OpCodes.Ldc_I8, unchecked((long)JsValue.TdzBits));
                        _il.Emit(OpCodes.Beq, bail);
                        Forward(node);
                        break;
                    }

                case IrOp.Operator:
                    Operator(node);
                    break;
                case IrOp.ToBoolean:
                    if (node.Imm == 0 && node.Inputs[0].Rep == Rep.Float64)
                    {
                        Push(node.Inputs[0], Rep.Float64);
                        Call(nameof(Vm.Jit.TruthyNumber));
                    }
                    else
                    {
                        Push(node.Inputs[0], Rep.Tagged);
                        Call(node.Imm switch { 0 => nameof(Vm.Jit.Truthy), 1 => nameof(Vm.Jit.IsNullish), 3 => nameof(Vm.Jit.IsExit), _ => nameof(Vm.Jit.IsUndefined) });
                    }

                    Set(node, Rep.Bit);
                    break;
                case IrOp.GetProp:
                    Position(node);
                    _il.Emit(OpCodes.Ldarg_1);
                    Code(node);
                    Push(node.Inputs[0], Rep.Tagged);
                    _il.Emit(OpCodes.Ldc_I4, node.Imm);
                    _il.Emit(OpCodes.Ldc_I4, node.Imm2);
                    Call(node.BytecodeOp == global::RecursiveAI.OneEcma.Op.FGetLength ? nameof(Vm.Jit.GetLength) : nameof(Vm.Jit.GetProp));
                    Set(node, Rep.Tagged);
                    break;
                case IrOp.SetProp:
                    Position(node);
                    Code(node);
                    PushAll(node);
                    _il.Emit(OpCodes.Ldc_I4, node.Imm);
                    _il.Emit(OpCodes.Ldc_I4, node.Imm2);
                    Call(nameof(Vm.Jit.SetProp));
                    break;
                case IrOp.GetElem:
                    Position(node);
                    Site(node);
                    PushAll(node);
                    _il.Emit(OpCodes.Ldarg_1);
                    Call(nameof(Vm.Jit.ElementInPlace));
                    Set(node, Rep.Tagged);
                    break;
                case IrOp.SetElem:
                    Position(node);
                    Site(node);
                    PushAll(node);
                    Call(nameof(Vm.Jit.SetElem));
                    break;
                case IrOp.LoadGlobal:
                    Position(node);
                    Function(node);
                    Code(node);
                    _il.Emit(OpCodes.Ldc_I4, node.Imm);
                    _il.Emit(OpCodes.Ldc_I4, node.Imm2);
                    Call(nameof(Vm.Jit.FreeLoadGlobal));
                    Set(node, Rep.Tagged);
                    break;
                case IrOp.NewObject or IrOp.NewArray:
                    Position(node);
                    _il.Emit(OpCodes.Ldarg_1);
                    Function(node);
                    _il.Emit(OpCodes.Ldc_I4, node.Imm);
                    Call(node.Op == IrOp.NewObject ? nameof(Vm.Jit.FreeNewObject) : nameof(Vm.Jit.FreeNewArray));
                    Set(node, Rep.Tagged);
                    break;
                case IrOp.ArrayPush:
                    Position(node);
                    PushAll(node);
                    Call(nameof(Vm.Jit.ArrayPush));
                    break;
                case IrOp.DefineField:
                    Position(node);
                    Code(node);
                    PushAll(node);
                    _il.Emit(OpCodes.Ldc_I4, node.Imm);
                    _il.Emit(OpCodes.Ldc_I4, node.Imm2);
                    Call(nameof(Vm.Jit.DefineField));
                    break;

                case IrOp.Call or IrOp.Construct:
                    Position(node);
                    Invoke(node);
                    break;
                case IrOp.CallBuiltin:
                    Position(node);
                    CallBuiltin(node);
                    break;

                case IrOp.GuardType:
                    GuardType(node);
                    break;
                case IrOp.GuardShape:
                    GuardShape(node);
                    break;
                case IrOp.GuardHolder:
                    {
                        Target bail = Bail(DeoptReason.Holder, node);
                        Constant(node.Value.Ref!, typeof(JsObject));
                        _il.Emit(OpCodes.Ldfld, ObjectShape);
                        Constant(node.Shapes![0], typeof(object));
                        _il.Emit(OpCodes.Bne_Un, bail);
                        break;
                    }

                case IrOp.GuardCallee:
                    {
                        Target bail = Bail(DeoptReason.Callee, node);
                        Var function = _il.DeclareLocal(typeof(ScriptFunction));
                        _low.ObjectOf(Held(node.Inputs[0]), function, bail);
                        _il.Emit(OpCodes.Ldloc, function);
                        _il.Emit(OpCodes.Ldfld, FunctionCodeOf);
                        Constant(node.Target!, typeof(FunctionCode));
                        _il.Emit(OpCodes.Bne_Un, bail);
                        _il.Emit(OpCodes.Ldloc, function);
                        _il.Emit(OpCodes.Ldfld, FunctionRealm);
                        _il.Emit(OpCodes.Ldarg_1);
                        _il.Emit(OpCodes.Ldfld, AgentRealm);
                        _il.Emit(OpCodes.Bne_Un, bail);
                        Keep(node.Inputs[0], function);
                        Forward(node);
                        break;
                    }

                case IrOp.GuardBuiltin:
                    {
                        Target bail = Bail(DeoptReason.Builtin, node);
                        _low.Reference(Held(node.Inputs[0]));
                        Constant(node.Value.Ref!, typeof(object));
                        _il.Emit(OpCodes.Bne_Un, bail);
                        Forward(node);
                        break;
                    }

                case IrOp.GuardStress:
                    {
                        Target bail = Bail(DeoptReason.Stress, node);
                        _il.Emit(OpCodes.Ldarg_1);
                        Call(nameof(Vm.Jit.StressFails));
                        _il.Emit(OpCodes.Brtrue, bail);
                        break;
                    }

                case IrOp.LoadField:
                    {
                        Var obj = ObjectIn(node.Inputs[0]);
                        Var to = node.Rep == Rep.Tagged ? Local(node, typeof(JsValue)) : _il.DeclareLocal(typeof(JsValue));
                        _low.LoadSlot(obj, node.Imm, to);
                        if (node.Rep != Rep.Tagged)
                        {
                            _il.Emit(OpCodes.Ldloc, to);
                            Set(node, Rep.Tagged);
                        }

                        break;
                    }

                case IrOp.StoreField:
                    {
                        Var obj = ObjectIn(node.Inputs[0]);
                        _low.SlotReference(obj, node.Imm);
                        Push(node.Inputs[1], Rep.Tagged);
                        _il.Emit(OpCodes.Call, CopyValue);
                        break;
                    }

                case IrOp.Unbox:
                    if (Resolve(node.Inputs[0]) is { Rep: Rep.Tagged, Op: not (IrOp.Constant or IrOp.Param or IrOp.Callee or IrOp.Receiver) } held)
                    {
                        _low.ValueBitsOf(Local(held, typeof(JsValue)));
                        _low.DoubleFromBits();
                    }
                    else
                    {
                        Push(node.Inputs[0], Rep.Float64);
                    }

                    Set(node, Rep.Float64);
                    break;
                case IrOp.Box:
                    Push(node.Inputs[0], Rep.Float64);
                    Set(node, Rep.Float64);
                    break;
                case IrOp.FAdd or IrOp.FSub or IrOp.FMul or IrOp.FDiv or IrOp.FMod:
                    Push(node.Inputs[0], Rep.Float64);
                    Push(node.Inputs[1], Rep.Float64);
                    if (node.Op == IrOp.FMod)
                    {
                        Call(nameof(Vm.Jit.Remainder));
                    }
                    else
                    {
                        _il.Emit(node.Op switch { IrOp.FAdd => OpCodes.Add, IrOp.FSub => OpCodes.Sub, IrOp.FMul => OpCodes.Mul, _ => OpCodes.Div });
                    }

                    Set(node, Rep.Float64);
                    break;
                case IrOp.FNeg:
                    Push(node.Inputs[0], Rep.Float64);
                    _il.Emit(OpCodes.Neg);
                    Set(node, Rep.Float64);
                    break;
                case IrOp.BitNot:
                    Push(node.Inputs[0], Rep.Float64);
                    Call(nameof(Vm.Jit.BitNotNumber));
                    Set(node, Rep.Float64);
                    break;
                case IrOp.FCompare:
                    FloatCompare(node);
                    break;
                case IrOp.SameValue:
                    PushAll(node);
                    Call(nameof(Vm.Jit.SameBits));
                    Set(node, Rep.Bit);
                    break;
                case IrOp.BoxBit:
                    Push(node.Inputs[0], Rep.Bit);
                    Set(node, Rep.Bit);
                    break;

                case IrOp.Fuel:
                    Position(node);
                    _il.Emit(OpCodes.Ldarg_1);
                    Call(nameof(Vm.Jit.Fuel));
                    break;
                case IrOp.Alloc:
                    Position(node);
                    _il.Emit(OpCodes.Ldarg_1);
                    _il.Emit(OpCodes.Ldc_I8, (long)node.Imm);
                    _il.Emit(OpCodes.Callvirt, Alloc);
                    break;

                case IrOp.EnterInline:
                    EnterInline(node);
                    break;
                case IrOp.LeaveInline:
                    Leave(node, node.Inputs.Count > 0 ? node.Inputs[0] : null);
                    break;

                case IrOp.Jump:
                    Edge(_block.Successors[0], 0, next);
                    break;
                case IrOp.Branch:
                    {
                        Target no = _il.DefineLabel();
                        Push(node.Inputs[0], Rep.Bit);
                        _il.Emit(OpCodes.Brfalse, no);
                        Edge(_block.Successors[0], 0, null);
                        _il.MarkLabel(no);
                        Edge(_block.Successors[1], _block.Successors[1] == _block.Successors[0] ? 1 : 0, next);
                        break;
                    }

                case IrOp.Return:
                    Leave(node, node.Inputs.Count > 1 ? node.Inputs[1] : null);
                    Push(node.Inputs[0], Rep.Tagged);
                    _il.Emit(OpCodes.Ret);
                    break;
                case IrOp.OuterThis:
                    Position(node);
                    _low.Reference(Held(node.Inputs[0]));
                    _il.Emit(OpCodes.Castclass, typeof(ScriptFunction));
                    Call(nameof(Vm.Jit.FreeOuterThis));
                    Set(node, Rep.Tagged);
                    break;
                case IrOp.ForInStart or IrOp.ForInNext:
                    Position(node);
                    _il.Emit(OpCodes.Ldarg_1);
                    Push(node.Inputs[0], Rep.Tagged);
                    Call(node.Op == IrOp.ForInStart ? nameof(Vm.Jit.FreeForIn) : nameof(Vm.Jit.ForInNext));
                    Set(node, Rep.Tagged);
                    break;
                case IrOp.CatchPoint:
                    _il.Emit(OpCodes.Ldloc, _acts[node.Context]);
                    _il.Emit(OpCodes.Ldc_I4, node.Pc);
                    _il.Emit(OpCodes.Stfld, ActPc);
                    _data.CatchPoints[node.Pc] = _points.Count;
                    _catches.Add((node.Pc, _points.Count, node.State!));
                    _points.Add(DeoptPoint.Of(DeoptReason.Catch, node.State!));
                    break;
                case IrOp.Deopt:
                    _il.Emit(OpCodes.Br, Bail(DeoptReason.Unseen, node));
                    break;
                case IrOp.Unreachable:
                    _il.Emit(OpCodes.Ldnull);
                    _il.Emit(OpCodes.Throw);
                    break;
                default:
                    throw new Unsupported();
            }
        }

        private void Leave(Node node, Node? env)
        {
            _il.Emit(OpCodes.Ldarg_1);
            Code(node);
            if (env is null)
            {
                Call(nameof(Vm.Jit.FreeLeave));
                return;
            }

            Push(env, Rep.Env);
            Call(nameof(Vm.Jit.FreeLeaveScopes));
        }

        /// <summary>A guard that changes the representation makes its own value; the others stand for their input (<see cref="Resolve"/>).</summary>
        private void Forward(Node node)
        {
            if (Resolve(node) == node && node.Rep != Rep.None)
            {
                Push(node.Inputs[0], node.Rep);
                _il.Emit(OpCodes.Stloc, Local(node, TypeOfRep(node.Rep)));
            }
        }

        private void Edge(Block to, int occurrence, Block? next)
        {
            int index = -1;
            for (int i = 0, seen = 0; i < to.Predecessors.Count; i++)
            {
                if (to.Predecessors[i] == _block && seen++ == occurrence)
                {
                    index = i;
                    break;
                }
            }

            // All of them are read before any is written: a phi may be another's input on this edge.
            var moved = new List<Node>();
            foreach (Node phi in to.Phis)
            {
                if (phi.Rep != Rep.None && Resolve(phi.Inputs[index]) != phi)
                {
                    Push(phi.Inputs[index], phi.Rep);
                    moved.Add(phi);
                }
            }

            for (int i = moved.Count - 1; i >= 0; i--)
            {
                _il.Emit(OpCodes.Stloc, Local(moved[i], TypeOfRep(moved[i].Rep)));
            }

            if (to != next)
            {
                _il.Emit(OpCodes.Br, _labels[to]);
            }
        }

        private void Operator(Node node)
        {
            if (node.Observable)
            {
                Position(node);
            }

            Rep made = Rep.Tagged;
            switch (node.BytecodeOp)
            {
                case global::RecursiveAI.OneEcma.Op.Add:
                    Site(node);
                    _il.Emit(OpCodes.Ldarg_1);
                    PushAll(node);
                    Call(nameof(Vm.Jit.Add));
                    break;
                case global::RecursiveAI.OneEcma.Op.Sub or global::RecursiveAI.OneEcma.Op.Mul or global::RecursiveAI.OneEcma.Op.Div or global::RecursiveAI.OneEcma.Op.Mod or global::RecursiveAI.OneEcma.Op.BitAnd or global::RecursiveAI.OneEcma.Op.BitOr or global::RecursiveAI.OneEcma.Op.BitXor or global::RecursiveAI.OneEcma.Op.Shl or global::RecursiveAI.OneEcma.Op.Shr or global::RecursiveAI.OneEcma.Op.UShr:
                    Site(node);
                    PushAll(node);
                    Call(node.BytecodeOp.ToString());
                    break;
                case global::RecursiveAI.OneEcma.Op.Lt or global::RecursiveAI.OneEcma.Op.Gt or global::RecursiveAI.OneEcma.Op.Le or global::RecursiveAI.OneEcma.Op.Ge:
                    Site(node);
                    PushAll(node);
                    Call(node.BytecodeOp.ToString());
                    made = Rep.Bit;
                    break;
                case global::RecursiveAI.OneEcma.Op.Neg or global::RecursiveAI.OneEcma.Op.ToNumeric or global::RecursiveAI.OneEcma.Op.Inc or global::RecursiveAI.OneEcma.Op.Dec or global::RecursiveAI.OneEcma.Op.Typeof or global::RecursiveAI.OneEcma.Op.BitNot or global::RecursiveAI.OneEcma.Op.In:
                    PushAll(node);
                    Call(node.BytecodeOp.ToString());
                    break;
                case global::RecursiveAI.OneEcma.Op.Eq or global::RecursiveAI.OneEcma.Op.Ne or global::RecursiveAI.OneEcma.Op.StrictEq or global::RecursiveAI.OneEcma.Op.StrictNe:
                    PushAll(node);
                    Call(node.BytecodeOp.ToString());
                    made = Rep.Bit;
                    break;
                case global::RecursiveAI.OneEcma.Op.DeleteProp:
                    PushAll(node);
                    Code(node);
                    _il.Emit(OpCodes.Ldc_I4, node.Imm);
                    _il.Emit(OpCodes.Ldc_I4, node.Imm2);
                    Call(nameof(Vm.Jit.FreeDeleteProp));
                    break;
                case global::RecursiveAI.OneEcma.Op.DeleteElem:
                    PushAll(node);
                    _il.Emit(OpCodes.Ldc_I4, node.Imm2);
                    Call(nameof(Vm.Jit.FreeDeleteElem));
                    break;
                case global::RecursiveAI.OneEcma.Op.JmpIfStrictEq:
                    PushAll(node);
                    Call(nameof(Vm.Jit.StrictEq));
                    made = Rep.Bit;
                    break;
                case global::RecursiveAI.OneEcma.Op.Not:
                    Push(node.Inputs[0], Rep.Tagged);
                    Call(nameof(Vm.Jit.Truthy));
                    _il.Emit(OpCodes.Ldc_I4, 0);
                    _il.Emit(OpCodes.Ceq);
                    made = Rep.Bit;
                    break;
                case global::RecursiveAI.OneEcma.Op.Plus:
                    Push(node.Inputs[0], Rep.Tagged);
                    Call(nameof(Vm.Jit.ToNumber));
                    made = Rep.Float64;
                    break;
                default:
                    throw new Unsupported();
            }

            Set(node, made);
        }

        /// <summary>The first two arguments of a helper that records what it saw: the function's code and the instruction.</summary>
        private void Site(Node node)
        {
            Code(node);
            _il.Emit(OpCodes.Ldc_I4, node.Pc);
        }

        private void FloatCompare(Node node)
        {
            Push(node.Inputs[0], Rep.Float64);
            Push(node.Inputs[1], Rep.Float64);

            // NaN compares false with everything but "not equal": "a <= b" is the negation of "a > b or unordered".
            (OpCode op, bool negate) = node.BytecodeOp switch
            {
                global::RecursiveAI.OneEcma.Op.Lt => (OpCodes.Clt, false),
                global::RecursiveAI.OneEcma.Op.Gt => (OpCodes.Cgt, false),
                global::RecursiveAI.OneEcma.Op.Le => (OpCodes.Cgt_Un, true),
                global::RecursiveAI.OneEcma.Op.Ge => (OpCodes.Clt_Un, true),
                global::RecursiveAI.OneEcma.Op.Eq or global::RecursiveAI.OneEcma.Op.StrictEq or global::RecursiveAI.OneEcma.Op.JmpIfStrictEq => (OpCodes.Ceq, false),
                global::RecursiveAI.OneEcma.Op.Ne or global::RecursiveAI.OneEcma.Op.StrictNe => (OpCodes.Ceq, true),
                _ => throw new Unsupported(),
            };
            _il.Emit(op);
            if (negate)
            {
                _il.Emit(OpCodes.Ldc_I4, 0);
                _il.Emit(OpCodes.Ceq);
            }

            Set(node, Rep.Bit);
        }

        /// <summary>A call through the frameless form's site helpers: a frameless callee is called straight, any other through the VM.</summary>
        private void Invoke(Node node)
        {
            bool construct = node.Op == IrOp.Construct;
            int named = construct ? 1 : 2;
            int argc = node.Inputs.Count - named;
            _il.Emit(OpCodes.Ldarg_1);
            if (argc > Analysis.MaxFreeArity)
            {
                for (int i = 0; i < named; i++)
                {
                    Push(node.Inputs[i], Rep.Tagged);
                }

                _il.Emit(OpCodes.Ldc_I4, argc);
                _il.Emit(OpCodes.Newarr, typeof(JsValue));
                for (int i = 0; i < argc; i++)
                {
                    _il.Emit(OpCodes.Dup);
                    _il.Emit(OpCodes.Ldc_I4, i);
                    Push(node.Inputs[named + i], Rep.Tagged);
                    _il.Emit(OpCodes.Stelem, typeof(JsValue));
                }

                Call(construct ? nameof(Vm.Jit.FreeNewMany) : nameof(Vm.Jit.FreeCallMany));
            }
            else
            {
                PushAll(node);
                Call((construct ? "FreeNew" : "FreeSite") + argc.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }

            Result(node, required: true);
        }

        /// <summary>Stores what a call returned, first leaving the method when the callee left (the frame state is the one at the call).</summary>
        private void Result(Node node, bool required)
        {
            Var result = node.Rep == Rep.Tagged ? Local(node, typeof(JsValue)) : _il.DeclareLocal(typeof(JsValue));
            _il.Emit(OpCodes.Stloc, result);
            if (required || node.State is not null)
            {
                Target exit = Bail(DeoptReason.Callee, node.State, atCall: true);
                _il.Emit(OpCodes.Ldloc, result);
                Call(nameof(Vm.Jit.IsExit));
                _il.Emit(OpCodes.Brtrue, exit);
            }

            if (node.Rep is not (Rep.Tagged or Rep.None))
            {
                _il.Emit(OpCodes.Ldloc, result);
                Set(node, Rep.Tagged);
            }
        }

        /// <summary>
        /// A built-in's short form, billed and counted as the compiled tier bills it (Translator.CallBuiltin), with the ordinary call where
        /// there is a reason to stop or the short form cannot answer. The function has been guarded.
        /// </summary>
        private void CallBuiltin(Node node)
        {
            var function = node.Value.Ref as NativeFunction ?? throw new Unsupported();
            KnownBuiltin known = function.Known;
            // f.call(o, ...): the receiver is the first argument of call, and the calls are two.
            bool through = node.Imm == 1;
            int self = through ? 2 : 1;
            int argc = node.Inputs.Count - 2;
            int taken = node.Inputs.Count - self - 1;
            if (through && (!Builtins.ShortForms.Takes(known, taken) || argc > Analysis.MaxFreeArity))
            {
                throw new Unsupported();
            }

            if (!through && (!Builtins.ShortForms.Takes(known, argc) || argc > Analysis.MaxFreeArity))
            {
                _il.Emit(OpCodes.Ldarg_1);
                PushAll(node);
                Call("FreeCall" + argc.ToString(System.Globalization.CultureInfo.InvariantCulture));
                Result(node, required: false);
                return;
            }

            Target cold = _il.DefineLabel();
            Target done = _il.DefineLabel();
            Var result = node.Rep == Rep.Tagged ? Local(node, typeof(JsValue)) : _il.DeclareLocal(typeof(JsValue));
            if (known == KnownBuiltin.CharCodeAt)
            {
                Var unit = _il.DeclareLocal(typeof(int));
                _il.Emit(OpCodes.Ldarg_1);
                Push(node.Inputs[1], Rep.Tagged);
                Push(node.Inputs[2], Rep.Tagged);
                Call(nameof(Vm.Jit.CharCodeInPlace));
                _il.Emit(OpCodes.Stloc, unit);
                _il.Emit(OpCodes.Ldloc, unit);
                _il.Emit(OpCodes.Ldc_I4, 0);
                _il.Emit(OpCodes.Blt, cold);
                _il.Emit(OpCodes.Ldloc, unit);
                _il.Emit(OpCodes.Conv_R8);
                Call(nameof(Vm.Jit.Box));
            }
            else
            {
                _il.Emit(OpCodes.Ldarg_1);
                _il.Emit(OpCodes.Ldfld, AgentFuel);
                _il.Emit(OpCodes.Ldc_I8, 0L);
                _il.Emit(OpCodes.Ble, cold);
                _il.Emit(OpCodes.Ldarg_1);
                _il.Emit(OpCodes.Ldfld, AgentAlarm);
                _il.Emit(OpCodes.Callvirt, AlarmRung);
                _il.Emit(OpCodes.Brtrue, cold);
                if (through)
                {
                    // The last question, as it is numbered when the answer is yes (Translator.CallBuiltin).
                    _il.Emit(OpCodes.Ldarg_1);
                    Call(nameof(Vm.Jit.RoomThrough));
                    _il.Emit(OpCodes.Brfalse, cold);
                }

                _il.Emit(OpCodes.Ldarg_1);
                if (through)
                {
                    _low.Reference(Held(node.Inputs[0]));
                    _il.Emit(OpCodes.Castclass, typeof(NativeFunction));
                }

                Constant(function, typeof(NativeFunction));
                Call(through ? nameof(Vm.Jit.CountThrough) : nameof(Vm.Jit.CountBuiltin));
                Constant(function, typeof(NativeFunction));
                _il.Emit(OpCodes.Ldarg_1);
                PushAll(node, self);
                if (known == KnownBuiltin.IsArray)
                {
                    Call(nameof(Vm.Jit.IsArrayInPlace));
                }
                else if (known == KnownBuiltin.StringConstructor)
                {
                    Call(nameof(Vm.Jit.StringInPlace));
                }
                else
                {
                    var types = new Type[3 + taken];
                    Array.Fill(types, typeof(JsValue));
                    (types[0], types[1]) = (typeof(NativeFunction), typeof(Agent));
                    _il.Emit(OpCodes.Call, typeof(Builtins.ShortForms).GetMethod(known.ToString(), Members, types)!);
                }
            }

            _il.Emit(OpCodes.Stloc, result);
            _il.Emit(OpCodes.Br, done);
            _il.MarkLabel(cold);
            _il.Emit(OpCodes.Ldarg_1);
            PushAll(node);
            Call("FreeCall" + argc.ToString(System.Globalization.CultureInfo.InvariantCulture));
            _il.Emit(OpCodes.Stloc, result);
            _il.MarkLabel(done);
            if (node.Rep is not (Rep.Tagged or Rep.None))
            {
                _il.Emit(OpCodes.Ldloc, result);
                Set(node, Rep.Tagged);
            }
        }

        private void GuardType(Node node)
        {
            Node input = node.Inputs[0];
            if (input.Rep == Rep.Float64)
            {
                if (((TypeSet)node.Imm & TypeSet.Number) == 0)
                {
                    _il.Emit(OpCodes.Br, Bail(DeoptReason.Type, node));
                }

                Forward(node);
                return;
            }

            Target bail = Bail(DeoptReason.Type, node);
            Var held = Held(input);
            if ((TypeSet)node.Imm == TypeSet.Number)
            {
                _low.ValueBitsOf(held);
                _low.GuardNumberBits(bail);
            }
            else
            {
                _il.Emit(OpCodes.Ldloc, held);
                _il.Emit(OpCodes.Ldc_I4, node.Imm);
                Call(nameof(Vm.Jit.IsOfType));
                _il.Emit(OpCodes.Brfalse, bail);
            }

            Forward(node);
        }

        private void GuardShape(Node node)
        {
            Target bail = Bail(DeoptReason.Shape, node);
            Var obj = _il.DeclareLocal(typeof(JsObject));
            _low.ObjectOf(Held(node.Inputs[0]), obj, bail);
            // The test of the interpreter's cache hit: the object's shape is one of those seen.
            _il.Emit(OpCodes.Ldloc, obj);
            _il.Emit(OpCodes.Ldfld, ObjectShape);
            if (node.Shapes!.Length == 1)
            {
                Constant(node.Shapes[0], typeof(object));
                _il.Emit(OpCodes.Bne_Un, bail);
            }
            else
            {
                Var shape = _il.DeclareLocal(typeof(Shape));
                _il.Emit(OpCodes.Stloc, shape);
                Target found = _il.DefineLabel();
                foreach (Shape seen in node.Shapes)
                {
                    _il.Emit(OpCodes.Ldloc, shape);
                    Constant(seen, typeof(object));
                    _il.Emit(OpCodes.Beq, found);
                }

                _il.Emit(OpCodes.Br, bail);
                _il.MarkLabel(found);
            }

            // A guard for writes: whether an object takes them straight into its slots (guarded, watched, exotic) is its own, not its shape's.
            if (node.Imm == 1)
            {
                _il.Emit(OpCodes.Ldloc, obj);
                _il.Emit(OpCodes.Callvirt, SlowWrite);
                _il.Emit(OpCodes.Brtrue, bail);
            }

            Keep(node.Inputs[0], obj);
            Forward(node);
        }

        private void EnterInline(Node node)
        {
            InlineContext context = node.Context;
            FunctionCode code = context.Code;
            Var function = _il.DeclareLocal(typeof(ScriptFunction));
            _low.Reference(Held(node.Inputs[0]));
            _il.Emit(OpCodes.Castclass, typeof(ScriptFunction));
            _il.Emit(OpCodes.Stloc, function);

            // The caller's record says where it is for as long as the call lasts: a stack trace or a throw site reads it there.
            _il.Emit(OpCodes.Ldloc, _acts[context.Parent!]);
            _il.Emit(OpCodes.Ldc_I4, context.CallPc);
            _il.Emit(OpCodes.Stfld, ActPc);

            // The order of a frameless prologue: the step and the depth, the receiver a sloppy function gets, the record.
            _il.Emit(OpCodes.Ldarg_1);
            _il.Emit(OpCodes.Ldloc, function);
            Call(nameof(Vm.Jit.FreeCharge));
            Var self = node.Rep == Rep.Tagged ? Local(node, typeof(JsValue)) : _il.DeclareLocal(typeof(JsValue));
            if (!code.Strict && code.Kind != FunctionKind.Arrow)
            {
                _il.Emit(OpCodes.Ldloc, function);
                Push(node.Inputs[1], Rep.Tagged);
                Call(ReadsThis(code) ? nameof(Vm.Jit.FreeSloppyThis) : nameof(Vm.Jit.FreeSloppyUnread));
            }
            else
            {
                Push(node.Inputs[1], Rep.Tagged);
            }

            _il.Emit(OpCodes.Stloc, self);
            _il.Emit(OpCodes.Ldarg_1);
            _il.Emit(OpCodes.Ldloc, function);
            _il.Emit(OpCodes.Ldloc, self);
            Call(nameof(Vm.Jit.FreeRecord));
            if (!_acts.TryGetValue(context, out Var? act))
            {
                _acts[context] = act = _il.DeclareLocal(typeof(Act));
            }

            _il.Emit(OpCodes.Stloc, act);
        }
    }
}
