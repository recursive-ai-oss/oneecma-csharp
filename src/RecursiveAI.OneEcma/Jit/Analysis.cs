namespace RecursiveAI.OneEcma.Jit;

/// <summary>What the compiled code knows about a value without looking at it.</summary>
internal enum Kind : byte
{
    /// <summary>Always a number: kept unboxed in a <see cref="double"/>.</summary>
    Number,

    /// <summary>Anything: kept as a <see cref="JsValue"/>.</summary>
    Any,
}

/// <summary>
/// The facts the translation needs about one function's bytecode: which instructions are reachable, the operand stack (depth and
/// kinds) before each of them, which locals always hold numbers, which locals are read later from each loop header, and where the
/// jump targets and loop entries are.
/// </summary>
internal sealed partial class Analysis
{
    /// <summary>Functions larger than this stay interpreted: their native frames would eat the stack headroom kept for callees.</summary>
    private const int MaxSlots = 400;

    private const int MaxOps = 12_000;

    private readonly FunctionCode _code;

    internal Instr[] Ops { get; }

    /// <summary>The operand stack before each instruction; null when the instruction cannot be reached.</summary>
    internal Kind[]?[] Stack { get; }

    /// <summary>The operand stack each instruction leaves for the one after it, before any merge there.</summary>
    internal Kind[]?[] After { get; }

    internal Kind[] Locals { get; }

    internal bool[] IsTarget { get; }

    /// <summary>
    /// Locals that are kept in the frame as well: an exception handler reads them, or a shared instruction reads or writes them there.
    /// </summary>
    internal bool[] Pinned { get; }

    internal List<int> LoopHeaders { get; } = [];

    /// <summary>
    /// The handler in place at each instruction, named by the position of the <see cref="Op.TryEnter"/> that set it, or -1; -2 where nothing
    /// gets to. Filled by <see cref="FreeArity"/>, for the frameless form only.
    /// </summary>
    internal int[] Region { get; private set; } = [];

    /// <summary>Where the code to be written guesses. Set by <see cref="CodeCache"/>; it is the plan in the key of the method.</summary>
    internal GuessPlan Guesses { get; set; } = GuessPlan.None;

    private ulong[][] _liveIn = [];

    private Analysis(FunctionCode code, Instr[] ops)
    {
        _code = code;
        Ops = ops;
        Stack = new Kind[]?[ops.Length];
        Locals = new Kind[code.NumLocals];
        IsTarget = new bool[ops.Length];
        Pinned = new bool[code.NumLocals];
        After = new Kind[]?[ops.Length];
    }

    internal bool LiveIn(int pc, int local) => (_liveIn[pc][local >> 6] & (1UL << local)) != 0;

    internal static bool IsCompare(Op op) => op is Op.Eq or Op.Ne or Op.StrictEq or Op.StrictNe or Op.Lt or Op.Le or Op.Gt or Op.Ge;

    /// <summary>Where control goes from a reachable instruction inside the function: its jump target or -1, and whether the next one follows.</summary>
    internal void Next(int pc, out int jump, out bool falls)
    {
        Instr ins = Ops[pc];
        falls = !(Leaves(ins.Op) || ins.Op is Op.Return or Op.ReturnUndef or Op.Jmp or Op.JmpBack);
        // A handler is entered by the interpreter, never by a jump.
        jump = ins.Op is Op.Jmp or Op.JmpBack or Op.JmpIfFalse or Op.JmpIfTrue or Op.JmpIfFalseKeep or Op.JmpIfTrueKeep or Op.JmpIfNotNullishKeep
            or Op.JmpIfNotUndefKeep or Op.JmpNullishUndef or Op.JmpNullishUndef2 or Op.JmpIfStrictEq or Op.ForInNext or Op.IterNext ? ins.A : -1;
    }

