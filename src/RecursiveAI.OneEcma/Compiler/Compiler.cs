using RecursiveAI.OneEcma.Runtime;
using RecursiveAI.OneEcma.Syntax;
using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma;

/// <summary>A compile-time mirror of one runtime environment (or of a scope that needs none).</summary>
internal sealed class CScope
{
    internal CScope? Parent;
    /// <summary>
    /// True for a scope that holds <c>var</c> declarations. The chain of these scopes lives as long as a function inside has not been
    /// compiled, so it holds nothing of the syntax tree: a tree node here would keep every function of the script.
    /// </summary>
    internal bool IsVarScope;
    internal ScopeInfo? Info;
    internal Dictionary<string, int>? Slots;
    internal bool IsWith;

    /// <summary>Names can appear at run time (sloppy direct eval declares vars here).</summary>
    internal bool DynamicNames;
    internal bool IsFunctionTop;
    internal bool IsStrict;
    internal ScopeKind Kind;

    /// <summary>
    /// True for a scope whose bindings live in the frame (fast mode): nothing can capture them, so there is no environment to push or pop.
    /// </summary>
    internal bool Elided;

    internal Dictionary<string, FrameVar>? Locals;

    /// <summary>Where the Nop that becomes <see cref="Op.InitLocalTdz"/> sits, when some binding is read or written before its initialization.</summary>
    internal int TdzPc = -1;
    internal int TdzFirst;
    internal int TdzCount;
    internal object? Fn;
}

/// <summary>A named binding kept in a frame slot.</summary>
internal sealed class FrameVar
{
    internal int Index;
    internal byte Kind;
    internal CScope Owner = null!;

    /// <summary>
    /// Set once code that initializes the binding has been compiled. Straight-line compile order is execution order inside one entry of
    /// the scope, so a later reference cannot see the binding uninitialized and needs no check (ECMA-262 9.1.1.1.1 GetBindingValue).
    /// </summary>
    internal bool Initialized;

    /// <summary>A switch's case clauses can be entered past a declaration, so every access stays checked.</summary>
    internal bool AlwaysChecked;
    internal bool HasTdz;
}

internal enum RefKind
{
    Local,
    Global,
    Dynamic,
}

internal struct Ref
{
    internal RefKind Kind;
    internal int Hops;
    internal int Slot;
    internal byte BindingKind;
    internal string Name;

    /// <summary>For a local binding kept in the frame: the variable (<see cref="Slot"/> is its frame index and <see cref="Hops"/> is unused).</summary>
    internal FrameVar? Var;
}

internal sealed class JumpLabel
{
    internal int Pc = -1;

    // The jumps that wait for Pc. Most labels have one, which needs no list.
    private int _first = -1;
    private List<int>? _more;

    internal bool HasFixups => _first >= 0;

    internal void AddFixup(int at)
    {
        if (_first < 0)
        {
            _first = at;
        }
        else
        {
            (_more ??= []).Add(at);
        }
    }

    /// <summary>Points every waiting jump at <see cref="Pc"/>.</summary>
    internal void Patch(EmitBuffer<Instr> ops)
    {
        if (_first < 0)
        {
            return;
        }

        Point(ops, _first);
        if (_more is not null)
        {
            foreach (int at in _more)
            {
                Point(ops, at);
            }
        }

        _first = -1;
        _more = null;
    }

    private void Point(EmitBuffer<Instr> ops, int at)
    {
        Instr i = ops[at];
        i.A = Pc;
        ops[at] = i;
    }
}

/// <summary>An entry of the compile-time control stack: what a jump out of the current position must undo first.</summary>
internal sealed class Control
{
    internal enum K
    {
        Loop,
        Block,
        Scope,
        Try,
        Finally,
        IterLoop,
        ForIn,
        Switch,
        With,
        IterRest,
    }

    internal K Kind;
    internal List<string>? Labels;
    internal JumpLabel? Break;
    internal JumpLabel? Continue;
    internal BlockStatement? Finalizer;

    /// <summary>For a try with a finally block: the scope the try statement is in, which is the scope the finally block is written in.</summary>
    internal CScope? FinalizerScope;
    internal bool Async;
    internal int StackItems;

    /// <summary>
    /// Compile-time stack depth where the entry was made, its own iterator record or for-in state included: what a jump to it
    /// finds on the stack. A return runs finally blocks with its loops' records still there, so a jump out of one pops down to this.
    /// </summary>
    internal int Depth;

    /// <summary>Compile-time stack depth right after the iterator record of a for-of loop was pushed.</summary>
    internal int RecordDepth;
    internal int DoneTemp = -1;

    /// <summary>For a scope entry whose bindings live in the frame: there is no environment to pop.</summary>
    internal bool NoEnv;

    /// <summary>For a using region: the cleanup that disposes the scope's resources on every way out.</summary>
    internal DisposeRegion? Dispose;
}

/// <summary>The code span of one scope that owns <c>using</c> declarations: its record local and the handler that disposes on a throw.</summary>
internal sealed class DisposeRegion
{
    internal int Temp;
    internal bool Async;
    internal JumpLabel Handler = new();
    internal JumpLabel End = new();
    internal Control? Ctl;
    internal int BaseDepth;
}

/// <summary>Compiles the syntax tree to bytecode (ECMA-262 semantics are cited where the code encodes a rule that is not obvious).</summary>
internal sealed partial class Compiler
{
    private readonly SourceText _source;
    private FnState _f = null!;
    private CScope? _scope;
    private readonly bool _evalUnit;

    /// <summary>Fast mode: bindings nothing can capture live in the frame instead of an environment (docs/executor.md, "Two tiers").</summary>
    private readonly bool _fast;

    /// <summary>ECMA-262 15.10: calls in tail position reuse the frame when the host asked for that.</summary>
    private readonly bool _tailCalls;

    private Compiler(SourceText source, bool evalUnit)
        : this(source, evalUnit, Agent.CurrentOrNull is { FastMode: true }, Agent.CurrentOrNull is { ProperTailCalls: true })
    {
    }

    private Compiler(SourceText source, bool evalUnit, bool fast, bool tailCalls)
    {
        _source = source;
        _evalUnit = evalUnit;
        _fast = fast;
        _tailCalls = tailCalls;
    }

    /// <summary>
    /// The <see cref="AppContext"/> switch that turns every form off (<see cref="Forms"/>), for telling whether a difference in behaviour
    /// comes from one.
    /// </summary>
    internal const string PlainInstructionsSwitch = "RecursiveAI.OneEcma.PlainInstructions";

    /// <summary>
    /// Whether fast mode writes forms: instructions that do the work of a short sequence in one step, whether in <see cref="Instr.Op"/>
    /// (<c>Fuse</c>) or in <see cref="Instr.Fast"/> (<c>Mark</c>). Without them the interpreter, a traced replay and compiled
    /// code all get plain instructions, and nothing else changes; every new form is written by one of the two, so this covers it.
    /// Holds for the whole process: set it before any engine is made, as code that is already compiled keeps what it has.
    /// </summary>
    internal static bool Forms = !(AppContext.TryGetSwitch(PlainInstructionsSwitch, out bool plain) && plain);

