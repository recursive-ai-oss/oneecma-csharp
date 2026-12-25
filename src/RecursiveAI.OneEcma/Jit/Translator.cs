using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Reflection.Emit;

namespace RecursiveAI.OneEcma.Jit;

/// <summary>
/// Translates one function's bytecode to IL. The operand stack and the locals live in IL locals (numbers unboxed); the frame is
/// written only where the interpreter or something called out needs it, and at every exit back to the interpreter. The IL is
/// verifiable: no pointers, no by-reference tricks, every array access bounds checked.
/// </summary>
[RequiresDynamicCode("Emits IL; callers check RuntimeFeature.IsDynamicCodeSupported.")]
internal sealed class Translator
{
    private const BindingFlags Members = BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    private static readonly FieldInfo FramePc = typeof(Frame).GetField("Pc", Members)!;
    private static readonly FieldInfo FrameSp = typeof(Frame).GetField("Sp", Members)!;
    private static readonly FieldInfo FrameStack = typeof(Frame).GetField("Stack", Members)!;
    private static readonly FieldInfo FrameCode = typeof(Frame).GetField("Code", Members)!;

    private static readonly FieldInfo FuncCode = typeof(ScriptFunction).GetField("Code", Members)!;
    private static readonly FieldInfo FuncEnv = typeof(ScriptFunction).GetField("Env", Members)!;
    private static readonly FieldInfo ActPc = typeof(Act).GetField("Pc", Members)!;

    private readonly FunctionCode _code;
    private readonly Analysis _a;

    // The frameless form (Frameless.cs): argument 2 is the function and not the frame, 3 is `this`, 4 and up are the parameters.
    private readonly bool _free;
    private readonly int _arity;
    private readonly LocalBuilder _act = null!;
    private readonly LocalBuilder _env = null!;
    private readonly LocalBuilder _context = null!;
    private readonly bool _scopes;

    // The .NET try block being emitted: the TryEnter it belongs to (-1: none), where its catch block goes on in the code around it, and the
    // thrown value on the way there. A return inside one goes through _return.
    private int _try = -1;
    private Label _landing;
    private LocalBuilder _caught = null!;
    private LocalBuilder? _result;
    private Label _return;

    // The environment each TryEnter found, for its handler; only when the function has scopes.
    private readonly Dictionary<int, LocalBuilder> _tryEnvs = [];

    // The ways out at a call, one for all calls with the same operands below them and the same handlers in place: the interpreter goes on in a frame.
    private readonly Dictionary<string, (Label Label, Kind[] Stack, bool[]? Live, int Try)> _ways = [];
    private readonly ILGenerator _il;
    private readonly LocalBuilder _st;
    private readonly LocalBuilder _fc;
    private readonly LocalBuilder[] _locals;
    private readonly LocalBuilder?[] _numbers;
    private readonly LocalBuilder?[] _values;
    private readonly Label[] _labels;
    private readonly Label _exit;

    private Translator(FunctionCode code, Analysis a, ILGenerator il, bool free = false, int arity = 0)
    {
        _arity = arity;
        _code = code;
        _a = a;
        _il = il;
        _st = il.DeclareLocal(typeof(JsValue[]));
        _fc = il.DeclareLocal(typeof(FunctionCode));
        _locals = new LocalBuilder[a.Locals.Length];
        for (int i = 0; i < _locals.Length; i++)
        {
            _locals[i] = il.DeclareLocal(a.Locals[i] == Kind.Number ? typeof(double) : typeof(JsValue));
        }

        _numbers = new LocalBuilder?[code.StackSize + 2];
        _values = new LocalBuilder?[code.StackSize + 2];
        _labels = new Label[a.Ops.Length];
        for (int i = 0; i < _labels.Length; i++)
        {
            _labels[i] = il.DefineLabel();
        }

        _exit = il.DefineLabel();
        _free = free;
        if (free)
        {
            _act = il.DeclareLocal(typeof(Act));
            _env = il.DeclareLocal(typeof(Env));
            _context = il.DeclareLocal(typeof(ThisContext));
            for (int pc = 0; pc < a.Ops.Length; pc++)
            {
                _scopes |= a.Stack[pc] is not null && a.Ops[pc].Op is Op.PushScope or Op.CopyScope;
            }
        }
    }

    /// <summary>The compiled form of <paramref name="code"/>.</summary>
    internal static CompiledCode Translate(FunctionCode code, Analysis a)
    {
        string name = "js:" + code.Name;
        Profiling.UniqueName(ref name);
        var method = new DynamicMethod(name, typeof(JsValue), [typeof(object), typeof(Agent), typeof(Frame), typeof(int)], typeof(Translator).Module, skipVisibility: true);
        new Translator(code, a, method.GetILGenerator()).Body();
        // Closed over an unused first argument: a delegate to a static method without one goes through a thunk that shifts
        // the arguments on every call.
        return method.CreateDelegate<CompiledCode>(null);
    }

    /// <summary>The frameless form of <paramref name="code"/>, or null when it must have a frame.</summary>
    internal static Delegate? TranslateFree(FunctionCode code, Analysis a)
    {
        int arity = a.FreeArity();
        if (arity < 0)
        {
            return null;
        }

        var args = new Type[4 + arity];
        Array.Fill(args, typeof(JsValue));
        (args[0], args[1], args[2]) = (typeof(object), typeof(Agent), typeof(ScriptFunction));
        string name = "js:" + code.Name + "~frameless";
        Profiling.UniqueName(ref name);
        var method = new DynamicMethod(name, typeof(JsValue), args, typeof(Translator).Module, skipVisibility: true);
        new Translator(code, a, method.GetILGenerator(), free: true, arity).FreeBody();
        return method.CreateDelegate(Vm.Jit.FreeTypes[arity], null);
    }

    private void FreeBody()
    {
        Label noRoom = _il.DefineLabel();
        _il.Emit(OpCodes.Ldarg_1);
        _il.Emit(OpCodes.Ldarg_2);
        Call(nameof(Vm.Jit.FreeCharge));
        if (!_code.Strict && _code.Kind != FunctionKind.Arrow)
        {
            _il.Emit(OpCodes.Ldarg_2);
            _il.Emit(OpCodes.Ldarg_3);
            Call(_a.ReadsThis() ? nameof(Vm.Jit.FreeSloppyThis) : nameof(Vm.Jit.FreeSloppyUnread));
            _il.Emit(OpCodes.Starg_S, (byte)3);
        }

        _il.Emit(OpCodes.Ldarg_1);
        _il.Emit(OpCodes.Ldarg_2);
        Call(Agent.CompiledMargin(_code) - Agent.FrameMargin <= Agent.FreeFrameBytes ? nameof(Vm.Jit.FreeRoom) : nameof(Vm.Jit.FreeRoomLarge));
        _il.Emit(OpCodes.Brfalse, noRoom);
        _il.Emit(OpCodes.Ldarg_1);
        _il.Emit(OpCodes.Ldarg_2);
        _il.Emit(OpCodes.Ldarg_3);
        Call(nameof(Vm.Jit.FreeRecord));
        _il.Emit(OpCodes.Stloc, _act);
        _il.Emit(OpCodes.Ldarg_2);
        _il.Emit(OpCodes.Ldfld, FuncCode);
        _il.Emit(OpCodes.Stloc, _fc);
        _il.Emit(OpCodes.Ldarg_2);
        _il.Emit(OpCodes.Ldfld, FuncEnv);
        _il.Emit(OpCodes.Stloc, _env);
        FreeRegion(0);
        if (_result is not null)
        {
            _il.MarkLabel(_return);
            _il.Emit(OpCodes.Ldloc, _result);
            _il.Emit(OpCodes.Ret);
        }

        // Called without host stack to run on: a frame ready to start, and out.
        _il.MarkLabel(noRoom);
        _il.Emit(OpCodes.Ldarg_1);
        _il.Emit(OpCodes.Ldarg_2);
        _il.Emit(OpCodes.Ldarg_3);
        Int(_arity);
        Call(nameof(Vm.Jit.FreeNoRoom));
        _il.Emit(OpCodes.Stloc, _st);
        StoreArguments();
        Call(nameof(Vm.Jit.Exit));
        _il.Emit(OpCodes.Ret);
        if (_ways.Count > 0)
        {
            Ways();
        }
    }

