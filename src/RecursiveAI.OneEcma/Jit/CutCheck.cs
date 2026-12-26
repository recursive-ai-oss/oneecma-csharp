using System.Collections.Concurrent;

namespace RecursiveAI.OneEcma.Jit;

/// <summary>
/// What one compiled method takes over from the frame and leaves in it, written down by the <see cref="Translator"/> as it decides
/// it. Only made when <see cref="CutCheck.Enabled"/>.
/// </summary>
internal sealed class CutRecord
{
    /// <summary>A call enters at the first instruction and takes nothing over: the frame's locals are all undefined there.</summary>
    internal bool EntersAtStart;

    /// <summary>The entries: the instruction, how many operands are read from the frame, and which locals.</summary>
    internal readonly List<(int Pc, int Operands, bool[] Locals)> Entries = [];

    /// <summary>The jumps out of the method, by target: the locals stored in the frame on the way.</summary>
    internal readonly List<(int Target, bool[] Locals)> Crossings = [];

    /// <summary>The locals stored where the method leaves for the interpreter.</summary>
    internal bool[] ExitLocals = [];

    /// <summary>Operands [From, To) stored in the frame: by the instruction <c>At</c>, or on the jump out to <c>Target</c> when <c>At</c> is negative.</summary>
    internal readonly List<(int At, int Target, int From, int To)> Spills = [];

    /// <summary>
    /// An operand taken for a constant instead of read: before the instruction <c>At</c> runs (<c>Edge</c> negative), on the way from
    /// <c>At</c> to <c>Edge</c>, or on the jump out to <c>Target</c> (<c>At</c> negative).
    /// </summary>
    internal readonly List<(int At, int Edge, int Target, int Slot, ulong Bits)> Constants = [];

    /// <summary>Stores to a local that also went to the frame.</summary>
    internal readonly List<(int At, int Local)> WrittenThrough = [];

    /// <summary>Locals read back from the frame after an instruction the interpreter ran.</summary>
    internal readonly List<(int At, int Local)> Reloaded = [];

    /// <summary>Instructions of the kind the interpreter runs on the frame that this method has in its own code: nothing goes to the frame for them.</summary>
    internal readonly HashSet<int> InPlace = [];

    /// <summary>The last instruction the translation of each instruction covered.</summary>
    internal readonly List<(int First, int Last)> Covered = [];
}

/// <summary>
/// Checks, for a method the <see cref="Translator"/> has just written, that every value still needed is where the code that runs
/// next looks for it, whichever way the method is entered or left. A function compiled as one method takes over every local at every entry and
/// writes every local back; a range of a function cut into several (<see cref="SplitCode"/>) carries only what it thinks is needed,
/// and a value it leaves out wrongly is a wrong result far from its cause. The check does not read the IL. It takes what the
/// translator wrote down (<see cref="CutRecord"/>) and compares it with what it works out for itself from the bytecode: which locals
/// are read later (with the handlers and the instructions that read a local in the frame, which the translator's own analysis
/// leaves to <see cref="Analysis.Pinned"/>), whether a local in the method is the frame's, newer, or was never taken over, and
/// which operands hold a known constant.
/// <para>
/// On in debug builds, and where a test run turns it on; a release build makes no record and runs none of this. A failed check
/// throws <see cref="Fault"/>, which the background compilations do not swallow.
/// </para>
/// </summary>
internal static class CutCheck
{
    /// <summary>Whether methods are checked as they are compiled.</summary>
#if DEBUG
    internal static bool Enabled = true;
#else
    internal static bool Enabled;
#endif

    /// <summary>Every failed check so far, for a run that cannot see the exception.</summary>
    internal static readonly ConcurrentQueue<string> Faults = new();

    private static long _checked;

    /// <summary>How many methods were checked.</summary>
    internal static long Checked => Interlocked.Read(ref _checked);

    /// <summary>A method that does not carry over what is needed. An internal error: the translator and this check disagree.</summary>
    internal sealed class Fault(string message) : InvalidOperationException(message);

    /// <summary>What an instruction does to the operands, as far as constants among them go.</summary>
    private enum Shape : byte
    {
        /// <summary>Not an instruction compiled code has.</summary>
        Unknown,

        /// <summary>Writes no operand that is still there afterwards.</summary>
        None,

        /// <summary>Writes the slot above the operands.</summary>
        Push,

