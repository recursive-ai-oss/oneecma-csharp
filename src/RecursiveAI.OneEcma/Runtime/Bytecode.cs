using System.Runtime.CompilerServices;
using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma;

/// <summary>Bytecode operations. Operands are <c>A</c> and <c>B</c>; the operand stack is per frame.</summary>
internal enum Op : ushort
{
    Nop,

    // constants and stack
    PushUndef, PushNull, PushTrue, PushFalse, PushInt, PushConst, Pop, Dup, Dup2, Swap, Rot3, Rot4, DupUnder,

    // temporaries kept in the frame below the operand stack
    LoadLocal, StoreLocal, SetLocal,

    // named bindings kept in the frame (fast mode): checked forms for a binding that may still be uninitialized
    LoadLocalChecked, StoreLocalChecked, ThrowConstAssignLocal, InitLocalTdz, ChargeEnv,

    // bindings
    LoadSlot, LoadSlotChecked, StoreSlot, StoreSlotChecked, InitSlot, ThrowConstAssign, LoadImport,
    LoadGlobal, StoreGlobal, TypeofGlobal, DeclareGlobals, InitGlobalLexical, DefineGlobalFunction,
    LoadDyn, StoreDyn, StoreVarDyn, ResolveDynRef, GetDynRef, PutDynRef, TypeofDyn, DeleteDyn, LoadDynCall, InitDyn, DeclareEvalVar,
    PushScope, PopScope, CopyScope, PushWith, LoadArg, CreateArguments, CollectRest,
    LoadThis, LoadThisChecked, LoadNewTarget, LoadFunction,

    // properties
    GetProp, SetProp, GetElem, SetElem, GetMethod, GetElemMethod, DeleteProp, DeleteElem,
    GetSuper, GetSuperElem, SetSuper, SetSuperElem, ToPropKey, SuperRefElem, GlobalUnbound,
    PrivateGet, PrivateSet, PrivateIn,
    In, InstanceOf,

    // literals and classes
    NewObject, NewArray, NewArrayLit, ArrayPush, ArrayPushHole, ArraySpread, DefineField, DefineFieldComputed, DefineMethodOp,
    CopyDataProps, SetProtoLiteral, NewRegExp, TemplateObject, SetFnNameKey, ObjectRest,
    NewClass, DefineClassField, AddPrivateMethod, RunStaticBlock, NewPrivateName,

    // operators
    Add, Sub, Mul, Div, Mod, Exp, BitAnd, BitOr, BitXor, Shl, Shr, UShr,
    Eq, Ne, StrictEq, StrictNe, Lt, Le, Gt, Ge,
    Neg, Plus, Not, BitNot, Typeof, ToNumeric, Inc, Dec, ToStringOp, RequireObjectCoercible, TemplateConcat,

    // control flow
    Jmp, JmpIfFalse, JmpIfTrue, JmpIfFalseKeep, JmpIfTrueKeep, JmpIfNotNullishKeep, JmpIfNotUndefKeep,
    JmpNullishUndef, JmpNullishUndef2, JmpIfStrictEq, JmpBack,
    TryEnter, TryLeave, Throw, SaveThrow, Rethrow, ThrowError, Return, ReturnUndef,

    // calls
    Call, TailCall, TailCallEval, CallSpread, New, NewSpread, SuperCall, SuperCallSpread, SuperConstructor, SuperCallOn, SuperCallSpreadOn, SetPropStrict, SetElemStrict, SetSuperStrict, SetSuperElemStrict, SetFnNameArg, CallEval, CallEvalSpread, ImportCallOp, ImportMeta, MakeClosure,

    // iteration
    GetIterator, GetIteratorLit, IterCloseLit, IterNext, IterClose, IterCloseIfNotDone, IterCloseSilent, IterStep, IterRest,
    ForInStart, ForInNext,
    AsyncIterNextStart, AsyncIterResult, AsyncIterCloseStart,

    // generators and async
    GenStart, Yield, YieldStar, Await,

    // misc
    Debugger, ThrowIfNotObject, CheckObjectCoercibleDestructure, GetAsyncIterator,

    // Fast mode only: the first instruction of a short sequence is replaced by one that runs the whole sequence when its operands are
    // numbers and otherwise does exactly what the instruction it replaced did. The instructions after it stay in place (and stay jump
    // targets), so positions and behaviour are those of the unfused code. See Compiler.Fuse.
    FCmpLocalInt, FCmpSlotInt, FIncLocal, FIncSlot, FAddIntLocal, FAddIntSlot, FLtJf, FLeJf, FGtJf, FGeJf, FStrictEqJf, FStrictNeJf,
    // Fast mode: GetProp of "length", answered without a cache for strings and arrays and otherwise done as GetProp.
    FGetLength,
    // Fast mode: a statement-level assignment in code that tracks a completion value (Dup, StoreLocal a, StoreLocal c) in one step, and
    // the same for a local that gets an integer added (LoadLocal a, PushInt k, Add, Dup, StoreLocal a, StoreLocal c).
    FStore2, FAddIntLocalC,
    // Fast mode: LoadLocal or PushConst followed by Add, in one dispatch (the Add itself runs unchanged).
    FAddLocal, FAddConst,

    // explicit resource management: a local holds the DisposeRecord of the scope that owns the using declarations
    DisposeNew, DisposeAdd, DisposeSetErr, DisposeRun, DisposeStep, DisposeCatch, DisposeFinish,

    // Fast mode, for a function whose arguments object may never be needed (see Compiler.ArrowReadsArguments): the binding holds a
    // marker. ArgsLength, ArgsElem and ArgsForApply read the arguments from the frame; ArgsObject follows every other read of the
    // binding and makes the object the first time.
    LazyArguments, ArgsLength, ArgsElem, ArgsForApply, ArgsObject,

    // Fast mode, in Instr.Fast only (Compiler.Mark): the interpreter's own form of the first instruction of a sequence, which does the whole
    // sequence when nothing in it can throw or call out and otherwise only what the instruction itself does. Instr.Op keeps the plain
    // instruction (or one of the older forms above) for everyone else: the compiled tier, a traced replay, the tables. C holds what the
    // form needs; J is a conditional jump, and the low bits of C say which and of what (Compiler.JumpBits).
    // V is an instruction that pushes a value from the frame or a constant: LoadLocal, PushConst, PushInt, PushNull, PushUndef, PushTrue,
    // PushFalse. C has it as the number of a local, or the complement of the number of a constant (Compiler.Mark adds what is missing).
    // LoadLocal GetProp, and the same with a StoreLocal; LoadThis, Dup, LoadSlot(Checked) as the receiver; with a jump; GetMethod; .length.
    FGetLocal, FGetLocalTo, FGetThis, FGetDup, FGetSlot, FGetJ, FGetMethodLocal, FGetLengthLocal,
    // V V; LoadLocal LoadLocal GetElem; V GetElem; StoreLocal V; V Call; LoadSlot(Checked) PushUndef, and with V Call; two LoadSlot(Checked).
    FPush2, FGetElem2, FGetElemV, FMove, FCallV, FSlotUndef, FSlotCallV, FSlots2,
    // LoadArg StoreLocal and LoadArg InitSlot 0, repeated: the parameters copied at entry. PushInt Pop PushUndef: void 0. PushInt Not, PushInt Neg.
    FArgs, FArgSlots, FVoid, FPushOther,
    // SetProp Pop; V SetProp Pop; LoadThis V SetProp Pop; LoadLocal V SetProp Pop; V DefineField.
    FSetPop, FSetPopV, FThisSet, FLocalSet, FDefineV,
    // Comparisons with their jump: on the operand stack; with a V, on the stack or in a local; PushConst, PushInt or PushNull with a local or
    // a property of one; typeof; loose; none but the value itself.
    FStrictJ, FStrictV, FLocalStrictV, FConstLocalJ, FIntLocalJ, FNullLocalJ, FIntGetJ, FNullGetJ, FTypeofJ, FLooseJ, FNotJ, FLocalJ,
    // Dup StoreLocal, and with a jump.
    FDupStore, FDupStoreJ,
    // A property of a local, and a constant: LoadLocal GetProp PushInt BitAnd, PushInt LoadLocal GetProp BitAnd, each with or without JmpIfFalse.
    FGetAnd, FIntGetAnd,
    // LoadLocal PushConst/PushInt JmpIfStrictEq, repeated for one local: a switch.
    FCases,
    // LoadSlotChecked ToNumeric Inc StoreSlotChecked; i++ with the JmpBack; i < a.length with the JmpIfFalse, both locals.
    FIncSlotChecked, FIncLocalBack, FLessLength,
}