    /// <summary>The instruction an interpreter shortcut replaced: the shortcuts keep the operands the plain form reads and leave the rest of the sequence in place.</summary>
    internal static Op Plain(Op op) => op switch
    {
        Op.FCmpLocalInt or Op.FIncLocal or Op.FAddIntLocal or Op.FAddIntLocalC or Op.FAddLocal => Op.LoadLocal,
        Op.FCmpSlotInt or Op.FIncSlot or Op.FAddIntSlot => Op.LoadSlot,
        Op.FLtJf => Op.Lt,
        Op.FLeJf => Op.Le,
        Op.FGtJf => Op.Gt,
        Op.FGeJf => Op.Ge,
        Op.FStrictEqJf => Op.StrictEq,
        Op.FStrictNeJf => Op.StrictNe,
        Op.FStore2 => Op.Dup,
        Op.FAddConst => Op.PushConst,
        Op.FGetLength => Op.GetProp,
        _ => op,
    };

    /// <summary>Analyses <paramref name="code"/>, or returns null when it uses something only the interpreter does.</summary>
    internal static Analysis? Of(FunctionCode code)
    {
        if (code.IsAsync || code.IsGenerator || code.Ops.Length > MaxOps || code.NumLocals + code.StackSize > MaxSlots
            || code.Kind is FunctionKind.Module or FunctionKind.Eval)
        {
            return null;
        }

        var ops = new Instr[code.Ops.Length];
        for (int i = 0; i < ops.Length; i++)
        {
            ops[i] = code.Ops[i];
            ops[i].Op = Plain(ops[i].Op);
        }

        var a = new Analysis(code, ops);
        if (!a.Flow())
        {
            return null;
        }

        a.Liveness();
        a.Pin();

        // A local read before it is written holds undefined at first, so it is not always a number; nor do we assume anything of a
        // pinned one. Demoting can change what other values are known to be, so the flow runs again.
        bool demoted = false;
        for (int l = 0; l < a.Locals.Length; l++)
        {
            if (a.Locals[l] == Kind.Number && (a.Pinned[l] || a.LiveIn(0, l)))
            {
                a.Locals[l] = Kind.Any;
                demoted = true;
            }
        }

        if (demoted)
        {
            a.Flow();
        }

        return a;
    }

    private void Pin()
    {
        for (int pc = 0; pc < Ops.Length; pc++)
        {
            if (Stack[pc] is null)
            {
                continue;
            }

            Instr ins = Ops[pc];
            if (ins.Op == Op.TryEnter)
            {
                for (int l = 0; l < Pinned.Length; l++)
                {
                    Pinned[l] |= LiveIn(ins.A, l);
                }
            }
            else if (ins.Op is Op.IterStep or Op.IterRest or Op.IterCloseIfNotDone or Op.IterCloseSilent or Op.IterCloseLit && ins.A >= 0)
            {
                Pinned[ins.A] = true;
            }
        }
    }

    /// <summary>Whether the translation handles an instruction itself.</summary>
    internal static bool Native(Op op) => op is Op.Nop or Op.PushUndef or Op.PushNull or Op.PushTrue or Op.PushFalse or Op.PushInt or Op.PushConst
        or Op.Pop or Op.Dup or Op.Dup2 or Op.Swap or Op.Rot3 or Op.Rot4 or Op.DupUnder
        or Op.LoadLocal or Op.StoreLocal or Op.SetLocal or Op.LoadLocalChecked or Op.StoreLocalChecked or Op.InitLocalTdz or Op.ChargeEnv
        or Op.LoadSlot or Op.LoadSlotChecked or Op.StoreSlot or Op.StoreSlotChecked or Op.InitSlot or Op.LoadGlobal or Op.StoreGlobal
        or Op.PushScope or Op.PopScope or Op.CopyScope or Op.LoadArg or Op.LoadThis
        or Op.GetProp or Op.SetProp or Op.GetElem or Op.SetElem or Op.GetMethod or Op.GetElemMethod
        or Op.NewObject or Op.NewArray or Op.ArrayPush or Op.MakeClosure
        or Op.Add or Op.Sub or Op.Mul or Op.Div or Op.Mod or Op.BitAnd or Op.BitOr or Op.BitXor or Op.Shl or Op.Shr or Op.UShr
        or Op.Eq or Op.Ne or Op.StrictEq or Op.StrictNe or Op.Lt or Op.Le or Op.Gt or Op.Ge
        or Op.Neg or Op.Plus or Op.Not or Op.ToNumeric or Op.Inc or Op.Dec
        or Op.Jmp or Op.JmpIfFalse or Op.JmpIfTrue or Op.JmpIfFalseKeep or Op.JmpIfTrueKeep or Op.JmpIfNotNullishKeep
        or Op.JmpIfNotUndefKeep or Op.JmpNullishUndef or Op.JmpNullishUndef2 or Op.JmpIfStrictEq or Op.JmpBack
        or Op.TryEnter or Op.TryLeave or Op.Return or Op.ReturnUndef or Op.Call or Op.New
        or Op.DefineField or Op.Typeof or Op.BitNot or Op.In or Op.CheckObjectCoercibleDestructure or Op.ForInNext;

