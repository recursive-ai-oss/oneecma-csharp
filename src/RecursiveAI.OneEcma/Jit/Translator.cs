using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Reflection.Emit;

namespace RecursiveAI.OneEcma.Jit;

/// <summary>
/// Translates one function's bytecode to IL. The operand stack and the locals live in IL locals (numbers unboxed); the frame is
/// written only where the interpreter or something called out needs it, and at every exit back to the interpreter. The IL
/// uses no pointers and every array access is bounds checked; what C# could not say is that it sets the fields of a JsValue one by one
/// (see "small operations written in place"), in locals and through the bounds-checked address of an array element.
/// </summary>
[RequiresDynamicCode("Emits IL; callers check RuntimeFeature.IsDynamicCodeSupported.")]
internal sealed partial class Translator
{
    private const BindingFlags Members = BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    private static readonly FieldInfo FramePc = typeof(Frame).GetField("Pc", Members)!;
    private static readonly FieldInfo FrameSp = typeof(Frame).GetField("Sp", Members)!;
    private static readonly FieldInfo FrameStack = typeof(Frame).GetField("Stack", Members)!;
    private static readonly FieldInfo FrameCode = typeof(Frame).GetField("Code", Members)!;
    private static readonly FieldInfo FrameEnv = typeof(Frame).GetField("Env", Members)!;
    private static readonly FieldInfo EnvParent = typeof(Env).GetField("Parent", Members)!;
    private static readonly FieldInfo EnvSlots = typeof(Env).GetField("Slots", Members)!;
    private static readonly FieldInfo CodeConsts = typeof(FunctionCode).GetField("Consts", Members)!;
    private static readonly FieldInfo CallsSettledField = typeof(FunctionCode).GetField("CallsSettled", Members)!;
    private static readonly FieldInfo ValueRef = typeof(JsValue).GetField("Ref", Members)!;
    private static readonly FieldInfo ValueBits = typeof(JsValue).GetField("_bits", Members)!;
    private static readonly FieldInfo FunctionRealm = typeof(JsFunction).GetField("Realm", Members)!;
    private static readonly FieldInfo AgentRealm = typeof(Agent).GetField("Realm", Members)!;
    private static readonly FieldInfo AgentFuel = typeof(Agent).GetField("Fuel", Members)!;
    private static readonly FieldInfo AgentAlarm = typeof(Agent).GetField("Alarm", Members)!;
    private static readonly MethodInfo AlarmRung = typeof(Alarm).GetProperty("Rung", Members)!.GetMethod!;
    private static readonly FieldInfo ExitMarker = typeof(Vm.Jit).GetField("ExitMarker", Members)!;

    private static readonly FieldInfo FuncCode = typeof(ScriptFunction).GetField("Code", Members)!;
    private static readonly FieldInfo FuncEnv = typeof(ScriptFunction).GetField("Env", Members)!;
    private static readonly FieldInfo ActPc = typeof(Act).GetField("Pc", Members)!;

    private readonly FunctionCode _code;
    private readonly Analysis _a;

    // The frameless form (Frameless.cs): argument 2 is the function and not the frame, 3 is `this`, 4 and up are the parameters.
    // When it reads `arguments`, 4 is a span of them instead, and the environment they are mapped to is kept when they are (sloppy functions).
    private readonly bool _free;
    private readonly int _arity;
    private readonly bool _span;
    private LocalBuilder? _mapped;

    // The form with a frame that takes the plain one's place (CodeCache): its call sites test for a frameless callee and call it.
    private readonly bool _direct;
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
    private readonly Dictionary<string, (Label Label, Kind[] Stack, bool[]? Live, int Try, List<int>? Walks, bool Deopt)> _ways = [];
    private readonly Emitter _il;

    // The instructions this method holds, [_from, _to): all of them, or one range of a function made of several methods (SplitCode).
    private readonly SplitPlan? _plan;
    private readonly int _from;
    private readonly int _to;

    // A range has only the locals its instructions use; what else is live stays in the frame. Those it writes go back there.
    private readonly bool[] _used;
    private readonly bool[] _written;

    // Jumps out of the range, by target: each leaves at a stub after the code (Crossings).
    private readonly Dictionary<int, Label> _crossings = [];
    private readonly LocalBuilder _st;
    private readonly LocalBuilder _fc;
    private readonly LocalBuilder?[] _locals;
    private readonly LocalBuilder?[] _numbers;
    private readonly LocalBuilder?[] _values;
    private readonly Label[] _labels;
    private readonly Label _exit;

    // For the small operations written in place: the slot being stored to, and the payload of a boolean.
    private readonly LocalBuilder _slot;
    private readonly LocalBuilder _payload;

    // For the operators written in place: the reference of the operand being tested, and the same as a string.
    private readonly LocalBuilder _object;
    private readonly LocalBuilder _string;

    // Operands whose value is known here, as the payload of a value without a reference; numbers already boxed by Ready.
    private readonly ulong?[] _known;

    // The string constant an operand holds, where that is known here: its number in the constants, plus 1. One whose only reader is an operator
    // that has it in its own code is not loaded at all (_unread), and the operator loads it itself if it has to.
    private readonly int[] _text;
    private readonly bool[] _unread;
    private readonly bool[] _ready;

    // Whether stores and constants are written in place, or as calls the JIT inlines (see "small operations written in place").
    private readonly bool _inPlace;

    // What the method takes over and leaves behind, written down for CutCheck; null unless methods are being checked. With it: the
    // instruction being written, the one a jump or fall being written goes to, and the target of the stub being written.
    private readonly CutRecord? _record;
    private int _at = -1;
    private int _edge = -1;
    private int _stub = -1;

    /// <summary>
    /// The bytecode length from which they are written in place, where the JIT starts to refuse inlining. In every function they took 0.7%
    /// fewer instructions on warm React, Vue and Preact page scripts, but more IL to compile: 7% more instructions on Vue's first run.
    /// </summary>
    private const int InPlaceFrom = 300;