internal struct Instr
{
    internal Op Op;

    /// <summary>What the interpreter dispatches on: <see cref="Op"/>, or a form that also does the instructions after it (Compiler.Mark).</summary>
    internal Op Fast;
    internal int A;
    internal int B;

    /// <summary>The operands <see cref="Fast"/> has beside A and B, which stay those of the plain instruction.</summary>
    internal int C;

    public override readonly string ToString() => Op + " " + A + " " + B;
}

/// <summary>One live binding table: names and kinds of a runtime scope, shared by all its instances.</summary>
internal sealed class ScopeInfo
{
    internal string[] Names = [];
    internal byte[] Kinds = [];
    internal JsValue[] Template = [];
    internal bool IsFunctionVarScope;

    /// <summary>The parameter environment of a function with parameter expressions; the body's vars live in a separate scope.</summary>
    internal bool IsParamScope;

    /// <summary>The names of a catch pattern: lexical until initialized, but a direct eval may still declare them with var (B.3.4).</summary>
    internal bool IsCatchPatternScope;
    internal bool IsStrict;
    private Dictionary<string, int>? _index;

    private sbyte _blank;

    // Set only on the copy made for one environment that a sloppy direct eval has added names to (see Env.EnsureExtra): the names,
    // and the scope it was copied from, which the environment returns to when it is freed. Kept here so that the few such
    // environments, not every environment, pay for a reference.
    internal Dictionary<string, Cell>? Extra;
    internal ScopeInfo? Base;

    /// <summary>A copy of this scope for one environment's added names; it has no free list of its own to speak of.</summary>
    /// <summary>A copy for one evaluation of shared code: only for a scope no environment has been made of, whose pool is empty.</summary>
    internal ScopeInfo Copy() => (ScopeInfo)MemberwiseClone();

    internal ScopeInfo WithAddedNames() => new()
    {
        Names = Names,
        Kinds = Kinds,
        Template = Template,
        IsFunctionVarScope = IsFunctionVarScope,
        IsParamScope = IsParamScope,
        IsCatchPatternScope = IsCatchPatternScope,
        IsStrict = IsStrict,
        ChargeAtCreate = ChargeAtCreate,
        _index = _index,
        _blank = _blank,
        Extra = new Dictionary<string, Cell>(StringComparer.Ordinal),
        Base = this,
    };

    /// <summary>True when every binding starts undefined, so a new or cleared slot array needs nothing copied into it.</summary>
    internal bool Blank
    {
        get
        {
            if (_blank == 0)
            {
                _blank = 1;
                foreach (JsValue v in Template)
                {
                    if (!v.IsUndefined)
                    {
                        _blank = -1;
                        break;
                    }
                }
            }

            return _blank > 0;
        }
    }

    internal const int MaxFree = 32;
    internal Env[]? FreeEnvs;
    internal int FreeCount;

    /// <summary>
    /// True when each environment of this scope is billed as it is made: it belongs to a generator, an async function, a script, eval
    /// code or a module. Every other scope's environments are billed when something first holds on to them
    /// (<see cref="Env.MarkCaptured"/>), because one that nothing holds is recycled and costs no new memory. Either way the charge
    /// does not depend on what a pool happened to hold, so it is the same in a replay, which reuses nothing.
    /// </summary>
    internal bool ChargeAtCreate;

    internal const byte KVar = 0;
    internal const byte KLet = 1;
    internal const byte KConst = 2;
    internal const byte KFuncName = 3;
    internal const byte KImport = 4;

    internal int IndexOf(string name)
    {
        if (_index is null)
        {
            _index = new Dictionary<string, int>(Names.Length, StringComparer.Ordinal);
            for (int i = 0; i < Names.Length; i++)
            {
                _index[Names[i]] = i;
            }
        }

        return _index.TryGetValue(name, out int v) ? v : -1;
    }
}

/// <summary>A shared mutable binding: a global lexical declaration or a variable introduced by sloppy direct eval.</summary>
internal sealed class Cell
{
    internal JsValue Value;
    internal bool IsConst;
    internal bool Deletable;
}

/// <summary>A runtime environment record: declarative slots, or an object environment for <c>with</c>.</summary>
internal class Env
{
    internal Env? Parent;
    internal readonly JsValue[] Slots;

    /// <summary>The scope this is an instance of; null for a <c>with</c> environment (<see cref="WithEnv"/>).</summary>
    internal ScopeInfo? Info;

    internal JsObject? WithObject => this is WithEnv w ? w.Object : null;

    /// <summary>The names a sloppy direct eval added, or null.</summary>
    internal Dictionary<string, Cell>? Extra => Info?.Extra;

    /// <summary>The table for names a sloppy direct eval adds to this environment (19.2.1.3 EvalDeclarationInstantiation).</summary>
    internal Dictionary<string, Cell> EnsureExtra()
    {
        if (Info!.Extra is null)
        {
            Info = Info.WithAddedNames();
        }

        return Info.Extra!;
    }

    /// <summary>
    /// Set once something that outlives the call (a closure, a mapped arguments object) holds this environment. It is set on every
    /// ancestor too, because holding an environment holds its chain. Only environments never captured are reused after the call.
    /// </summary>
    internal bool Captured;

    /// <summary>True once this environment has been billed (see <see cref="ScopeInfo.ChargeAtCreate"/>).</summary>
    internal bool Charged;

    internal void MarkCaptured()
    {
        for (Env? e = this; e is not null && !e.Captured; e = e.Parent)
        {
            e.Captured = true;
            if (!e.Charged && e.Info is { } info)
            {
                e.Charged = true;
                Agent.CurrentOrNull?.Alloc(EnvBytes + (16L * info.Template.Length));
            }
        }
    }

    /// <summary>
    /// Bills what <see cref="MarkCaptured"/> would, without keeping the environment from being reused: for a holder that may never
    /// come to exist. Call <see cref="MarkCaptured"/> when it does; that bills nothing more.
    /// </summary>
    internal void ChargeAsCaptured()
    {
        for (Env? e = this; e is not null && !e.Captured; e = e.Parent)
        {
            if (!e.Charged && e.Info is { } info)
            {
                e.Charged = true;
                Agent.CurrentOrNull?.Alloc(EnvBytes + (16L * info.Template.Length));
            }
        }
    }