    /// <summary>Instructions the compiled code runs through the interpreter's out-of-loop handler: they work on the frame's operand stack.</summary>
    internal static bool Shared(Op op) => op is Op.SuperCall or Op.SuperConstructor or Op.SuperCallOn or Op.SuperCallSpreadOn
        or Op.Exp or Op.ToStringOp or Op.RequireObjectCoercible or Op.TemplateConcat
        or Op.DefineFieldComputed or Op.SetProtoLiteral or Op.CopyDataProps or Op.ObjectRest or Op.NewRegExp or Op.TemplateObject
        or Op.ArrayPushHole or Op.ArraySpread or Op.DeleteProp or Op.DeleteElem or Op.InstanceOf or Op.TypeofGlobal
        or Op.LoadNewTarget or Op.LoadFunction or Op.ToPropKey or Op.DefineMethodOp or Op.SetFnNameKey or Op.CollectRest
        or Op.CreateArguments or Op.DeclareGlobals or Op.InitGlobalLexical or Op.DefineGlobalFunction
        or Op.ForInStart or Op.NewArrayLit or Op.GetIterator or Op.GetIteratorLit or Op.IterCloseLit or Op.IterStep or Op.IterRest or Op.IterClose or Op.IterCloseIfNotDone or Op.IterCloseSilent
        or Op.ThrowIfNotObject or Op.Debugger or Op.CallSpread or Op.NewSpread
        or Op.LazyArguments or Op.ArgsLength or Op.ArgsElem or Op.ArgsForApply or Op.ArgsObject or Op.SaveThrow
        or Op.SuperCallSpread or Op.GetSuper or Op.SuperRefElem or Op.GetSuperElem or Op.SetSuper or Op.SetSuperElem
        or Op.PrivateGet or Op.PrivateSet or Op.PrivateIn || Jumps(op);

    /// <summary>Shared instructions that may also go to their target, leaving the operand stack as it was.</summary>
    internal static bool Jumps(Op op) => op is Op.ForInNext or Op.IterNext;

    /// <summary>Instructions that always throw: the compiled code leaves for the interpreter, which runs them.</summary>
    internal static bool Leaves(Op op) => op is Op.Throw or Op.Rethrow or Op.ThrowError or Op.ThrowConstAssign or Op.ThrowConstAssignLocal;

    /// <summary>The most parameters a frameless function has, and the most arguments a call passes as .NET arguments.</summary>
    internal const int MaxFreeArity = 12;

    /// <summary>What <see cref="FreeArity"/> is for a function that gets its arguments as a span, however many, because it reads <c>arguments</c>.</summary>
    internal const int SpanArity = MaxFreeArity + 1;

    /// <summary>
    /// How many parameters the frameless form of this function takes (Frameless.cs), <see cref="SpanArity"/> when it takes them as a span, or
    /// -1 when it must have a frame: it runs a shared instruction, which works on the frame, its handlers do not nest, it reads
    /// <c>arguments</c> and writes a parameter, or it is not a function that script calls plainly.
    /// </summary>
    internal int FreeArity()
    {
        if (_code.Kind is not (FunctionKind.Normal or FunctionKind.Arrow or FunctionKind.Method))
        {
            return -1;
        }

        int arity = _code.Length;
        bool span = false;
        bool rest = false;
        for (int pc = 0; pc < Ops.Length; pc++)
        {
            if (Stack[pc] is null)
            {
                continue;
            }

            Instr ins = Ops[pc];
            if (Shared(ins.Op) && !SharedFree(ins.Op))
            {
                return -1;
            }

            if (ins.Op == Op.LoadArg)
            {
                arity = Math.Max(arity, ins.A + 1);
            }

            span |= ins.Op == Op.LazyArguments;
            rest |= ins.Op == Op.CollectRest;
        }

        // A rest parameter takes every argument there is, so it takes the span too.
        if (span || rest)
        {
            return (!span || !WritesParameter()) && FindRegions() ? SpanArity : -1;
        }

        return arity <= MaxFreeArity && FindRegions() ? arity : -1;
    }