    /// <summary>
    /// Emits what runs under the handler <see cref="_try"/>, from <paramref name="pc"/> on, passing over the code of other handlers. So a jump
    /// out of a try statement, which has its finally block in the middle of the try block's bytecode, lands outside the .NET block. Falling
    /// from one instruction to the next still works: only TryEnter and TryLeave change the handler, and they see to it themselves.
    /// </summary>
    private void FreeRegion(int pc)
    {
        int region = _try;
        for (; pc < _a.Ops.Length; pc++)
        {
            if (_a.Region[pc] == region && _a.Stack[pc] is { } stack)
            {
                _il.MarkLabel(_labels[pc]);
                if (_a.Ops[pc].Op == Op.TryEnter)
                {
                    FreeTry(pc, stack);
                }
                else
                {
                    pc = Instruction(pc, stack);
                }
            }
        }
    }

    /// <summary>Writes the parameters to the array in <see cref="_st"/>.</summary>
    private void StoreArguments()
    {
        for (int i = 0; i < _arity; i++)
        {
            _il.Emit(OpCodes.Ldloc, _st);
            Int(i);
            _il.Emit(OpCodes.Ldarg_S, (byte)(4 + i));
            Call(nameof(Vm.Jit.Store));
        }
    }

    /// <summary>Whether a parameter may be read after a call, so that a frame made at a call must have them.</summary>
    private bool ReadsArgumentsLate()
    {
        bool called = false;
        for (int pc = 0; pc < _a.Ops.Length; pc++)
        {
            if (_a.Stack[pc] is not null)
            {
                called |= _a.Ops[pc].Op is Op.Call or Op.New;
                if (called && _a.Ops[pc].Op == Op.LoadArg)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private const int OwnWaysUpTo = 1500;

    /// <summary>Whether a closure this function made may hold its <c>this</c>.</summary>
    private bool SharesThis()
    {
        for (int pc = 0; pc < _a.Ops.Length; pc++)
        {
            if (_a.Stack[pc] is not null && _a.Ops[pc].Op == Op.MakeClosure && _code.Functions[_a.Ops[pc].A].UsesOuterThis)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Where the call at <paramref name="pc"/> with <paramref name="below"/> operands under it goes when it returned Exit. A frameless function
    /// writes only the locals that are read after the call: one way for all calls would keep every local alive across every call, which the
    /// runtime pays for with a store to the native stack at each assignment. A very large function shares them all the same, for its size.
    /// Under a handler, what the handler reads counts as read after the call, and the frame gets the handlers in place there (Ways).
    /// </summary>
    private Label Way(int pc, Kind[] stack, int below)
    {
        Kind[] kept = stack[..below];
        bool[]? live = null;
        string key = string.Concat(kept.Select(k => k == Kind.Number ? 'n' : 'v'));
        if (_free && _a.Ops.Length <= OwnWaysUpTo)
        {
            live = new bool[_locals.Length];
            for (int i = 0; i < live.Length; i++)
            {
                live[i] = _a.LiveIn(pc + 1, i);
                for (int t = _try; t >= 0; t = _a.Region[t])
                {
                    live[i] |= _a.LiveIn(_a.Ops[t].A, i);
                }
            }

            key += ' ' + string.Concat(live.Select(l => l ? '1' : '0'));
        }

        if (_try >= 0)
        {
            key += " try " + _try.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        if (!_ways.TryGetValue(key, out (Label Label, Kind[] Stack, bool[]? Live, int Try) way))
        {
            _ways[key] = way = (_il.DefineLabel(), kept, live, _try);
        }

        return way.Label;
    }

    private void LocalOrNull(LocalBuilder? local)
    {
        if (local is null)
        {
            _il.Emit(OpCodes.Ldnull);
        }
        else
        {
            _il.Emit(OpCodes.Ldloc, local);
        }
    }

    /// <summary>
    /// Gives the frame just made the handlers in place under the TryEnter at <paramref name="pc"/>, the outermost first: the .NET block of
    /// each has been left with the call.
    /// </summary>
    private void Handlers(int pc)
    {
        if (pc < 0)
        {
            return;
        }

        Handlers(_a.Region[pc]);
        _il.Emit(OpCodes.Ldarg_1);
        Int(_a.Ops[pc].A);
        Int(_code.NumLocals + _a.Stack[pc]!.Length - _a.Ops[pc].B);
        LocalOrNull(_tryEnvs.GetValueOrDefault(pc));
        Call(nameof(Vm.Jit.FreeExitHandler));
    }

    /// <summary>The ways out at calls, then the common exit.</summary>
    private void Ways()
    {
        bool sharesThis = _free && SharesThis();
        bool shared = !_free;
        foreach ((Label label, Kind[] stack, bool[]? live, int handler) in _ways.Values)
        {
            _il.MarkLabel(label);
            if (_free)
            {
                // The position is in the record, where the call put it.
                _il.Emit(OpCodes.Ldarg_1);
                _il.Emit(OpCodes.Ldloc, _act);
                LocalOrNull(_scopes ? _env : null);
                LocalOrNull(sharesThis ? _context : null);
                Int(_code.NumLocals + stack.Length);
                Call(nameof(Vm.Jit.FreeExit));
                _il.Emit(OpCodes.Stloc, _st);
                Handlers(handler);
            }

            Spill(stack, 0, stack.Length);
            if (live is null)
            {
                shared = true;
                _il.Emit(OpCodes.Br, _exit);
            }
            else
            {
                StoreLocals(live);
                Out();
            }
        }

        if (shared)
        {
            Leave();
        }
    }

    /// <summary>
    /// A handler and the code it covers: a .NET exception block for <see cref="JsException"/> alone, so that limits and faults pass. Entering
    /// and leaving it costs nothing at run time but the copy of the environment when the function has scopes. The catch block only keeps the
    /// thrown value and goes on after the block: a local assigned inside a catch block would live in memory in the whole function, and the
    /// operands and the environment are used everywhere. What is on the operand stack below the handler is in the method's locals and stays.
    /// </summary>
    private void FreeTry(int pc, Kind[] s)
    {
        Instr ins = _a.Ops[pc];
        (int outer, Label outerLanding, LocalBuilder outerCaught) = (_try, _landing, _caught);
        LocalBuilder? env = _scopes ? _il.DeclareLocal(typeof(Env)) : null;
        if (env is not null)
        {
            _il.Emit(OpCodes.Ldloc, _env);
            _il.Emit(OpCodes.Stloc, env);
            _tryEnvs[pc] = env;
        }

        Convert(_a.After[pc]!, pc + 1);
        _try = pc;
        _caught = _il.DeclareLocal(typeof(JsValue));
        _landing = _il.BeginExceptionBlock();
        FreeRegion(pc + 1);
        _il.BeginCatchBlock(typeof(JsException));
        _il.Emit(OpCodes.Ldarg_1);
        _il.Emit(OpCodes.Ldloc, _act);
        Call(nameof(Vm.Jit.FreeCatch));
        _il.Emit(OpCodes.Stloc, _caught);
        _il.EndExceptionBlock(); // marks _landing here

        _il.Emit(OpCodes.Ldloc, _caught);
        (_try, _landing, _caught) = (outer, outerLanding, outerCaught);
        int depth = s.Length - ins.B;
        StoreValue(depth);
        if (env is not null)
        {
            _il.Emit(OpCodes.Ldloc, env);
            _il.Emit(OpCodes.Stloc, _env);
        }

        Goto([.. s[..depth], Kind.Any], ins.A);
    }

    /// <summary>With the thrown value on the IL stack: a throw whose handler is in this function goes there without a .NET exception.</summary>
    private void FreeLand()
    {
        _il.Emit(OpCodes.Stloc, _caught);
        _il.Emit(OpCodes.Leave, _landing);
    }

    /// <summary>Ends the method with the value on the IL stack; a .NET try block can only be left by a jump.</summary>
    private void FreeRet()
    {
        if (_try < 0)
        {
            _il.Emit(OpCodes.Ret);
            return;
        }

        if (_result is null)
        {
            _result = _il.DeclareLocal(typeof(JsValue));
            _return = _il.DefineLabel();
        }

        _il.Emit(OpCodes.Stloc, _result);
        _il.Emit(OpCodes.Leave, _return);
    }

    /// <summary>Emits an instruction that is different without a frame; false for the others.</summary>
    private bool FreeInstruction(int pc, Instr ins, Kind[] s)
    {
        int d = s.Length;
        switch (ins.Op)
        {
            case Op.TryLeave:
                Convert(_a.After[pc]!, pc + 1);
                _il.Emit(OpCodes.Leave, _labels[pc + 1]);
                return true;
            case Op.SaveThrow:
                BoxNumbers(s, d);
                _il.Emit(OpCodes.Ldarg_1);
                _il.Emit(OpCodes.Ldloc, ValueAt(d - 1));
                Call(nameof(Vm.Jit.FreeSaveThrow));
                StoreValue(d - 1);
                return true;
            case Op.Rethrow when _try >= 0:
                _il.Emit(OpCodes.Ldarg_1);
                LoadValue(d - 1, s[d - 1]);
                Call(nameof(Vm.Jit.FreeRethrowHere));
                FreeLand();
                return true;
            case Op.Rethrow:
                LoadValue(d - 1, s[d - 1]);
                Call(nameof(Vm.Jit.FreeRethrow));
                _il.Emit(OpCodes.Ret);
                return true;
            case Op.Throw when _try >= 0:
                _il.Emit(OpCodes.Ldarg_1);
                _il.Emit(OpCodes.Ldloc, _fc);
                Int(pc);
                LoadValue(d - 1, s[d - 1]);
                Call(nameof(Vm.Jit.FreeThrowHere));
                FreeLand();
                return true;
            case Op.Throw:
                _il.Emit(OpCodes.Ldloc, _fc);
                Int(pc);
                LoadValue(d - 1, s[d - 1]);
                Call(nameof(Vm.Jit.FreeThrow));
                _il.Emit(OpCodes.Ret);
                return true;
            case Op.ThrowError:
                Position(pc);
                _il.Emit(OpCodes.Ldloc, _fc);
                Int(ins.A);
                Int(ins.B);
                Call(nameof(Vm.Jit.FreeThrowError));
                FreeRet();
                return true;
            case Op.ThrowConstAssignLocal:
                Position(pc);
                _il.Emit(OpCodes.Ldloc, _locals[ins.A]);
                if (_a.Locals[ins.A] == Kind.Number)
                {
                    Call(nameof(Vm.Jit.Box));
                }

                _il.Emit(OpCodes.Ldloc, _fc);
                Int(ins.B);
                Call(nameof(Vm.Jit.FreeThrowConstLocal));
                FreeRet();
                return true;
            case Op.ThrowConstAssign:
                Position(pc);
                _il.Emit(OpCodes.Ldloc, _env);
                Int(ins.A);
                Int(ins.B);
                Call(nameof(Vm.Jit.FreeThrowConst));
                FreeRet();
                return true;
            case Op.LoadSlot or Op.LoadSlotChecked:
                if (ins.Op == Op.LoadSlotChecked)
                {
                    Position(pc);
                }

                _il.Emit(OpCodes.Ldloc, _env);
                Int(ins.A);
                Int(ins.B);
                Call(ins.Op == Op.LoadSlot ? nameof(Vm.Jit.FreeLoadSlot) : nameof(Vm.Jit.FreeLoadSlotChecked));
                StoreValue(d);
                return true;
            case Op.StoreSlot or Op.StoreSlotChecked or Op.InitSlot:
                if (ins.Op == Op.StoreSlotChecked)
                {
                    Position(pc);
                }

                _il.Emit(OpCodes.Ldloc, _env);
                Int(ins.A);
                Int(ins.B);
                LoadValue(d - 1, s[d - 1]);
                Call(ins.Op == Op.StoreSlotChecked ? nameof(Vm.Jit.FreeStoreSlotChecked) : nameof(Vm.Jit.FreeStoreSlot));
                return true;
            case Op.LoadGlobal:
                Position(pc);
                _il.Emit(OpCodes.Ldarg_2);
                _il.Emit(OpCodes.Ldloc, _fc);
                Int(ins.A);
                Int(ins.B);
                Call(nameof(Vm.Jit.FreeLoadGlobal));
                StoreValue(d);
                return true;
            case Op.StoreGlobal:
                Position(pc);
                _il.Emit(OpCodes.Ldarg_2);
                _il.Emit(OpCodes.Ldloc, _fc);
                Int(ins.A);
                LoadValue(d - 1, s[d - 1]);
                Int(ins.B);
                Call(nameof(Vm.Jit.FreeStoreGlobal));
                return true;
            case Op.PushScope:
                Position(pc);
                _il.Emit(OpCodes.Ldloc, _env);
                _il.Emit(OpCodes.Ldloc, _fc);
                Int(ins.A);
                Call(nameof(Vm.Jit.FreePushScope));
                _il.Emit(OpCodes.Stloc, _env);
                return true;
            case Op.PopScope or Op.CopyScope:
                Position(pc);
                _il.Emit(OpCodes.Ldloc, _env);
                Call(ins.Op == Op.PopScope ? nameof(Vm.Jit.FreePopScope) : nameof(Vm.Jit.FreeCopyScope));
                _il.Emit(OpCodes.Stloc, _env);
                return true;
            case Op.ForInStart:
                BoxNumbers(s, d);
                Position(pc);
                _il.Emit(OpCodes.Ldarg_1);
                _il.Emit(OpCodes.Ldloc, ValueAt(d - 1));
                Call(nameof(Vm.Jit.FreeForIn));
                StoreValue(d - 1);
                return true;
            case Op.ForInNext:
                BoxNumbers(s, d);
                Position(pc);
                _il.Emit(OpCodes.Ldarg_1);
                _il.Emit(OpCodes.Ldloc, ValueAt(d - 1));
                Call(nameof(Vm.Jit.ForInNext));
                StoreValue(d);
                _il.Emit(OpCodes.Ldloc, ValueAt(d));
                Call(nameof(Vm.Jit.IsExit));
                _il.Emit(OpCodes.Brtrue, _labels[ins.A]);
                return true;
            case Op.DeleteProp:
                BoxNumbers(s, d);
                Position(pc);
                _il.Emit(OpCodes.Ldloc, ValueAt(d - 1));
                _il.Emit(OpCodes.Ldloc, _fc);
                Int(ins.A);
                Int(ins.B);
                Call(nameof(Vm.Jit.FreeDeleteProp));
                StoreValue(d - 1);
                return true;
            case Op.DeleteElem:
                BoxNumbers(s, d);
                Position(pc);
                _il.Emit(OpCodes.Ldloc, ValueAt(d - 2));
                _il.Emit(OpCodes.Ldloc, ValueAt(d - 1));
                Int(ins.B);
                Call(nameof(Vm.Jit.FreeDeleteElem));
                StoreValue(d - 2);
                return true;
            case Op.LoadArg:
                _il.Emit(OpCodes.Ldarg_S, (byte)(4 + ins.A));
                StoreValue(d);
                return true;
            case Op.LoadThis:
                if (_code.Kind == FunctionKind.Arrow)
                {
                    Position(pc);
                    _il.Emit(OpCodes.Ldarg_2);
                    Call(nameof(Vm.Jit.FreeOuterThis));
                }
                else
                {
                    _il.Emit(OpCodes.Ldarg_3);
                }

                StoreValue(d);
                return true;
            case Op.MakeClosure:
                Position(pc);
                _il.Emit(OpCodes.Ldarg_2);
                _il.Emit(OpCodes.Ldloc, _env);
                _il.Emit(OpCodes.Ldloc, _fc);
                Int(ins.A);
                _il.Emit(OpCodes.Ldarg_3);
                _il.Emit(OpCodes.Ldloca, _context);
                Call(nameof(Vm.Jit.FreeClosure));
                StoreValue(d);
                return true;
            case Op.NewObject or Op.NewArray:
                Position(pc);
                _il.Emit(OpCodes.Ldarg_1);
                _il.Emit(OpCodes.Ldarg_2);
                Int(ins.A);
                Call(ins.Op == Op.NewObject ? nameof(Vm.Jit.FreeNewObject) : nameof(Vm.Jit.FreeNewArray));
                StoreValue(d);
                return true;
            case Op.Return or Op.ReturnUndef:
                _il.Emit(OpCodes.Ldarg_1);
                _il.Emit(OpCodes.Ldloc, _fc);
                if (_scopes)
                {
                    _il.Emit(OpCodes.Ldloc, _env);
                }

                Call(_scopes ? nameof(Vm.Jit.FreeLeaveScopes) : nameof(Vm.Jit.FreeLeave));
                if (ins.Op == Op.Return)
                {
                    LoadValue(d - 1, s[d - 1]);
                }
                else
                {
                    Call(nameof(Vm.Jit.Undefined));
                }

                FreeRet();
                return true;
            default:
                return false;
        }
    }

    /// <summary>After a shared instruction the analysis takes every operand for an arbitrary value.</summary>
    private void BoxNumbers(Kind[] s, int count)
    {
        for (int i = 0; i < count; i++)
        {
            if (s[i] == Kind.Number)
            {
                LoadNumber(i);
                Call(nameof(Vm.Jit.Box));
                StoreValue(i);
            }
        }
    }

    private void Body()
    {
        // A negative entry runs nothing and reads no frame: calling it makes the runtime compile the method.
        Label run = _il.DefineLabel();
        _il.Emit(OpCodes.Ldarg_3);
        Int(0);
        _il.Emit(OpCodes.Bge, run);
        Call(nameof(Vm.Jit.Exit));
        _il.Emit(OpCodes.Ret);
        _il.MarkLabel(run);

        _il.Emit(OpCodes.Ldarg_2);
        _il.Emit(OpCodes.Ldfld, FrameStack);
        _il.Emit(OpCodes.Stloc, _st);
        _il.Emit(OpCodes.Ldarg_2);
        _il.Emit(OpCodes.Ldfld, FrameCode);
        _il.Emit(OpCodes.Stloc, _fc);

        // A call enters at the start, with a frame whose locals are all undefined, which is what the method's own locals hold
        // to begin with: nothing is read from the frame. A loop that begins the function is entered with what it has stored.
        if (!_a.LoopHeaders.Contains(0))
        {
            _il.Emit(OpCodes.Ldarg_3);
            _il.Emit(OpCodes.Brfalse, _labels[0]);
        }

        Entries();

        for (int pc = 0; pc < _a.Ops.Length; pc++)
        {
            if (_a.Stack[pc] is { } stack)
            {
                _il.MarkLabel(_labels[pc]);
                pc = Instruction(pc, stack);
            }
        }

        Ways();
    }

    /// <summary>The common exit: the operands, position and stack pointer are already in the frame.</summary>
    private void Leave()
    {
        _il.MarkLabel(_exit);
        if (!_free)
        {
            _il.Emit(OpCodes.Ldarg_1);
            _il.Emit(OpCodes.Ldarg_2);
            Call(nameof(Vm.Jit.Adopt));
        }

        StoreLocals(null);
        Out();
    }

    /// <summary>Writes the locals to the frame's stack, only the <paramref name="live"/> ones when given.</summary>
    private void StoreLocals(bool[]? live)
    {
        for (int i = 0; i < _locals.Length; i++)
        {
            if (live is not null && !live[i])
            {
                continue;
            }

            _il.Emit(OpCodes.Ldloc, _st);
            Int(i);
            _il.Emit(OpCodes.Ldloc, _locals[i]);
            if (_a.Locals[i] == Kind.Number)
            {
                Call(nameof(Vm.Jit.Box));
            }

            Call(nameof(Vm.Jit.Store));
        }
    }

    private void Out()
    {
        if (_free && ReadsArgumentsLate())
        {
            _il.Emit(OpCodes.Ldarg_1);
            Int(_arity);
            Call(nameof(Vm.Jit.FreeExitArgs));
            _il.Emit(OpCodes.Stloc, _st);
            StoreArguments();
        }

        Call(nameof(Vm.Jit.Exit));
        _il.Emit(OpCodes.Ret);
    }

    /// <summary>
    /// Where the interpreter can hand a running frame over: the start, loop headers, and the instruction after a call (the callee was
    /// interpreted, or returned to the interpreter). The frame holds what the analysis says it does, so nothing is checked.
    /// </summary>
    private void Entries()
    {
        // A plain list, sorted and without repeats below: a sorted set would be one more framework generic for a fresh process to compile.
        var entries = new List<int>(_a.LoopHeaders) { 0 };
        for (int pc = 0; pc + 1 < _a.Ops.Length; pc++)
        {
            if (_a.Stack[pc] is not null && _a.Ops[pc].Op is Op.Call or Op.New)
            {
                entries.Add(pc + 1);
            }
        }

        entries.Sort();
        int distinct = 1;
        for (int i = 1; i < entries.Count; i++)
        {
            if (entries[i] != entries[distinct - 1])
            {
                entries[distinct++] = entries[i];
            }
        }

        entries.RemoveRange(distinct, entries.Count - distinct);

        // One stub per entry takes over its operands; they share the code that takes over the locals.
        var stubs = new Label[_a.Ops.Length];
        Label none = _il.DefineLabel();
        Label locals = _il.DefineLabel();
        LocalBuilder target = _il.DeclareLocal(typeof(int));
        for (int pc = 0; pc < stubs.Length; pc++)
        {
            stubs[pc] = entries.BinarySearch(pc) >= 0 ? _il.DefineLabel() : none;
        }

        _il.Emit(OpCodes.Ldarg_3);
        _il.Emit(OpCodes.Switch, stubs);
        _il.MarkLabel(none);
        Call(nameof(Vm.Jit.Exit));
        _il.Emit(OpCodes.Ret);

        var targets = new List<Label>(entries.Count);
        foreach (int pc in entries)
        {
            _il.MarkLabel(stubs[pc]);
            Kind[] stack = _a.Stack[pc]!;
            for (int d = 0; d < stack.Length; d++)
            {
                Reload(d, stack[d]);
            }

            Int(targets.Count);
            _il.Emit(OpCodes.Stloc, target);
            _il.Emit(OpCodes.Br, locals);
            targets.Add(_labels[pc]);
        }

        _il.MarkLabel(locals);
        for (int i = 0; i < _locals.Length; i++)
        {
            FrameValue(i);
            if (_a.Locals[i] == Kind.Number)
            {
                Call(nameof(Vm.Jit.NumberOrZero));
            }

            _il.Emit(OpCodes.Stloc, _locals[i]);
        }

        _il.Emit(OpCodes.Ldloc, target);
        _il.Emit(OpCodes.Switch, [.. targets]);
        Call(nameof(Vm.Jit.Exit));
        _il.Emit(OpCodes.Ret);
    }

    /// <summary>Reads operand <paramref name="d"/> from the frame.</summary>
    private void Reload(int d, Kind kind)
    {
        FrameValue(_code.NumLocals + d);
        if (kind == Kind.Number)
        {
            Call(nameof(Vm.Jit.Num));
            _il.Emit(OpCodes.Stloc, NumberAt(d));
        }
        else
        {
            _il.Emit(OpCodes.Stloc, ValueAt(d));
        }
    }

    /// <summary>Writes a pinned local through to the frame.</summary>
    private void WriteThrough(int local)
    {
        if (!_free && _a.Pinned[local])
        {
            _il.Emit(OpCodes.Ldloc, _st);
            Int(local);
            _il.Emit(OpCodes.Ldloc, _locals[local]);
            Call(nameof(Vm.Jit.Store));
        }
    }

    private void FrameValue(int slot)
    {
        _il.Emit(OpCodes.Ldloc, _st);
        Int(slot);
        _il.Emit(OpCodes.Ldelem, typeof(JsValue));
    }

    // ---- operand stack ----

    private LocalBuilder NumberAt(int d) => _numbers[d] ??= _il.DeclareLocal(typeof(double));

    private LocalBuilder ValueAt(int d) => _values[d] ??= _il.DeclareLocal(typeof(JsValue));

    private void LoadNumber(int d) => _il.Emit(OpCodes.Ldloc, NumberAt(d));

    private void StoreNumber(int d) => _il.Emit(OpCodes.Stloc, NumberAt(d));

    private void StoreValue(int d) => _il.Emit(OpCodes.Stloc, ValueAt(d));

    /// <summary>Pushes operand <paramref name="d"/> as a <see cref="JsValue"/>.</summary>
    private void LoadValue(int d, Kind kind)
    {
        if (kind == Kind.Number)
        {
            LoadNumber(d);
            Call(nameof(Vm.Jit.Box));
        }
        else
        {
            _il.Emit(OpCodes.Ldloc, ValueAt(d));
        }
    }

    private void Move(int from, Kind kind, int to)
    {
        if (kind == Kind.Number)
        {
            LoadNumber(from);
            StoreNumber(to);
        }
        else
        {
            _il.Emit(OpCodes.Ldloc, ValueAt(from));
            StoreValue(to);
        }
    }

    /// <summary>Writes operands below <paramref name="depth"/> into the frame.</summary>
    private void Spill(Kind[] stack, int from, int depth)
    {
        for (int d = from; d < depth; d++)
        {
            _il.Emit(OpCodes.Ldloc, _st);
            Int(_code.NumLocals + d);
            LoadValue(d, stack[d]);
            Call(nameof(Vm.Jit.Store));
        }
    }

    // ---- control flow ----

    /// <summary>True when going to <paramref name="target"/> needs operands converted to the kinds it expects.</summary>
    private bool Converts(Kind[] have, int target)
    {
        Kind[] want = _a.Stack[target]!;
        for (int d = 0; d < want.Length; d++)
        {
            if (want[d] == Kind.Any && have[d] == Kind.Number)
            {
                return true;
            }
        }

        return false;
    }

    private void Convert(Kind[] have, int target)
    {
        Kind[] want = _a.Stack[target]!;
        for (int d = 0; d < want.Length; d++)
        {
            if (want[d] == Kind.Any && have[d] == Kind.Number)
            {
                LoadNumber(d);
                Call(nameof(Vm.Jit.Box));
                StoreValue(d);
            }
        }
    }

    private void Goto(Kind[] have, int target)
    {
        Convert(have, target);
        _il.Emit(OpCodes.Br, _labels[target]);
    }

    /// <summary>With a bool on the IL stack: goes to <paramref name="target"/> when it equals <paramref name="when"/>.</summary>
    private void Branch(bool when, Kind[] have, int target)
    {
        if (!Converts(have, target))
        {
            _il.Emit(when ? OpCodes.Brtrue : OpCodes.Brfalse, _labels[target]);
            return;
        }

        Label stay = _il.DefineLabel();
        _il.Emit(when ? OpCodes.Brfalse : OpCodes.Brtrue, stay);
        Goto(have, target);
        _il.MarkLabel(stay);
    }

    private void Truthy(int d, Kind kind)
    {
        LoadValueOrNumber(d, kind);
        Call(kind == Kind.Number ? nameof(Vm.Jit.TruthyNumber) : nameof(Vm.Jit.Truthy));
    }

    private void LoadValueOrNumber(int d, Kind kind)
    {
        if (kind == Kind.Number)
        {
            LoadNumber(d);
        }
        else
        {
            _il.Emit(OpCodes.Ldloc, ValueAt(d));
        }
    }

    // ---- emitting helpers ----

    // The short forms: the runtime stops optimizing a method whose IL is over 60,000 bytes, and large scripts have functions near that.
    private void Int(int v)
    {
        if (v is >= 0 and <= 8)
        {
            _il.Emit(SmallInts[v]);
        }
        else if (v is >= sbyte.MinValue and <= sbyte.MaxValue)
        {
            _il.Emit(OpCodes.Ldc_I4_S, (sbyte)v);
        }
        else
        {
            _il.Emit(OpCodes.Ldc_I4, v);
        }
    }

    private static readonly OpCode[] SmallInts =
        [OpCodes.Ldc_I4_0, OpCodes.Ldc_I4_1, OpCodes.Ldc_I4_2, OpCodes.Ldc_I4_3, OpCodes.Ldc_I4_4, OpCodes.Ldc_I4_5, OpCodes.Ldc_I4_6, OpCodes.Ldc_I4_7, OpCodes.Ldc_I4_8];

    private void Call(string name) =>
        _il.Emit(OpCodes.Call, typeof(Vm.Jit).GetMethod(name, Members)!);

    private void Position(int pc)
    {
        if (_free)
        {
            _il.Emit(OpCodes.Ldloc, _act);
            Int(pc);
            _il.Emit(OpCodes.Stfld, ActPc);
            return;
        }

        _il.Emit(OpCodes.Ldarg_2);
        Int(pc);
        _il.Emit(OpCodes.Stfld, FramePc);
    }

    private void StackPointer(int depth)
    {
        _il.Emit(OpCodes.Ldarg_2);
        Int(_code.NumLocals + depth);
        _il.Emit(OpCodes.Stfld, FrameSp);
    }

    private static bool IsCompare(Op op) => op is Op.Eq or Op.Ne or Op.StrictEq or Op.StrictNe or Op.Lt or Op.Le or Op.Gt or Op.Ge;

    /// <summary>Leaves a comparison of the two top operands on the IL stack as a bool.</summary>
    private void Compare(Op op, Kind[] s)
    {
        int b = s.Length - 1;
        int a = b - 1;
        if (s[a] == Kind.Number && s[b] == Kind.Number)
        {
            // IEEE comparisons: everything involving NaN is false except inequality.
            Label yes = _il.DefineLabel();
            Label done = _il.DefineLabel();
            LoadNumber(a);
            LoadNumber(b);
            _il.Emit(op switch
            {
                Op.Lt => OpCodes.Blt,
                Op.Le => OpCodes.Ble,
                Op.Gt => OpCodes.Bgt,
                Op.Ge => OpCodes.Bge,
                Op.Ne or Op.StrictNe => OpCodes.Bne_Un,
                _ => OpCodes.Beq,
            }, yes);
            Int(0);
            _il.Emit(OpCodes.Br, done);
            _il.MarkLabel(yes);
            Int(1);
            _il.MarkLabel(done);
            return;
        }

        LoadValue(a, s[a]);
        LoadValue(b, s[b]);
        Call(op.ToString());
    }

    private static bool IsEquality(Op op) => op is Op.Eq or Op.Ne or Op.StrictEq or Op.StrictNe;

    /// <summary>
    /// For the <c>typeof</c> at <paramref name="pc"/>: whether its result is only compared with a string literal, written after it
    /// (<c>typeof x === 'number'</c>) or before it (<c>"number" == typeof x</c>, as minifiers write it). Then no string is needed.
    /// </summary>
    private (int Word, int Compare, int Result)? TypeofCompared(int pc, Kind[] s)
    {
        Instr next = _a.Ops[pc + 1];
        if (_a.IsTarget[pc + 1])
        {
            return null;
        }

        if (next.Op == Op.PushConst && Word(next.A) is { } after && IsEquality(_a.Ops[pc + 2].Op) && !_a.IsTarget[pc + 2])
        {
            return (after, pc + 2, s.Length - 1);
        }

        if (!IsEquality(next.Op) || s.Length < 2)
        {
            return null;
        }

        // Back to where the other operand was pushed, through straight-line code that leaves that stack slot alone.
        int slot = s.Length - 2;
        for (int j = pc - 1; j >= 0 && !_a.IsTarget[j + 1] && _a.Stack[j] is { } at; j--)
        {
            Instr x = _a.Ops[j];
            if (at.Length == slot && x.Op == Op.PushConst)
            {
                return Word(x.A) is { } before ? (before, pc + 1, slot) : null;
            }

            // The lowest stack slot the instruction writes.
            int lowest = x.Op switch
            {
                Op.LoadLocal or Op.LoadLocalChecked or Op.LoadSlot or Op.LoadSlotChecked or Op.LoadArg or Op.LoadThis or Op.LoadThisChecked
                    or Op.LoadGlobal or Op.LoadImport or Op.PushConst or Op.PushInt => at.Length,
                Op.GetProp => at.Length - 1,
                Op.GetElem => at.Length - 2,
                _ => -1,
            };
            if (lowest <= slot)
            {
                break;
            }
        }

        return null;
    }

    private int? Word(int constant) => CodeCache.TypeWord(_code.Consts[constant]) is var word && word >= -1 ? word : null;

    /// <summary><c>typeof</c>, the literal and the comparison in one step, with the branch on it where one follows.</summary>
    private int TypeTest(Kind[] s, int word, int compare, int result)
    {
        int d = s.Length;
        string? test = word switch
        {
            0 => nameof(Vm.Jit.TypeofUndefined),
            1 => nameof(Vm.Jit.TypeofObject),
            2 => nameof(Vm.Jit.TypeofBoolean),
            3 => nameof(Vm.Jit.TypeofNumber),
            4 => nameof(Vm.Jit.TypeofString),
            5 => nameof(Vm.Jit.TypeofSymbol),
            6 => nameof(Vm.Jit.TypeofBigInt),
            7 => nameof(Vm.Jit.TypeofFunction),
            _ => null,
        };
        if (test is null)
        {
            Int(0); // no value's type has this name
        }
        else
        {
            LoadValue(d - 1, s[d - 1]);
            Call(test);
        }

        if (_a.Ops[compare].Op is Op.Ne or Op.StrictNe)
        {
            Int(0);
            _il.Emit(OpCodes.Ceq);
        }

        return BoolResult(compare, result);
    }

    /// <summary>With a bool on the IL stack that the comparison at <paramref name="pc"/> leaves in <paramref name="slot"/>.</summary>
    private int BoolResult(int pc, int slot)
    {
        if (_a.Ops[pc + 1].Op == Op.JmpIfFalse && !_a.IsTarget[pc + 1])
        {
            Branch(false, _a.Stack[pc + 1]![..slot], _a.Ops[pc + 1].A);
            return Fall(pc + 1, pc + 2);
        }

        Call(nameof(Vm.Jit.Boolean));
        StoreValue(slot);
        return Fall(pc, pc + 1);
    }

    /// <summary>Emits the instruction at <paramref name="pc"/> and returns the last one it covered.</summary>
    private int Instruction(int pc, Kind[] s)
    {
        Instr ins = _a.Ops[pc];
        Op op = ins.Op;
        int d = s.Length;
        if (_free && FreeInstruction(pc, ins, s))
        {
            return Analysis.Leaves(op) || op is Op.Return or Op.ReturnUndef or Op.TryLeave ? pc : Fall(pc, pc + 1);
        }

        if (Analysis.Leaves(op))
        {
            Spill(s, 0, d);
            Position(pc);
            StackPointer(d);
#if ONEECMA_PROFILE
            _il.Emit(OpCodes.Ldarg_2);
            Int((int)op);
            _il.Emit(OpCodes.Call, typeof(Profiling).GetMethod(nameof(Profiling.Leaves), Members)!);
#endif
            _il.Emit(OpCodes.Br, _exit);
            return pc;
        }

        if (Analysis.Shared(op))
        {
            Position(pc);
            Spill(s, 0, d);
            _il.Emit(OpCodes.Ldarg_1);
            _il.Emit(OpCodes.Ldarg_2);
            Int(pc);
            Int(_code.NumLocals + d);
            Call(op switch
            {
                Op.SuperCall => nameof(Vm.Jit.SuperCall),
                Op.SuperConstructor => nameof(Vm.Jit.SuperConstructor),
                Op.SuperCallOn => nameof(Vm.Jit.SuperCallOn),
                _ => nameof(Vm.Jit.Shared),
            });
            for (int i = 0; i < _locals.Length; i++)
            {
                if (_a.Pinned[i])
                {
                    FrameValue(i);
                    _il.Emit(OpCodes.Stloc, _locals[i]);
                }
            }

            if (Analysis.Jumps(op))
            {
                // The handler answers with the next position.
                Label next = _il.DefineLabel();
                Int(pc + 1);
                _il.Emit(OpCodes.Beq, next);
                for (int i = 0; i < d; i++)
                {
                    Reload(i, _a.Stack[ins.A]![i]);
                }

                _il.Emit(OpCodes.Br, _labels[ins.A]);
                _il.MarkLabel(next);
            }
            else
            {
                _il.Emit(OpCodes.Pop);
            }

            Kind[] after = _a.After[pc]!;
            for (int i = 0; i < after.Length; i++)
            {
                Reload(i, after[i]);
            }

            return Fall(pc, pc + 1);
        }

        switch (op)
        {
            case Op.Nop or Op.Pop:
                break;
            case Op.PushUndef:
                Call(nameof(Vm.Jit.Undefined));
                StoreValue(d);
                break;
            case Op.PushNull:
                Call(nameof(Vm.Jit.Null));
                StoreValue(d);
                break;
            case Op.PushTrue or Op.PushFalse:
                Int(op == Op.PushTrue ? 1 : 0);
                Call(nameof(Vm.Jit.Boolean));
                StoreValue(d);
                break;
            case Op.PushInt:
                _il.Emit(OpCodes.Ldc_R8, (double)ins.A);
                StoreNumber(d);
                break;
            case Op.PushConst:
                if (_code.Consts[ins.A].IsNumber)
                {
                    _il.Emit(OpCodes.Ldc_R8, _code.Consts[ins.A].Num);
                    StoreNumber(d);
                }
                else
                {
                    _il.Emit(OpCodes.Ldloc, _fc);
                    Int(ins.A);
                    Call(nameof(Vm.Jit.Const));
                    StoreValue(d);
                }

                break;
            case Op.Dup:
                Move(d - 1, s[d - 1], d);
                break;
            case Op.DupUnder:
                Move(d - 2, s[d - 2], d);
                break;
            case Op.Dup2:
                Move(d - 2, s[d - 2], d);
                Move(d - 1, s[d - 1], d + 1);
                break;
            case Op.Swap:
                Rotate(s, d - 2, 2);
                break;
            case Op.Rot3:
                Rotate(s, d - 3, 3);
                break;
            case Op.Rot4:
                Rotate(s, d - 4, 4);
                break;
            case Op.LoadLocal or Op.LoadLocalChecked:
                if (op == Op.LoadLocalChecked)
                {
                    Position(pc);
                    CheckLocal(ins);
                }

                _il.Emit(OpCodes.Ldloc, _locals[ins.A]);
                if (_a.Locals[ins.A] == Kind.Number)
                {
                    StoreNumber(d);
                }
                else
                {
                    StoreValue(d);
                }

                break;
            case Op.StoreLocal or Op.StoreLocalChecked or Op.SetLocal:
                if (op == Op.StoreLocalChecked)
                {
                    Position(pc);
                    CheckLocal(ins);
                }

                if (_a.Locals[ins.A] == Kind.Number)
                {
                    LoadNumber(d - 1);
                }
                else
                {
                    LoadValue(d - 1, s[d - 1]);
                }

                _il.Emit(OpCodes.Stloc, _locals[ins.A]);
                WriteThrough(ins.A);
                break;
            case Op.InitLocalTdz:
                for (int i = 0; i < ins.B; i++)
                {
                    Call(nameof(Vm.Jit.Tdz));
                    _il.Emit(OpCodes.Stloc, _locals[ins.A + i]);
                    WriteThrough(ins.A + i);
                }

                break;
            case Op.ChargeEnv:
                Position(pc);
                _il.Emit(OpCodes.Ldarg_1);
                Int(ins.A);
                Call(nameof(Vm.Jit.ChargeEnv));
                break;
            case Op.LoadSlot or Op.LoadSlotChecked:
                Position(pc);
                _il.Emit(OpCodes.Ldarg_2);
                Int(ins.A);
                Int(ins.B);
                Call(op == Op.LoadSlot ? nameof(Vm.Jit.LoadSlot) : nameof(Vm.Jit.LoadSlotChecked));
                StoreValue(d);
                break;
            case Op.StoreSlot or Op.StoreSlotChecked or Op.InitSlot:
                Position(pc);
                _il.Emit(OpCodes.Ldarg_2);
                Int(ins.A);
                Int(ins.B);
                LoadValue(d - 1, s[d - 1]);
                Call(op == Op.StoreSlotChecked ? nameof(Vm.Jit.StoreSlotChecked) : nameof(Vm.Jit.StoreSlot));
                break;
            case Op.LoadGlobal:
                Position(pc);
                _il.Emit(OpCodes.Ldarg_2);
                _il.Emit(OpCodes.Ldloc, _fc);
                Int(ins.A);
                Int(ins.B);
                Call(nameof(Vm.Jit.LoadGlobal));
                StoreValue(d);
                break;
            case Op.StoreGlobal:
                Position(pc);
                _il.Emit(OpCodes.Ldarg_2);
                _il.Emit(OpCodes.Ldloc, _fc);
                Int(ins.A);
                LoadValue(d - 1, s[d - 1]);
                Int(ins.B);
                Call(nameof(Vm.Jit.StoreGlobal));
                break;
            case Op.PushScope:
                Position(pc);
                _il.Emit(OpCodes.Ldarg_2);
                _il.Emit(OpCodes.Ldloc, _fc);
                Int(ins.A);
                Call(nameof(Vm.Jit.PushScope));
                break;
            case Op.PopScope or Op.CopyScope:
                Position(pc);
                _il.Emit(OpCodes.Ldarg_2);
                Call(op == Op.PopScope ? nameof(Vm.Jit.PopScope) : nameof(Vm.Jit.CopyScope));
                break;
            case Op.LoadArg:
                _il.Emit(OpCodes.Ldarg_2);
                Int(ins.A);
                Call(nameof(Vm.Jit.LoadArg));
                StoreValue(d);
                break;
            case Op.LoadThis:
                Position(pc);
                _il.Emit(OpCodes.Ldarg_2);
                Call(nameof(Vm.Jit.LoadThis));
                StoreValue(d);
                break;
            case Op.MakeClosure:
                Position(pc);
                _il.Emit(OpCodes.Ldarg_2);
                _il.Emit(OpCodes.Ldloc, _fc);
                Int(ins.A);
                Call(nameof(Vm.Jit.MakeClosure));
                StoreValue(d);
                break;
            case Op.GetProp or Op.GetMethod:
                Position(pc);
                if (op == Op.GetMethod)
                {
                    Move(d - 1, s[d - 1], d);
                }

                _il.Emit(OpCodes.Ldarg_1);
                _il.Emit(OpCodes.Ldloc, _fc);
                LoadValue(d - 1, s[d - 1]);
                Int(ins.A);
                Int(ins.B);
                // Asked of the instruction, not of the name: compiled code is shared by bytecode, which does not hold names.
                Call(_code.Ops[pc].Op == Op.FGetLength ? nameof(Vm.Jit.GetLength) : nameof(Vm.Jit.GetProp));
                StoreValue(d - 1);
                break;
            case Op.SetProp:
                Position(pc);
                _il.Emit(OpCodes.Ldloc, _fc);
                LoadValue(d - 2, s[d - 2]);
                LoadValue(d - 1, s[d - 1]);
                Int(ins.A);
                Int(ins.B);
                Call(nameof(Vm.Jit.SetProp));
                Move(d - 1, s[d - 1], d - 2);
                break;
            case Op.GetElem:
                Position(pc);
                LoadValue(d - 2, s[d - 2]);
                LoadValue(d - 1, s[d - 1]);
                Call(nameof(Vm.Jit.GetElem));
                StoreValue(d - 2);
                break;
            case Op.GetElemMethod:
                Position(pc);
                LoadValue(d - 2, s[d - 2]);
                LoadValue(d - 1, s[d - 1]);
                Call(nameof(Vm.Jit.GetElem));
                Move(d - 2, s[d - 2], d - 1);
                StoreValue(d - 2);
                break;
            case Op.SetElem:
                Position(pc);
                _il.Emit(OpCodes.Ldloc, _fc);
                LoadValue(d - 3, s[d - 3]);
                LoadValue(d - 2, s[d - 2]);
                LoadValue(d - 1, s[d - 1]);
                Call(nameof(Vm.Jit.SetElem));
                Move(d - 1, s[d - 1], d - 3);
                break;
            case Op.NewObject or Op.NewArray:
                Position(pc);
                _il.Emit(OpCodes.Ldarg_1);
                _il.Emit(OpCodes.Ldarg_2);
                Int(ins.A);
                Call(op == Op.NewObject ? nameof(Vm.Jit.NewObject) : nameof(Vm.Jit.NewArray));
                StoreValue(d);
                break;
            case Op.DefineField:
                Position(pc);
                _il.Emit(OpCodes.Ldloc, _fc);
                LoadValue(d - 2, s[d - 2]);
                LoadValue(d - 1, s[d - 1]);
                Int(ins.A);
                Int(ins.B);
                Call(nameof(Vm.Jit.DefineField));
                break;
            case Op.Typeof:
                if (TypeofCompared(pc, s) is { } test)
                {
                    return TypeTest(s, test.Word, test.Compare, test.Result);
                }

                LoadValue(d - 1, s[d - 1]);
                Call(nameof(Vm.Jit.Typeof));
                StoreValue(d - 1);
                break;
            case Op.BitNot:
                if (s[d - 1] == Kind.Number)
                {
                    LoadNumber(d - 1);
                    Call(nameof(Vm.Jit.BitNotNumber));
                    StoreNumber(d - 1);
                }
                else
                {
                    Position(pc);
                    LoadValue(d - 1, Kind.Any);
                    Call(nameof(Vm.Jit.BitNot));
                    StoreValue(d - 1);
                }

                break;
            case Op.In:
                Position(pc);
                LoadValue(d - 2, s[d - 2]);
                LoadValue(d - 1, s[d - 1]);
                Call(nameof(Vm.Jit.In));
                StoreValue(d - 2);
                break;
            case Op.CheckObjectCoercibleDestructure:
                Position(pc);
                LoadValue(d - 1, s[d - 1]);
                _il.Emit(OpCodes.Ldloc, _fc);
                Int(ins.A);
                Int(ins.B);
                Call(nameof(Vm.Jit.CheckDestructure));
                break;
            case Op.ForInNext:
                // Both ways on expect every operand as an arbitrary value.
                for (int i = 0; i < d; i++)
                {
                    if (s[i] == Kind.Number)
                    {
                        LoadNumber(i);
                        Call(nameof(Vm.Jit.Box));
                        StoreValue(i);
                    }
                }

                Position(pc);
                _il.Emit(OpCodes.Ldarg_1);
                _il.Emit(OpCodes.Ldloc, ValueAt(d - 1));
                Call(nameof(Vm.Jit.ForInNext));
                StoreValue(d);
                _il.Emit(OpCodes.Ldloc, ValueAt(d));
                Call(nameof(Vm.Jit.IsExit));
                _il.Emit(OpCodes.Brtrue, _labels[ins.A]);
                break;
            case Op.ArrayPush:
                Position(pc);
                LoadValue(d - 2, s[d - 2]);
                LoadValue(d - 1, s[d - 1]);
                Call(nameof(Vm.Jit.ArrayPush));
                break;
            case Op.Add or Op.Sub or Op.Mul or Op.Div or Op.Mod or Op.BitAnd or Op.BitOr or Op.BitXor or Op.Shl or Op.Shr or Op.UShr:
                Arithmetic(pc, op, s);
                break;
            case Op.Eq or Op.Ne or Op.StrictEq or Op.StrictNe or Op.Lt or Op.Le or Op.Gt or Op.Ge:
                if (s[d - 2] != Kind.Number || s[d - 1] != Kind.Number)
                {
                    Position(pc);
                }

                Compare(op, s);

                // A comparison feeding a conditional jump branches on it directly.
                return BoolResult(pc, d - 2);
            case Op.Neg or Op.ToNumeric or Op.Inc or Op.Dec:
                if (s[d - 1] == Kind.Number)
                {
                    if (op != Op.ToNumeric)
                    {
                        LoadNumber(d - 1);
                        if (op == Op.Neg)
                        {
                            _il.Emit(OpCodes.Neg);
                        }
                        else
                        {
                            _il.Emit(OpCodes.Ldc_R8, 1.0);
                            _il.Emit(op == Op.Inc ? OpCodes.Add : OpCodes.Sub);
                        }

                        StoreNumber(d - 1);
                    }
                }
                else
                {
                    Position(pc);
                    LoadValue(d - 1, Kind.Any);
                    Call(op.ToString());
                    StoreValue(d - 1);
                }

                break;
            case Op.Plus:
                if (s[d - 1] != Kind.Number)
                {
                    Position(pc);
                    LoadValue(d - 1, Kind.Any);
                    Call(nameof(Vm.Jit.ToNumber));
                    StoreNumber(d - 1);
                }

                break;
            case Op.Not:
                Truthy(d - 1, s[d - 1]);
                Int(0);
                _il.Emit(OpCodes.Ceq);
                Call(nameof(Vm.Jit.Boolean));
                StoreValue(d - 1);
                break;
            case Op.Jmp:
                Goto(s, ins.A);
                return pc;
            case Op.JmpBack:
                Position(pc);
                _il.Emit(OpCodes.Ldarg_1);
                Call(nameof(Vm.Jit.Fuel));
                Goto(s, ins.A);
                return pc;
            case Op.JmpIfFalse or Op.JmpIfTrue:
                Truthy(d - 1, s[d - 1]);
                Branch(op == Op.JmpIfTrue, s[..(d - 1)], ins.A);
                break;
            case Op.JmpIfFalseKeep or Op.JmpIfTrueKeep:
                Truthy(d - 1, s[d - 1]);
                Branch(op == Op.JmpIfTrueKeep, s, ins.A);
                break;
            case Op.JmpIfNotNullishKeep or Op.JmpIfNotUndefKeep:
                LoadValue(d - 1, s[d - 1]);
                Call(op == Op.JmpIfNotNullishKeep ? nameof(Vm.Jit.IsNullish) : nameof(Vm.Jit.IsUndefined));
                Branch(false, s, ins.A);
                break;
            case Op.JmpNullishUndef or Op.JmpNullishUndef2:
                {
                    int at = op == Op.JmpNullishUndef ? d - 1 : d - 2;
                    Label stay = _il.DefineLabel();
                    LoadValue(at, s[at]);
                    Call(nameof(Vm.Jit.IsNullish));
                    _il.Emit(OpCodes.Brfalse, stay);
                    Call(nameof(Vm.Jit.Undefined));
                    StoreValue(at);
                    Goto([.. s[..at], Kind.Any], ins.A);
                    _il.MarkLabel(stay);
                    break;
                }

            case Op.JmpIfStrictEq:
                Position(pc);
                Compare(Op.StrictEq, s);
                Branch(true, s[..(d - 2)], ins.A);
                break;
            case Op.TryEnter:
                // What is below the handler stays as it is for as long as the handler is in place, and must be in the frame for it.
                Spill(s, 0, d - ins.B);
                _il.Emit(OpCodes.Ldarg_2);
                Int(ins.A);
                Int(_code.NumLocals + d - ins.B);
                Call(nameof(Vm.Jit.TryEnter));
                break;
            case Op.TryLeave:
                _il.Emit(OpCodes.Ldarg_2);
                Call(nameof(Vm.Jit.TryLeave));
                break;
            case Op.Return or Op.ReturnUndef:
                Position(pc);
                _il.Emit(OpCodes.Ldarg_2);
                if (op == Op.Return)
                {
                    LoadValue(d - 1, s[d - 1]);
                }
                else
                {
                    Call(nameof(Vm.Jit.Undefined));
                }

                Call(nameof(Vm.Jit.Return));
                _il.Emit(OpCodes.Ret);
                return pc;
            case Op.Call or Op.New:
                Invoke(pc, ins, s);
                break;
            default:
                throw new InvalidOperationException("internal error: no translation for " + op);
        }

        return Fall(pc, pc + 1);
    }

    /// <summary>Continues from <paramref name="last"/> to <paramref name="next"/>, which is emitted right after.</summary>
    private int Fall(int last, int next)
    {
        // A join may expect a wider kind than this way in leaves.
        Convert(_a.After[last]!, next);
        return last;
    }

    private void CheckLocal(Instr ins)
    {
        if (_a.Locals[ins.A] == Kind.Any)
        {
            _il.Emit(OpCodes.Ldloc, _locals[ins.A]);
            _il.Emit(OpCodes.Ldloc, _fc);
            Int(ins.B);
            Call(nameof(Vm.Jit.CheckLocal));
        }
    }

    /// <summary>Moves the first of <paramref name="count"/> operands from <paramref name="at"/> to the top of them.</summary>
    private void Rotate(Kind[] s, int at, int count)
    {
        for (int i = 0; i < count; i++)
        {
            LoadValueOrNumber(at + i, s[at + i]);
        }

        for (int i = count - 1; i >= 0; i--)
        {
            int to = at + ((i + count - 1) % count);
            _il.Emit(OpCodes.Stloc, s[at + i] == Kind.Number ? NumberAt(to) : ValueAt(to));
        }
    }

    private void Arithmetic(int pc, Op op, Kind[] s)
    {
        int b = s.Length - 1;
        int a = b - 1;
        bool numbers = s[a] == Kind.Number && s[b] == Kind.Number;
        if (numbers && op is Op.Add or Op.Sub or Op.Mul or Op.Div or Op.Mod)
        {
            LoadNumber(a);
            LoadNumber(b);
            if (op == Op.Mod)
            {
                Call(nameof(Vm.Jit.Remainder));
            }
            else
            {
                _il.Emit(op switch { Op.Add => OpCodes.Add, Op.Sub => OpCodes.Sub, Op.Mul => OpCodes.Mul, _ => OpCodes.Div });
            }

            StoreNumber(a);
            return;
        }

        if (!numbers)
        {
            Position(pc);
        }

        if (op == Op.Add)
        {
            _il.Emit(OpCodes.Ldarg_1);
        }

        LoadValue(a, s[a]);
        LoadValue(b, s[b]);
        Call(op.ToString());
        if (op == Op.UShr || (numbers) || (op != Op.Add && (s[a] == Kind.Number || s[b] == Kind.Number)))
        {
            Call(nameof(Vm.Jit.Num));
            StoreNumber(a);
        }
        else
        {
            StoreValue(a);
        }
    }

    private void Invoke(int pc, Instr ins, Kind[] s)
    {
        int d = s.Length;
        int bs = d - ins.A - (ins.Op == Op.Call ? 2 : 1);
        Position(pc);
        LocalBuilder result = ValueAt(bs);
        string argc = ins.A.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (_free)
        {
            _il.Emit(OpCodes.Ldarg_1);
            bool many = ins.A > Analysis.MaxFreeArity;
            int named = many ? d - ins.A : d;
            for (int i = bs; i < named; i++)
            {
                LoadValue(i, s[i]);
            }

            if (many)
            {
                Int(ins.A);
                _il.Emit(OpCodes.Newarr, typeof(JsValue));
                for (int i = named; i < d; i++)
                {
                    _il.Emit(OpCodes.Dup);
                    Int(i - named);
                    LoadValue(i, s[i]);
                    _il.Emit(OpCodes.Stelem, typeof(JsValue));
                }
            }

            Call(many ? ins.Op == Op.New ? nameof(Vm.Jit.FreeNewMany) : nameof(Vm.Jit.FreeCallMany) : (ins.Op == Op.New ? "FreeNew" : "FreeSite") + argc);
            _il.Emit(OpCodes.Stloc, result);
            _il.Emit(OpCodes.Ldloc, result);
            Call(nameof(Vm.Jit.IsExit));
            if (_try < 0)
            {
                _il.Emit(OpCodes.Brtrue, Way(pc, s, bs));
                return;
            }

            // The ways are outside every .NET try block, which can only be left like this.
            Label stayed = _il.DefineLabel();
            _il.Emit(OpCodes.Brfalse, stayed);
            _il.Emit(OpCodes.Leave, Way(pc, s, bs));
            _il.MarkLabel(stayed);
            return;
        }

        _il.Emit(OpCodes.Ldarg_1);
        _il.Emit(OpCodes.Ldarg_2);
        Int(_code.NumLocals + bs);
        if (ins.A <= Analysis.MaxFreeArity)
        {
            // Frameless.g.cs. The test for a callee without a frame, the call, and the spill for one with a frame are in helpers, of which
            // the runtime compiles the test and the call into the site. It gives up optimizing a method not only by its IL size but also
            // by how often its IL names a local, so a site names each operand once.
            for (int i = bs; i < d; i++)
            {
                LoadValue(i, s[i]);
            }

            Call((ins.Op == Op.New ? "FramedNew" : "FramedSite") + argc);
        }
        else
        {
            Spill(s, bs, d);
            Int(ins.A);
            Call(ins.Op == Op.Call ? nameof(Vm.Jit.Call) : nameof(Vm.Jit.Construct));
        }

        _il.Emit(OpCodes.Stloc, result);
        _il.Emit(OpCodes.Ldloc, result);
        Call(nameof(Vm.Jit.IsExit));

        // The callee runs in the interpreter and returns into this frame: what is below the call must be there.
        _il.Emit(OpCodes.Brtrue, Way(pc, s, bs));
    }
}