    /// <summary>A fresh environment for <paramref name="info"/>, taken from the scope's free list when one is there.</summary>
    internal static Env Obtain(Env? parent, ScopeInfo info)
    {
        if (info.FreeCount > 0)
        {
            // An environment that is billed as it is made is billed again when it is reused, so the pool changes no bill.
            if (info.ChargeAtCreate)
            {
                Agent.CurrentOrNull?.Alloc(EnvBytes + (16L * info.Template.Length));
            }

            Env e = info.FreeEnvs![--info.FreeCount];
            if (info.ChargeAtCreate)
            {
                // Its call may be suspended and then dropped, and the pool must not be what keeps it.
                info.FreeEnvs[info.FreeCount] = null!;
            }

            e.Parent = parent;
            if (!info.Blank)
            {
                Array.Copy(info.Template, e.Slots, e.Slots.Length);
            }

            return e;
        }

        return new Env(parent, info, charge: info.ChargeAtCreate);
    }

    /// <summary>Puts the environments a finished call created, innermost first, on their scopes' free lists, stopping at the first one a closure holds.</summary>
    internal static void Release(Env? e)
    {
        while (e is not null && !e.Captured && e.Info is { } info)
        {
            Env? parent = e.Parent;
            e.Free(info);
            e = parent;
        }
    }

    /// <summary>
    /// Leaves the block scope <paramref name="e"/> and returns the one around it, putting it on its scope's free list unless a closure
    /// holds it. Nothing else does once the block is left: a suspended call keeps only its current chain, a handler the chain at its
    /// <c>try</c>, which is left after it, and a mapped arguments object the function's own scope, which no block end leaves. Not for a
    /// traced run, which keeps environments to explain errors with.
    /// </summary>
    internal static Env? Leave(Env e)
    {
        Env? parent = e.Parent;
        if (!e.Captured && e.Info is { } info)
        {
            e.Free(info);
        }

        return parent;
    }

    private void Free(ScopeInfo info)
    {
        // An environment with added names goes back as a plain one of the scope it was made for.
        if (info.Base is { } made)
        {
            Info = info = made;
        }

        if (info.FreeCount < ScopeInfo.MaxFree)
        {
            // The next call that holds on to it pays for it again, as for a new one.
            Charged = info.ChargeAtCreate;
            JsValue.Wipe(Slots);
            Parent = null;
            info.FreeEnvs ??= new Env[ScopeInfo.MaxFree];
            int n = info.FreeCount;
            if (!ReferenceEquals(info.FreeEnvs[n], this))
            {
                info.FreeEnvs[n] = this;
            }

            info.FreeCount = n + 1;
        }
    }

    /// <summary>Estimated bytes of an environment record without its slots (parent, info, flags, header); each slot is a 16-byte value.</summary>
    internal const int EnvBytes = 80;

    internal Env(Env? parent, ScopeInfo info, bool charge = true)
    {
        // 9.1.1.1 / 9.1.1.3: see ScopeInfo.ChargeAtCreate for when a fresh environment is billed.
        if (charge)
        {
            Charged = true;
            Agent.CurrentOrNull?.Alloc(EnvBytes + (16L * info.Template.Length));
        }

        Parent = parent;
        Info = info;
        // A plain array and, only when some binding starts otherwise, a copy: cheaper than cloning the template.
        Slots = info.Template.Length == 0 ? [] : new JsValue[info.Template.Length];
        if (!info.Blank)
        {
            info.Template.CopyTo(Slots, 0);
        }
    }

    /// <summary>For <see cref="WithEnv"/>, which has no bindings of its own.</summary>
    private protected Env(Env? parent)
    {
        Parent = parent;
        Slots = [];
    }

    private Env(Env parent, ScopeInfo info, JsValue[] slots)
    {
        Charged = info.ChargeAtCreate;
        if (Charged)
        {
            Agent.CurrentOrNull?.Alloc(EnvBytes + (16L * slots.Length));
        }

        Parent = parent.Parent;
        Info = info;
        Slots = slots;
    }

    /// <summary>A view of this environment's bindings with another parent, for a report: nothing is billed.</summary>
    internal Env Over(Env? parent) => this is WithEnv w ? new WithEnv(parent, w) : new Env(parent, this);

    private Env(Env? parent, Env view)
    {
        Parent = parent;
        Info = view.Info;
        Slots = view.Slots;
        Captured = true;
        Charged = true;
    }

    /// <summary>CreatePerIterationEnvironment (14.7.4.4): a copy with the same parent.</summary>
    internal Env Copy() => new(this, Info!, (JsValue[])Slots.Clone());
}

/// <summary>The object environment of a <c>with</c> statement (9.1.1.2).</summary>
internal sealed class WithEnv : Env
{
    internal readonly JsObject Object;

    internal WithEnv(Env? parent, JsObject withObject)
        : base(parent)
    {
        Agent.CurrentOrNull?.Alloc(EnvBytes);
        Object = withObject;
    }

    // A view for a report: nothing is billed.
    internal WithEnv(Env? parent, WithEnv view)
        : base(parent)
    {
        Object = view.Object;
        Captured = true;
        Charged = true;
    }
}

/// <summary>A binding imported from another module: reads go through to the exporting module's environment.</summary>
internal sealed class ImportRef
{
    internal Env? Env;
    internal int Slot;
    internal ModuleRecord? NsModule;
    internal string Name = "";
}

internal struct Handler
{
    internal int Pc;
    internal int Sp;
    internal Env? Env;
}

internal enum FunctionKind : byte
{
    Normal,
    Arrow,
    Method,
    Getter,
    Setter,
    ClassConstructor,
    DerivedConstructor,
    Script,
    Eval,
    Module,
    FieldInit,
    StaticBlock,
}

/// <summary>Where the value stored by one instruction was written in the source.</summary>
internal readonly record struct ValueSpan(int Pc, int Start, int End);

/// <summary>A function body that has not been compiled: its tree, the scopes around it and the settings it is to be compiled with.</summary>
internal sealed record PendingBody(
    Syntax.FunctionNode Node, CScope? Scope, FunctionKind EnclosingKind, bool Fast, bool TailCalls, bool EvalUnit, bool UnknownParent);

/// <summary>Compiled code of one function, script, module or eval body.</summary>
internal sealed partial class FunctionCode
{
    /// <summary>Frameless calls left until the optimizing tier looks at this code; 0 (the start) never gets there.</summary>
    internal int OptCountdown;

    /// <summary>What <see cref="OptCountdown"/> was set to, and the calls of earlier countdowns added up.</summary>
    internal int OptChunk;
    internal int OptCounted;

    /// <summary>What the engine knows about all code with this bytecode, for its optimizing tier; null before it is asked for.</summary>
    internal Jit.Opt.OptShare? Share;

    /// <summary>Instructions at which a guess of optimized code has failed, in this code or any other with the same bytecode.</summary>
    internal HashSet<int>? FailedGuesses
    {
        get => Share is null ? _failedGuesses : Share.FailedGuesses;
        set
        {
            if (Share is null)
            {
                _failedGuesses = value;
            }
            else
            {
                Share.FailedGuesses = value;
            }
        }
    }

    private HashSet<int>? _failedGuesses;

    /// <summary>How many optimized methods of this bytecode were discarded.</summary>
    internal int OptDiscards
    {
        get => Share is null ? _optDiscards : Share.Discards;
        set
        {
            if (Share is null)
            {
                _optDiscards = value;
            }
            else
            {
                Share.Discards = value;
            }
        }
    }

    private int _optDiscards;

    /// <summary>What is needed to compile the body, until the first call makes the bytecode; the fields from <see cref="Ops"/> down to the caches are empty till then.</summary>
    internal PendingBody? Pending;

    /// <summary>Set once the engine has this code in its list of codes to sweep when a realm is released.</summary>
    internal bool Tracked;

    internal Instr[] Ops = [];
    internal int[] SpanStart = [];