    /// <summary>The product is a template of <see cref="SharedCode"/>: it belongs to no engine.</summary>
    private bool _template;

    /// <summary>The kind of the nearest function that is not an arrow, which decides what a direct eval may refer to.</summary>
    private static FunctionKind EffectiveKind(FnState? f) => f is null ? FunctionKind.Script : f.Kind == FunctionKind.Arrow ? f.EnclosingKind : f.Kind;

    /// <summary>Per-function emission state.</summary>
    private sealed class FnState
    {
        internal FnState(Stack<FnState> pool)
        {
            // Nested functions are compiled while the outer one is still open, so a small stack of finished states is reused:
            // the containers are allocated for the deepest nesting once, and the next compile on the thread starts with them.
            if (pool.TryPop(out FnState? spare))
            {
                Ops = spare.Ops;
                Spans = spare.Spans;
                ValSpans = spare.ValSpans;
                Consts = spare.Consts;
                ConstIndex = spare.ConstIndex;
                NumberIndex = spare.NumberIndex;
                StringIndex = spare.StringIndex;
                Names = spare.Names;
                NameIndex = spare.NameIndex;
                LazyText = spare.LazyText;
                Funcs = spare.Funcs;
                Scopes = spare.Scopes;
                Tables = spare.Tables;
                FreeTemps = spare.FreeTemps;
                Controls = spare.Controls;
                Disposes = spare.Disposes;
            }
            else
            {
                Ops = new();
                Spans = new();
                ValSpans = [];
                Consts = [];
                Names = [];
                Funcs = [];
                Scopes = [];
                Tables = [];
                Controls = [];
                Disposes = [];
            }
        }

        /// <summary>Empties the containers so the state can be handed to the next function; nothing here is referenced by the finished code.</summary>
        internal void Recycle(Stack<FnState> pool)
        {
            // Buffers that grew for a huge function, or a deep nesting, are dropped rather than kept for the life of the thread.
            // Cleared first: it gives back what it borrowed.
            Ops.Clear();
            Spans.Clear();
            if (pool.Count >= 8 || Consts.Capacity > 1 << 11 || Names.Capacity > 1 << 11 || ConstIndex?.Count > 1 << 11 || NumberIndex?.Count > 1 << 11 || StringIndex?.Count > 1 << 11)
            {
                return;
            }

            ValSpans.Clear();
            Consts.Clear();
            ConstIndex?.Clear();
            NumberIndex?.Clear();
            StringIndex?.Clear();
            Names.Clear();
            NameIndex?.Clear();
            LazyText?.Clear();
            Funcs.Clear();
            Scopes.Clear();
            Tables.Clear();
            FreeTemps?.Clear();
            Controls.Clear();
            Disposes.Clear();
            // This state is finished; only its containers are read again, by the constructor of the next one.
            pool.Push(this);
        }

        /// <summary>The scopes around the function being compiled, without any of its own.</summary>
        internal CScope? OuterScope;

        internal EmitBuffer<Instr> Ops;

        /// <summary>Source span and report position of each instruction, in step with <see cref="Ops"/>.</summary>
        internal EmitBuffer<SpanRec> Spans;
        internal int CurP = -1;
        internal int ValS = -1;
        internal int ValE;
        internal List<ValueSpan> ValSpans;
        internal int StmtStart = -1;
        internal List<JsValue> Consts;
        internal Dictionary<object, int>? ConstIndex;
        internal Dictionary<long, int>? NumberIndex;
        internal Dictionary<string, int>? StringIndex;
        internal List<string> Names;
        internal Dictionary<string, int>? NameIndex;

        /// <summary>Triples (name index, source start, source end) of the callee texts that are cut from the source on demand; see <see cref="FunctionCode.NameAt"/>.</summary>
        internal List<int>? LazyText;
        internal List<FunctionCode> Funcs;
        internal List<ScopeInfo> Scopes;
        internal List<object> Tables;
        internal int CacheCount;
        internal bool HasLiterals;
        internal int NumLocals;
        internal int BindingLocals;

        /// <summary>The function makes its arguments object on demand (see <see cref="Op.LazyArguments"/>).</summary>
        internal bool LazyArguments;
        internal Stack<int>? FreeTemps;
        internal int Depth;
        internal int MaxDepth;
        internal List<Control> Controls;
        internal FunctionKind Kind;
        internal bool Strict;
        internal bool IsAsync;
        internal bool IsGenerator;
        internal FunctionKind EnclosingKind = FunctionKind.Script;
        internal int CompletionTemp = -1;
        internal int CurS;
        internal int CurE;
        internal bool HasAwait;
        internal CScope? FunctionTopScope;
        internal bool InClassFieldInit;

        /// <summary>The innermost scope with <c>using</c> declarations being compiled.</summary>
        internal List<DisposeRegion> Disposes;
    }

    private readonly struct SpanRec(int start, int end, int pos)
    {
        internal readonly int Start = start;
        internal readonly int End = end;
        internal readonly int Pos = pos;
    }

    // Compiling never runs script, so one pool per thread is shared by every compile on it.
    [ThreadStatic]
    private static Stack<FnState>? s_fnPool;

    private readonly Stack<FnState> _fnPool = s_fnPool ??= new();

    // ---- entry points ------------------------------------------------------------------------

    /// <summary>Compiles a script (ECMA-262 16.1.7 GlobalDeclarationInstantiation is performed by the DeclareGlobals instruction).</summary>
    internal static FunctionCode CompileScript(Syntax.Program program, SourceText source, bool dynamicFunction = false)
        => WithStack(() => new Compiler(source, false) { _unboundFunctionName = dynamicFunction }.RunScript(program));

    /// <summary>The script of a parse, from the code its engines share when it is a prepared source's.</summary>
    internal static FunctionCode CompileScript(Syntax.ParseResult parsed) => parsed.Shared is { } shared
        ? shared.Instantiate(parsed, static (parsed, template) => WithStack(() => new Compiler(parsed.Source, false) { _template = template }.RunScript(parsed.Program)))
        : CompileScript(parsed.Program, parsed.Source);

    /// <summary>The module of a parse, from the code its engines share when it is a prepared source's.</summary>
    internal static FunctionCode CompileModule(Syntax.ParseResult parsed, string moduleId) => parsed.Shared is { } shared
        // A prepared module is linked only under the name it was prepared with, so the template's name is every engine's.
        ? shared.Instantiate(parsed, static (parsed, template) => WithStack(() => new Compiler(parsed.Source, false) { _template = template }.RunModule(parsed.Program, parsed.Source.Name)))
        : CompileModule(parsed.Program, parsed.Source, moduleId);