    private Translator(FunctionCode code, Analysis a, Emitter il, SplitPlan? plan, int range, CutRecord? record, bool free = false, int arity = 0, bool direct = false)
    {
        _record = record;
        _deoptChecks = code.DeoptChecks;
        _arity = arity;
        _span = free && arity == Analysis.SpanArity;
        _direct = direct;
        _code = code;
        _a = a;
        _il = il;
        _plan = plan;
        _from = plan is null ? 0 : plan.Starts[range];
        _to = plan is null || range + 1 == plan.Starts.Length ? a.Ops.Length : plan.Starts[range + 1];
        _used = new bool[a.Locals.Length];
        _written = new bool[a.Locals.Length];
        FindLocals();
        _st = il.DeclareLocal(typeof(JsValue[]));
        _fc = il.DeclareLocal(typeof(FunctionCode));
        _slot = il.DeclareLocal(typeof(JsValue).MakeByRefType());
        _payload = il.DeclareLocal(typeof(ulong));
        _object = il.DeclareLocal(typeof(object));
        _string = il.DeclareLocal(typeof(string));
        _known = new ulong?[code.StackSize + 2];
        _text = new int[code.StackSize + 2];
        _unread = new bool[code.StackSize + 2];
        _ready = new bool[code.StackSize + 2];
        _inPlace = a.Ops.Length >= InPlaceFrom;
        il.LimitsLocals = _inPlace;
        _locals = new LocalBuilder?[a.Locals.Length];
        for (int i = 0; i < _locals.Length; i++)
        {
            _locals[i] = _used[i] ? il.DeclareLocal(a.Locals[i] == Kind.Number ? typeof(double) : typeof(JsValue)) : null;
        }

        _numbers = new LocalBuilder?[code.StackSize + 2];
        _values = new LocalBuilder?[code.StackSize + 2];
        _labels = new Label[a.Ops.Length];
        for (int i = _from; i < _to; i++)
        {
            _labels[i] = il.DefineLabel();
        }

        _exit = il.DefineLabel();
        FindWalks();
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

    /// <summary>
    /// The compiled form of <paramref name="code"/> that runs a frame: the plain one, or when <paramref name="direct"/> the one whose call
    /// sites call frameless functions directly. One method, or several when one would be over the JIT's limits, whose ranges are then
    /// still to be compiled (<see cref="SplitCode.CompileWarm"/>). The two forms are counted and cut each for itself: a direct call site is
    /// larger than a plain one.
    /// </summary>
    internal static CompiledCode Translate(FunctionCode code, Analysis a, bool direct)
    {
        int[] bytes = new int[a.Ops.Length];
        int[] references = new int[a.Ops.Length];
        int[] locals = new int[a.Ops.Length];

        // A function long enough to need cutting is counted first and written once it is known in which form.
        if ((a.Ops.Length < CountFrom || Fits(code, a, null, 0, direct, bytes, references, locals))
            && Translate(code, a, null, 0, direct, bytes, references, locals) is { } whole)
        {
            return whole;
        }

        for (double scale = 1; ; scale *= 0.85)
        {
            SplitPlan plan = SplitPlan.Of(a, bytes, references, locals, scale);
            bool fits = true;
            for (int range = 0; range < plan.Starts.Length && fits && plan.NearLimits; range++)
            {
                fits = Fits(code, a, plan, range, direct, null, null, null);
            }

            // The last word is for a function no cut helps: its largest ranges run unoptimized, as all of it did.
            if (fits || scale < 0.1)
            {
                return new SplitCode(code, a, plan, direct).Run;
            }
        }
    }

    /// <summary>Shorter functions are far from the limits.</summary>
    private const int CountFrom = 300;

    /// <summary>Whether the JIT optimizes this method; writes nothing.</summary>
    private static bool Fits(FunctionCode code, Analysis a, SplitPlan? plan, int range, bool direct, int[]? bytes, int[]? references, int[]? locals)
    {
        var il = new Emitter(null);
        new Translator(code, a, il, plan, range, null, direct: direct).Body(bytes, references, locals);
        return il.JitOptimizes;
    }

    /// <summary>One range of a function made of several methods.</summary>
    internal static CompiledCode Translate(FunctionCode code, Analysis a, SplitPlan plan, int range, bool direct) => Translate(code, a, plan, range, direct, null, null, null)!;

    /// <summary>The method, or null when it is a whole function the JIT would not optimize.</summary>
    private static CompiledCode? Translate(FunctionCode code, Analysis a, SplitPlan? plan, int range, bool direct, int[]? bytes, int[]? references, int[]? locals)
    {
        string name = "js:" + code.Name + (direct ? "~direct" : "") + (plan is null ? "" : "[" + (range + 1) + "/" + plan.Starts.Length + "]");
        Profiling.UniqueName(ref name);
        var method = new DynamicMethod(name, typeof(JsValue), [typeof(object), typeof(Agent), typeof(Frame), typeof(int)], typeof(Translator).Module, skipVisibility: true);
        var il = new Emitter(method.GetILGenerator());
        CutRecord? record = CutCheck.Enabled ? new CutRecord() : null;
        new Translator(code, a, il, plan, range, record, direct: direct).Body(bytes, references, locals);
        if (record is not null)
        {
            CutCheck.Verify(code, a, plan, range, record);
        }

        if (plan is null && !il.JitOptimizes)
        {
            return null;
        }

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

        bool span = arity == Analysis.SpanArity;
        var args = new Type[span ? 5 : 4 + arity];
        Array.Fill(args, typeof(JsValue));
        (args[0], args[1], args[2]) = (typeof(object), typeof(Agent), typeof(ScriptFunction));
        if (span)
        {
            args[4] = typeof(ReadOnlySpan<JsValue>);
        }

        string name = "js:" + code.Name + "~frameless";
        Profiling.UniqueName(ref name);
        var method = new DynamicMethod(name, typeof(JsValue), args, typeof(Translator).Module, skipVisibility: true);
        var il = new Emitter(method.GetILGenerator());
        new Translator(code, a, il, null, 0, null, free: true, arity).FreeBody();

        // A frameless form is one method: it has no frame to go from one method to the next with. Over the JIT's limits it would run
        // unoptimized, so it is not made, and the function goes on running with a frame, in several methods. Below them it is made
        // however many locals the JIT ends up with (FreeLimitsLocals).
        il.LimitsLocals = FreeLimitsLocals;
        return il.JitOptimizes ? method.CreateDelegate(Vm.Jit.FreeTypes[arity], null) : null;
    }

    /// <summary>
    /// Whether a function gets no frameless form when its count of the JIT's locals is over <see cref="SplitPlan.MaxLocals"/>, where a
    /// form with a frame is cut. It is not: past that count the JIT stops compiling helpers into the method, and a call from it is
    /// still made without a frame.
    /// </summary>
    private const bool FreeLimitsLocals = false;

    /// <summary>
    /// About how many locals the JIT ends up with at a call site that tests for a frameless callee and calls it (FramedSite, FramedNew,
    /// FreeSite and FreeNew in Frameless.g.cs): the helper is compiled into the site, and its test, the callee's code and the value
    /// returned get locals of the JIT's own. <see cref="Emitter"/> counts 3 for a call; a function is cut by this count.
    /// </summary>
    private const int SiteLocals = 12;

    /// <summary>A call of a helper for a call site that the JIT compiles into it.</summary>
    private void Site(string name)
    {
        Call(name);
        _il.Inlined(SiteLocals - 3);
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
        if (_span && !_a.ReadsArgumentsObject())
        {
            // The record is used again from call to call, and a frame made on the way out takes the object in it: none here.
            _il.Emit(OpCodes.Ldloc, _act);
            Call(nameof(Vm.Jit.FreeNoArguments));
        }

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
        if (_span)
        {
            Span();
            Call(nameof(Vm.Jit.FreeNoRoomSpan));
        }
        else
        {
            Int(_arity);
            Call(nameof(Vm.Jit.FreeNoRoom));
            _il.Emit(OpCodes.Stloc, _st);
            StoreArguments();
        }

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

        // The instruction written before this one, when it is also the one before it in the bytecode.
        int last = -1;
        int cold = _cold.Count;
        for (; pc < _a.Ops.Length; pc++)
        {
            if (_a.Region[pc] == region && _a.Stack[pc] is { } stack)
            {
                _il.MarkLabel(_labels[pc]);

                // What is known of the operands holds along the bytecode: not at the target of a jump, and not after instructions that
                // were passed over or written elsewhere, which a TryLeave among them falls out of.
                if (last != pc - 1 || _a.IsTarget[pc])
                {
                    ForgetAll();
                }

                if (_a.Ops[pc].Op == Op.TryEnter)
                {
                    FreeTry(pc, stack);
                    ForgetAll();
                }
                else
                {
                    pc = Instruction(pc, stack);
                    last = pc;
                }

                Array.Clear(_ready);
            }
        }

        ColdArms(cold, null, null, null);
    }

    private void Span() => _il.Emit(OpCodes.Ldarg_S, (byte)4);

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

        // The interpreter has the engine's walk as the operand of a for-in, where this method may have the object: this way out makes it.
        List<int>? walks = null;
        foreach (Analysis.Walk walk in _walks)
        {
            if (walk.Depth < below && walk.Open[pc])
            {
                (walks ??= []).Add(walk.Depth);
                key += " walk " + walk.Depth.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        if (_try >= 0)
        {
            key += " try " + _try.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        if (!_ways.TryGetValue(key, out (Label Label, Kind[] Stack, bool[]? Live, int Try, List<int>? Walks, bool Deopt) way))
        {
            _ways[key] = way = (_il.DefineLabel(), kept, live, _try, walks, false);
        }

        // The way stores them (Ways).
        _record?.Spills.Add((_at, _stub, 0, below));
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
        foreach ((Label label, Kind[] stack, bool[]? live, int handler, List<int>? walks, bool deopt) in _ways.Values)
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
                Call(deopt ? nameof(Vm.Jit.FreeDeopt) : nameof(Vm.Jit.FreeExit));
                _il.Emit(OpCodes.Stloc, _st);
                Handlers(handler);
            }

            foreach (int depth in walks ?? [])
            {
                HandOverWalk(depth);
            }

            StoreOperandsCold(stack, stack.Length);
            if (live is null)
            {
                shared = true;
                _il.Emit(OpCodes.Br, _exit);
            }
            else
            {
                StoreLocals(live);

                // Before any call too: the interpreter may read a parameter that no instruction after a call does.
                if (deopt && !_span && _arity > 0 && !ReadsArgumentsLate())
                {
                    _il.Emit(OpCodes.Ldarg_1);
                    Int(_arity);
                    Call(nameof(Vm.Jit.FreeExitArgs));
                    _il.Emit(OpCodes.Stloc, _st);
                    StoreArguments();
                }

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
        if (FreeShared(pc, ins, s))
        {
            return true;
        }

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
                _il.Emit(OpCodes.Ldloc, _locals[ins.A]!);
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
                if (_span)
                {
                    Span();
                    Int(ins.A);
                    Call("At");
                }
                else
                {
                    _il.Emit(OpCodes.Ldarg_S, (byte)(4 + ins.A));
                }

                StoreValue(d);
                return true;
            case Op.LazyArguments:
                Position(pc);
                _il.Emit(OpCodes.Ldarg_1);
                _il.Emit(OpCodes.Ldloc, _act);
                Span();
                _il.Emit(OpCodes.Ldloc, _env);
                Int(ins.A);
                Call(nameof(Vm.Jit.FreeArguments));
                StoreValue(d);
                if (ins.A == 1)
                {
                    _mapped = _il.DeclareLocal(typeof(Env));
                    _il.Emit(OpCodes.Ldloc, _env);
                    _il.Emit(OpCodes.Stloc, _mapped);
                }

                return true;
            case Op.ArgsLength:
                _il.Emit(OpCodes.Ldloc, ValueAt(d - 1));
                Span();
                _il.Emit(OpCodes.Ldloc, _act);
                Int(pc);
                Call(nameof(Vm.Jit.FreeArgumentsLength));
                StoreValue(d - 1);
                return true;
            case Op.ArgsElem:
                bool number = _mapped is null && s[d - 1] == Kind.Number;
                if (!number)
                {
                    Ready(s, 1);
                }

                _il.Emit(OpCodes.Ldloc, ValueAt(d - 2));
                if (number)
                {
                    LoadNumber(d - 1);
                }
                else
                {
                    LoadValue(d - 1, s[d - 1]);
                }

                Span();
                _il.Emit(OpCodes.Ldloc, _act);
                if (_mapped is not null)
                {
                    _il.Emit(OpCodes.Ldloc, _mapped);
                }

                Int(pc);
                Call(_mapped is not null ? nameof(Vm.Jit.FreeArgumentSlow) : number ? nameof(Vm.Jit.FreeArgumentAt) : nameof(Vm.Jit.FreeArgument));
                StoreValue(d - 2);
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
            case Op.NewArray when ins.B != 0:
                Position(pc);
                _il.Emit(OpCodes.Ldarg_1);
                _il.Emit(OpCodes.Ldarg_2);
                _il.Emit(OpCodes.Ldloc, _fc);
                Int(ins.B - 1);
                Call(nameof(Vm.Jit.FreeNewConstantArray));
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

    /// <summary>What the method for a range (or for all of the function) takes over and leaves behind, without making the method.</summary>
    internal static CutRecord Describe(FunctionCode code, Analysis a, SplitPlan? plan, int range, bool direct = false)
    {
        var record = new CutRecord();
        new Translator(code, a, new Emitter(null), plan, range, record, direct: direct).Body(null, null, null);
        return record;
    }

    /// <summary>The locals the instructions of this method use, and those they write. The method of a whole function holds them all.</summary>
    /// <remarks>
    /// Iterator instructions name a local too (the done flag of an array pattern) and are not counted: a method that is cut runs them
    /// through the interpreter's handler, on the frame, and the frameless form, which uses the .NET local, is never cut.
    /// </remarks>
    private void FindLocals()
    {
        if (_plan is null)
        {
            Array.Fill(_used, true);
            Array.Fill(_written, true);
            return;
        }

        for (int pc = _from; pc < _to; pc++)
        {
            Instr ins = _a.Ops[pc];
            if (_a.Stack[pc] is null)
            {
                continue;
            }

            if (ins.Op is Op.LoadLocal or Op.LoadLocalChecked)
            {
                _used[ins.A] = true;
            }
            else if (ins.Op is Op.StoreLocal or Op.StoreLocalChecked or Op.SetLocal)
            {
                _used[ins.A] = _written[ins.A] = true;
            }
            else if (ins.Op == Op.InitLocalTdz)
            {
                Array.Fill(_used, true, ins.A, ins.B);
                Array.Fill(_written, true, ins.A, ins.B);
            }
        }
    }

    private void Body(int[]? bytes, int[]? references, int[]? locals)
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
        if (_from == 0 && !_a.LoopHeaders.Contains(0))
        {
            _il.Emit(OpCodes.Ldarg_3);
            _il.Emit(OpCodes.Brfalse, _labels[0]);
            if (_record is not null)
            {
                _record.EntersAtStart = true;
            }
        }

        Entries();

        for (int pc = _from; pc < _to; pc++)
        {
            if (_a.Stack[pc] is { } stack)
            {
                int first = pc;
                int offset = _il.Offset;
                int before = _il.References;
                int localsBefore = _il.JitLocals;
                _il.MarkLabel(_labels[pc]);
                if (pc == _from || _a.IsTarget[pc])
                {
                    ForgetAll();
                }

                _at = pc;
                pc = Instruction(pc, stack);
                _at = -1;
                _record?.Covered.Add((first, pc));
                if (pc >= _to)
                {
                    // Instructions translated as one must end where the method does: past it nothing jumps on to the next range.
                    throw new InvalidOperationException("internal error: the translation of " + _a.Ops[first].Op + " at " + first + " runs past the end of its method at " + _to);
                }

                Array.Clear(_ready);
                if (bytes is not null)
                {
                    bytes[first] = _il.Offset - offset;
                    references![first] = _il.References - before;
                    locals![first] = _il.JitLocals - localsBefore;
                }
            }
        }

        ColdArms(0, bytes, references, locals);

        Crossings();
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

    /// <summary>
    /// Writes the locals to the frame's stack. A frameless method writes them all to the frame just made, or only the
    /// <paramref name="live"/> ones when given. A method with a frame writes those it has written, but no pinned one: that is in the frame
    /// since it was stored, and this method may hold nothing of it: a range entered in the middle does not take over one that only a
    /// handler still reads (Needed), and would overwrite it here.
    /// </summary>
    private void StoreLocals(bool[]? live)
    {
        bool[]? stored = _record is null || _free ? null : _record.ExitLocals = new bool[_locals.Length];
        for (int i = 0; i < _locals.Length; i++)
        {
            if (_free ? live is null || live[i] : _written[i] && !_a.Pinned[i])
            {
                _il.Emit(OpCodes.Ldloc, _st);
                Int(i);
                _il.Emit(OpCodes.Ldloc, _locals[i]!);
                Call(_a.Locals[i] == Kind.Number ? nameof(Vm.Jit.StoreNumberCold) : nameof(Vm.Jit.StoreCold));
                if (stored is not null)
                {
                    stored[i] = true;
                }
            }
        }
    }

    private void Out()
    {
        if (_span)
        {
            _il.Emit(OpCodes.Ldarg_1);
            _il.Emit(OpCodes.Ldloc, _act);
            Span();
            LocalOrNull(_mapped);
            Call(nameof(Vm.Jit.FreeExitSpan));
        }
        else if (_free && ReadsArgumentsLate())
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

    private void StoreInFrame(int local)
    {
        FrameSlot(local);
        StoreInElement(_locals[local]!, _a.Locals[local], null);
    }

    private void LoadFromFrame(int local)
    {
        FrameValue(local);
        if (_a.Locals[local] == Kind.Number)
        {
            Call(nameof(Vm.Jit.NumberOrZero));
        }

        _il.Emit(OpCodes.Stloc, _locals[local]!);
    }

    /// <summary>Where a jump to <paramref name="pc"/> goes: the instruction itself, or the stub that leaves this range for the one that has it.</summary>
    private Label To(int pc)
    {
        if (pc >= _from && pc < _to)
        {
            return _labels[pc];
        }

        if (!_crossings.TryGetValue(pc, out Label stub))
        {
            stub = _il.DefineLabel();
            _crossings.Add(pc, stub);
        }

        return stub;
    }

    /// <summary>
    /// The jumps out of this range. The operands already have the kinds the target expects. Of the locals the frame lacks only what
    /// this range writes and the target may still read: one not written on the way here was live at the entry too, and taken over there.
    /// </summary>
    private void Crossings()
    {
        // What is known of the operands is known where an instruction is written, not here after the last one.
        ForgetAll();
        foreach ((int target, Label stub) in _crossings)
        {
            _il.MarkLabel(stub);
            _stub = target;
            Kind[] stack = _a.Stack[target]!;
            Spill(stack, 0, stack.Length);
            bool[]? stored = _record is null ? null : new bool[_locals.Length];
            for (int i = 0; i < _locals.Length; i++)
            {
                if (_written[i] && !_a.Pinned[i] && _a.LiveIn(target, i))
                {
                    StoreInFrame(i);
                    if (stored is not null)
                    {
                        stored[i] = true;
                    }
                }
            }

            _stub = -1;
            if (stored is not null)
            {
                _record!.Crossings.Add((target, stored));
            }

            Position(target);
            StackPointer(stack.Length);
            Call(nameof(Vm.Jit.Continue));
            _il.Emit(OpCodes.Ret);
        }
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

        if (_plan is not null)
        {
            for (int pc = _from; pc < _to; pc++)
            {
                if (_plan.IsCrossed[pc])
                {
                    entries.Add(pc);
                }
            }

            entries.RemoveAll(pc => pc < _from || pc >= _to);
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

        if (entries.Count == 0)
        {
            Call(nameof(Vm.Jit.Exit));
            _il.Emit(OpCodes.Ret);
            return;
        }

        entries.RemoveRange(distinct, entries.Count - distinct);

        // One stub per entry takes over its operands. The entries that need the same locals share the code that takes them over: for a
        // whole function that is every entry and every local; an entry another range jumps to takes only what is still needed there.
        var stubs = new Label[_to - _from];
        Label none = _il.DefineLabel();
        LocalBuilder target = _il.DeclareLocal(typeof(int));
        for (int pc = _from; pc < _to; pc++)
        {
            stubs[pc - _from] = entries.BinarySearch(pc) >= 0 ? _il.DefineLabel() : none;
        }

        _il.Emit(OpCodes.Ldarg_3);
        if (_from > 0)
        {
            Int(_from);
            _il.Emit(OpCodes.Sub);
        }

        _il.Emit(OpCodes.Switch, stubs);
        _il.MarkLabel(none);
        Call(nameof(Vm.Jit.Exit));
        _il.Emit(OpCodes.Ret);

        var groups = new List<(bool[] Locals, Label Label, List<Label> Targets)>();
        foreach (int pc in entries)
        {
            _il.MarkLabel(stubs[pc - _from]);
            Kind[] stack = _a.Stack[pc]!;
            for (int d = 0; d < stack.Length; d++)
            {
                Reload(d, stack[d]);
            }

            bool[] needed = Needed(pc);
            _record?.Entries.Add((pc, stack.Length, needed));
            int g = groups.FindIndex(x => x.Locals.AsSpan().SequenceEqual(needed));
            if (g < 0)
            {
                g = groups.Count;
                groups.Add((needed, _il.DefineLabel(), []));
            }

            Int(groups[g].Targets.Count);
            _il.Emit(OpCodes.Stloc, target);
            _il.Emit(OpCodes.Br, groups[g].Label);
            groups[g].Targets.Add(_labels[pc]);
        }

        foreach ((bool[] locals, Label label, List<Label> targets) in groups)
        {
            _il.MarkLabel(label);
            for (int i = 0; i < _locals.Length; i++)
            {
                if (locals[i])
                {
                    LoadFromFrame(i);
                }
            }

            if (targets.Count == 1)
            {
                _il.Emit(OpCodes.Br, targets[0]);
                continue;
            }

            _il.Emit(OpCodes.Ldloc, target);
            _il.Emit(OpCodes.Switch, [.. targets]);
            Call(nameof(Vm.Jit.Exit));
            _il.Emit(OpCodes.Ret);
        }
    }

    /// <summary>The locals an entry takes over from the frame.</summary>
    private bool[] Needed(int pc)
    {
        if (_plan is null || !_plan.IsCrossed[pc])
        {
            return _used;
        }

        var needed = new bool[_used.Length];
        for (int i = 0; i < needed.Length; i++)
        {
            needed[i] = _used[i] && _a.LiveIn(pc, i);
        }

        return needed;
    }

    /// <summary>Reads operand <paramref name="d"/> from the frame.</summary>
    private void Reload(int d, Kind kind)
    {
        Forget(d);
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
            StoreInFrame(local);
            _record?.WrittenThrough.Add((_at, local));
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

    private void Forget(int d)
    {
        _known[d] = null;
        _text[d] = 0;
        _unread[d] = false;
    }

    private void ForgetAll()
    {
        Array.Clear(_known);
        Array.Clear(_text);
        Array.Clear(_unread);
    }

    private void StoreNumber(int d)
    {
        Forget(d);
        _il.Emit(OpCodes.Stloc, NumberAt(d));
    }

    private void StoreValue(int d)
    {
        Forget(d);
        _il.Emit(OpCodes.Stloc, ValueAt(d));
    }

    // ---- small operations written in place ----
    // The JIT inlines nothing more into a method once it holds 921 locals (0.9 * JitMaxLocalsToTrack: dotnet/runtime v10.0.0
    // src/coreclr/jit/compiler.hpp:2327, fginline.cpp:1132), and its importer and every inlined helper add some: past about 430
    // bytecode instructions the helpers below stayed calls. Written here they add none. They set the two fields of a JsValue, which
    // are not readonly for this reason (Runtime/JsValue.cs). In a short function the JIT inlines all of them, so
    // stores, constants and boxes can stay calls there (_inPlace), at about half the IL.

    /// <summary>The value without a reference that has payload <paramref name="bits"/>, into <paramref name="to"/>.</summary>
    private void Constant(LocalBuilder to, ulong bits)
    {
        if (!_inPlace && (bits == 0 || bits == JsValue.Null.Bits))
        {
            Call(bits == 0 ? nameof(Vm.Jit.Undefined) : nameof(Vm.Jit.Null));
            _il.Emit(OpCodes.Stloc, to);
            return;
        }

        _il.Emit(OpCodes.Ldloca, to);
        if (bits == 0)
        {
            _il.Emit(OpCodes.Initobj, typeof(JsValue));
            return;
        }

        _il.Emit(OpCodes.Ldc_I8, (long)bits);
        NoReference(to);
    }

    private void StoreConstant(int d, JsValue v)
    {
        Constant(ValueAt(d), v.Bits);
        Forget(d);
        _known[d] = v.Bits;
    }

    /// <summary>With a bool on the IL stack: makes it operand <paramref name="d"/>.</summary>
    private void StoreBoolean(int d)
    {
        Forget(d);
        if (!_inPlace)
        {
            Call(nameof(Vm.Jit.Boolean));
            _il.Emit(OpCodes.Stloc, ValueAt(d));
            return;
        }

        _il.Emit(OpCodes.Conv_U8);
        _il.Emit(OpCodes.Ldc_I8, (long)JsValue.FromBoolean(false).Bits);
        _il.Emit(OpCodes.Add);
        _il.Emit(OpCodes.Stloc, _payload);
        _il.Emit(OpCodes.Ldloca, ValueAt(d));
        _il.Emit(OpCodes.Ldloc, _payload);
        NoReference(ValueAt(d));
    }

    /// <summary>With the address of <paramref name="to"/> and a payload on the IL stack: makes it the value without a reference that has it.</summary>
    private void NoReference(LocalBuilder to)
    {
        _il.Emit(OpCodes.Stfld, ValueBits);
        _il.Emit(OpCodes.Ldloca, to);
        _il.Emit(OpCodes.Ldnull);
        _il.Emit(OpCodes.Stfld, ValueRef);
    }

    /// <summary>The number in <paramref name="from"/> as a value.</summary>
    private void Box(LocalBuilder to, LocalBuilder from)
    {
        if (!_inPlace)
        {
            _il.Emit(OpCodes.Ldloc, from);
            Call(nameof(Vm.Jit.Box));
            _il.Emit(OpCodes.Stloc, to);
            return;
        }

        _il.Emit(OpCodes.Ldloca, to);
        _il.Emit(OpCodes.Ldloc, from);
        Call(nameof(Vm.Jit.NumberBits));
        NoReference(to);
    }

    /// <summary>Boxes operand <paramref name="d"/>, a number, into its value local; what is known of it stays.</summary>
    private void BoxOperand(int d)
    {
        Taken(d);
        if (_inPlace && _known[d] is { } bits)
        {
            Constant(ValueAt(d), bits);
        }
        else
        {
            Box(ValueAt(d), NumberAt(d));
        }
    }

    /// <summary>
    /// Boxes the top <paramref name="count"/> operands that are numbers, before anything is on the IL stack (a store to a local whose
    /// address is taken makes the JIT copy what is there). <see cref="LoadValue"/> then only loads them, until the instruction ends.
    /// </summary>
    private void Ready(Kind[] s, int count)
    {
        for (int d = s.Length - count; d < s.Length; d++)
        {
            if (s[d] == Kind.Number)
            {
                BoxOperand(d);
                _ready[d] = true;
            }
        }
    }

    /// <summary>Pushes the frame's slots and the number of one.</summary>
    private void FrameSlot(int slot)
    {
        _il.Emit(OpCodes.Ldloc, _st);
        Int(slot);
    }

    /// <summary>
    /// With slots and the number of one on the IL stack: stores <paramref name="from"/> there, or the value that is known to be in it. As in
    /// <see cref="JsValue.Copy"/> a value without a reference is written without the write barrier. The two fields are written
    /// through the slot's address, with the array's bounds checked: storing the value as a whole (<c>stelem</c>) needs no address, and
    /// cost 2 to 4% more instructions on React, Vue and Preact page scripts.
    /// </summary>
    private void StoreInElement(LocalBuilder from, Kind kind, ulong? known)
    {
        if (!_inPlace)
        {
            _il.Emit(OpCodes.Ldloc, from);
            if (kind == Kind.Number)
            {
                Call(nameof(Vm.Jit.Box));
            }

            Call(nameof(Vm.Jit.Store));
            return;
        }

        _il.Emit(OpCodes.Ldelema, typeof(JsValue));
        _il.Emit(OpCodes.Stloc, _slot);
        _il.Emit(OpCodes.Ldloc, _slot);
        if (known is { } bits)
        {
            _il.Emit(OpCodes.Ldc_I8, (long)bits);
        }
        else
        {
            _il.Emit(OpCodes.Ldloc, from);
            if (kind == Kind.Number)
            {
                Call(nameof(Vm.Jit.NumberBits));
            }
            else
            {
                _il.Emit(OpCodes.Ldfld, ValueBits);
            }
        }

        _il.Emit(OpCodes.Stfld, ValueBits);
        Label done = default;
        if (known is null && kind == Kind.Any)
        {
            Label none = _il.DefineLabel();
            done = _il.DefineLabel();
            _il.Emit(OpCodes.Ldloc, from);
            _il.Emit(OpCodes.Ldfld, ValueRef);
            _il.Emit(OpCodes.Brfalse, none);
            _il.Emit(OpCodes.Ldloc, _slot);
            _il.Emit(OpCodes.Ldloc, from);
            _il.Emit(OpCodes.Ldfld, ValueRef);
            _il.Emit(OpCodes.Stfld, ValueRef);
            _il.Emit(OpCodes.Br, done);
            _il.MarkLabel(none);
        }

        _il.Emit(OpCodes.Ldloc, _slot);
        _il.Emit(OpCodes.Ldnull);
        _il.Emit(OpCodes.Stfld, ValueRef);
        if (known is null && kind == Kind.Any)
        {
            _il.MarkLabel(done);
        }
    }

    /// <summary>With slots and the number of one on the IL stack: makes its value operand <paramref name="d"/>, field by field as it is stored.</summary>
    private void LoadElement(int d)
    {
        LocalBuilder to = ValueAt(d);
        Forget(d);
        if (!_inPlace)
        {
            _il.Emit(OpCodes.Ldelem, typeof(JsValue));
            _il.Emit(OpCodes.Stloc, to);
            return;
        }

        _il.Emit(OpCodes.Ldelema, typeof(JsValue));
        _il.Emit(OpCodes.Stloc, _slot);
        _il.Emit(OpCodes.Ldloca, to);
        _il.Emit(OpCodes.Ldloc, _slot);
        _il.Emit(OpCodes.Ldfld, ValueRef);
        _il.Emit(OpCodes.Stfld, ValueRef);
        _il.Emit(OpCodes.Ldloca, to);
        _il.Emit(OpCodes.Ldloc, _slot);
        _il.Emit(OpCodes.Ldfld, ValueBits);
        _il.Emit(OpCodes.Stfld, ValueBits);
    }

    /// <summary>Stores operand <paramref name="d"/> in the slot whose array and number are on the IL stack.</summary>
    private void StoreOperand(int d, Kind kind)
    {
        Taken(d);
        StoreInElement(kind == Kind.Number ? NumberAt(d) : ValueAt(d), kind, _known[d]);
    }

    /// <summary>Writes down that what is known of operand <paramref name="d"/> is about to be used in its place.</summary>
    private void Taken(int d)
    {
        if (_record is not null && _known[d] is { } bits)
        {
            _record.Constants.Add((_at, _edge, _stub, d, bits));
        }
    }

    /// <summary>Pushes the slots of the environment <paramref name="hops"/> out, and the slot's number.</summary>
    private void EnvSlot(int hops, int slot)
    {
        _il.Emit(OpCodes.Ldarg_2);
        _il.Emit(OpCodes.Ldfld, FrameEnv);
        for (; hops > 0; hops--)
        {
            _il.Emit(OpCodes.Ldfld, EnvParent);
        }

        _il.Emit(OpCodes.Ldfld, EnvSlots);
        Int(slot);
    }

    /// <summary>With the payload of a binding's value on the IL stack: goes on at the label returned when it has been initialised.</summary>
    private Label IfInitialised()
    {
        Label ok = _il.DefineLabel();
        _il.Emit(OpCodes.Ldc_I8, (long)JsValue.Tdz.Bits);
        _il.Emit(OpCodes.Bne_Un, ok);
        return ok;
    }

    /// <summary>With nothing on the IL stack: goes to the label returned when the value in <paramref name="v"/> does not mean "exit".</summary>
    private Label IfNotExit(LocalBuilder v)
    {
        Label stayed = _il.DefineLabel();
        _il.Emit(OpCodes.Ldloc, v);
        _il.Emit(OpCodes.Ldfld, ValueRef);
        _il.Emit(OpCodes.Ldsfld, ExitMarker);
        _il.Emit(OpCodes.Bne_Un, stayed);
        return stayed;
    }

    /// <summary>With nothing on the IL stack: goes to <paramref name="way"/> when the value in <paramref name="v"/> means "exit".</summary>
    private void IfExit(LocalBuilder v, Label way)
    {
        _il.Emit(OpCodes.Ldloc, v);
        _il.Emit(OpCodes.Ldfld, ValueRef);
        _il.Emit(OpCodes.Ldsfld, ExitMarker);
        _il.Emit(OpCodes.Beq, way);
    }

    /// <summary>Pushes operand <paramref name="d"/> as a <see cref="JsValue"/>.</summary>
    private void LoadValue(int d, Kind kind)
    {
        if (kind == Kind.Number && !_ready[d])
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

        _known[to] = _known[from];
        _text[to] = _text[from];
    }

    /// <summary>Writes operands below <paramref name="depth"/> into the frame.</summary>
    private void Spill(Kind[] stack, int from, int depth)
    {
        _record?.Spills.Add((_at, _stub, from, depth));
        for (int d = from; d < depth; d++)
        {
            FrameSlot(_code.NumLocals + d);
            StoreOperand(d, stack[d]);
        }
    }

    /// <summary><see cref="Spill"/> on a way out that is rarely taken: calls, not code in place.</summary>
    private void SpillCold(Kind[] stack, int depth)
    {
        _record?.Spills.Add((_at, _stub, 0, depth));
        StoreOperandsCold(stack, depth);
    }

    /// <summary>
    /// Writes operands below <paramref name="depth"/> into the frame from where they are, with calls. Nothing known of an operand is used,
    /// so this also serves after the last instruction, on a way out that several calls share (Ways).
    /// </summary>
    private void StoreOperandsCold(Kind[] stack, int depth)
    {
        for (int d = 0; d < depth; d++)
        {
            _il.Emit(OpCodes.Ldloc, _st);
            Int(_code.NumLocals + d);
            LoadValueOrNumber(d, stack[d]);
            Call(stack[d] == Kind.Number ? nameof(Vm.Jit.StoreNumberCold) : nameof(Vm.Jit.StoreCold));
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
        _edge = target;
        for (int d = 0; d < want.Length; d++)
        {
            if (want[d] == Kind.Any && have[d] == Kind.Number)
            {
                BoxOperand(d);
            }
        }

        _edge = -1;
    }

    private void Goto(Kind[] have, int target)
    {
        Convert(have, target);
        _il.Emit(OpCodes.Br, To(target));
    }

    /// <summary>With a bool on the IL stack: goes to <paramref name="target"/> when it equals <paramref name="when"/>.</summary>
    private void Branch(bool when, Kind[] have, int target)
    {
        if (!Converts(have, target))
        {
            _il.Emit(when ? OpCodes.Brtrue : OpCodes.Brfalse, To(target));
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
    private void Int(int v) => _il.Emit(OpCodes.Ldc_I4, v);

    private void Call(string name) => _il.Emit(OpCodes.Call, Helpers.GetOrAdd(name, static n => typeof(Vm.Jit).GetMethod(n, Members)!));

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, MethodInfo> Helpers = new();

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

    /// <summary>Leaves a comparison of the two top operands on the IL stack as a bool.</summary>
    private void Compare(int pc, Op op, Kind[] s)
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

        Ready(s, 2);
        if (!IsEquality(op))
        {
            SiteOf(pc);
        }

        LoadAny(a, s[a]);
        LoadAny(b, s[b]);
        if (IsEquality(op))
        {
            Call(op.ToString());
        }
        else
        {
            Recording(op.ToString());
        }
    }

    // The first arguments of a helper that records what it is given (FunctionCode.SawTypes).
    private void SiteOf(int pc)
    {
        if (_code.Recorded)
        {
            _il.Emit(OpCodes.Ldloc, _fc);
            Int(pc);
        }
    }

    // The plain helper, or for code that is recorded for the one that takes SiteOf's arguments.
    private void Recording(string name) => Call(_code.Recorded ? name + "Noting" : name);

    private static bool IsEquality(Op op) => op is Op.Eq or Op.Ne or Op.StrictEq or Op.StrictNe;

    /// <summary>With a bool on the IL stack that the comparison at <paramref name="pc"/> leaves in <paramref name="slot"/>.</summary>
    private int BoolResult(int pc, int slot)
    {
        // Only a jump this method holds: one a cut has put into the next range is written there.
        if (pc + 1 < _to && _a.Ops[pc + 1].Op == Op.JmpIfFalse && !_a.IsTarget[pc + 1])
        {
            Branch(false, _a.Stack[pc + 1]![..slot], _a.Ops[pc + 1].A);
            return Fall(pc + 1, pc + 2);
        }

        StoreBoolean(slot);
        return Fall(pc, pc + 1);
    }

    // ---- equality and typeof written in place ----
    //
    // ===, !==, == and != where one operand is a constant or a number are tests of the other operand's two fields; typeof x === "..."
    // is a test of x. What the tests in place do not settle (a rope, a long text, a conversion, an object that may be document.all)
    // calls the operator as it is. Of the strings compared with, the code depends on the length, the first character and which typeof
    // name it is: those are in the key of the shared code (CodeCache.LabelOf); the text itself is read from the running function.

    // The payload of every number is at least this, and no other value has one as large.
    private const long NumbersFrom = 1L << 33;

    private string TextAt(int d) => (string)_code.Consts[_text[d] - 1].Ref!;

    private bool IsEmptyText(int d) => _text[d] != 0 && TextAt(d).Length == 0;

    /// <summary>Whether the instruction at <paramref name="pc"/> can be translated as one with those before it.</summary>
    private bool Joins(int pc) => pc < _to && !_a.IsTarget[pc] && _a.Stack[pc] is not null;

    /// <summary>
    /// Whether the string pushed at <paramref name="pc"/> as operand <paramref name="d"/> is read by nothing but an operator that loads it itself
    /// (<see cref="LoadAny"/>): that operator comes next, or after instructions that make one more operand and cannot hand the operands over.
    /// </summary>
    private bool ReadByOperator(int pc, int d)
    {
        for (int at = pc + 1; Joins(at); at++)
        {
            Op op = _a.Ops[at].Op;
            if (!_free && Analysis.Shared(op))
            {
                return false;
            }

            int depth = _a.Stack[at]!.Length;
            if (IsEquality(op) || op == Op.Add)
            {
                return depth == d + 1 || depth == d + 2;
            }

            if (depth == d + 1 ? op is not (Op.LoadLocal or Op.LoadLocalChecked or Op.LoadSlot or Op.LoadSlotChecked or Op.LoadArg)
                : depth != d + 2 || op is not (Op.GetProp or Op.Typeof))
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>Pushes operand <paramref name="d"/> as a <see cref="JsValue"/>, also one that was not loaded.</summary>
    private void LoadAny(int d, Kind kind)
    {
        if (_unread[d])
        {
            _il.Emit(OpCodes.Ldloc, _fc);
            Int(_text[d] - 1);
            Call(nameof(Vm.Jit.Const));
        }
        else
        {
            LoadValue(d, kind);
        }
    }

    private void Bits(int d)
    {
        _il.Emit(OpCodes.Ldloc, ValueAt(d));
        _il.Emit(OpCodes.Ldfld, ValueBits);
    }

    private void Reference(int d)
    {
        _il.Emit(OpCodes.Ldloc, ValueAt(d));
        _il.Emit(OpCodes.Ldfld, ValueRef);
    }

    /// <summary>The comparison at <paramref name="pc"/> with a constant or a number, or null when neither operand is one.</summary>
    private int? Equality(int pc, Op op, Kind[] s)
    {
        int b = s.Length - 1;
        int a = b - 1;
        if ((s[a] == Kind.Number) == (s[b] == Kind.Number) ? s[a] == Kind.Number || !IsConstant(a) && !IsConstant(b) : false)
        {
            return null;
        }

        if (_text[a] != 0 && _text[b] != 0)
        {
            return null;
        }

        Label same = _il.DefineLabel();
        Label other = _il.DefineLabel();
        Test(pc, op is Op.Eq or Op.Ne ? Op.Eq : Op.StrictEq, s, same, other);
        bool negated = op is Op.Ne or Op.StrictNe;
        return Land(pc, s[..a], negated ? other : same, negated ? same : other);
    }

    private bool IsConstant(int d) => _text[d] != 0 || _known[d] is not null;

    /// <summary>
    /// Goes to <paramref name="same"/> or <paramref name="other"/> by whether the two top operands are equal; one is a constant or a number.
    /// </summary>
    private void Test(int pc, Op op, Kind[] s, Label same, Label other)
    {
        int b = s.Length - 1;
        int a = b - 1;
        bool loose = op == Op.Eq;
        int c = _text[a] != 0 ? a : _text[b] != 0 ? b : _known[a] is not null ? a : _known[b] is not null ? b : s[a] == Kind.Number ? a : b;
        int x = a + b - c;
        if (_text[c] != 0)
        {
            if (s[x] == Kind.Number)
            {
                Rest(loose);
                return;
            }

            TextTest(pc, c, x, loose, same, other);
            return;
        }

        if (_known[c] is { } bits)
        {
            Taken(c);
            bool nullish = bits <= JsValue.Null.Bits;
            bool number = bits >= (ulong)NumbersFrom;
            if (s[x] == Kind.Number)
            {
                // No number is undefined or null; true == 1 is the operator's.
                Rest(loose && !nullish);
                return;
            }

            if (nullish && (loose || bits == 0))
            {
                // Undefined is every payload below 2^32 without a reference; null is the next one there is.
                Reference(x);
                _il.Emit(OpCodes.Stloc, _object);
                Label none = _il.DefineLabel();
                _il.Emit(OpCodes.Ldloc, _object);
                _il.Emit(OpCodes.Brfalse, none);
                if (loose)
                {
                    _il.Emit(OpCodes.Ldloc, _object);
                    Call(nameof(Vm.Jit.IsHtmlDda));
                    _il.Emit(OpCodes.Brtrue, same);
                }

                _il.Emit(OpCodes.Br, other);
                _il.MarkLabel(none);
                Bits(x);
                _il.Emit(OpCodes.Ldc_I8, loose ? (long)JsValue.Null.Bits : (1L << 32) - 1);
                _il.Emit(OpCodes.Ble_Un, same);
                _il.Emit(OpCodes.Br, other);
                return;
            }

            double value = number ? JsValue.NumberFrom(bits) : 0;
            Bits(x);
            if (number && value == 0)
            {
                // 0 and -0 differ in the top bit alone.
                _il.Emit(OpCodes.Ldc_I8, long.MaxValue);
                _il.Emit(OpCodes.And);
                bits = JsValue.FromNumber(0).Bits & long.MaxValue;
            }

            if (!double.IsNaN(value))
            {
                // Any other number, null and a boolean have one payload each.
                _il.Emit(OpCodes.Ldc_I8, (long)bits);
                _il.Emit(OpCodes.Beq, same);
            }
            else
            {
                _il.Emit(OpCodes.Pop);
            }

            if (loose)
            {
                if (number)
                {
                    IfNumber(x, other);
                }

                Rest(true);
            }
            else
            {
                _il.Emit(OpCodes.Br, other);
            }

            return;
        }

        // A number that is not constant.
        Bits(x);
        _il.Emit(OpCodes.Ldc_I8, NumbersFrom);
        _il.Emit(OpCodes.Blt_Un, loose ? Cold(pc, Convert) : other);
        LoadNumber(c);
        _il.Emit(OpCodes.Ldloc, ValueAt(x));
        Call(nameof(Vm.Jit.Num));
        _il.Emit(OpCodes.Beq, same);
        _il.Emit(OpCodes.Br, other);

        // What is left: a comparison that converts, or one of different types.
        void Rest(bool converts) => _il.Emit(OpCodes.Br, converts ? Cold(pc, Convert) : other);

        void Convert()
        {
            Position(pc);
            Ready(s, 2);
            LoadAny(a, s[a]);
            LoadAny(b, s[b]);
            Call(nameof(Vm.Jit.EqOther));
            _il.Emit(OpCodes.Brtrue, same);
            _il.Emit(OpCodes.Br, other);
        }
    }

    // What the tests in place leave to the operators as they are, in the order met: emitted after the code of the method (or of the try block), so
    // that the usual way falls through. The JIT has no profile to move it.
    private readonly List<(int Pc, Label At, ulong?[] Known, int[] Text, bool[] Unread, Action Emit)> _cold = [];

    /// <summary>A label whose code, <paramref name="emit"/>, comes after the rest; it must end in a jump. Operands are as they are known here.</summary>
    private Label Cold(int pc, Action emit)
    {
        Label at = _il.DefineLabel();
        _cold.Add((pc, at, [.. _known], [.. _text], [.. _unread], emit));
        return at;
    }

    private void ColdArms(int from, int[]? bytes, int[]? references, int[]? locals)
    {
        for (int i = from; i < _cold.Count; i++)
        {
            var cold = _cold[i];
            (int offset, int before, int localsBefore) = (_il.Offset, _il.References, _il.JitLocals);
            cold.Known.CopyTo(_known, 0);
            cold.Text.CopyTo(_text, 0);
            cold.Unread.CopyTo(_unread, 0);
            _il.MarkLabel(cold.At);
            _at = cold.Pc;
            cold.Emit();
            _at = -1;
            Array.Clear(_ready);
            if (bytes is not null)
            {
                bytes[cold.Pc] += _il.Offset - offset;
                references![cold.Pc] += _il.References - before;
                locals![cold.Pc] += _il.JitLocals - localsBefore;
            }
        }

        _cold.RemoveRange(from, _cold.Count - from);
        ForgetAll();
    }

    private void IfNumber(int x, Label to)
    {
        Bits(x);
        _il.Emit(OpCodes.Ldc_I8, NumbersFrom);
        _il.Emit(OpCodes.Bge_Un, to);
    }

    /// <summary><see cref="Test"/> of operand <paramref name="x"/> with the string constant that is operand <paramref name="c"/>.</summary>
    private void TextTest(int pc, int c, int x, bool loose, Label same, Label other)
    {
        string text = TextAt(c);
        int constant = _text[c] - 1;
        int name = Array.IndexOf(CodeCache.TypeNames, text);
        Label scan = Cold(pc, () => Ask(nameof(Vm.Jit.SameText), false));
        Reference(x);
        _il.Emit(OpCodes.Stloc, _object);
        if (name >= 0)
        {
            // Often what typeof gave, and then the very string it gives.
            _il.Emit(OpCodes.Ldloc, _object);
            _il.Emit(OpCodes.Ldsfld, TypeNameFields[name]);
            _il.Emit(OpCodes.Beq, same);
        }

        _il.Emit(OpCodes.Ldloc, _object);
        _il.Emit(OpCodes.Isinst, typeof(string));
        _il.Emit(OpCodes.Stloc, _string);
        _il.Emit(OpCodes.Ldloc, _string);
        _il.Emit(OpCodes.Brfalse, Cold(pc, NoString));
        _il.Emit(OpCodes.Ldloc, _string);
        _il.Emit(OpCodes.Call, TextLength);
        Int(text.Length);
        _il.Emit(OpCodes.Bne_Un, other);
        if (text.Length is > 0 and < Agent.LongTextChars)
        {
            // A long text is billed for being compared, so the operator has to.
            _il.Emit(OpCodes.Ldloc, _string);
            Int(0);
            _il.Emit(OpCodes.Call, TextChar);
            Int(text[0]);
            _il.Emit(OpCodes.Bne_Un, other);
        }

        _il.Emit(OpCodes.Br, text.Length == 0 ? same : scan);

        void NoString()
        {
            _il.Emit(OpCodes.Ldloc, _object);
            _il.Emit(OpCodes.Isinst, typeof(Rope));
            _il.Emit(OpCodes.Brtrue, scan);
            if (!loose)
            {
                _il.Emit(OpCodes.Br, other);
                return;
            }

            // Undefined and null equal no string; a number, a boolean or an object is converted.
            Label converts = _il.DefineLabel();
            _il.Emit(OpCodes.Ldloc, _object);
            _il.Emit(OpCodes.Brtrue, converts);
            Bits(x);
            _il.Emit(OpCodes.Ldc_I8, (long)JsValue.Null.Bits);
            _il.Emit(OpCodes.Ble_Un, other);
            _il.MarkLabel(converts);
            Ask(nameof(Vm.Jit.EqText), true);
        }

        void Ask(string helper, bool value)
        {
            Position(pc);
            _il.Emit(OpCodes.Ldloc, value ? ValueAt(x) : _object);
            _il.Emit(OpCodes.Ldloc, _fc);
            Int(constant);
            Call(helper);
            _il.Emit(OpCodes.Brtrue, same);
            _il.Emit(OpCodes.Br, other);
        }
    }

    // The strings typeof gives, in the order of CodeCache.TypeNames.
    internal static readonly FieldInfo[] TypeNameFields =
    [
        typeof(Vm.Jit).GetField(nameof(Vm.Jit.UndefinedName), Members)!,
        typeof(Vm.Jit).GetField(nameof(Vm.Jit.ObjectName), Members)!,
        typeof(Vm.Jit).GetField(nameof(Vm.Jit.BooleanName), Members)!,
        typeof(Vm.Jit).GetField(nameof(Vm.Jit.NumberName), Members)!,
        typeof(Vm.Jit).GetField(nameof(Vm.Jit.StringName), Members)!,
        typeof(Vm.Jit).GetField(nameof(Vm.Jit.SymbolName), Members)!,
        typeof(Vm.Jit).GetField(nameof(Vm.Jit.BigIntName), Members)!,
        typeof(Vm.Jit).GetField(nameof(Vm.Jit.FunctionName), Members)!,
    ];

    /// <summary>
    /// typeof of the top operand with the comparison it feeds, when that is with a string literal; null otherwise. The literal is pushed before
    /// the operand (<c>"number" == typeof x</c>, as minifiers write it) or right after the typeof. Both and the comparison are in this method:
    /// with a cut in between, each instruction is written on its own.
    /// </summary>
    private int? TypeTest(int pc, Kind[] s)
    {
        int x = s.Length - 1;
        int at = pc + 1;
        int constant;
        if (Joins(at) && _a.Ops[at].Op is Op.PushConst)
        {
            constant = _a.Ops[at++].A;
        }
        else if (x > 0 && _text[x - 1] != 0)
        {
            constant = _text[x - 1] - 1;
            x--;
        }
        else
        {
            return null;
        }

        if (!Joins(at) || !IsEquality(_a.Ops[at].Op) || _code.Consts[constant].Ref is not string text)
        {
            return null;
        }

        Label yes = _il.DefineLabel();
        Label no = _il.DefineLabel();
        int d = s.Length - 1;
        if (s[d] == Kind.Number || !CodeCache.TypeNames.Contains(text))
        {
            // Known here: no value's type has any other name. Nor would the comparison be charged for a long one, as the lengths differ.
            _il.Emit(OpCodes.Br, text == "number" ? yes : no);
        }
        else
        {
            switch (text)
            {
                case "number":
                    IfNumber(d, yes);
                    break;
                case "boolean":
                    // False and true are neighbours.
                    Bits(d);
                    _il.Emit(OpCodes.Ldc_I8, 1L);
                    _il.Emit(OpCodes.Or);
                    _il.Emit(OpCodes.Ldc_I8, (long)JsValue.True.Bits);
                    _il.Emit(OpCodes.Beq, yes);
                    break;
                case "undefined" or "object":
                    Label none = _il.DefineLabel();
                    Reference(d);
                    _il.Emit(OpCodes.Stloc, _object);
                    _il.Emit(OpCodes.Ldloc, _object);
                    _il.Emit(OpCodes.Brfalse, none);
                    _il.Emit(OpCodes.Ldloc, _object);
                    Call(text == "object" ? nameof(Vm.Jit.IsTypeObject) : nameof(Vm.Jit.IsHtmlDda));
                    _il.Emit(OpCodes.Brtrue, yes);
                    _il.Emit(OpCodes.Br, no);
                    _il.MarkLabel(none);
                    Bits(d);
                    _il.Emit(OpCodes.Ldc_I8, text == "object" ? (long)JsValue.Null.Bits : (1L << 32) - 1);
                    _il.Emit(text == "object" ? OpCodes.Beq : OpCodes.Ble_Un, yes);
                    break;
                default:
                    Reference(d);
                    Call(text switch
                    {
                        "string" => nameof(Vm.Jit.IsText),
                        "function" => nameof(Vm.Jit.IsTypeFunction),
                        "symbol" => nameof(Vm.Jit.IsTypeSymbol),
                        _ => nameof(Vm.Jit.IsTypeBigInt),
                    });
                    _il.Emit(OpCodes.Brtrue, yes);
                    break;
            }

            _il.Emit(OpCodes.Br, no);
        }

        bool negated = _a.Ops[at].Op is Op.Ne or Op.StrictNe;
        return Land(at, s[..x], negated ? no : yes, negated ? yes : no);
    }

    /// <summary>
    /// Goes on after the comparison at <paramref name="last"/>, which has gone to <paramref name="yes"/> or <paramref name="no"/>, with the operands
    /// <paramref name="below"/> it: with the jump it feeds, if one comes next, else with its boolean. Returns the last instruction covered.
    /// </summary>
    private int Land(int last, Kind[] below, Label yes, Label no)
    {
        int d = below.Length;
        Forget(d);
        Instr next = Joins(last + 1) ? _a.Ops[last + 1] : default;
        bool keeps = next.Op is Op.JmpIfFalseKeep or Op.JmpIfTrueKeep;
        if (keeps || next.Op is Op.JmpIfFalse or Op.JmpIfTrue)
        {
            bool when = next.Op is Op.JmpIfTrue or Op.JmpIfTrueKeep;
            int target = next.A;

            // a && b in an if: the jump on the kept false leads to the jump that tests it.
            while (keeps && target >= _from && target < _to && _a.Ops[target] is var there && there.A >= _from && there.A < _to
                && there.Op is var op && (op == next.Op || op == (when ? Op.JmpIfTrue : Op.JmpIfFalse))
                && (!_free || (_a.Region[target] == _try && _a.Region[there.A] == _try)))
            {
                target = there.A;
                keeps = op == next.Op;
            }

            _il.MarkLabel(when ? yes : no);
            if (keeps)
            {
                Constant(ValueAt(d), JsValue.FromBoolean(when).Bits);
            }

            Goto(keeps ? [.. below, Kind.Any] : below, target);
            _il.MarkLabel(when ? no : yes);
            return Fall(last + 1, last + 2);
        }

        Label done = _il.DefineLabel();
        _il.MarkLabel(no);
        Constant(ValueAt(d), JsValue.False.Bits);
        _il.Emit(OpCodes.Br, done);
        _il.MarkLabel(yes);
        Constant(ValueAt(d), JsValue.True.Bits);
        _il.MarkLabel(done);
        return Fall(last, last + 1);
    }

    /// <summary>Emits the instruction at <paramref name="pc"/> and returns the last one it covered.</summary>
    private int Instruction(int pc, Kind[] s)
    {
        Instr ins = _a.Ops[pc];
        Op op = ins.Op;
        int d = s.Length;
        if (_deoptChecks)
        {
            DeoptCheck(pc, s);
        }

        if (_a.CasesAt(pc) is { } cases)
        {
            return Cases(cases, s);
        }

        if (op is Op.ForInStart or Op.ForInNext && WalkAt(pc, s) is { } walk)
        {
            if (op == Op.ForInStart)
            {
                StartWalk(pc, walk, s);
            }
            else
            {
                NextKey(pc, walk, s);
            }

            return Fall(pc, pc + 1);
        }

        if (_free && FreeInstruction(pc, ins, s))
        {
            return Analysis.Leaves(op) || op is Op.Return or Op.ReturnUndef or Op.TryLeave ? pc : Fall(pc, pc + 1);
        }

        if (Analysis.Leaves(op))
        {
            SpillCold(s, d);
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
                if (_a.Pinned[i] && _used[i])
                {
                    FrameValue(i);
                    _il.Emit(OpCodes.Stloc, _locals[i]!);
                    _record?.Reloaded.Add((pc, i));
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

                _il.Emit(OpCodes.Br, To(ins.A));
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
                StoreConstant(d, JsValue.Undefined);
                break;
            case Op.PushNull:
                StoreConstant(d, JsValue.Null);
                break;
            case Op.PushTrue or Op.PushFalse:
                StoreConstant(d, JsValue.FromBoolean(op == Op.PushTrue));
                break;
            case Op.PushInt:
                _il.Emit(OpCodes.Ldc_R8, (double)ins.A);
                StoreNumber(d);
                _known[d] = JsValue.FromNumber(ins.A).Bits;
                break;
            case Op.PushConst:
                if (_code.Consts[ins.A].IsNumber)
                {
                    _il.Emit(OpCodes.Ldc_R8, _code.Consts[ins.A].Num);
                    StoreNumber(d);
                    _known[d] = _code.Consts[ins.A].Bits;
                }
                else
                {
                    bool text = _code.Consts[ins.A].Ref is string;
                    if (text && ReadByOperator(pc, d))
                    {
                        Forget(d);
                        _unread[d] = true;
                    }
                    else
                    {
                        _il.Emit(OpCodes.Ldloc, _fc);
                        _il.Emit(OpCodes.Ldfld, CodeConsts);
                        Int(ins.A);
                        LoadElement(d);
                    }

                    _text[d] = text ? ins.A + 1 : 0;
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
                    CheckLocal(pc, ins);
                }

                _il.Emit(OpCodes.Ldloc, _locals[ins.A]!);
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
                    CheckLocal(pc, ins);
                }

                if (_a.Locals[ins.A] == Kind.Number)
                {
                    LoadNumber(d - 1);
                }
                else
                {
                    Ready(s, 1);
                    LoadValue(d - 1, s[d - 1]);
                }

                _il.Emit(OpCodes.Stloc, _locals[ins.A]!);
                WriteThrough(ins.A);
                break;
            case Op.InitLocalTdz:
                for (int i = 0; i < ins.B; i++)
                {
                    Constant(_locals[ins.A + i]!, JsValue.Tdz.Bits);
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
                EnvSlot(ins.A, ins.B);
                LoadElement(d);
                if (op == Op.LoadSlotChecked)
                {
                    _il.Emit(OpCodes.Ldloc, ValueAt(d));
                    _il.Emit(OpCodes.Ldfld, ValueBits);
                    Label ok = IfInitialised();
                    Position(pc);
                    _il.Emit(OpCodes.Ldarg_2);
                    Int(ins.A);
                    Int(ins.B);
                    Call(nameof(Vm.Jit.LoadSlotChecked));
                    StoreValue(d);
                    _il.MarkLabel(ok);
                }

                break;
            case Op.StoreSlot or Op.StoreSlotChecked or Op.InitSlot:
                if (op == Op.StoreSlotChecked)
                {
                    EnvSlot(ins.A, ins.B);
                    _il.Emit(OpCodes.Ldelema, typeof(JsValue));
                    _il.Emit(OpCodes.Ldfld, ValueBits);
                    Label ok = IfInitialised();
                    Position(pc);
                    _il.Emit(OpCodes.Ldarg_2);
                    Int(ins.A);
                    Int(ins.B);
                    Call(nameof(Vm.Jit.LoadSlotChecked));
                    _il.Emit(OpCodes.Pop);
                    _il.MarkLabel(ok);
                }

                EnvSlot(ins.A, ins.B);
                StoreOperand(d - 1, s[d - 1]);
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
                Ready(s, 1);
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
                Ready(s, 1);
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
                Ready(s, 2);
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
                Ready(s, 2);
                SiteOf(pc);
                LoadValue(d - 2, s[d - 2]);
                LoadValue(d - 1, s[d - 1]);
                _il.Emit(OpCodes.Ldarg_1);
                Recording(nameof(Vm.Jit.GetElem));
                StoreValue(d - 2);
                break;
            case Op.GetElemMethod:
                Position(pc);
                Ready(s, 2);
                SiteOf(pc);
                LoadValue(d - 2, s[d - 2]);
                LoadValue(d - 1, s[d - 1]);
                _il.Emit(OpCodes.Ldarg_1);
                Recording(nameof(Vm.Jit.GetElem));
                Move(d - 2, s[d - 2], d - 1);
                StoreValue(d - 2);
                break;
            case Op.SetElem:
                Position(pc);
                Ready(s, 3);
                if (_code.Recorded)
                {
                    SiteOf(pc);
                }
                else
                {
                    _il.Emit(OpCodes.Ldloc, _fc);
                }

                LoadValue(d - 3, s[d - 3]);
                LoadValue(d - 2, s[d - 2]);
                LoadValue(d - 1, s[d - 1]);
                Recording(nameof(Vm.Jit.SetElem));
                Move(d - 1, s[d - 1], d - 3);
                break;
            case Op.NewArray when ins.B != 0:
                Position(pc);
                _il.Emit(OpCodes.Ldarg_1);
                _il.Emit(OpCodes.Ldarg_2);
                Int(ins.B - 1);
                Call(nameof(Vm.Jit.NewConstantArray));
                StoreValue(d);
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
                Ready(s, 2);
                _il.Emit(OpCodes.Ldloc, _fc);
                LoadValue(d - 2, s[d - 2]);
                LoadValue(d - 1, s[d - 1]);
                Int(ins.A);
                Int(ins.B);
                Call(nameof(Vm.Jit.DefineField));
                break;
            case Op.Typeof:
                if (TypeTest(pc, s) is { } tested)
                {
                    return tested;
                }

                Ready(s, 1);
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
                Ready(s, 2);
                LoadValue(d - 2, s[d - 2]);
                LoadValue(d - 1, s[d - 1]);
                Call(nameof(Vm.Jit.In));
                StoreValue(d - 2);
                break;
            case Op.CheckObjectCoercibleDestructure:
                Position(pc);
                Ready(s, 1);
                LoadValue(d - 1, s[d - 1]);
                _il.Emit(OpCodes.Ldloc, _fc);
                Int(ins.A);
                Int(ins.B);
                Call(nameof(Vm.Jit.CheckDestructure));
                break;
            case Op.ArrayPush:
                Position(pc);
                Ready(s, 2);
                LoadValue(d - 2, s[d - 2]);
                LoadValue(d - 1, s[d - 1]);
                Call(nameof(Vm.Jit.ArrayPush));
                break;
            case Op.Add or Op.Sub or Op.Mul or Op.Div or Op.Mod or Op.BitAnd or Op.BitOr or Op.BitXor or Op.Shl or Op.Shr or Op.UShr:
                Arithmetic(pc, op, s);
                break;
            case Op.Eq or Op.Ne or Op.StrictEq or Op.StrictNe or Op.Lt or Op.Le or Op.Gt or Op.Ge:
                if (IsEquality(op) && Equality(pc, op, s) is { } compared)
                {
                    return compared;
                }

                if (s[d - 2] != Kind.Number || s[d - 1] != Kind.Number)
                {
                    Position(pc);
                }

                Compare(pc, op, s);

                // A comparison feeding a conditional jump branches on it directly.
                if (IsEquality(op) && Joins(pc + 1) && _a.Ops[pc + 1].Op is Op.JmpIfFalseKeep or Op.JmpIfTrueKeep or Op.JmpIfTrue)
                {
                    Label yes = _il.DefineLabel();
                    Label no = _il.DefineLabel();
                    _il.Emit(OpCodes.Brtrue, yes);
                    _il.Emit(OpCodes.Br, no);
                    return Land(pc, s[..(d - 2)], yes, no);
                }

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

                        // -1 in the source is 1 and a negation.
                        ulong? negated = op == Op.Neg && _known[d - 1] is { } bits ? JsValue.FromNumber(-JsValue.NumberFrom(bits)).Bits : null;
                        StoreNumber(d - 1);
                        _known[d - 1] = negated;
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
                StoreBoolean(d - 1);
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
                Ready(s, 1);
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
                    // Only on this way: what is known of the operand on the other one stays.
                    Constant(ValueAt(at), 0);
                    Goto([.. s[..at], Kind.Any], ins.A);
                    _il.MarkLabel(stay);
                    break;
                }

            case Op.JmpIfStrictEq:
                // A label that is not in a run of string cases (StringCases.cs).
                if (s[d - 2] != Kind.Number && _text[d - 2] == 0 && _known[d - 1] is not null)
                {
                    Label same = _il.DefineLabel();
                    Label other = _il.DefineLabel();
                    Test(pc, Op.StrictEq, s, same, other);
                    _il.MarkLabel(same);
                    Goto(s[..(d - 2)], ins.A);
                    _il.MarkLabel(other);
                    break;
                }

                Position(pc);
                Compare(pc, Op.StrictEq, s);
                Branch(true, s[..(d - 2)], ins.A);
                break;
            case Op.TryEnter:
                // What is below the handler stays as it is for as long as the handler is in place, and must be in the frame for it: a for-in
                // around the handler goes on with the engine's walk from here.
                foreach (Analysis.Walk around in _walks)
                {
                    if (around.Open[pc] && around.Depth < d - ins.B)
                    {
                        HandOverWalk(around.Depth);
                        _il.Emit(OpCodes.Ldnull);
                        _il.Emit(OpCodes.Stloc, WalkLocals(around.Depth).Keys);
                    }
                }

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
                if (op == Op.Return)
                {
                    Ready(s, 1);
                }
                else
                {
                    Constant(ValueAt(d), 0);
                }

                _il.Emit(OpCodes.Ldarg_2);
                LoadValue(op == Op.Return ? d - 1 : d, op == Op.Return ? s[d - 1] : Kind.Any);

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
        if (next == _to)
        {
            _il.Emit(OpCodes.Br, To(next));
        }

        return last;
    }

    private void CheckLocal(int pc, Instr ins)
    {
        if (_a.Locals[ins.A] == Kind.Any)
        {
            _il.Emit(OpCodes.Ldloc, _locals[ins.A]!);
            _il.Emit(OpCodes.Ldfld, ValueBits);
            Label ok = IfInitialised();
            Position(pc);
            _il.Emit(OpCodes.Ldloc, _locals[ins.A]!);
            _il.Emit(OpCodes.Ldloc, _fc);
            Int(ins.B);
            Call(nameof(Vm.Jit.CheckLocal));
            _il.MarkLabel(ok);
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

        Array.Clear(_known, at, count);
        Array.Clear(_text, at, count);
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

        // "" + x and x + "" are x when x is a string. A literal that was not loaded has no value to pass on.
        if (op == Op.Add && (IsEmptyText(a) && s[b] == Kind.Any || IsEmptyText(b) && s[a] == Kind.Any) && !_unread[IsEmptyText(a) ? b : a])
        {
            int x = IsEmptyText(a) ? b : a;
            Label done = _il.DefineLabel();
            Label convert = Cold(pc, () =>
            {
                Position(pc);
                _il.Emit(OpCodes.Ldarg_1);
                LoadAny(a, s[a]);
                LoadAny(b, s[b]);
                Call(nameof(Vm.Jit.AddSlow));
                StoreValue(a);
                _il.Emit(OpCodes.Br, done);
            });
            Reference(x);
            Call(nameof(Vm.Jit.IsText));
            _il.Emit(OpCodes.Brfalse, convert);
            _il.Emit(OpCodes.Ldloc, ValueAt(x));
            StoreValue(a);
            _il.MarkLabel(done);
            return;
        }

        if (!numbers)
        {
            Position(pc);
        }

        Ready(s, 2);
        SiteOf(pc);
        if (op == Op.Add)
        {
            _il.Emit(OpCodes.Ldarg_1);
        }

        LoadAny(a, s[a]);
        LoadAny(b, s[b]);
        Recording(op.ToString());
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
        Position(pc);
        NoteCall(pc, ins, s);
        if (!CallBuiltin(pc, ins, s))
        {
            Invoke(pc, ins, s, guessed: false);
        }
    }

    // For an engine with the optimizing tier on, every compiled call site says what it is about to call (Feedback.cs): the calls between two frameless functions pass no
    // other place that could.
    private void NoteCall(int pc, Instr ins, Kind[] s)
    {
        int callee = s.Length - ins.A - (ins.Op == Op.Call ? 2 : 1);
        if (!_code.NotesCalls || s[callee] == Kind.Number)
        {
            return;
        }

        Label settled = _il.DefineLabel();
        _il.Emit(OpCodes.Ldloc, _fc);
        _il.Emit(OpCodes.Ldfld, CallsSettledField);
        _il.Emit(OpCodes.Brtrue, settled);
        _il.Emit(OpCodes.Ldloc, _fc);
        Int(pc);
        Reference(callee);
        if (ins.Op == Op.Call && s[callee + 1] != Kind.Number)
        {
            Reference(callee + 1);
        }
        else
        {
            _il.Emit(OpCodes.Ldnull);
        }

        Call(nameof(Vm.Jit.NoteCall));
        _il.MarkLabel(settled);
    }

    /// <summary>The ordinary call; <paramref name="guessed"/> where a guess at the callee was wrong, for which nothing is compiled into the site.</summary>
    private void Invoke(int pc, Instr ins, Kind[] s, bool guessed)
    {
        int d = s.Length;
        int bs = d - ins.A - (ins.Op == Op.Call ? 2 : 1);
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

            if (many)
            {
                Call(ins.Op == Op.New ? nameof(Vm.Jit.FreeNewMany) : nameof(Vm.Jit.FreeCallMany));
            }
            else if (guessed)
            {
                Call("FreeCall" + argc);
            }
            else
            {
                Site((ins.Op == Op.New ? "FreeNew" : "FreeSite") + argc);
            }

            StoreValue(bs);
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
        if (_direct && ins.A <= Analysis.MaxFreeArity)
        {
            // Frameless.g.cs. The test for a callee without a frame, the call, and the spill for one with a frame are in helpers, of which
            // the runtime compiles the test and the call into the site. It gives up optimizing a method not only by its IL size but also
            // by how often its IL names a local, so a site names each operand once.
            for (int i = bs; i < d; i++)
            {
                LoadValue(i, s[i]);
            }

            if (guessed)
            {
                Call("FramedCall" + argc);
            }
            else
            {
                Site((ins.Op == Op.New ? "FramedNew" : "FramedSite") + argc);
            }

            // The helper stores them for a callee that runs a frame.
            _record?.Spills.Add((_at, _stub, bs, d));
        }
        else
        {
            // The plain form, and a call with more arguments than a frameless function takes: the operands go to the frame.
            Spill(s, bs, d);
            Int(ins.A);
            Call(_direct ? ins.Op == Op.Call ? nameof(Vm.Jit.Call) : nameof(Vm.Jit.Construct) : ins.Op == Op.Call ? nameof(Vm.Jit.PlainCall) : nameof(Vm.Jit.PlainConstruct));
        }

        StoreValue(bs);

        // The callee runs in the interpreter and returns into this frame: what is below the call must be there.
        IfExit(result, Way(pc, s, bs));
    }

    // The built-ins a call site found to be the ones it guessed; the first only for f.call.
    private LocalBuilder? _through;
    private LocalBuilder? _builtin;
    private LocalBuilder? _unit;

    /// <summary>
    /// A call whose callee was one built-in with a short form each time the interpreter noted it (<see cref="GuessKind.Builtin"/>, <see cref="GuessKind.CallOfBuiltin"/>).
    /// When it is that function again and nothing asks the engine to stop, the step and the call are counted and the short form is called
    /// with the operands; it answers, or makes the ordinary call itself, and never says "exit". Else the ordinary call is made, out of the
    /// way; nothing has happened by then. False, and nothing written, when nothing is guessed here. The position is stored.
    /// </summary>
    private bool CallBuiltin(int pc, Instr ins, Kind[] s)
    {
        if (!_a.Guesses.At(pc, out int cell, out int cells) || _a.Guesses.KindOf(cell) is not (GuessKind.Builtin or GuessKind.CallOfBuiltin))
        {
            return false;
        }

        int d = s.Length;
        int bs = d - ins.A - 2;
        if (s[bs] == Kind.Number || (cells == 2 && s[bs + 1] == Kind.Number))
        {
            return false;
        }

        Label done = _il.DefineLabel();
        Label cold = Cold(pc, () =>
        {
            Invoke(pc, ins, s, guessed: true);
            _il.Emit(OpCodes.Br, done);
        });
        var known = (KnownBuiltin)_a.Guesses.ConstantOf(cell + cells - 1);
        _builtin ??= _il.DeclareLocal(typeof(NativeFunction));

        // f.call(o, ...): the receiver is the first argument, and the calls are two.
        int self = bs + cells;
        if (cells == 2)
        {
            // A Function.prototype.call from another realm is a call like any other.
            _through ??= _il.DeclareLocal(typeof(NativeFunction));
            GuardBuiltin(bs, cell, _through, cold);
            _il.Emit(OpCodes.Ldloc, _through);
            _il.Emit(OpCodes.Ldfld, FunctionRealm);
            _il.Emit(OpCodes.Ldarg_1);
            _il.Emit(OpCodes.Ldfld, AgentRealm);
            _il.Emit(OpCodes.Bne_Un, cold);
        }

        GuardBuiltin(self - 1, cell + cells - 1, _builtin, cold);
        if (known == KnownBuiltin.CharCodeAt)
        {
            _unit ??= _il.DeclareLocal(typeof(int));
            _il.Emit(OpCodes.Ldarg_1);
            LoadValue(self, s[self]);
            LoadValue(self + 1, s[self + 1]);
            Call(nameof(Vm.Jit.CharCodeInPlace));
            _il.Emit(OpCodes.Stloc, _unit);
            _il.Emit(OpCodes.Ldloc, _unit);
            Int(0);
            _il.Emit(OpCodes.Blt, cold);
            _il.Emit(OpCodes.Ldloc, _unit);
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
            _il.Emit(OpCodes.Call, AlarmRung);
            _il.Emit(OpCodes.Brtrue, cold);
            if (cells == 2)
            {
                // The last question, as it is numbered when the answer is yes.
                _il.Emit(OpCodes.Ldarg_1);
                Call(nameof(Vm.Jit.RoomThrough));
                _il.Emit(OpCodes.Brfalse, cold);
            }

            _il.Emit(OpCodes.Ldarg_1);
            if (cells == 2)
            {
                _il.Emit(OpCodes.Ldloc, _through!);
            }

            _il.Emit(OpCodes.Ldloc, _builtin);
            Call(cells == 2 ? nameof(Vm.Jit.CountThrough) : nameof(Vm.Jit.CountBuiltin));
            _il.Emit(OpCodes.Ldloc, _builtin);
            _il.Emit(OpCodes.Ldarg_1);
            for (int i = self; i < d; i++)
            {
                LoadValue(i, s[i]);
            }

            switch (known)
            {
                case KnownBuiltin.IsArray:
                    Call(nameof(Vm.Jit.IsArrayInPlace));
                    break;
                case KnownBuiltin.StringConstructor:
                    Call(nameof(Vm.Jit.StringInPlace));
                    break;
                default:
                    _il.Emit(OpCodes.Call, ShortForm(known, d - self - 1));
                    break;
            }
        }

        StoreValue(bs);
        _il.MarkLabel(done);
        return true;
    }

    /// <summary>
    /// Goes to <paramref name="cold"/> unless operand <paramref name="d"/> is the function in guess cell <paramref name="cell"/> of the running code, which is
    /// then in <paramref name="found"/>. The cell is empty once its realm is released, and an operand can be without a reference.
    /// </summary>
    private void GuardBuiltin(int d, int cell, LocalBuilder found, Label cold)
    {
        _il.Emit(OpCodes.Ldloc, _fc);
        Int(cell);
        Call(nameof(Vm.Jit.GuessedBuiltin));
        _il.Emit(OpCodes.Stloc, found);
        _il.Emit(OpCodes.Ldloc, found);
        _il.Emit(OpCodes.Brfalse, cold);
        Reference(d);
        _il.Emit(OpCodes.Ldloc, found);
        _il.Emit(OpCodes.Bne_Un, cold);
    }

    /// <summary>The short form of a built-in for this many arguments (Builtins/ShortForms.cs), which has the built-in's name.</summary>
    private static MethodInfo ShortForm(KnownBuiltin known, int argc) => ShortForms.GetOrAdd((known, argc), static k =>
    {
        var types = new Type[3 + k.Argc];
        Array.Fill(types, typeof(JsValue));
        (types[0], types[1]) = (typeof(NativeFunction), typeof(Agent));
        return typeof(Builtins.ShortForms).GetMethod(k.Known.ToString(), Members, types)!;
    });

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(KnownBuiltin Known, int Argc), MethodInfo> ShortForms = new();
}