    /// <summary>The offset a stack trace reports for each instruction (V8's position: a property name, an operator, a callee).</summary>
    internal int[] Pos = [];
    internal int[] SpanEnd = [];

    /// <summary>For a store into a binding or an object-literal property: the span of the value written, in instruction order.</summary>
    internal ValueSpan[]? ValueSpans;

    /// <summary>The span of the value written by the store at <paramref name="pc"/>, when the compiler recorded one.</summary>
    internal bool TryGetValueSpan(int pc, out int start, out int end)
    {
        ValueSpan[]? spans = ValueSpans;
        int lo = 0;
        int hi = (spans?.Length ?? 0) - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            ValueSpan s = spans![mid];
            if (s.Pc == pc)
            {
                start = s.Start;
                end = s.End;
                return true;
            }

            if (s.Pc < pc)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        start = end = 0;
        return false;
    }
    internal JsValue[] Consts = [];

    /// <summary>The IL form of this code once it has run often enough (see the Jit directory); null while it is interpreted.</summary>
    internal CompiledCode? Compiled;

    /// <summary>
    /// The frameless form of this code (Frameless.cs), a <c>FreeCodeN</c> for its N parameters; null when it has none, or none yet:
    /// it is made when the compiled code has gone on being called with a frame (<see cref="FramedCalls"/>).
    /// </summary>
    internal Delegate? Free;

    /// <summary>Counts the discards of optimized code, so that a method still being compiled is not installed after one.</summary>
    internal int OptEpoch;

    /// <summary>
    /// Calls with a frame since this code was compiled, counted from 1 until its frameless form is asked for (Vm.WantFree); 0 when
    /// they are not counted: it is not compiled, cannot run without a frame, or has been asked for.
    /// </summary>
    internal int FramedCalls;

    /// <summary>
    /// Calls of frameless functions from the call sites of the first compiled form, which reach them through an adapter, counted from
    /// 1 until the form whose call sites call them directly is asked for (Vm.WantDirect); 0 when they are not counted.
    /// </summary>
    internal int AdaptedCalls;

    /// <summary>How many .NET exceptions a script throw has cost in frameless activations of this code (Vm.Unwound); too many and it gets frames again.</summary>
    internal int FreeThrows;

    /// <summary>Calls and loop back-edges so far; <see cref="int.MaxValue"/> once compiling was given up.</summary>
    internal int Heat;
    internal string[] Names = [];
    internal FunctionCode[] Functions = [];
    internal ScopeInfo[] Scopes = [];
    internal object[] Tables = [];
    // One place per instruction that caches a lookup, filled when it first runs: much of a compiled function is never reached.
    internal PropCache?[] Caches = [];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal PropCache Cache(int index) => Caches[index] ?? NewCache(index);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private PropCache NewCache(int index) => Caches[index] = new PropCache();

    /// <summary>
    /// For compiled code: what this engine had seen, at the sites that guess, when it asked for the compiled form (<see cref="Jit.GuessPlan"/>).
    /// The method is shared by all engines that run the same bytecode with the same plan, so it names no shape or function itself: it reads
    /// them here, at positions it knows. In another engine, which has seen other objects, the compares fail and the site goes the general way.
    /// </summary>
    internal Guess[] Guesses = [];

    /// <summary>
    /// The plan <see cref="Guesses"/> was filled by; null until a form is asked for, and never replaced afterwards: the forms this code has or
    /// is still to get are made for it and hold its constants.
    /// </summary>
    internal Jit.GuessPlan? GuessPlan;

    /// <summary>
    /// By position: the built-in with a short form that the call there went to last while this code was interpreted, or for <c>f.call(...)</c> of
    /// one, both functions (<see cref="CallOfBuiltin"/>). The inline caches hold the callee of a method call only, not that of <c>isArray(x)</c>
    /// or <c>has.call(o, k)</c>. Only code that is getting warm has it (Vm.Warm), until the guesses are made from it (<see cref="GuessPlan"/>).
    /// </summary>
    internal object?[]? SeenBuiltins;

    /// <summary>Notes the callee of the call at <paramref name="pc"/>, a function with <see cref="NativeFunction.Known"/> set, for <see cref="SeenBuiltins"/>.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal void SawBuiltin(int pc, NativeFunction fn, object? receiver)
    {
        object?[] seen = SeenBuiltins ??= new object?[Ops.Length];
        if (fn.Known != KnownBuiltin.FunctionCall)
        {
            if (!ReferenceEquals(seen[pc], fn))
            {
                seen[pc] = fn;
            }
        }
        else if (receiver is NativeFunction { Known: > KnownBuiltin.FunctionCall } inner
            && !(seen[pc] is CallOfBuiltin c && ReferenceEquals(c.Builtin, inner) && ReferenceEquals(c.Call, fn)))
        {
            seen[pc] = new CallOfBuiltin(fn, inner);
        }
    }

    internal string Name = "";

    /// <summary>For an anonymous function assigned to a member (<c>o.handler = function () {}</c>), the target's text, which stack traces show as V8 does; null otherwise.</summary>
    internal string? InferredName;

    /// <summary>The name stack traces show instead of <see cref="Name"/> (<c>eval</c> for code made by <c>new Function</c>).</summary>
    internal string? StackName;
    internal int Length;

    /// <summary>The values of <c>length</c> and <c>name</c> that the arrow functions made from this code share.</summary>
    internal JsValue[]? ArrowSlots;

    /// <summary>The same for plain functions whose <c>prototype</c> object is still to be made.</summary>
    internal JsValue[]? PlainSlots;
    internal bool Strict;
    internal bool IsAsync;
    internal bool IsGenerator;
    internal FunctionKind Kind;
    internal int NumLocals;

    /// <summary>How many of <see cref="NumLocals"/> hold named bindings kept in the frame (fast mode); they are not part of a frame's bill.</summary>
    internal int BindingLocals;

    /// <summary>For a sloppy function that makes its arguments object on demand: the parameter environment slot each index maps to, or -1.</summary>
    internal int[]? LazyArgumentsMap;

    /// <summary>True for the function made from an async function body evaluated by the host: it is the top level of the code, so a report shows it as <c>&lt;top-level&gt;</c>.</summary>
    internal bool IsBody;
    internal int StackSize;

    /// <summary>Null without regular-expression literals. One object for a template and all its copies.</summary>
    internal LiteralPatterns? Literals;

    /// <summary>What <see cref="StackSize"/> holds beyond the deepest operand stack the compiler counted.</summary>
    internal const int SpareStack = 8;

    /// <summary>
    /// The leading slots of a frame's stack that a call can write: the locals, then the operand stack at its deepest. A frame to
    /// be used again is cleared only this far, so nothing may write above it.
    /// </summary>
    internal int UsedSlots => NumLocals + StackSize - SpareStack;
    internal SourceText Source = null!;
    internal int SrcStart;
    internal int SrcEnd;
    internal ScopeInfo? FuncScope;
    internal bool HasParamExpressions;
    internal bool IsClassMember;

    /// <summary>What the host attached to the node this code was compiled from (built trees only); null for parsed code.</summary>
    internal HostInfo? Host;
    internal string ModuleId = "";
    internal bool AllowsNewTarget;
    internal bool AllowsSuperProperty;
    internal bool AllowsSuperCall;
    internal bool InFieldInit;

    internal bool IsArrow => Kind == FunctionKind.Arrow;

    /// <summary>An arrow function that reads its creator's <c>this</c>, <c>super</c> or <c>new.target</c>, itself or through a nested arrow or direct eval.</summary>
    internal bool UsesOuterThis;