    /// <summary>
    /// Compiles the result of parsing with <see cref="Syntax.ParseGoal.AsyncFunctionBody"/> as a script whose value is the async function
    /// that runs the body; the caller calls it.
    /// </summary>
    internal static FunctionCode CompileAsyncBody(Syntax.ParseResult parsed)
    {
        Syntax.FunctionNode fn = parsed.AsyncBody ?? throw new InvalidOperationException("The parse result is not an async function body.");
        Syntax.Program p = parsed.Program;
        var wrapper = new Syntax.Program(p.Start, p.End, [new Syntax.ExpressionStatement(fn.Start, fn.End, fn, null)], false, false, p.Scope);
        return WithStack(() => new Compiler(parsed.Source, false).RunScript(wrapper));
    }

    /// <summary>Compiles the result of parsing with <see cref="Syntax.ParseGoal.AsyncFunctionBody"/> as an async script cell: the script returns the async body, whose top-level declarations are global.</summary>
    internal static FunctionCode CompileCell(Syntax.ParseResult parsed)
    {
        Syntax.FunctionNode fn = parsed.AsyncBody ?? throw new InvalidOperationException("The parse result is not an async function body.");
        return WithStack(() => new Compiler(parsed.Source, false).RunCell(parsed.Program, fn));
    }

    /// <summary>Compiles eval code; <paramref name="direct"/> is true for a direct eval call.</summary>
    internal static FunctionCode CompileEval(Syntax.Program program, SourceText source, bool direct)
        => WithStack(() => new Compiler(source, true).RunEval(program, direct));

    internal static FunctionCode CompileModule(Syntax.Program program, SourceText source, string moduleId)
        => WithStack(() => new Compiler(source, false).RunModule(program, moduleId));

    /// <summary>Compiles here, or from the start on a large stack when this one is too nearly full for the tree.</summary>
    private static T WithStack<T>(Func<T> compile)
    {
        try
        {
            return compile();
        }
        catch (DeepStack.Needed)
        {
            return DeepStack.Run(compile);
        }
    }

    // ---- emission helpers --------------------------------------------------------------------

    private int Emit(Op op, int a = 0, int b = 0)
    {
        FnState f = _f;
        f.Ops.Add(new Instr { Op = op, A = a, B = b });
        f.Spans.Add(new SpanRec(f.CurS, f.CurE, f.CurP >= 0 ? f.CurP : f.CurS));
        if (f.ValS >= 0 && op is Op.InitSlot or Op.StoreSlot or Op.StoreSlotChecked or Op.InitGlobalLexical or Op.StoreGlobal or Op.DefineField or Op.SetProp or Op.SetElem)
        {
            // Where the stored value was written, so a traced replay can say where a binding or property got its value.
            f.ValSpans.Add(new ValueSpan(f.Ops.Count - 1, f.ValS, f.ValE));
        }
        AdjustDepth(op, a, b);
        return f.Ops.Count - 1;
    }

    private void AdjustDepth(Op op, int a, int b)
    {
        int d = Effect(op, a, b);
        _f.Depth += d;
        if (_f.Depth > _f.MaxDepth)
        {
            _f.MaxDepth = _f.Depth;
        }

        if (_f.Depth < 0)
        {
            _f.Depth = 0;
        }
    }

    internal static int Effect(Op op, int a, int b)
    {
        switch (op)
        {
            case Op.PushUndef: case Op.PushNull: case Op.PushTrue: case Op.PushFalse: case Op.PushInt: case Op.PushConst:
            case Op.Dup: case Op.DupUnder: case Op.LoadLocal: case Op.LoadLocalChecked: case Op.LoadSlot: case Op.LoadSlotChecked: case Op.LoadImport:
            case Op.LoadGlobal: case Op.TypeofGlobal: case Op.LoadDyn: case Op.TypeofDyn: case Op.DeleteDyn:
            case Op.LoadThis: case Op.LoadThisChecked: case Op.LoadNewTarget: case Op.LoadFunction: case Op.LoadArg:
            case Op.NewObject: case Op.NewArray: case Op.NewArrayLit: case Op.NewRegExp: case Op.TemplateObject: case Op.MakeClosure: case Op.ImportMeta:
            case Op.CreateArguments: case Op.LazyArguments: case Op.CollectRest: case Op.GetMethod:
            case Op.GetIterator: case Op.GetIteratorLit: case Op.GetAsyncIterator: case Op.IterNext: case Op.IterStep: case Op.IterRest: case Op.ForInNext:
            case Op.NewPrivateName: case Op.AsyncIterNextStart: case Op.AsyncIterCloseStart: case Op.GetSuper: case Op.ResolveDynRef: case Op.GlobalUnbound:
                return 1;
            case Op.Dup2: case Op.LoadDynCall:
                return 2;
            case Op.Pop: case Op.StoreLocal: case Op.StoreLocalChecked: case Op.StoreSlot: case Op.StoreSlotChecked: case Op.InitSlot: case Op.StoreGlobal:
            case Op.InitGlobalLexical: case Op.DefineGlobalFunction: case Op.StoreDyn: case Op.StoreVarDyn: case Op.InitDyn: case Op.PushWith:
            case Op.JmpIfFalse: case Op.JmpIfTrue: case Op.Throw: case Op.Rethrow: case Op.Return: case Op.ThrowIfNotObject:
            case Op.ArrayPush: case Op.ArraySpread: case Op.SetProtoLiteral: case Op.CopyDataProps: case Op.DefineField:
            case Op.Add: case Op.Sub: case Op.Mul: case Op.Div: case Op.Mod: case Op.Exp: case Op.BitAnd: case Op.BitOr: case Op.BitXor:
            case Op.Shl: case Op.Shr: case Op.UShr: case Op.Eq: case Op.Ne: case Op.StrictEq: case Op.StrictNe: case Op.Lt: case Op.Le: case Op.Gt: case Op.Ge:
            case Op.In: case Op.InstanceOf: case Op.GetElem: case Op.ArgsElem: case Op.DeleteElem: case Op.TemplateConcat: case Op.SetProp: case Op.PrivateGet: case Op.PrivateIn:
            case Op.SetSuperElem: case Op.SetSuperElemStrict: case Op.JmpIfFalseKeep: case Op.JmpIfTrueKeep: case Op.JmpIfNotNullishKeep: case Op.JmpIfNotUndefKeep:
            case Op.NewSpread: case Op.ObjectRest:
                return -1;
            case Op.RunStaticBlock: case Op.SetElem: case Op.DefineFieldComputed: case Op.CallSpread: case Op.CallEvalSpread: case Op.PrivateSet: case Op.JmpIfStrictEq:
                return -2;
            case Op.DefineClassField: case Op.AddPrivateMethod:
                return -3;
            case Op.DefineMethodOp: return a < 0 ? -2 : -1;
            case Op.Call: case Op.TailCall: case Op.TailCallEval: case Op.CallEval: return -(a + 1);
            case Op.New: return -a;
            case Op.SuperCall: return a < 0 ? 1 : 1 - a;
            case Op.SuperConstructor: return 1;
            case Op.SetPropStrict: return -1;
            case Op.SetElemStrict: return -2;
            case Op.SuperCallOn: return -a;
            case Op.SuperCallSpreadOn: return -1;
            case Op.NewClass: return (b & 1) != 0 ? 1 : 2;
            case Op.YieldStar: return -2;
            case Op.DisposeNew: case Op.DisposeStep: return 1;
            case Op.DisposeSetErr: case Op.DisposeCatch: return -1;
            case Op.PutDynRef: return (b & 2) != 0 ? -1 : -2;
            case Op.ImportCallOp: return a == 1 ? -1 : 0;
            default: return 0;
        }
    }