        /// <summary>Writes the top operand, the second or the third or the fourth from the top, and nothing below.</summary>
        Top1,
        Top2,
        Top3,
        Top4,

        /// <summary>Leaves its result where the callee was.</summary>
        Call,
        New,

        /// <summary>Run by the interpreter on the frame: every operand goes there and comes back.</summary>
        Shared,
    }

    private const byte InFrame = 1; // the method holds nothing of the local: the frame has it
    private const byte Same = 2;    // the method's local and the frame agree
    private const byte Newer = 4;   // written here since, and not in the frame

    /// <summary>Whether the check knows what <paramref name="op"/> does; every instruction compiled code has must be declared here.</summary>
    internal static bool Knows(Op op) => ShapeOf(op) != Shape.Unknown;

    /// <summary>Whether the check takes <paramref name="op"/> for one the interpreter runs on the frame.</summary>
    internal static bool RunsOnFrame(Op op) => ShapeOf(op) == Shape.Shared;

    private static Shape ShapeOf(Op op) => op switch
    {
        Op.Nop or Op.Pop or Op.StoreLocal or Op.StoreLocalChecked or Op.SetLocal or Op.InitLocalTdz or Op.ChargeEnv
            or Op.StoreSlot or Op.StoreSlotChecked or Op.InitSlot or Op.StoreGlobal or Op.PushScope or Op.PopScope or Op.CopyScope
            or Op.ArrayPush or Op.DefineField or Op.CheckObjectCoercibleDestructure
            or Op.Jmp or Op.JmpBack or Op.JmpIfFalse or Op.JmpIfTrue or Op.JmpIfFalseKeep or Op.JmpIfTrueKeep or Op.JmpIfNotNullishKeep
            or Op.JmpIfNotUndefKeep or Op.JmpIfStrictEq or Op.JmpNullishUndef or Op.JmpNullishUndef2 or Op.TryEnter or Op.TryLeave
            or Op.Return or Op.ReturnUndef or Op.Throw or Op.Rethrow or Op.ThrowError or Op.ThrowConstAssign or Op.ThrowConstAssignLocal => Shape.None,
        Op.PushUndef or Op.PushNull or Op.PushTrue or Op.PushFalse or Op.PushInt or Op.PushConst or Op.Dup or Op.DupUnder or Op.Dup2
            or Op.LoadLocal or Op.LoadLocalChecked or Op.LoadSlot or Op.LoadSlotChecked or Op.LoadGlobal or Op.LoadArg or Op.LoadThis
            or Op.NewObject or Op.NewArray or Op.MakeClosure => Shape.Push,
        Op.GetProp or Op.GetMethod or Op.Typeof or Op.BitNot or Op.Neg or Op.Plus or Op.Not or Op.ToNumeric or Op.Inc or Op.Dec => Shape.Top1,
        Op.Add or Op.Sub or Op.Mul or Op.Div or Op.Mod or Op.BitAnd or Op.BitOr or Op.BitXor or Op.Shl or Op.Shr or Op.UShr
            or Op.Eq or Op.Ne or Op.StrictEq or Op.StrictNe or Op.Lt or Op.Le or Op.Gt or Op.Ge
            or Op.In or Op.GetElem or Op.GetElemMethod or Op.SetProp or Op.Swap => Shape.Top2,
        Op.Rot3 or Op.SetElem => Shape.Top3,
        Op.Rot4 => Shape.Top4,
        Op.Call => Shape.Call,
        Op.New => Shape.New,
        Op.SuperCall or Op.SuperConstructor or Op.SuperCallOn or Op.SuperCallSpreadOn or Op.SuperCallSpread
            or Op.Exp or Op.ToStringOp or Op.RequireObjectCoercible or Op.TemplateConcat
            or Op.DefineFieldComputed or Op.SetProtoLiteral or Op.CopyDataProps or Op.ObjectRest or Op.NewRegExp or Op.TemplateObject
            or Op.ArrayPushHole or Op.ArraySpread or Op.DeleteProp or Op.DeleteElem or Op.InstanceOf or Op.TypeofGlobal
            or Op.LoadNewTarget or Op.LoadFunction or Op.ToPropKey or Op.DefineMethodOp or Op.SetFnNameKey or Op.CollectRest
            or Op.CreateArguments or Op.DeclareGlobals or Op.InitGlobalLexical or Op.DefineGlobalFunction
            or Op.ForInStart or Op.ForInNext or Op.NewArrayLit or Op.GetIterator or Op.GetIteratorLit or Op.IterNext or Op.IterClose
            or Op.IterCloseLit or Op.IterStep or Op.IterRest or Op.IterCloseIfNotDone or Op.IterCloseSilent
            or Op.ThrowIfNotObject or Op.Debugger or Op.CallSpread or Op.NewSpread
            or Op.LazyArguments or Op.ArgsLength or Op.ArgsElem or Op.ArgsForApply or Op.ArgsObject or Op.SaveThrow
            or Op.GetSuper or Op.SuperRefElem or Op.GetSuperElem or Op.SetSuper or Op.SetSuperElem
            or Op.PrivateGet or Op.PrivateSet or Op.PrivateIn => Shape.Shared,
        _ => Shape.Unknown,
    };