    /// <summary>The name of a named function expression whose name got no scope, because the function never says it.</summary>
    internal string? UnboundSelfName;

    /// <summary>A closure of this code holds the environment its maker closed over, not the one it is made in.</summary>
    internal bool Detached;

    /// <summary>No script can reach a function object of this code, so one serves every call in the same environment and realm.</summary>
    internal bool Unobservable;

    /// <summary>The last closure of <see cref="Unobservable"/> code. Weak, so it keeps nothing alive.</summary>
    internal WeakReference<ScriptFunction>? LastClosure;

    /// <summary>Finished frames of this code, ready for the next call; see <see cref="Frame.Recycle"/>.</summary>
    internal Frame[]? FreeFrames;
    internal int FreeCount;

    /// <summary>
    /// Finished frames the library would have on the free list: what decides whether a call is billed for a new one. More than
    /// <see cref="FreeCount"/> when calls ran without a frame, or in a traced replay, which pools none; both bill as the library does.
    /// </summary>
    internal int Bank;

    internal string SourceText => Source.Text.Substring(SrcStart, SrcEnd - SrcStart);

    /// <summary>Triples (name index, source start, source end) of the names in <see cref="Names"/> that are still empty until <see cref="NameAt"/> cuts them from the source.</summary>
    internal int[]? LazyText;

    /// <summary>The name at <paramref name="index"/>; a callee text that was left to the source is cut from it now (it is only read to word an error).</summary>
    internal string NameAt(int index)
    {
        string name = Names[index];
        if (name.Length == 0 && LazyText is { } lazy)
        {
            for (int i = 0; i + 2 < lazy.Length; i += 3)
            {
                if (lazy[i] == index)
                {
                    return Names[index] = Source.Text.Substring(lazy[i + 1], lazy[i + 2] - lazy[i + 1]);
                }
            }
        }

        return name;
    }
}

/// <summary>An inline cache for a named property site.</summary>
internal sealed class PropCache
{
    internal Shape? Shape;
    internal int Slot;
    internal Shape? HolderShape;
    internal JsObject? Holder;
    internal Cell? Cell;

    /// <summary>Own and one-step prototype hits for the other receiver shapes a site has seen, newest first from <see cref="Oldest"/>.</summary>
    internal PropHit[]? Others;

    /// <summary>The entry of <see cref="Others"/> the next displaced hit overwrites.</summary>
    internal int Oldest;

    /// <summary>
    /// For the optimizing tier: the hits this cache has held, once it has held more than one shape. Null before that, when the
    /// cache itself says what was seen, and while the tier is off.
    /// </summary>
    internal SeenProperties? Seen;

    /// <summary>A global read that found an ordinary data property: the global object, its shape and shape version, and how many global lexical bindings existed (a later one would shadow the property).</summary>
    internal JsObject? GlobalObject;
    internal int GlobalVersion;
    internal int GlobalLexicalCount;

    /// <summary>A hit on a prototype more than one step away, or an accessor on any prototype (see <see cref="ChainHit"/>).</summary>
    internal ChainHit? Chain;

    /// <summary>How often a prototype walk was tried for <see cref="Chain"/>; a site that misses or keeps seeing new shapes stops trying.</summary>
    internal int ChainFills;

    /// <summary>Walks recorded after <see cref="ChainFills"/> was used up, because none the site held applied.</summary>
    internal int Rerecords;

    /// <summary>How many receiver shapes beside the newest a site remembers.</summary>
    private const int OtherHits = 4;

    /// <summary>Forgets every hit, leaving the cache as a new one, but keeping the array of <see cref="Others"/>.</summary>
    internal void Reset()
    {
        Shape = HolderShape = null;
        Holder = GlobalObject = null;
        Cell = null;
        Chain = null;
        Slot = Oldest = GlobalVersion = GlobalLexicalCount = ChainFills = Rerecords = 0;
        Seen = null;
        if (Others is { } others)
        {
            Array.Clear(others);
        }
    }

    /// <summary>
    /// Records a hit: a property of the receiver itself (<paramref name="holder"/> null) or of its prototype. The previous hit is kept
    /// when it was for another shape, so a site that sees a few shapes stays cached for all of them.
    /// </summary>
    internal void Fill(Shape shape, int slot, JsObject? holder, Shape? holderShape)
    {
        if (Seen is { Megamorphic: false } list)
        {
            list.Saw(shape, slot, holder, holderShape);
        }

        if (Shape is { } old && !ReferenceEquals(old, shape))
        {
            if (Seen is null && Agent.CurrentOrNull?.Opt is not null)
            {
                Seen = new SeenProperties();
                Seen.Saw(old, Slot, Holder, HolderShape);
                Seen.Saw(shape, slot, holder, holderShape);
            }

            var displaced = new PropHit { ShapeId = old.Id, Slot = Slot, HolderShapeId = Holder is null ? 0 : HolderShape!.Id };
            PropHit[] others = Others ??= new PropHit[OtherHits];
            others[Oldest] = displaced;
            Oldest = (Oldest + 1) % OtherHits;
        }

        Shape = shape;
        Slot = slot;
        Holder = holder;
        HolderShape = holderShape;
    }
}

/// <summary>
/// One remembered hit of a <see cref="PropCache"/>. It names shapes by <see cref="Shape.Id"/> and holds no object, so a site does not
/// keep the prototypes, and with them the data, of receivers it saw earlier. A one-step holder is the receiver shape's prototype.
/// </summary>
internal struct PropHit
{
    internal long ShapeId;

    /// <summary>The shape of the prototype that has the property, or zero for a property of the receiver itself.</summary>
    internal long HolderShapeId;
    internal int Slot;
}

/// <summary>
/// A cached walk of the prototype chain, for a read that was found on a prototype or nowhere, or for an assignment that adds a property: the
/// receiver's shape and, for each prototype walked, the shape (and, for a dictionary-mode shape, the version) it had. It is valid
/// exactly while all of those are unchanged. An ordinary shape includes its prototype and is replaced by a new shape whenever a key is
/// added, removed or reconfigured, and a dictionary shape counts such changes in <see cref="Shape.Version"/>, so unchanged shapes mean
/// the lookup would walk the same objects and find the same answer. A found slot is read again on every hit, so a changed value or
/// getter is seen. Like <see cref="PropHit"/> it holds no object.
/// </summary>
internal sealed class ChainHit
{
    internal long ReceiverId;

    /// <summary>The receiver shape's version, which matters for a dictionary shape: it can gain a key that shadows the one cached.</summary>
    internal int ReceiverVersion;
    internal long[] ShapeIds = [];
    internal int[] Versions = [];

    /// <summary>The property was found on the last prototype walked. False for a read of an absent property and for an assignment that adds.</summary>
    internal bool Found;
    internal int Slot;
    internal bool IsAccessor;

    /// <summary>
    /// An accessor the receiver has itself: <see cref="Slot"/> is read from the receiver, for reads only. The
    /// receiver's shape alone says it is there, so keys added elsewhere in a dictionary shape do not matter.
    /// </summary>
    internal bool Own;

    /// <summary>For an assignment that adds: the number of the shape the receiver moves to. Zero for a read.</summary>
    internal long NextId;

    /// <summary>The hit recorded before this one, for another receiver shape.</summary>
    internal ChainHit? Older;