    private static JumpLabel NewLabel() => new();

    private void Mark(JumpLabel l)
    {
        l.Pc = _f.Ops.Count;
        l.Patch(_f.Ops);
    }

    private void Jump(Op op, JumpLabel l, int b = 0)
    {
        if (l.Pc >= 0)
        {
            Emit(op, l.Pc, b);
            return;
        }

        int at = Emit(op, 0, b);
        l.AddFixup(at);
    }

    private int AddConst(JsValue v)
    {
        // Numbers are keyed by their bits (so 0 and -0 stay apart) and strings by themselves, in dictionaries of their own, so a constant
        // costs no boxed key or concatenated string.
        int idx;
        if (v.IsNumber)
        {
            long bits = BitConverter.DoubleToInt64Bits(v.Num);
            if (_f.NumberIndex is not null && _f.NumberIndex.TryGetValue(bits, out idx))
            {
                return idx;
            }

            _f.Consts.Add(v);
            idx = _f.Consts.Count - 1;
            (_f.NumberIndex ??= new())[bits] = idx;
            return idx;
        }

        if (v.Ref is string s)
        {
            if (_f.StringIndex is not null && _f.StringIndex.TryGetValue(s, out idx))
            {
                return idx;
            }

            _f.Consts.Add(v);
            idx = _f.Consts.Count - 1;
            (_f.StringIndex ??= new(StringComparer.Ordinal))[s] = idx;
            return idx;
        }

        object key = v.IsBigInt ? v.Ref! : new object();
        if (_f.ConstIndex is not null && _f.ConstIndex.TryGetValue(key, out idx))
        {
            return idx;
        }

        _f.Consts.Add(v);
        idx = _f.Consts.Count - 1;
        (_f.ConstIndex ??= new())[key] = idx;
        return idx;
    }

    private int NameConst(string name)
    {
        if (_f.NameIndex is not null && _f.NameIndex.TryGetValue(name, out int i))
        {
            return i;
        }

        _f.Names.Add(name);
        (_f.NameIndex ??= new(StringComparer.Ordinal))[name] = _f.Names.Count - 1;
        return _f.Names.Count - 1;
    }

    private int NewCache() => _f.CacheCount++;

    private int AddTable(object o)
    {
        _f.Tables.Add(o);
        return _f.Tables.Count - 1;
    }

    private int NewTemp()
    {
        if (_f.FreeTemps is { Count: > 0 })
        {
            return _f.FreeTemps!.Pop();
        }

        return _f.NumLocals++;
    }

    private void FreeTemp(int t) => (_f.FreeTemps ??= new()).Push(t);

    private void SetSpan(Node n)
    {
        _f.CurS = n.Start;
        _f.CurE = n.End;
        _f.CurP = -1;
    }

    private void SetSpan(int s, int e)
    {
        _f.CurS = s;
        _f.CurE = e;
        _f.CurP = -1;
    }

    /// <summary>
    /// The offset of the operator that follows an operand ending at <paramref name="from"/>: stack traces point at the operator of a
    /// binary operation or an assignment, not at its first operand.
    /// </summary>
    private int OperatorPos(int from)
    {
        string t = _source.Text;
        int i = from;
        while (i < t.Length)
        {
            char c = t[i];
            if (c is ' ' or '\t' or '\r' or '\n' or ')' or '\u00A0' or '\u2028' or '\u2029')
            {
                i++;
            }
            else if (c == '/' && i + 1 < t.Length && t[i + 1] == '/')
            {
                while (i < t.Length && t[i] is not ('\n' or '\r'))
                {
                    i++;
                }
            }
            else if (c == '/' && i + 1 < t.Length && t[i + 1] == '*')
            {
                int end = t.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? t.Length : end + 2;
            }
            else
            {
                return i;
            }
        }

        return from;
    }

    private void PushNumber(double d)
    {
        if (d == Math.Floor(d) && Math.Abs(d) < 1_000_000_000 && !(d == 0 && double.IsNegative(d)))
        {
            Emit(Op.PushInt, (int)d);
        }
        else
        {
            Emit(Op.PushConst, AddConst(JsValue.FromNumber(d)));
        }
    }

    private void PushString(string s) => Emit(Op.PushConst, AddConst(JsValue.FromString(s)));

    // ---- scopes -------------------------------------------------------------------------------

    private static byte KindOf(Binding b, ScopeKind scopeKind) => b.Kind switch
    {
        BindingKind.Let => ScopeInfo.KLet,
        BindingKind.Class => scopeKind == ScopeKind.Class ? ScopeInfo.KConst : ScopeInfo.KLet,
        BindingKind.Const => ScopeInfo.KConst,
        BindingKind.Import => ScopeInfo.KImport,
        _ => ScopeInfo.KVar,
    };

    [ThreadStatic]
    private static List<string>? _scopeNames;

    [ThreadStatic]
    private static List<byte>? _scopeKinds;

    [ThreadStatic]
    private static List<bool>? _scopeTdz;