    /// <summary>The local an instruction the interpreter runs reads in the frame, beside the operands; -1 for none.</summary>
    private static int FrameRead(Instr ins) =>
        ins.Op is Op.IterStep or Op.IterRest or Op.IterCloseIfNotDone or Op.IterCloseSilent or Op.IterCloseLit ? ins.A : -1;

    /// <summary>The local such an instruction writes in the frame; -1 for none.</summary>
    private static int FrameWrite(Instr ins) => ins.Op is Op.IterStep or Op.IterRest ? ins.A : -1;

    /// <summary>Where control goes from an instruction: its jump target or -1, and whether the next one follows. A handler is entered by the interpreter.</summary>
    private static void Next(Instr ins, out int jump, out bool falls)
    {
        switch (ins.Op)
        {
            case Op.Return or Op.ReturnUndef or Op.Throw or Op.Rethrow or Op.ThrowError or Op.ThrowConstAssign or Op.ThrowConstAssignLocal:
                jump = -1;
                falls = false;
                break;
            case Op.Jmp or Op.JmpBack:
                jump = ins.A;
                falls = false;
                break;
            case Op.JmpIfFalse or Op.JmpIfTrue or Op.JmpIfFalseKeep or Op.JmpIfTrueKeep or Op.JmpIfNotNullishKeep or Op.JmpIfNotUndefKeep
                or Op.JmpNullishUndef or Op.JmpNullishUndef2 or Op.JmpIfStrictEq or Op.ForInNext or Op.IterNext:
                jump = ins.A;
                falls = true;
                break;
            default:
                jump = -1;
                falls = true;
                break;
        }
    }

    /// <summary>Checks the method for a range of <paramref name="code"/> (or all of it) against <paramref name="record"/>; throws <see cref="Fault"/>.</summary>
    internal static void Verify(FunctionCode code, Analysis a, SplitPlan? plan, int range, CutRecord record)
    {
        Interlocked.Increment(ref _checked);
        if (Find(code, a, plan, range, record) is { } fault)
        {
            Faults.Enqueue(fault);
            throw new Fault(fault);
        }
    }

    /// <summary>The first thing wrong with the method <paramref name="record"/> describes, or null.</summary>
    internal static string? Find(FunctionCode code, Analysis a, SplitPlan? plan, int range, CutRecord record)
    {
        int from = plan is null ? 0 : plan.Starts[range];
        int to = plan is null || range + 1 == plan.Starts.Length ? a.Ops.Length : plan.Starts[range + 1];
        string? fault = new Pass(code, a, from, to, record).Run();
        return fault is null ? null : "internal error: the compiled method for instructions " + from + " to " + to + " of " + code.Name + " " + fault;
    }

    private sealed class Pass(FunctionCode code, Analysis a, int from, int to, CutRecord record)
    {
        private readonly int _locals = a.Locals.Length;
        private readonly int _words = (a.Locals.Length + 63) / 64;
        private ulong[][] _live = [];
        private ulong[] _handlers = [];
        private ulong?[]?[] _constants = [];

        internal string? Run()
        {
            for (int pc = 0; pc < a.Ops.Length; pc++)
            {
                if (a.Stack[pc] is not null && ShapeOf(a.Ops[pc].Op) == Shape.Unknown)
                {
                    return "has " + a.Ops[pc].Op + " at " + pc + ", which the check of compiled methods does not know";
                }
            }

            Liveness();
            Constants();
            return Locals() ?? Claims();
        }