    /// <summary>
    /// Whether this hit applies to a receiver that has <paramref name="receiver"/> now. <paramref name="holder"/> is then the prototype
    /// the property was found on, when it was found on one.
    /// </summary>
    internal bool Valid(Shape receiver, out JsObject? holder)
    {
        holder = null;
        if (receiver.Id != ReceiverId || (receiver.Version != ReceiverVersion && !Own))
        {
            return false;
        }

        long[] ids = ShapeIds;
        int[] versions = Versions;
        JsObject? p = receiver.Proto, last = null;
        for (int i = 0; i < ids.Length; i++)
        {
            if (p is null)
            {
                return false;
            }

            Shape s = p.Shape;
            if (s.Id != ids[i] || s.Version != versions[i])
            {
                return false;
            }

            last = p;
            p = s.Proto;
        }

        if (Found)
        {
            holder = last;
        }

        return true;
    }

    /// <summary>
    /// Whether the walk recorded here past one receiver holds past another, whose shape is <paramref name="receiver"/> and which the
    /// caller has found to lack the key. Prototypes with equal shapes need not be the same object, so each one walked is asked again
    /// whether its shape lists all it has, and <paramref name="holder"/> is the one reached from this receiver.
    /// </summary>
    internal bool ValidPast(Shape receiver, string name, out JsObject? holder)
    {
        holder = null;
        if (Own || NextId != 0)
        {
            return false;
        }

        long[] ids = ShapeIds;
        int[] versions = Versions;
        JsObject? p = receiver.Proto, last = null;
        for (int i = 0; i < ids.Length; i++)
        {
            if (p is null || p.OverridesGet || !(p.IsPlainStorage || (p is JsArray && name != "length")))
            {
                return false;
            }

            Shape s = p.Shape;
            if (s.Id != ids[i] || s.Version != versions[i])
            {
                return false;
            }

            last = p;
            p = s.Proto;
        }

        // The key was on no prototype only if the chain still ends where it did.
        if (!Found && p is not null)
        {
            return false;
        }

        if (Found)
        {
            holder = last;
        }

        return true;
    }

    /// <summary>Records the shapes of the first <paramref name="walked"/> prototypes from <paramref name="receiver"/> as they are now.</summary>
    internal void Watch(Shape receiver, int walked)
    {
        ShapeIds = new long[walked];
        Versions = new int[walked];
        JsObject? p = receiver.Proto;
        for (int i = 0; i < walked; i++)
        {
            Shape s = p!.Shape;
            ShapeIds[i] = s.Id;
            Versions[i] = s.Version;
            p = s.Proto;
        }
    }
}

internal enum ResumeMode : byte
{
    Next,
    Throw,
    Return,
}

internal enum FrameState : byte
{
    Running,
    SuspendedStart,
    SuspendedYield,
    Awaiting,
    Completed,

    /// <summary>An entry frame whose compiled run left a frame for the interpreter loop to go on with.</summary>
    HandedOver,
}

/// <summary>
/// What <c>this</c>, <c>super</c> and <c>new.target</c> read. A call's frame is its own context until an arrow function or direct
/// eval needs it beyond the call; the values then move to a small object of their own, so that nothing keeps the frame.
/// </summary>
internal class ThisContext
{
    internal ScriptFunction? Func;
    internal JsValue This;
    internal JsObject? NewTarget;
}

/// <summary>An activation: operand stack, locals, environment and the bookkeeping the interpreter needs to suspend it.</summary>
internal sealed partial class Frame : ThisContext
{
    internal FunctionCode Code;
    internal Frame? Caller;
    internal Realm Realm;
    internal JsValue[] Stack;
    internal int Sp;
    internal int Pc;
    internal Env? Env;
    /// <summary>This frame, or the detached context it shares with its arrow functions; every read of <c>this</c> inside a function goes through here.</summary>
    internal ThisContext Context;
    internal JsValue[]? ArgArr;
    internal int ArgOff;
    internal int ArgCount;

    /// <summary>The arguments object of a function that makes it on demand, once made, and the environment it maps its parameters from.</summary>
    internal JsArguments? ArgsObject;
    internal Env? ArgsEnv;

    /// <summary>The array a call from .NET copies its arguments into, reused with the frame.</summary>
    internal JsValue[]? OwnArgs;
    internal List<Handler>? Handlers;
    internal bool IsEntry;
    internal bool IsConstruct;

    /// <summary>
    /// A getter or a Proxy "get" trap the interpreter runs as a frame of its loop. It holds a level of the native depth, as the
    /// call from .NET it stands for does, which whatever takes the frame off the stack gives back.
    /// </summary>
    internal bool IsAccessor;

    /// <summary>For a Proxy "get" trap the interpreter runs as a frame: the proxy's target, which its result is checked against.</summary>
    internal JsObject? TrapTarget;

    /// <summary>An entry frame that frameless code made (Jit.FreeToFramed): its loop returns Exit when the host stack is short.</summary>
    internal bool Nested;

    /// <summary>For such a frame (<see cref="Nested"/>) once a tail call has taken its place: the frame that runs in its stead and returns for it.</summary>
    internal Frame? Replacement;

    /// <summary>What <see cref="Agent.CallDepth"/> was when this frame became the running one: frameless calls above it have records from here up.</summary>
    internal int Depth;
    internal FrameState State;
    internal ResumeMode Mode;

    /// <summary>True once the body itself has taken <see cref="Mode"/> (a throw or return resumption): a later <c>yield*</c> must not read it.</summary>
    internal bool ModeSpent;

    /// <summary>True while this frame queues the resumption of its own await: it is still on the stack.</summary>
    internal bool Queuing;
    internal JsValue Sent;

    /// <summary>The throw site of <see cref="Sent"/> when an await resumes with a rejection.</summary>
    internal ThrowPoint SentFrom;
    internal object? Owner;
    internal JsValue Completion;
    internal int Base;
    internal bool AwaitedInStar;

    /// <summary>True while a <c>return</c> resumption of an async <c>yield*</c> is being awaited (27.6.3.7 AsyncGeneratorUnwrapYieldResumption).</summary>
    internal bool StarUnwrap;
    internal ResumeMode StarMode;
    internal bool RawYield;

    /// <summary>For an entry frame compiled code ran without the interpreter loop (<see cref="FrameState.HandedOver"/>): where the loop goes on.</summary>
    internal Frame? HandoverFrame;

    /// <summary>What resumes this frame after an await, made at its first one.</summary>
    internal AwaitReaction? Resumption;

    internal JsException? HandoverError;

    /// <summary>Estimated bytes of a frame besides its value stack: the fields, a handler list slot and the array header.</summary>
    internal const int FrameBytes = 240;

    internal Frame(FunctionCode code, Realm realm, bool charge = true)
    {
        if (code.Pending is not null)
        {
            Compiler.CompilePending(code);
        }

        // A plain function's activation record is billed when it is created; one reused from the code's free list is not new memory.
        // Generator and async frames are billed for every activation, reused or not (see Obtain).
        int slots = code.NumLocals + code.StackSize + 2;
        if (charge)
        {
            Agent.CurrentOrNull?.Alloc(Bill(code));
        }

        if (!code.Tracked)
        {
            Agent.CurrentOrNull?.Track(code);
        }

        Code = code;
        Realm = realm;
        Stack = new JsValue[slots];
        Base = code.NumLocals;
        Sp = Base;
        Context = this;
    }

    /// <summary>What a new frame of <paramref name="code"/> is billed. The same however the compiler lays out locals: it counts the temporaries and the operand stack only.</summary>
    internal static long Bill(FunctionCode code) => FrameBytes + (16L * (code.NumLocals + code.StackSize + 2 - code.BindingLocals));