    /// <summary>Builds the runtime layout for an AST scope; returns null when the scope needs no environment.</summary>
    private CScope? EnterScope(Scope? ast, bool functionTop = false, IEnumerable<string>? extraNames = null, bool forceMaterialize = false, bool paramsTdz = false, Predicate<Binding>? filter = null, bool canElide = false)
    {
        if (ast is null && extraNames is null && !forceMaterialize)
        {
            return null;
        }

        // Copied from and never kept, and nothing below compiles another function, so one set per thread serves every scope.
        List<string> names = _scopeNames ??= [];
        List<byte> kinds = _scopeKinds ??= [];
        List<bool> tdz = _scopeTdz ??= [];
        names.Clear();
        kinds.Clear();
        tdz.Clear();

        // A bundle's wrapper function can declare thousands of names, too many to look for one by one.
        HashSet<string>? many = ast?.Bindings.Count > 16 ? new(ast.Bindings.Count, StringComparer.Ordinal) : null;
        if (ast is not null)
        {
            foreach (Binding b in ast.Bindings.Iter())
            {
                if (filter is not null && !filter(b))
                {
                    continue;
                }

                if (many is null ? names.Contains(b.Name) : !many.Add(b.Name))
                {
                    continue;
                }

                names.Add(b.Name);
                byte k = KindOf(b, ast.Kind);
                if (b.Kind is BindingKind.Parameter or BindingKind.CatchParameter && paramsTdz)
                {
                    // Parameters, and the names of a catch pattern (14.15.2), are in their temporal dead zone until initialized, so
                    // default-value code reads them checked (10.2.11 step 21).
                    k = ScopeInfo.KLet;
                }

                kinds.Add(k);
                tdz.Add(k is ScopeInfo.KLet or ScopeInfo.KConst || (b.Kind == BindingKind.Parameter && paramsTdz));
            }
        }

        if (extraNames is not null)
        {
            foreach (string n in extraNames)
            {
                if (many is null ? !names.Contains(n) : many.Add(n))
                {
                    names.Add(n);
                    bool hiddenDefault = n == "*default*"; // the binding of `export default <expression>` starts uninitialized
                    kinds.Add(n.StartsWith('#') ? ScopeInfo.KConst : hiddenDefault ? ScopeInfo.KLet : ScopeInfo.KVar);
                    tdz.Add(hiddenDefault);
                }
            }
        }

        bool dynamic = ast is not null && ast.ContainsDirectEval && !ast.IsStrict && ast.IsVarScope;
        if (names.Count == 0 && !forceMaterialize && !(dynamic && functionTop))
        {
            // No bindings: nothing to materialize, but the compile-time chain still needs to know about
            // `with`-free transparent scopes only through their parent.
            return null;
        }

        // The scopes of eval code itself keep their environments: an eval can declare names at run time. A function written inside eval
        // code is as closed as any other, so its bindings can live in its frame.
        if (_fast && canElide && ast is not null && !forceMaterialize && _f.Kind != FunctionKind.Eval && !dynamic && CanKeepInFrame(ast, extraNames))
        {
            return EnterElidedScope(ast, names, kinds, tdz, functionTop);
        }

        var info = new ScopeInfo
        {
            Names = [.. names],
            Kinds = [.. kinds],
            IsFunctionVarScope = ast is not null && ast.IsVarScope,
            IsStrict = ast?.IsStrict ?? false,
            ChargeAtCreate = ChargeScopesAtCreate,
            IsCatchPatternScope = paramsTdz && ast?.Kind == ScopeKind.Catch,
        };
        info.Template = new JsValue[names.Count];
        for (int i = 0; i < names.Count; i++)
        {
            if (tdz[i])
            {
                info.Template[i] = JsValue.Tdz;
            }
        }

        var cs = new CScope
        {
            Parent = _scope, IsVarScope = ast?.IsVarScope ?? false, Info = info, Slots = new Dictionary<string, int>(names.Count, StringComparer.Ordinal),
            IsFunctionTop = functionTop, DynamicNames = dynamic, IsStrict = ast?.IsStrict ?? false, Kind = ast?.Kind ?? ScopeKind.Block,
        };
        for (int i = 0; i < names.Count; i++)
        {
            cs.Slots[names[i]] = i;
        }

        _f.Scopes.Add(info);
        _scope = cs;
        Emit(Op.PushScope, _f.Scopes.Count - 1);
        return cs;
    }

    /// <summary>
    /// True when the environments of the function being compiled are billed as they are made (see <see cref="ScopeInfo.ChargeAtCreate"/>).
    /// </summary>
    private bool ChargeScopesAtCreate => _f.IsAsync || _f.IsGenerator || _f.Kind == FunctionKind.Module;