        private static bool Live(ulong[] set, int local) => (set[local >> 6] & (1UL << local)) != 0;

        /// <summary>
        /// The locals read later, from each instruction. Unlike <see cref="Analysis.LiveIn"/> this counts the reads the interpreter does
        /// in the frame, and takes every instruction for one that may throw into any handler of the function.
        /// </summary>
        private void Liveness()
        {
            _live = new ulong[a.Ops.Length + 1][];
            for (int pc = 0; pc <= a.Ops.Length; pc++)
            {
                _live[pc] = new ulong[_words];
            }

            _handlers = new ulong[_words];
            var handlers = new List<int>();
            for (int pc = 0; pc < a.Ops.Length; pc++)
            {
                if (a.Stack[pc] is not null && a.Ops[pc].Op == Op.TryEnter)
                {
                    handlers.Add(a.Ops[pc].A);
                }
            }

            var live = new ulong[_words];
            for (bool changed = true; changed;)
            {
                changed = false;
                foreach (int handler in handlers)
                {
                    for (int w = 0; w < _words; w++)
                    {
                        _handlers[w] |= _live[handler][w];
                    }
                }

                for (int pc = a.Ops.Length - 1; pc >= 0; pc--)
                {
                    if (a.Stack[pc] is null)
                    {
                        continue;
                    }

                    Instr ins = a.Ops[pc];
                    Next(ins, out int jump, out bool falls);
                    for (int w = 0; w < _words; w++)
                    {
                        live[w] = (jump >= 0 ? _live[jump][w] : 0) | (falls ? _live[pc + 1][w] : 0);
                    }

                    switch (ins.Op)
                    {
                        case Op.StoreLocal or Op.SetLocal:
                            live[ins.A >> 6] &= ~(1UL << ins.A);
                            break;
                        case Op.InitLocalTdz:
                            for (int i = ins.A; i < ins.A + ins.B; i++)
                            {
                                live[i >> 6] &= ~(1UL << i);
                            }

                            break;
                        // A checked store reads the local first.
                        case Op.LoadLocal or Op.LoadLocalChecked or Op.StoreLocalChecked or Op.ThrowConstAssignLocal:
                            live[ins.A >> 6] |= 1UL << ins.A;
                            break;
                        default:
                            if (FrameRead(ins) is >= 0 and int read)
                            {
                                live[read >> 6] |= 1UL << read;
                            }

                            break;
                    }

                    for (int w = 0; w < _words; w++)
                    {
                        live[w] |= _handlers[w];
                        if (live[w] != _live[pc][w])
                        {
                            _live[pc][w] = live[w];
                            changed = true;
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Which operands hold a known constant before each instruction, on every way there. This is a fact of the bytecode, whichever
        /// method or tier ran the instructions before, so it is worked out over the whole function.
        /// </summary>
        private void Constants()
        {
            _constants = new ulong?[]?[a.Ops.Length];
            var work = new Stack<int>();
            Reach(0, []);
            for (int pc = 0; pc < a.Ops.Length; pc++)
            {
                if (a.Stack[pc] is not null && a.Ops[pc].Op == Op.TryEnter && a.Stack[a.Ops[pc].A] is { } handler)
                {
                    // A handler starts with what the frame holds: nothing is known of it.
                    Reach(a.Ops[pc].A, new ulong?[handler.Length]);
                }
            }

            while (work.Count > 0)
            {
                int pc = work.Pop();
                Next(a.Ops[pc], out int jump, out bool falls);
                if (jump >= 0 && a.Stack[jump] is not null)
                {
                    Reach(jump, After(pc, jump, jumps: true));
                }

                if (falls && pc + 1 < a.Ops.Length && a.Stack[pc + 1] is not null)
                {
                    Reach(pc + 1, After(pc, pc + 1, jumps: false));
                }
            }

            void Reach(int pc, ulong?[] state)
            {
                if (_constants[pc] is not { } old)
                {
                    _constants[pc] = state;
                    work.Push(pc);
                    return;
                }

                bool changed = false;
                for (int i = 0; i < old.Length && i < state.Length; i++)
                {
                    if (old[i] is not null && old[i] != state[i])
                    {
                        old[i] = null;
                        changed = true;
                    }
                }

                if (changed)
                {
                    work.Push(pc);
                }
            }
        }

        /// <summary>The constants among the operands when the instruction at <paramref name="pc"/> has gone on to <paramref name="target"/>.</summary>
        private ulong?[] After(int pc, int target, bool jumps)
        {
            Instr ins = a.Ops[pc];
            ulong?[] before = _constants[pc]!;
            int d = a.Stack[pc]!.Length;
            var after = new ulong?[a.Stack[target]!.Length];
            Shape shape = ShapeOf(ins.Op);
            if (shape == Shape.Shared)
            {
                return after;
            }

            int lowest = shape switch
            {
                Shape.Push => d,
                Shape.Top1 => d - 1,
                Shape.Top2 => d - 2,
                Shape.Top3 => d - 3,
                Shape.Top4 => d - 4,
                Shape.Call => d - ins.A - 2,
                Shape.New => d - ins.A - 1,
                _ => int.MaxValue,
            };

            // The number a number already is: these leave it alone.
            if (ins.Op is Op.Plus or Op.ToNumeric && a.Stack[pc]![d - 1] == Kind.Number)
            {
                lowest = int.MaxValue;
            }

            for (int i = 0; i < after.Length && i < before.Length && i < lowest; i++)
            {
                after[i] = before[i];
            }

            switch (ins.Op)
            {
                case Op.PushUndef:
                    Set(d, JsValue.Undefined.Bits);
                    break;
                case Op.PushNull:
                    Set(d, JsValue.Null.Bits);
                    break;
                case Op.PushTrue or Op.PushFalse:
                    Set(d, JsValue.FromBoolean(ins.Op == Op.PushTrue).Bits);
                    break;
                case Op.PushInt:
                    Set(d, JsValue.FromNumber(ins.A).Bits);
                    break;
                case Op.PushConst:
                    Set(d, code.Consts[ins.A].IsNumber ? code.Consts[ins.A].Bits : null);
                    break;
                // -1 in the source is 1 and a negation.
                case Op.Neg:
                    Set(d - 1, a.Stack[pc]![d - 1] == Kind.Number && before[d - 1] is { } number ? JsValue.FromNumber(-JsValue.NumberFrom(number)).Bits : null);
                    break;
                case Op.Dup:
                    Set(d, before[d - 1]);
                    break;
                case Op.DupUnder:
                    Set(d, before[d - 2]);
                    break;
                case Op.Dup2:
                    Set(d, before[d - 2]);
                    Set(d + 1, before[d - 1]);
                    break;
                // An assignment leaves the value assigned.
                case Op.SetProp:
                    Set(d - 2, before[d - 1]);
                    break;
                case Op.SetElem:
                    Set(d - 3, before[d - 1]);
                    break;
                // The receiver stays, above the method.
                case Op.GetMethod:
                    Set(d, before[d - 1]);
                    break;
                case Op.GetElemMethod:
                    Set(d - 1, before[d - 2]);
                    break;
                // The way to the target leaves undefined where the operand was.
                case Op.JmpNullishUndef when jumps:
                    Set(d - 1, null);
                    break;
                case Op.JmpNullishUndef2 when jumps:
                    Set(d - 2, null);
                    break;
            }

            return after;

            void Set(int slot, ulong? bits)
            {
                if (slot >= 0 && slot < after.Length)
                {
                    after[slot] = bits;
                }
            }
        }

        /// <summary>
        /// Follows the method from each of its entries with, for every local, whether the method holds nothing of it, the same as the
        /// frame, or something newer, and looks at every way out with that.
        /// </summary>
        private string? Locals()
        {
            var state = new byte[]?[a.Ops.Length];
            var work = new Stack<int>();
            var through = new HashSet<(int, int)>(record.WrittenThrough);
            ILookup<int, int> reloaded = record.Reloaded.ToLookup(x => x.At, x => x.Local);
            ILookup<int, (int From, int To)> spilled = record.Spills.Where(x => x.At >= 0).ToLookup(x => x.At, x => (x.From, x.To));

            if (record.EntersAtStart)
            {
                if (from != 0)
                {
                    return "is entered by a call, and does not begin the function";
                }

                // The frame's locals are undefined, and so are the method's, but for those it keeps as numbers.
                var start = new byte[_locals];
                for (int i = 0; i < _locals; i++)
                {
                    start[i] = a.Locals[i] == Kind.Number ? InFrame : Same;
                }

                Reach(0, start);
            }

            foreach ((int pc, int operands, bool[] locals) in record.Entries)
            {
                if (pc < from || pc >= to || a.Stack[pc] is not { } stack)
                {
                    return "has an entry at " + pc + ", which it does not hold";
                }

                if (operands != stack.Length)
                {
                    return "takes over " + operands + " operands at its entry " + pc + ", where " + stack.Length + " are on the stack";
                }

                var entry = new byte[_locals];
                for (int i = 0; i < _locals; i++)
                {
                    entry[i] = locals[i] ? Same : InFrame;
                }

                Reach(pc, entry);
            }

            while (work.Count > 0)
            {
                int pc = work.Pop();
                Instr ins = a.Ops[pc];
                byte[] s = (byte[])state[pc]!.Clone();
                int d = a.Stack[pc]!.Length;

                // Whatever throws here, a handler goes on with the frame as it is.
                for (int i = 0; i < _locals; i++)
                {
                    if ((s[i] & Newer) != 0 && Live(_handlers, i))
                    {
                        return "holds local " + i + " newer than the frame at " + pc + ", where a handler that reads it may be entered";
                    }
                }

                Shape shape = ShapeOf(ins.Op);
                if (Analysis.Leaves(ins.Op))
                {
                    // The interpreter runs the instruction itself.
                    if (Exit(pc, s, _live[pc], d, spilled) is { } fault)
                    {
                        return fault;
                    }

                    continue;
                }

                if (ins.Op is Op.Call or Op.New)
                {
                    // The callee may run in the interpreter, which then goes on after the call.
                    if (Exit(pc, s, _live[pc + 1], d, spilled) is { } fault)
                    {
                        return fault;
                    }
                }
                else if ((shape == Shape.Shared && !record.InPlace.Contains(pc)) || ins.Op == Op.TryEnter)
                {
                    int needed = shape == Shape.Shared ? d : d - ins.B;
                    if (!Covers(spilled[pc], needed))
                    {
                        return "does not store all " + needed + " operands in the frame for " + ins.Op + " at " + pc;
                    }
                }

                switch (ins.Op)
                {
                    case Op.LoadLocal or Op.LoadLocalChecked:
                        if (Read(pc, s, ins.A) is { } unread)
                        {
                            return unread;
                        }

                        break;
                    case Op.StoreLocal or Op.SetLocal or Op.StoreLocalChecked:
                        // A checked store reads the local first.
                        if (ins.Op == Op.StoreLocalChecked && Read(pc, s, ins.A) is { } unreadChecked)
                        {
                            return unreadChecked;
                        }

                        s[ins.A] = through.Contains((pc, ins.A)) ? Same : Newer;
                        break;
                    case Op.InitLocalTdz:
                        for (int i = ins.A; i < ins.A + ins.B; i++)
                        {
                            s[i] = through.Contains((pc, i)) ? Same : Newer;
                        }

                        break;
                }

                if (shape == Shape.Shared)
                {
                    if (FrameRead(ins) is >= 0 and int read && (s[read] & Newer) != 0)
                    {
                        return "holds local " + read + " newer than the frame at " + pc + ", where " + ins.Op + " reads it there";
                    }

                    if (FrameWrite(ins) is >= 0 and int written)
                    {
                        s[written] = InFrame;
                    }

                    foreach (int local in reloaded[pc])
                    {
                        if ((s[local] & Newer) != 0)
                        {
                            return "reads local " + local + " back from the frame after " + pc + ", over a newer value";
                        }

                        s[local] = Same;
                    }
                }

                Next(ins, out int jump, out bool falls);
                if ((jump >= 0 ? Go(pc, jump, s) : null) is { } jumpFault)
                {
                    return jumpFault;
                }

                if ((falls ? Go(pc, pc + 1, s) : null) is { } fallFault)
                {
                    return fallFault;
                }
            }

            return null;

            void Reach(int pc, byte[] incoming)
            {
                if (state[pc] is not { } old)
                {
                    state[pc] = incoming;
                    work.Push(pc);
                    return;
                }

                bool changed = false;
                for (int i = 0; i < old.Length; i++)
                {
                    if ((old[i] | incoming[i]) != old[i])
                    {
                        old[i] |= incoming[i];
                        changed = true;
                    }
                }

                if (changed)
                {
                    work.Push(pc);
                }
            }

            string? Go(int pc, int target, byte[] s)
            {
                if (target >= from && target < to)
                {
                    Reach(target, (byte[])s.Clone());
                    return null;
                }

                // Out of the method: the next one, or the interpreter, goes on at the target with the frame.
                int at = record.Crossings.FindIndex(x => x.Target == target);
                if (at < 0)
                {
                    return "goes from " + pc + " to " + target + " outside it, and has no way out to there";
                }

                if (!Covers(record.Spills.Where(x => x.At < 0 && x.Target == target).Select(x => (x.From, x.To)), a.Stack[target]!.Length))
                {
                    return "does not store all " + a.Stack[target]!.Length + " operands in the frame on its way out to " + target;
                }

                return Leave(s, record.Crossings[at].Locals, _live[target], "on its way out from " + pc + " to " + target);
            }
        }

        private static string? Read(int pc, byte[] s, int local) =>
            (s[local] & InFrame) != 0 ? "reads local " + local + " at " + pc + ", which an entry on a way there did not take over" : null;

        private string? Exit(int pc, byte[] s, ulong[] live, int operands, ILookup<int, (int From, int To)> spilled)
        {
            if (!Covers(spilled[pc], operands))
            {
                return "does not store all " + operands + " operands in the frame where it leaves for the interpreter at " + pc;
            }

            return Leave(s, record.ExitLocals, live, "where it leaves for the interpreter at " + pc);
        }

        /// <summary>A way out that stores <paramref name="stored"/>, with the locals as in <paramref name="s"/> and <paramref name="live"/> read afterwards.</summary>
        private string? Leave(byte[] s, bool[] stored, ulong[] live, string where)
        {
            for (int i = 0; i < _locals; i++)
            {
                if (!Live(live, i))
                {
                    continue;
                }

                if (stored[i] && (s[i] & InFrame) != 0)
                {
                    return "stores local " + i + " " + where + ", which it never took over and which is read later";
                }

                if (!stored[i] && (s[i] & Newer) != 0)
                {
                    return "leaves local " + i + " behind " + where + ", which is newer than the frame and read later";
                }
            }

            return null;
        }

        private static bool Covers(IEnumerable<(int From, int To)> spills, int operands)
        {
            var seen = new bool[Math.Max(operands, 0)];
            foreach ((int first, int end) in spills)
            {
                for (int i = Math.Max(first, 0); i < end && i < seen.Length; i++)
                {
                    seen[i] = true;
                }
            }

            return Array.TrueForAll(seen, x => x);
        }

        /// <summary>Every operand the translator took for a constant is that constant there, on every way.</summary>
        private string? Claims()
        {
            var last = new Dictionary<int, int>();
            foreach ((int first, int end) in record.Covered)
            {
                last[first] = end;
            }

            foreach ((int at, int edge, int target, int slot, ulong bits) in record.Constants)
            {
                if (at >= 0 && edge < 0)
                {
                    if (_constants[at] is not { } before || slot >= before.Length || before[slot] != bits)
                    {
                        return Wrong("at " + at);
                    }

                    continue;
                }

                // On the way from one instruction to another: out of the translated instruction, or out of the method from anywhere in it.
                int goal = at >= 0 ? edge : target;
                int begin = at >= 0 ? at : from;
                int end = at >= 0 ? last.GetValueOrDefault(at, at) : to - 1;
                bool any = false;
                for (int pc = begin; pc <= end; pc++)
                {
                    if (_constants[pc] is null)
                    {
                        continue;
                    }

                    Next(a.Ops[pc], out int jump, out bool falls);
                    foreach ((bool goes, bool jumps) in new[] { (jump == goal, true), (falls && pc + 1 == goal, false) })
                    {
                        if (goes)
                        {
                            any = true;
                            ulong?[] after = After(pc, goal, jumps);
                            if (slot >= after.Length || after[slot] != bits)
                            {
                                return Wrong("on the way from " + pc + " to " + goal);
                            }
                        }
                    }
                }

                if (!any && at >= 0)
                {
                    return Wrong("on a way from " + at + " to " + goal + " that does not exist");
                }

                string Wrong(string where) => "takes operand " + slot + " for a constant " + where + ", where it need not be one";
            }

            return null;
        }
    }
}