    /// <summary>
    /// The context of this frame's <c>this</c> as something that may outlive the call. Arrow functions and eval code made from the
    /// same call share it, so <c>super()</c> in any of them is seen by all.
    /// </summary>
    internal ThisContext DetachContext()
    {
        if (ReferenceEquals(Context, this))
        {
            Context = new ThisContext { Func = Func, This = This, NewTarget = NewTarget };
        }

        return Context;
    }

    internal const int MaxFreePerCode = 64;

    /// <summary>
    /// Returns a finished frame to its code's free list. Only a frame that nothing else references qualifies. A generator or async
    /// frame must also have completed: whoever held it (the generator object, the promise it awaited) has let go by then. A frame
    /// that is only suspended is left alone. Entry, eval, script and module frames are never reused.
    /// </summary>
    internal static void Recycle(Frame f)
    {
        FunctionCode c = f.Code;
        // Eval code runs in its caller's environment, which it does not own, so its frame must never release it.
        if (f.IsEntry || c.Kind is FunctionKind.Eval or FunctionKind.Script or FunctionKind.Module)
        {
            return;
        }

        if (c.IsAsync || c.IsGenerator)
        {
            if (f.State != FrameState.Completed)
            {
                // Suspended, and possibly for good: it must not keep the frames that happened to call it, which are reused.
                f.LeaveCaller();
                return;
            }

            f.SentFrom = default;
            if (c.FreeCount >= MaxFreePerCode)
            {
                return;
            }
        }
        else
        {
            // A plain function's frames are billed by the bank (see Obtain), which frameless calls fill and draw on too.
            if (c.Bank >= MaxFreePerCode)
            {
                return;
            }

            c.Bank++;
        }

        // Release's own first test, made here: a function without scopes of its own runs in its closure's environment, mostly a
        // captured one, and then there is nothing to call for.
        if (f.Env is { Captured: false } env)
        {
            Env.Release(env);
        }

        JsValue.Wipe(f.Stack, c.UsedSlots);
        if (CheckWipes)
        {
            f.RequireWiped();
        }

        if (f.OwnArgs is { } own)
        {
            JsValue.Wipe(own);
        }

        f.Handlers?.Clear();
        f.Func = null;
        f.Caller = null;
        f.Env = null;
        f.This = default;
        f.NewTarget = null;
        f.ArgArr = null;
        f.ArgsObject = null;
        f.ArgsEnv = null;
        f.Owner = null;
        f.Sent = default;
        f.Completion = default;
        f.NativeCaller = null;
        f.NativeCallerThis = default;
        f.CallReceiver = default;
        // Calls nest like a stack, so a frame mostly returns to the slot it was taken from, and a field mostly holds what it
        // is about to be given; testing first saves the collector's write barrier on every call.
        if (!ReferenceEquals(f.Context, f))
        {
            f.Context = f;
        }

        // Most code never has a second activation at once, and a page holds tens of thousands of codes: the array starts at one.
        Frame[] free = c.FreeFrames ??= new Frame[1];
        int n = c.FreeCount;
        if (n == free.Length)
        {
            if (n >= MaxFreePerCode)
            {
                return;
            }

            Array.Resize(ref c.FreeFrames, Math.Min(n * 4, MaxFreePerCode));
            free = c.FreeFrames;
        }

        if (!ReferenceEquals(free[n], f))
        {
            free[n] = f;
        }

        c.FreeCount = n + 1;
    }

    /// <summary>
    /// Set by test runs: every recycled frame is then looked over for a value left above <see cref="FunctionCode.UsedSlots"/>,
    /// which would mean that something writes deeper than the compiler counted.
    /// </summary>
    internal static bool CheckWipes;

    private void RequireWiped()
    {
        foreach (ref readonly JsValue v in Stack.AsSpan())
        {
            if (v.Bits != 0 || v.Ref is not null)
            {
                throw new InvalidOperationException("A recycled frame still holds a value: " + Code.Name + ", " + Code.UsedSlots + " slots used of " + Stack.Length);
            }
        }
    }

    /// <summary>Forgets who called this frame; the next entry sets it again.</summary>
    internal void LeaveCaller()
    {
        Caller = null;
        NativeCaller = null;
        NativeCallerThis = default;
    }

    /// <summary>What <see cref="Recycle"/> would have kept, counted without keeping the frame.</summary>
    internal static void NoteRecycled(Frame f)
    {
        FunctionCode c = f.Code;
        if (c.IsAsync || c.IsGenerator || f.IsEntry || c.Kind is FunctionKind.Eval or FunctionKind.Script or FunctionKind.Module || c.Bank >= MaxFreePerCode)
        {
            return;
        }

        c.Bank++;
    }

    /// <summary>A frame for <paramref name="code"/>: a recycled one when available, else a new one.</summary>
    // One call from where a script function is entered, instead of three.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Frame Obtain(FunctionCode code, Realm realm)
    {
        // A plain function's bill follows the bank, which frameless calls draw on too; whether there is a frame to use again is
        // another matter. A generator or async function has no bank: its frame is billed for every activation, reused or not.
        if (code.Bank > 0)
        {
            code.Bank--;
        }
        else if (code.FreeCount > 0)
        {
            Agent.CurrentOrNull?.Alloc(Bill(code));
        }
        else
        {
            // Perhaps the first call, which compiles the body: only then is it known what a frame costs.
            Profiling.NewFrame(code);
            return new Frame(code, realm);
        }

        return Take(code, realm);
    }

    /// <summary>A frame that has been billed or taken from the bank already.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Frame Take(FunctionCode code, Realm realm)
    {
        if (code.FreeCount > 0)
        {
            Frame f = code.FreeFrames![--code.FreeCount];
            if (code.IsAsync || code.IsGenerator)
            {
                // A suspended call may be dropped, and the pool must not be what keeps it.
                code.FreeFrames[code.FreeCount] = null!;
            }

            if (!ReferenceEquals(f.Realm, realm))
            {
                f.Realm = realm;
            }

            f.Sp = f.Base;
            f.Pc = 0;
            f.State = FrameState.Running;
            f.Mode = ResumeMode.Next;
            f.ModeSpent = false;
            f.IsConstruct = false;
            f.NativeCallerNew = false;
            f.AwaitedInStar = false;
            f.StarUnwrap = false;
            f.RawYield = false;
            f.ArgOff = 0;
            f.ArgCount = 0;
            return f;
        }

        Profiling.NewFrame(code);
        return new Frame(code, realm, charge: false);
    }

    /// <summary>The built-in function that called into this frame (an entry frame), with its receiver, so traces show it between the two script frames.</summary>
    internal NativeFunction? NativeCaller;

    /// <summary>For an arrow function, the receiver of the call (an arrow ignores it, but a trace shows it as V8 does).</summary>
    internal JsValue CallReceiver;

    internal JsValue NativeCallerThis;

    internal bool NativeCallerNew;

    internal static readonly SourceText NativeSource = new(string.Empty, "<anonymous>");

    /// <summary>Describes this activation for a stack trace. A suspended frame (an <c>await</c> in progress) reports the await; <paramref name="async"/> marks it as one stitched behind the running frames.</summary>
    internal StackFrameInfo ToInfo(bool async = false)
    {
        // A frame that is not running has already advanced past the instruction that suspended it.
        int at = State == FrameState.Awaiting || State == FrameState.SuspendedYield ? Pc - 1 : Pc;
        JsValue receiver = Code.Kind == FunctionKind.Arrow ? CallReceiver : Code.Kind == FunctionKind.DerivedConstructor ? Context.This : This;
        StackFrameInfo info = InfoOf(Code, Func, Realm, receiver, at, async, IsConstruct);
        if (Agent.CurrentOrNull?.Trace is null)
        {
            return info;
        }

        Env? visible = VisibleEnv();
        return info with { Locals = Diagnostics.Explain.LocalsOf(this, visible), ScopeEnv = visible, ScopeRealm = Realm, Unbound = Func?.Code.UnboundSelfName is null ? null : Func };
    }