    /// <summary>
    /// Whether the function itself assigns to a parameter after the store that begins with. Depths of scopes are not compared, so a store to
    /// another scope's slot of the same number counts too. A closure's assignment does not show here (its bytecode is not part of this one,
    /// nor of the code cache's key), which is why a mapped element is read from the parameter's slot.
    /// </summary>
    private bool WritesParameter()
    {
        for (int load = 0; load + 1 < Ops.Length; load++)
        {
            if (Stack[load] is null || Ops[load].Op != Op.LoadArg)
            {
                continue;
            }

            Instr begins = Ops[load + 1];
            bool local = begins.Op is Op.StoreLocal or Op.StoreLocalChecked or Op.SetLocal;
            for (int pc = 0; pc < Ops.Length; pc++)
            {
                Instr ins = Ops[pc];
                if (pc != load + 1 && Stack[pc] is not null && (local
                    ? ins.Op is Op.StoreLocal or Op.StoreLocalChecked or Op.SetLocal && ins.A == begins.A
                    : ins.Op is Op.StoreSlot or Op.StoreSlotChecked && ins.B == begins.B))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Finds which handler is in place where. A jump out of a try statement (return, break, continue) takes the handler off first and then
    /// runs the finally block, in the middle of the bytecode of the try block: that is why this is a walk and not a pair of positions.
    /// False when an instruction is reached under different handlers, or lies before the one that set its handler: no .NET block fits that.
    /// </summary>
    private bool FindRegions()
    {
        var region = new int[Ops.Length];
        Array.Fill(region, -2);
        Region = region;
        var work = new Stack<int>();
        region[0] = -1;
        work.Push(0);
        bool nests = true;
        while (work.Count > 0)
        {
            int pc = work.Pop();
            int here = region[pc];
            Instr ins = Ops[pc];
            switch (ins.Op)
            {
                case Op.Return or Op.ReturnUndef or Op.Throw or Op.Rethrow or Op.ThrowError or Op.ThrowConstAssign or Op.ThrowConstAssignLocal:
                    break;
                case Op.TryEnter:
                    To(ins.A, here);
                    To(pc + 1, pc);
                    break;
                case Op.TryLeave:
                    if (here < 0)
                    {
                        return false;
                    }

                    To(pc + 1, region[here]);
                    break;
                case Op.Jmp or Op.JmpBack:
                    To(ins.A, here);
                    break;
                case Op.JmpIfFalse or Op.JmpIfTrue or Op.JmpIfFalseKeep or Op.JmpIfTrueKeep or Op.JmpIfNotNullishKeep
                    or Op.JmpIfNotUndefKeep or Op.JmpNullishUndef or Op.JmpNullishUndef2 or Op.JmpIfStrictEq or Op.ForInNext or Op.IterNext:
                    To(ins.A, here);
                    To(pc + 1, here);
                    break;
                default:
                    To(pc + 1, here);
                    break;
            }
        }

        return nests;

        void To(int pc, int handler)
        {
            if (region[pc] == -2)
            {
                region[pc] = handler;
                nests &= pc > handler;
                work.Push(pc);
            }
            else
            {
                nests &= region[pc] == handler;
            }
        }
    }

    /// <summary>Shared instructions that need nothing of the frame but their operands, so frameless code calls a helper with those.</summary>
    internal static bool SharedFree(Op op) => op is Op.ForInStart or Op.ForInNext or Op.DeleteProp or Op.DeleteElem or Op.SaveThrow
        or Op.LazyArguments or Op.ArgsLength or Op.ArgsElem || FreeHelper(op);

    /// <summary>The shared instructions that <c>Translator.FreeShared</c> writes (FramelessOps.cs).</summary>
    internal static bool FreeHelper(Op op) => op is Op.ToStringOp or Op.RequireObjectCoercible or Op.ThrowIfNotObject or Op.TemplateConcat
        or Op.InstanceOf or Op.Exp or Op.TypeofGlobal or Op.TemplateObject or Op.NewRegExp or Op.ToPropKey or Op.ArrayPushHole
        or Op.CopyDataProps or Op.SetProtoLiteral or Op.ObjectRest or Op.ArraySpread or Op.DefineFieldComputed or Op.DefineMethodOp
        or Op.SetFnNameKey or Op.CollectRest or Op.NewArrayLit or Op.CallSpread or Op.NewSpread or Op.GetIterator or Op.GetIteratorLit
        or Op.IterNext or Op.IterStep or Op.IterRest or Op.IterClose or Op.IterCloseIfNotDone or Op.IterCloseLit or Op.IterCloseSilent;

    /// <summary>Whether the function reads <c>arguments</c> through the instructions that leave the object unmade.</summary>
    internal bool ReadsArgumentsObject()
    {
        for (int pc = 0; pc < Ops.Length; pc++)
        {
            if (Stack[pc] is not null && Ops[pc].Op == Op.LazyArguments)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether the function reads <c>this</c>, itself or perhaps through a closure it makes.</summary>
    internal bool ReadsThis()
    {
        for (int pc = 0; pc < Ops.Length; pc++)
        {
            if (Stack[pc] is not null && Ops[pc].Op is Op.LoadThis or Op.MakeClosure)
            {
                return true;
            }
        }

        return false;
    }

    private bool Flow()
    {
        bool again = true;
        while (again)
        {
            again = false;
            Array.Clear(Stack);
            Array.Clear(IsTarget);
            LoopHeaders.Clear();
            var work = new Stack<int>();
            Stack[0] = [];
            work.Push(0);
            while (work.Count > 0)
            {
                int pc = work.Pop();
                Instr ins = Ops[pc];
                Op op = ins.Op;
                Kind[] s = Stack[pc]!;
                int d = s.Length;
                if (Leaves(op))
                {
                    continue;
                }

                if (!Native(op) && !Shared(op))
                {
                    return false;
                }

                switch (op)
                {
                    case Op.Return or Op.ReturnUndef:
                        continue;
                    case Op.TryEnter:
                        // The handler starts with the stack cut back and the thrown value on top.
                        Reach(ins.A, [.. s[..(d - ins.B)], Kind.Any], work, jump: true);
                        FallTo(pc, s, work);
                        continue;
                    case Op.ForInNext or Op.IterNext:
                        Kind[] any = new Kind[d];
                        Array.Fill(any, Kind.Any);
                        Reach(ins.A, any, work, jump: true);
                        FallTo(pc, [.. any, Kind.Any], work);
                        continue;
                    case Op.Jmp or Op.JmpBack:
                        Reach(ins.A, s, work, jump: true);
                        if (op == Op.JmpBack && !LoopHeaders.Contains(ins.A))
                        {
                            LoopHeaders.Add(ins.A);
                        }

                        continue;
                    case Op.JmpIfFalse or Op.JmpIfTrue:
                        Reach(ins.A, s[..(d - 1)], work, jump: true);
                        FallTo(pc, s[..(d - 1)], work);
                        continue;
                    case Op.JmpIfFalseKeep or Op.JmpIfTrueKeep or Op.JmpIfNotNullishKeep or Op.JmpIfNotUndefKeep:
                        Reach(ins.A, s, work, jump: true);
                        FallTo(pc, s[..(d - 1)], work);
                        continue;
                    case Op.JmpNullishUndef:
                        Reach(ins.A, [.. s[..(d - 1)], Kind.Any], work, jump: true);
                        FallTo(pc, s, work);
                        continue;
                    case Op.JmpNullishUndef2:
                        Reach(ins.A, [.. s[..(d - 2)], Kind.Any], work, jump: true);
                        FallTo(pc, s, work);
                        continue;
                    case Op.JmpIfStrictEq:
                        Reach(ins.A, s[..(d - 2)], work, jump: true);
                        FallTo(pc, s[..(d - 2)], work);
                        continue;
                }

                Kind[] next = new Kind[d + Compiler.Effect(op, ins.A, ins.B)];
                Array.Copy(s, next, Math.Min(d, next.Length));
                again |= Step(ins, s, next);
                FallTo(pc, next, work);
            }
        }

        return true;
    }

    private void FallTo(int from, Kind[] stack, Stack<int> work)
    {
        After[from] = stack;
        Reach(from + 1, stack, work, jump: false);
    }

    private void Reach(int pc, Kind[] stack, Stack<int> work, bool jump)
    {
        IsTarget[pc] |= jump;
        Kind[]? old = Stack[pc];
        if (old is null)
        {
            Stack[pc] = (Kind[])stack.Clone();
            work.Push(pc);
            return;
        }

        bool changed = false;
        for (int i = 0; i < old.Length; i++)
        {
            if (old[i] == Kind.Number && stack[i] == Kind.Any)
            {
                old[i] = Kind.Any;
                changed = true;
            }
        }

        if (changed)
        {
            work.Push(pc);
        }
    }

    /// <summary>Fills the kinds <paramref name="ins"/> leaves in <paramref name="o"/>; returns true when a local stopped being always a number.</summary>
    private bool Step(Instr ins, Kind[] s, Kind[] o)
    {
        int d = s.Length;
        switch (ins.Op)
        {
            case Op.PushUndef or Op.PushNull or Op.PushTrue or Op.PushFalse:
                o[d] = Kind.Any;
                break;
            case Op.PushInt:
                o[d] = Kind.Number;
                break;
            case Op.PushConst:
                o[d] = _code.Consts[ins.A].IsNumber ? Kind.Number : Kind.Any;
                break;
            case Op.Dup:
                o[d] = s[d - 1];
                break;
            case Op.DupUnder:
                o[d] = s[d - 2];
                break;
            case Op.Dup2:
                o[d] = s[d - 2];
                o[d + 1] = s[d - 1];
                break;
            case Op.Swap:
                (o[d - 1], o[d - 2]) = (s[d - 2], s[d - 1]);
                break;
            case Op.Rot3:
                (o[d - 3], o[d - 2], o[d - 1]) = (s[d - 2], s[d - 1], s[d - 3]);
                break;
            case Op.Rot4:
                (o[d - 4], o[d - 3], o[d - 2], o[d - 1]) = (s[d - 3], s[d - 2], s[d - 1], s[d - 4]);
                break;
            case Op.LoadLocal or Op.LoadLocalChecked:
                o[d] = Locals[ins.A];
                break;
            case Op.StoreLocal or Op.StoreLocalChecked or Op.SetLocal:
                return s[d - 1] == Kind.Any && Demote(ins.A);
            case Op.InitLocalTdz:
                {
                    bool any = false;
                    for (int i = 0; i < ins.B; i++)
                    {
                        any |= Demote(ins.A + i);
                    }

                    return any;
                }

            case Op.Add:
                o[d - 2] = s[d - 2] == Kind.Number && s[d - 1] == Kind.Number ? Kind.Number : Kind.Any;
                break;
            case Op.Sub or Op.Mul or Op.Div or Op.Mod or Op.BitAnd or Op.BitOr or Op.BitXor or Op.Shl or Op.Shr:
                // With one number operand the result is a number: mixing a number with a BigInt throws.
                o[d - 2] = s[d - 2] == Kind.Number || s[d - 1] == Kind.Number ? Kind.Number : Kind.Any;
                break;
            case Op.UShr:
                o[d - 2] = Kind.Number;
                break;
            case Op.Plus:
                o[d - 1] = Kind.Number;
                break;
            case Op.Neg or Op.ToNumeric or Op.Inc or Op.Dec:
                break;
            case Op.GetMethod:
                o[d - 1] = Kind.Any;
                o[d] = s[d - 1];
                break;
            case Op.GetElemMethod:
                (o[d - 2], o[d - 1]) = (Kind.Any, s[d - 2]);
                break;
            case Op.SetProp:
                o[d - 2] = s[d - 1];
                break;
            case Op.SetElem:
                o[d - 3] = s[d - 1];
                break;
            case Op.Typeof:
                o[d - 1] = Kind.Any;
                break;
            case Op.BitNot:
                o[d - 1] = s[d - 1];
                break;
            case Op.In or Op.ArgsElem:
                o[d - 2] = Kind.Any;
                break;
            case Op.ArgsLength:
                o[d - 1] = Kind.Any;
                break;
            default:
                if (Shared(ins.Op))
                {
                    // Anything a shared instruction touches is read back from the frame as an arbitrary value.
                    Array.Fill(o, Kind.Any);
                }
                else
                {
                    // Every other instruction leaves its results, if any, on top as arbitrary values.
                    if (o.Length > 0 && (o.Length > d || Produces(ins.Op)))
                    {
                        o[^1] = Kind.Any;
                    }
                }

                break;
        }

        return false;
    }

    private static bool Produces(Op op) => op is Op.GetProp or Op.GetElem or Op.Eq or Op.Ne or Op.StrictEq or Op.StrictNe
        or Op.Lt or Op.Le or Op.Gt or Op.Ge or Op.Not or Op.Call or Op.New;

    private bool Demote(int local)
    {
        if (Locals[local] == Kind.Any)
        {
            return false;
        }

        Locals[local] = Kind.Any;
        return true;
    }

    private void Liveness()
    {
        int words = (Locals.Length + 63) / 64;
        _liveIn = new ulong[Ops.Length][];
        for (int i = 0; i < Ops.Length; i++)
        {
            _liveIn[i] = new ulong[words];
        }

        if (words == 0)
        {
            return;
        }

        var live = new ulong[words];
        bool changed = true;
        while (changed)
        {
            changed = false;
            for (int pc = Ops.Length - 1; pc >= 0; pc--)
            {
                if (Stack[pc] is null)
                {
                    continue;
                }

                Instr ins = Ops[pc];
                Array.Clear(live);
                switch (ins.Op)
                {
                    case Op.Return or Op.ReturnUndef or Op.Throw or Op.Rethrow or Op.ThrowError or Op.ThrowConstAssign or Op.ThrowConstAssignLocal:
                        break;
                    case Op.Jmp or Op.JmpBack:
                        Or(live, ins.A);
                        break;
                    case Op.JmpIfFalse or Op.JmpIfTrue or Op.JmpIfFalseKeep or Op.JmpIfTrueKeep or Op.JmpIfNotNullishKeep
                        or Op.JmpIfNotUndefKeep or Op.JmpNullishUndef or Op.JmpNullishUndef2 or Op.JmpIfStrictEq or Op.TryEnter or Op.ForInNext or Op.IterNext:
                        Or(live, ins.A);
                        Or(live, pc + 1);
                        break;
                    default:
                        Or(live, pc + 1);
                        break;
                }

                switch (ins.Op)
                {
                    case Op.LoadLocal or Op.LoadLocalChecked or Op.ThrowConstAssignLocal:
                        live[ins.A >> 6] |= 1UL << ins.A;
                        break;
                    case Op.StoreLocal or Op.SetLocal:
                        live[ins.A >> 6] &= ~(1UL << ins.A);
                        break;
                    case Op.StoreLocalChecked:
                        live[ins.A >> 6] |= 1UL << ins.A;
                        break;
                    case Op.IterStep or Op.IterRest or Op.IterCloseIfNotDone or Op.IterCloseLit or Op.IterCloseSilent when ins.A >= 0:
                        live[ins.A >> 6] |= 1UL << ins.A;
                        break;
                    case Op.InitLocalTdz:
                        for (int i = ins.A; i < ins.A + ins.B; i++)
                        {
                            live[i >> 6] &= ~(1UL << i);
                        }

                        break;
                }

                if (!live.AsSpan().SequenceEqual(_liveIn[pc]))
                {
                    live.CopyTo(_liveIn[pc], 0);
                    changed = true;
                }
            }
        }

        void Or(ulong[] into, int pc)
        {
            for (int w = 0; w < into.Length; w++)
            {
                into[w] |= _liveIn[pc][w];
            }
        }
    }
}