    /// <summary>
    /// Whether the bindings of <paramref name="ast"/> can live in the frame: no closure, class or direct eval inside can reach them, no
    /// <c>with</c> statement makes names dynamic, and nothing keeps the scope's environment (a mapped arguments object would).
    /// </summary>
    private static bool CanKeepInFrame(Scope ast, IEnumerable<string>? extraNames)
    {
        if (ast.Kind is ScopeKind.Class or ScopeKind.Global or ScopeKind.Module or ScopeKind.Eval || ast.ContainsWith || ScopeHasClosures(ast))
        {
            return false;
        }

        if (extraNames is not null)
        {
            foreach (string n in extraNames)
            {
                if (n != "arguments")
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>
    /// A scope whose bindings are frame slots. Nothing can hold such a scope's environment, so an environment would be recycled at once and
    /// cost nothing; only a scope billed when it is made (generators and async functions) leaves a trace, which <see cref="Op.ChargeEnv"/> keeps.
    /// </summary>
    private CScope EnterElidedScope(Scope ast, List<string> names, List<byte> kinds, List<bool> tdz, bool functionTop)
    {
        var cs = new CScope
        {
            Parent = _scope, IsVarScope = ast.IsVarScope, Elided = true, Fn = _f, IsFunctionTop = functionTop, IsStrict = ast.IsStrict, Kind = ast.Kind,
            Locals = new Dictionary<string, FrameVar>(names.Count, StringComparer.Ordinal),
        };
        int tdzCount = 0;
        foreach (bool t in tdz)
        {
            if (t)
            {
                tdzCount++;
            }
        }

        // The bindings that start in their temporal dead zone are contiguous, so one instruction resets them all.
        cs.TdzFirst = _f.NumLocals;
        cs.TdzCount = tdzCount;
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < names.Count; i++)
            {
                if (tdz[i] == (pass == 0))
                {
                    cs.Locals[names[i]] = new FrameVar { Index = _f.NumLocals++, Kind = kinds[i], Owner = cs, HasTdz = tdz[i], AlwaysChecked = ast.Kind == ScopeKind.Switch };
                    _f.BindingLocals++;
                }
            }
        }

        _scope = cs;
        if (ChargeScopesAtCreate)
        {
            Emit(Op.ChargeEnv, EnvBill(names.Count));
        }

        if (tdzCount > 0)
        {
            // Becomes InitLocalTdz when some access can run before the declaration; stays a Nop otherwise.
            cs.TdzPc = Emit(Op.Nop);
        }

        return cs;
    }

    private static int EnvBill(int slots) => Env.EnvBytes + (16 * slots);

    /// <summary>Notes that the binding may be read or written before it is initialized, so the scope entry must set its dead-zone marker.</summary>
    private void NeedTdz(FrameVar v)
    {
        CScope cs = v.Owner;
        if (cs.TdzPc >= 0 && _f.Ops[cs.TdzPc].Op == Op.Nop)
        {
            _f.Ops[cs.TdzPc] = new Instr { Op = Op.InitLocalTdz, A = cs.TdzFirst, B = cs.TdzCount };
        }
    }

    private void LeaveScope(CScope? cs)
    {
        if (cs is null)
        {
            return;
        }

        _scope = cs.Parent;
        if (!cs.Elided)
        {
            Emit(Op.PopScope);
        }
    }

    private Ref Resolve(string name, CScope? start = null, CScope? skipUntil = null)
    {
        bool crossedDynamic = false;
        bool skipping = skipUntil is not null;
        int hops = 0;
        for (CScope? cs = start ?? _scope; cs is not null; cs = cs.Parent)
        {
            if (skipping && ReferenceEquals(cs, skipUntil))
            {
                skipping = false;
            }

            if (cs.IsWith)
            {
                if (!skipping)
                {
                    crossedDynamic = true;
                }

                hops++;
                continue;
            }

            if (cs.Elided)
            {
                if (!skipping && cs.Locals!.TryGetValue(name, out FrameVar? fv))
                {
                    // A scope is only kept in the frame when no inner function exists, so no function boundary lies between here and it.
                    if (!ReferenceEquals(cs.Fn, _f) || crossedDynamic)
                    {
                        throw new InvalidOperationException("a frame binding was reached from another function");
                    }

                    return new Ref { Kind = RefKind.Local, Slot = fv.Index, BindingKind = fv.Kind, Name = name, Var = fv };
                }

                continue;
            }

            if (cs.Info is not null)
            {
                if (!skipping && cs.Slots!.TryGetValue(name, out int slot))
                {
                    if (crossedDynamic)
                    {
                        return new Ref { Kind = RefKind.Dynamic, Name = name };
                    }

                    return new Ref { Kind = RefKind.Local, Hops = hops, Slot = slot, BindingKind = cs.Info.Kinds[slot], Name = name };
                }

                hops++;
            }

            if (cs.DynamicNames && !skipping)
            {
                crossedDynamic = true;
            }
        }

        if (_evalUnit || crossedDynamic || _unknownParent)
        {
            return new Ref { Kind = RefKind.Dynamic, Name = name };
        }

        return new Ref { Kind = RefKind.Global, Name = name };
    }

    private bool _unknownParent;

    /// <summary>
    /// Fast mode: replaces the first instruction of a short sequence by one that runs the whole sequence in a single step when its
    /// operands are numbers (and otherwise does what the replaced instruction did). Nothing is removed or moved: the instructions after
    /// the first keep their places and remain jump targets, so behaviour, positions and handlers are those of the unfused code.
    /// </summary>
    private static Instr[] Fuse(Instr[] ops, List<string> names)
    {
        for (int i = 0; i + 1 < ops.Length; i++)
        {
            if (ops[i].Op == Op.GetProp && names[ops[i].A] == "length")
            {
                ops[i].Op = Op.FGetLength;
                continue;
            }

            if (ops[i + 1].Op == Op.JmpIfFalse)
            {
                Op fused = ops[i].Op switch
                {
                    Op.Lt => Op.FLtJf,
                    Op.Le => Op.FLeJf,
                    Op.Gt => Op.FGtJf,
                    Op.Ge => Op.FGeJf,
                    Op.StrictEq => Op.FStrictEqJf,
                    Op.StrictNe => Op.FStrictNeJf,
                    _ => Op.Nop,
                };
                if (fused != Op.Nop)
                {
                    ops[i].Op = fused;
                    continue;
                }
            }

            if (ops[i].Op == Op.Dup && i + 2 < ops.Length && ops[i + 1].Op == Op.StoreLocal && ops[i + 2].Op == Op.StoreLocal)
            {
                // Completion tracking: the value is stored to the variable and to the completion slot.
                int target = ops[i + 1].A;
                ops[i].A = target;
                ops[i].B = ops[i + 2].A;
                ops[i].Op = Op.FStore2;
                continue;
            }

            if (ops[i].Op == Op.LoadLocal && i + 5 < ops.Length && ops[i + 1].Op == Op.PushInt && ops[i + 2].Op == Op.Add
                && ops[i + 3].Op == Op.Dup && ops[i + 4].Op == Op.StoreLocal && ops[i + 4].A == ops[i].A && ops[i + 5].Op == Op.StoreLocal)
            {
                ops[i].B = ops[i + 5].A;
                ops[i].Op = Op.FAddIntLocalC;
                continue;
            }

            if (ops[i + 1].Op == Op.Add && ops[i].Op is Op.PushConst && ops[i].A >= 0)
            {
                ops[i].Op = Op.FAddConst;
                continue;
            }

            if (i + 3 >= ops.Length || ops[i].Op is not (Op.LoadSlot or Op.LoadLocal))
            {
                continue;
            }

            Instr a = ops[i];
            Instr b = ops[i + 1];
            Instr c = ops[i + 2];
            Instr d = ops[i + 3];
            bool local = a.Op == Op.LoadLocal;
            if (b.Op == Op.PushInt && c.Op is Op.Lt or Op.Le or Op.Gt or Op.Ge && d.Op == Op.JmpIfFalse)
            {
                ops[i].Op = local ? Op.FCmpLocalInt : Op.FCmpSlotInt;
            }
            else if (b.Op == Op.ToNumeric && c.Op == Op.Inc && SameStore(a, d))
            {
                ops[i].Op = local ? Op.FIncLocal : Op.FIncSlot;
            }
            else if (b.Op == Op.PushInt && c.Op == Op.Add && SameStore(a, d))
            {
                ops[i].Op = local ? Op.FAddIntLocal : Op.FAddIntSlot;
            }
            else if (local && b.Op == Op.Add)
            {
                ops[i].Op = Op.FAddLocal;
            }
        }

        return ops;
    }

    /// <summary>
    /// Fast mode: what the interpreter dispatches on (<see cref="Instr.Fast"/>). A sequence that is frequent and mostly moves values gets one
    /// form, at its first instruction; nothing else of any instruction changes, so each may still be jumped to, called from or entered
    /// after compiled code. Goes backwards and takes, at each instruction, the form after which the fewest dispatches are left on the
    /// way straight on; the first offered of equal ones. Which sequences: the most frequent ones, counted on page programs.
    /// </summary>
    private static void Mark(Instr[] ops, List<JsValue> consts, int locals)
    {
        // Constants added here for a V (Op.FGetLocal and on): instructions that carry their value themselves name none.
        int own = consts.Count;
        bool small = ops.Length + own < 0x2800 && locals <= short.MaxValue;
        // By instruction: dispatches from it straight on to the end. Zeroes follow the last instruction.
        int[] left = System.Buffers.ArrayPool<int>.Shared.Rent(ops.Length + 8);
        Array.Clear(left, ops.Length, 8);
        for (int i = ops.Length - 1; i >= 0; i--)
        {
            ref Instr ins = ref ops[i];
            Op op = Jit.Analysis.Plain(ins.Op);
            int best = left[i + LengthOf(ins.Op)];
            Op fast = ins.Op;
            int c = 0;
            Op one = At(i + 1);
            Op two = At(i + 2);
            switch (op)
            {
                case Op.LoadLocal when ins.Op != Op.FAddIntLocalC:
                    if (ins.Op == Op.FIncLocal && At(i + 4) == Op.JmpBack)
                    {
                        Offer(Op.FIncLocalBack, 5, 0);
                    }
                    else if (one == Op.GetProp && ops[i + 1].B < 0x10000)
                    {
                        int cache = ops[i + 1].B;
                        if (JumpBits(two, false) is >= 0 and int bits)
                        {
                            Offer(Op.FGetJ, 3, (cache << 4) | (bits & 2) | (bits >> 2));
                        }

                        if (ops[i + 1].Op == Op.FGetLength)
                        {
                            Offer(Op.FGetLengthLocal, 2, 0);
                        }

                        if (two == Op.PushInt && At(i + 3) == Op.BitAnd)
                        {
                            bool jumps = At(i + 4) == Op.JmpIfFalse;
                            Offer(Op.FGetAnd, jumps ? 5 : 4, (cache << 16) | (jumps ? 0 : 8));
                        }

                        if (two == Op.StoreLocal)
                        {
                            Offer(Op.FGetLocalTo, 3, cache);
                        }

                        Offer(Op.FGetLocal, 2, cache);
                    }
                    else if (one is Op.PushInt or Op.PushConst && two == Op.JmpIfStrictEq)
                    {
                        // The next case, if it is one of the same switch, costs nothing more.
                        ref Instr next = ref ops[i + 3 < ops.Length ? i + 3 : i];
                        fast = Op.FCases;
                        best = left[i + 3] - (next.Fast == Op.FCases && next.A == ins.A ? 1 : 0);
                    }
                    else if (one == Op.LoadLocal && two == Op.GetElem)
                    {
                        Offer(Op.FGetElem2, 3, ops[i + 1].A);
                    }
                    else if (one == Op.LoadLocal && ops[i + 2 < ops.Length ? i + 2 : i].Op == Op.FGetLength && At(i + 3) == Op.Lt && At(i + 4) == Op.JmpIfFalse)
                    {
                        Offer(Op.FLessLength, 5, ops[i + 1].A);
                    }
                    else if (JumpBits(one, false) is >= 0 and int bits)
                    {
                        Offer(Op.FLocalJ, 2, (bits & 2) | (bits >> 2));
                    }
                    else if (one == Op.GetMethod)
                    {
                        Offer(Op.FGetMethodLocal, 2, ops[i + 1].B);
                    }
                    else if (IsValue(one) && Strict(i + 2, out int how) && Offer(Op.FLocalStrictV, 4, 0))
                    {
                        c = (Value(i + 1) << 4) | how;
                    }
                    else if (IsValue(one) && two == Op.SetProp && At(i + 3) == Op.Pop && Offer(Op.FLocalSet, 4, 0))
                    {
                        c = Value(i + 1);
                    }

                    Consumed(i);
                    break;
                case Op.PushConst or Op.PushInt or Op.PushNull or Op.PushUndef or Op.PushTrue or Op.PushFalse:
                    if (op is Op.PushConst or Op.PushInt or Op.PushNull && one == Op.LoadLocal && ops[i + 1].A < 0x1000)
                    {
                        int local = ops[i + 1].A << 4;
                        if (Compares(i + 2, out int how, out int length) && (how & 8) == 0)
                        {
                            Offer(op == Op.PushConst ? Op.FConstLocalJ : op == Op.PushInt ? Op.FIntLocalJ : Op.FNullLocalJ, 2 + length, local | how);
                        }
                        else if (two == Op.GetProp && ops[i + 2].B < 0x10000 && op != Op.PushConst)
                        {
                            local |= ops[i + 2].B << 16;
                            if (Compares(i + 3, out how, out length) && (how & 8) == 0)
                            {
                                Offer(op == Op.PushInt ? Op.FIntGetJ : Op.FNullGetJ, 3 + length, local | how);
                            }
                            else if (op == Op.PushInt && At(i + 3) == Op.BitAnd)
                            {
                                bool jumps = At(i + 4) == Op.JmpIfFalse;
                                Offer(Op.FIntGetAnd, jumps ? 5 : 4, local | (jumps ? 0 : 8));
                            }
                        }
                        else if (two == Op.Typeof && op == Op.PushConst && consts[ins.A].Ref is string && Compares(i + 3, out how, out length, true))
                        {
                            Offer(Op.FTypeofJ, 3 + length, local | how);
                        }
                    }
                    else if (op == Op.PushInt && one == Op.Pop && two == Op.PushUndef)
                    {
                        Offer(Op.FVoid, 3, 0);
                    }
                    else if (op == Op.PushInt && one is Op.Not or Op.Neg && Offer(Op.FPushOther, 2, 0))
                    {
                        c = Constant(one == Op.Neg ? JsValue.FromNumber(-(double)ins.A) : JsValue.FromBoolean(ins.A == 0));
                    }

                    Consumed(i);
                    break;
                case Op.StoreLocal when IsValue(one) && Offer(Op.FMove, 2, 0, true):
                    c = Value(i + 1);
                    break;
                case Op.LoadArg when one == Op.StoreLocal || (one == Op.InitSlot && ops[i + 1].A == 0):
                    {
                        Op copy = one == Op.StoreLocal ? Op.FArgs : Op.FArgSlots;
                        ref Instr next = ref ops[i + 2 < ops.Length ? i + 2 : i];
                        fast = copy;
                        c = next.Fast == copy ? next.C + 1 : 1;
                        best = next.Fast == copy ? left[i + 2] - 1 : left[i + 2];
                        break;
                    }

                case Op.LoadThis when IsValue(one) && two == Op.SetProp && At(i + 3) == Op.Pop && Offer(Op.FThisSet, 4, 0):
                    c = Value(i + 1);
                    break;
                case Op.Dup when one == Op.StoreLocal && ins.Op != Op.FStore2:
                    {
                        if (JumpBits(two, false) is >= 0 and int bits)
                        {
                            Offer(Op.FDupStoreJ, 3, (ops[i + 1].A << 4) | (bits & 2) | (bits >> 2));
                        }

                        Offer(Op.FDupStore, 2, ops[i + 1].A);
                        break;
                    }

                case Op.LoadThis or Op.Dup when one == Op.GetProp:
                    {
                        Op get = op == Op.Dup ? Op.FGetDup : Op.FGetThis;
                        int into = two == Op.StoreLocal ? 1 : two == Op.InitSlot && ops[i + 2].A == 0 ? 2 : 0;
                        Offer(get, into == 0 ? 2 : 3, (ops[i + 1].B << 2) | into);
                        break;
                    }

                case Op.LoadSlot or Op.LoadSlotChecked:
                    if (one == Op.GetProp)
                    {
                        Offer(Op.FGetSlot, 2, ops[i + 1].B);
                    }
                    else if (one == Op.PushUndef)
                    {
                        if (IsValue(two) && At(i + 3) == Op.Call && Offer(Op.FSlotCallV, 4, 0))
                        {
                            c = Value(i + 2);
                        }

                        Offer(Op.FSlotUndef, 2, 0);
                    }
                    else if (one is Op.LoadSlot or Op.LoadSlotChecked)
                    {
                        Offer(Op.FSlots2, 2, 0, true);
                    }
                    else if (op == Op.LoadSlotChecked && one == Op.ToNumeric && two == Op.Inc && i + 3 < ops.Length
                        && ops[i + 3] is { Op: Op.StoreSlotChecked } to && to.A == ins.A && to.B == ins.B)
                    {
                        Offer(Op.FIncSlotChecked, 4, 0);
                    }

                    break;
                case Op.SetProp when one == Op.Pop:
                    Offer(Op.FSetPop, 2, 0);
                    break;
                case Op.Eq or Op.Ne when JumpBits(one, op == Op.Ne) is >= 0 and int bits:
                    Offer(Op.FLooseJ, 2, bits);
                    break;
                case Op.StrictEq or Op.StrictNe or Op.Not when JumpBits(one, op == Op.StrictNe) is >= 0 and int bits:
                    // !x is false when x is true: the other way round.
                    Offer(op == Op.Not ? Op.FNotJ : Op.FStrictJ, 2, op == Op.Not ? bits ^ 1 : bits);
                    break;
            }

            ins.Fast = fast;
            ins.C = c;
            left[i] = best + 1;

            // One that only moves values must save a dispatch: the next instruction may start a form that saves the move itself.
            bool Offer(Op form, int length, int operands, bool moves = false)
            {
                int then = left[i + length];
                if (then < best || (then == best && !moves && fast == ops[i].Op))
                {
                    (best, fast, c) = (then, form, operands);
                    return true;
                }

                return false;
            }

            // The forms any V can start: what takes it.
            void Consumed(int i)
            {
                Op one = At(i + 1);
                if (one == Op.SetProp && At(i + 2) == Op.Pop && Offer(Op.FSetPopV, 3, 0)
                    || one == Op.DefineField && Offer(Op.FDefineV, 2, 0)
                    || one == Op.GetElem && Offer(Op.FGetElemV, 2, 0)
                    || one == Op.Call && Offer(Op.FCallV, 2, 0))
                {
                    c = Value(i);
                }
                else if (Strict(i + 1, out int how) && Offer(Op.FStrictV, 3, 0))
                {
                    c = (Value(i) << 4) | how;
                }
                else if (IsValue(one) && Offer(Op.FPush2, 2, 0, true))
                {
                    c = (Value(i) & 0xFFFF) | (Value(i + 1) << 16);
                }
            }
        }

        System.Buffers.ArrayPool<int>.Shared.Return(left);

        Op At(int i) => i < ops.Length ? Jit.Analysis.Plain(ops[i].Op) : Op.Nop;

        // An instruction that pushes a value of the frame or a constant, whose number fits 15 bits: at most three constants are added at one
        // instruction, and the longest functions and those with the most locals are left alone.
        bool IsValue(Op op) => op is Op.LoadLocal or Op.PushConst or Op.PushInt or Op.PushNull or Op.PushUndef or Op.PushTrue or Op.PushFalse && small;

        int Value(int i) => Jit.Analysis.Plain(ops[i].Op) switch
        {
            Op.LoadLocal => ops[i].A,
            Op.PushConst => ~ops[i].A,
            Op.PushInt => ~Constant(JsValue.FromNumber(ops[i].A)),
            Op.PushNull => ~Constant(JsValue.Null),
            Op.PushTrue => ~Constant(JsValue.True),
            Op.PushFalse => ~Constant(JsValue.False),
            _ => ~Constant(default),
        };

        int Constant(JsValue v)
        {
            for (int k = Math.Max(own, consts.Count - 32); k < consts.Count; k++)
            {
                if (consts[k].Bits == v.Bits)
                {
                    return k;
                }
            }

            consts.Add(v);
            return consts.Count - 1;
        }

        // A strict comparison at i with its jump.
        bool Strict(int i, out int bits)
        {
            Op op = At(i);
            bits = op is Op.StrictEq or Op.StrictNe ? JumpBits(At(i + 1), op == Op.StrictNe) : -1;
            return bits >= 0;
        }

        // A strict comparison at i (with a string on one side, any), with the conditional jump after it (2 instructions) or alone (1, bit 8).
        bool Compares(int i, out int bits, out int length, bool texts = false)
        {
            Op op = At(i);
            bool not = op == Op.StrictNe || (texts && op == Op.Ne);
            if (!not && op != Op.StrictEq && !(texts && op == Op.Eq))
            {
                bits = length = 0;
                return false;
            }

            bits = JumpBits(At(i + 1), not);
            length = bits < 0 ? 1 : 2;
            bits = bits < 0 ? not ? 9 : 8 : bits;
            return true;
        }
    }

    /// <summary>
    /// How a fused comparison (of a, b; <paramref name="not"/>: is their difference asked for) goes on at the jump <paramref name="op"/>, or -1
    /// when it is none: 1: it jumps when they are the same; 2: a jump leaves the outcome on the stack; 4: which is true.
    /// </summary>
    private static int JumpBits(Op op, bool not) => op switch
    {
        Op.JmpIfFalse => not ? 1 : 0,
        Op.JmpIfFalseKeep => not ? 3 : 2,
        Op.JmpIfTrue => not ? 4 : 5,
        Op.JmpIfTrueKeep => not ? 6 : 7,
        _ => -1,
    };

    /// <summary>How many instructions the older forms (<see cref="Fuse"/>) go over when their operands are numbers.</summary>
    private static int LengthOf(Op op) => op switch
    {
        Op.FCmpLocalInt or Op.FCmpSlotInt or Op.FIncLocal or Op.FIncSlot or Op.FAddIntLocal or Op.FAddIntSlot => 4,
        Op.FLtJf or Op.FLeJf or Op.FGtJf or Op.FGeJf or Op.FAddLocal or Op.FAddConst => 2,
        Op.FStore2 => 3,
        Op.FAddIntLocalC => 6,
        _ => 1,
    };

    private static bool SameStore(Instr load, Instr store) => load.Op == Op.LoadSlot
        ? store.Op == Op.StoreSlot && store.A == load.A && store.B == load.B
        : store.Op == Op.StoreLocal && store.A == load.A;

    private FunctionCode Finish(FnState f, string name, int length, int srcStart, int srcEnd)
    {
        var code = new FunctionCode
        {
            Name = name,
            Length = length,
            Strict = f.Strict,
            IsAsync = f.IsAsync,
            IsGenerator = f.IsGenerator,
            Kind = f.Kind,
            Source = _source,
            SrcStart = srcStart,
            SrcEnd = srcEnd,
        };
        Finish(f, code);
        return code;
    }

    private void Finish(FnState f, FunctionCode code)
    {
        int n = f.Spans.Count;
        int[] starts = new int[n];
        int[] ends = new int[n];
        int[] poses = new int[n];
        for (int i = 0; i < n; i++)
        {
            SpanRec r = f.Spans[i];
            starts[i] = r.Start;
            ends[i] = r.End;
            poses[i] = r.Pos;
        }

        code.Ops = f.Ops.ToArray();
        if (_fast && Forms)
        {
            Mark(Fuse(code.Ops, f.Names), f.Consts, f.NumLocals);
        }
        else
        {
            foreach (ref Instr ins in code.Ops.AsSpan())
            {
                ins.Fast = ins.Op;
            }
        }

        code.SpanStart = starts;
        code.SpanEnd = ends;
        code.Pos = poses;
        code.ValueSpans = f.ValSpans.Count == 0 ? null : f.ValSpans.ToArray();
        code.Consts = [.. f.Consts];
        code.Names = [.. f.Names];
        code.LazyText = f.LazyText is { Count: > 0 } ? [.. f.LazyText] : null;
        code.Functions = [.. f.Funcs];
        code.Scopes = [.. f.Scopes];
        code.Tables = [.. f.Tables];
        code.Caches = f.CacheCount == 0 ? [] : new PropCache?[f.CacheCount];
        code.Literals = f.HasLiterals ? new LiteralPatterns() : null;
        code.NumLocals = f.NumLocals;
        code.BindingLocals = f.BindingLocals;
        code.StackSize = f.MaxDepth + FunctionCode.SpareStack;
        f.Recycle(_fnPool);
    }
}