    // What a report shows as in scope. A detached closure does not hold the environments of the function that called it, so they are
    // put back from the caller's frame, over copies of the callee's own that share their slots. Only a report pays for this.
    private Env? VisibleEnv()
    {
        if (!Code.Detached || Func is null || Caller is not { Func: { } maker } caller || Array.IndexOf(caller.Code.Functions, Code) < 0 || !ReferenceEquals(maker.Env, Func.Env))
        {
            return Env;
        }

        var own = new Stack<Env>();
        for (Env? e = Env; e is not null && !ReferenceEquals(e, Func.Env); e = e.Parent)
        {
            own.Push(e);
        }

        Env? visible = caller.Env;
        while (own.TryPop(out Env? e))
        {
            visible = e.Over(visible);
        }

        return visible;
    }

    /// <summary>The same for any activation, with a frame or without.</summary>
    internal static StackFrameInfo InfoOf(FunctionCode code, ScriptFunction? func, Realm realm, JsValue receiver, int at, bool async, bool construct)
    {
        int pc = Math.Clamp(at, 0, Math.Max(0, code.SpanStart.Length - 1));
        var span = code.SpanStart.Length == 0 ? new Span(0, 0) : new Span(code.SpanStart[pc], code.SpanEnd[pc]);
        bool top = code.Kind is FunctionKind.Script or FunctionKind.Module || code.IsBody;
        string? type = null;
        if (!top && !construct && func is not null && !receiver.IsNullish && !receiver.IsTdz && !(receiver.Ref is JsObject g && ReferenceEquals(g, realm.Global)))
        {
            type = TypeNameOf(receiver);
        }

        string name = top ? "" : code.StackName ?? (code.Kind == FunctionKind.Eval ? "eval" : code.Name);
        if (name.Length == 0 && func is not null)
        {
            // Computed keys and symbol-keyed methods get their name when the function is created, not when it is compiled.
            int ns = func.Shape.Lookup("name", out PropFlags nf);
            if (ns >= 0 && (nf & PropFlags.Accessor) == 0 && func.Slots[ns].IsString)
            {
                name = func.Slots[ns].AsString;
            }
        }

        if (name.Length == 0 && code.InferredName is { } inferred)
        {
            name = inferred;
            type = null;
        }

        return new StackFrameInfo(name, code.Source, span, async, construct)
        {
            Origin = realm.Weak,
            Pos = code.Pos.Length > pc ? code.Pos[pc] : -1,
            TypeName = type,
            IsTopLevel = top,
        };
    }

    /// <summary>The file name of code made by <c>eval</c> or <c>new Function</c> from this frame: V8 shows where it was created, as <c>eval at f (file:1:2), &lt;anonymous&gt;</c>.</summary>
    internal string EvalOrigin() => EvalOrigin(ToInfo());

    internal static string EvalOrigin(StackFrameInfo i)
    {
        LinePosition p = i.Position;
        string fn = i.Function.Length == 0 ? "<anonymous>" : i.Function;
        return "eval at " + fn + " (" + i.Source.Name + ":" + p.Line.ToString(System.Globalization.NumberFormatInfo.InvariantInfo) + ":"
            + p.Column.ToString(System.Globalization.NumberFormatInfo.InvariantInfo) + "), <anonymous>";
    }

    /// <summary>The receiver's class name as V8 prints it in <c>at Type.method</c>: the constructor's name, found without running any script.</summary>
    internal static string TypeNameOf(JsValue v)
    {
        if (v.IsString)
        {
            return "String";
        }

        if (v.IsNumber)
        {
            return "Number";
        }

        if (v.IsBoolean)
        {
            return "Boolean";
        }

        if (v.IsSymbol)
        {
            return "Symbol";
        }

        if (v.IsBigInt)
        {
            return "BigInt";
        }

        if (v.Ref is ProxyObject)
        {
            return "Proxy";
        }

        if (v.Ref is ScriptFunction { IsClassConstructor: true } cf)
        {
            return cf.Code.Name;
        }

        if (v.Ref is NativeFunction nf && nf.Slots[1].IsString && nf.IsConstructor)
        {
            return nf.Slots[1].AsString;
        }

        if (v.Ref is JsFunction)
        {
            return "Function";
        }

        if (v.Ref is JsGenerator gen)
        {
            return gen.Code.Name.Length > 0 ? gen.Code.Name : "Generator";
        }

        if (v.Ref is JsAsyncGenerator)
        {
            return "AsyncGenerator";
        }

        int links = 0;
        for (JsObject? q = v.Ref as JsObject; q is not null; q = q.Proto)
        {
            Agent.Link(ref links);
            int s = q.Shape.Lookup("constructor", out PropFlags f);
            if (s >= 0 && (f & PropFlags.Accessor) == 0 && q.Slots[s].Ref is JsFunction c)
            {
                int ns = c.Shape.Lookup("name", out PropFlags nf2);
                if (ns >= 0 && (nf2 & PropFlags.Accessor) == 0 && c.Slots[ns].IsString && c.Slots[ns].AsString.Length > 0)
                {
                    string ctorName = c.Slots[ns].AsString;
                    return ctorName == "Object" ? TagOrObject(v) : ctorName;
                }
            }
        }

        return TagOrObject(v);
    }

    // An ordinary object is "Object" to V8, except the namespace-like built-ins (JSON, Reflect, Math) that carry a tag.
    private static string TagOrObject(JsValue v)
    {
        int links = 0;
        for (JsObject? q = v.Ref as JsObject; q is not null; q = q.Proto)
        {
            Agent.Link(ref links);
            int ts = q.Shape.Lookup(new PropertyKey(WellKnown.ToStringTag), out PropFlags tf);
            if (ts >= 0)
            {
                return (tf & PropFlags.Accessor) == 0 && q.Slots[ts].IsString ? q.Slots[ts].AsString : "Object";
            }
        }

        return "Object";
    }
}

/// <summary><c>f.call(...)</c> where <c>f</c> is a built-in: Function.prototype.call and f.</summary>
internal sealed record CallOfBuiltin(NativeFunction Call, NativeFunction Builtin);

/// <summary>
/// One cell of <see cref="FunctionCode.Guesses"/>: the references compiled code compares with. Which of them a site uses is its
/// <see cref="Jit.GuessKind"/>'s business. Written on the engine's own thread, and emptied when a realm is released: a null reference
/// equals nothing a value can hold.
/// </summary>
internal struct Guess
{
    /// <summary>The shape of the receiver.</summary>
    internal Shape? Shape;

    /// <summary>The prototype a property is on, or a function a call goes to.</summary>
    internal JsObject? Object;

    /// <summary>A built-in a call goes to: with its type, so that the code which calls it does not test for that.</summary>
    internal NativeFunction? Builtin;

    /// <summary>The shape <see cref="Object"/> had.</summary>
    internal Shape? ObjectShape;

    /// <summary>A recorded walk of the prototype chain.</summary>
    internal ChainHit? Walk;

    /// <summary>The slot, for code that reads it here and does not have it as a constant.</summary>
    internal int Slot;

    internal void Forget()
    {
        Shape = ObjectShape = null;
        Object = null;
        Builtin = null;
        Walk = null;
    }
}

/// <summary>Host data attached to a function or class node of a built tree, and for a class the data of its members.</summary>
internal sealed class HostInfo
{
    internal object? Data;
    internal ClassMemberInfo[]? Members;
}
