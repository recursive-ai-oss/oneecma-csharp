using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma.Jit;

/// <summary>
/// Where a function too large for one method is cut. The .NET JIT compiles a method over any of its size limits without optimizing it
/// (60,000 bytes of IL, 20,000 IL instructions, 2,000 blocks, 8,000 references to locals and arguments: dotnet/runtime v10.0.0
/// src/coreclr/jit/compiler.h:9913-9917); the local references are the limit script functions meet first, at about 2,200 bytecode
/// instructions. Such a function becomes several methods over consecutive ranges of its bytecode (<see cref="SplitCode"/>).
/// </summary>
internal sealed class SplitPlan
{
    /// <summary>
    /// What the instructions of one method may take to begin with, below the JIT's limits by what a range adds: its entries, and
    /// storing and loading locals. What a range really takes is known once it is written (<see cref="Translator"/>), and then less is allowed.
    /// </summary>
    private const int MaxBytes = 50_000;

    private const int MaxReferences = 6_900;

    /// <summary>
    /// Of <see cref="Emitter.JitLocals"/>, for a whole function too: over it a function is cut although the JIT would still optimize it. The
    /// estimate leaves out what inlining adds, so this is below the JIT's own 1,024; measured on React, Vue and Preact page scripts
    /// (700 against 1,000 and no limit).
    /// </summary>
    internal const int MaxLocals = 700;

    /// <summary>The first instruction of each range, ascending, starting with 0.</summary>
    internal int[] Starts { get; }

    /// <summary>Instructions some other range jumps or falls to.</summary>
    internal bool[] IsCrossed { get; }

    /// <summary>Whether a range is so large that what it takes besides its instructions could bring it over the JIT's limits.</summary>
    internal bool NearLimits { get; }

    private SplitPlan(int[] starts, bool[] crossed, bool nearLimits)
    {
        NearLimits = nearLimits;
        Starts = starts;
        IsCrossed = crossed;
    }

    /// <summary>
    /// The cuts for <paramref name="a"/>, given what each instruction's translation takes (<paramref name="bytes"/>, <paramref name="references"/>).
    /// They depend on the bytecode alone, so every range can be translated on its own later. Of all ways to stay within the
    /// limits this takes the one whose cuts the fewest jumps go across, a jump in a loop counting ten times for each loop.
    /// <paramref name="scale"/> is the part of the limits to use.
    /// </summary>
    internal static SplitPlan Of(Analysis a, int[] bytes, int[] references, int[] locals, double scale)
    {
        double maxBytes = MaxBytes * scale;
        double maxReferences = MaxReferences * scale;
        double maxLocals = MaxLocals * 0.9 * scale;
        int n = a.Ops.Length;
        double[] weight = Weights(a);

        // across[c]: the weight of the jumps between an instruction before c and one from c on.
        var across = new double[n + 1];
        for (int pc = 0; pc < n; pc++)
        {
            if (a.Stack[pc] is not null)
            {
                a.Next(pc, out int jump, out bool falls);
                Edge(pc, jump);
                Edge(pc, falls ? pc + 1 : -1);
            }
        }

        for (int c = 1; c <= n; c++)
        {
            across[c] += across[c - 1];
        }

        // best[c]: the cheapest way to cut the instructions before c, with a cut at c; from[c]: the cut before it.
        var best = new double[n + 1];
        var from = new int[n + 1];
        var sumBytes = new long[n + 1];
        var sumReferences = new long[n + 1];
        var sumLocals = new long[n + 1];
        for (int pc = 0; pc < n; pc++)
        {
            sumBytes[pc + 1] = sumBytes[pc] + bytes[pc];
            sumReferences[pc + 1] = sumReferences[pc] + references[pc];
            sumLocals[pc + 1] = sumLocals[pc] + locals[pc];
        }

        // The candidates for the cut before c: the cuts within reach, cheapest first and each later than the one before it. What fits
        // only ever moves forward, so one leaves at the front when out of reach and at the back when a later cut is no dearer.
        var reach = new int[n + 1];
        int head = 0;
        int tail = 1;
        for (int c = 1; c <= n; c++)
        {
            best[c] = double.PositiveInfinity;
            if (c < n && !CanCut(a, c))
            {
                continue;
            }

            // The last cut stays even when the range from it does not fit.
            while (head < tail - 1 && !(sumBytes[c] - sumBytes[reach[head]] <= maxBytes && sumReferences[c] - sumReferences[reach[head]] <= maxReferences
                && sumLocals[c] - sumLocals[reach[head]] <= maxLocals))
            {
                head++;
            }

            from[c] = reach[head];

            // Operands on the stack are stored and loaded at every crossing, as locals are.
            best[c] = best[from[c]] + (c < n ? across[c] + (weight[c] * (1 + a.Stack[c]!.Length)) : 0);
            while (tail > head && best[reach[tail - 1]] >= best[c])
            {
                tail--;
            }

            reach[tail++] = c;
        }

        var starts = new List<int>();
        for (int c = from[n]; c > 0; c = from[c])
        {
            starts.Add(c);
        }

        starts.Add(0);
        starts.Reverse();
        int[] all = [.. starts];
        var crossed = new bool[n];
        for (int pc = 0; pc < n; pc++)
        {
            if (a.Stack[pc] is not null)
            {
                a.Next(pc, out int jump, out bool falls);
                Mark(pc, jump);
                Mark(pc, falls ? pc + 1 : -1);
            }
        }

        bool near = false;
        for (int i = 0; i < all.Length; i++)
        {
            int end = i + 1 < all.Length ? all[i + 1] : n;
            near |= sumBytes[end] - sumBytes[all[i]] > MaxBytes * 0.7 || sumReferences[end] - sumReferences[all[i]] > MaxReferences * 0.7;
        }

        return new SplitPlan(all, crossed, near);

        void Edge(int source, int target)
        {
            if (target >= 0)
            {
                across[Math.Min(source, target) + 1] += weight[source];
                across[Math.Max(source, target) + 1] -= weight[source];
            }
        }

        void Mark(int source, int target)
        {
            if (target >= 0 && RangeOf(all, source) != RangeOf(all, target))
            {
                crossed[target] = true;
            }
        }
    }

    internal static int RangeOf(int[] starts, int pc)
    {
        int i = Array.BinarySearch(starts, pc);
        return i >= 0 ? i : ~i - 1;
    }

    /// <summary>
    /// A comparison and the jump it feeds are translated as one, and so are the string cases of a switch: they stay together. A cut may fall between <c>typeof</c> and the
    /// literal it is compared with: the translator then writes each instruction on its own (<see cref="Translator"/>).
    /// </summary>
    private static bool CanCut(Analysis a, int c) =>
        a.Stack[c] is not null && !a.InsideCases(c) && (a.IsTarget[c] || a.Ops[c].Op != Op.JmpIfFalse || a.Stack[c - 1] is null || !Analysis.IsCompare(a.Ops[c - 1].Op));

    /// <summary>1 outside loops, times ten for each loop around the instruction, up to four.</summary>
    private static double[] Weights(Analysis a)
    {
        var last = new Dictionary<int, int>();
        for (int pc = 0; pc < a.Ops.Length; pc++)
        {
            if (a.Stack[pc] is not null && a.Ops[pc].Op == Op.JmpBack)
            {
                last[a.Ops[pc].A] = pc;
            }
        }

        var weight = new double[a.Ops.Length + 1];
        Array.Fill(weight, 1);
        foreach ((int header, int end) in last)
        {
            for (int pc = header; pc <= end; pc++)
            {
                weight[pc] = Math.Min(weight[pc] * 10, 10_000);
            }
        }

        return weight;
    }
}

/// <summary>
/// The compiled form of a function made of several methods: runs the range that holds the frame's position until one returns a
/// value or leaves for the interpreter. A range that jumps out of itself leaves the frame as an exit does (operands, the locals
/// still needed, position, stack pointer) and returns <see cref="Vm.Jit.Continue"/>. The ranges that had run before are compiled
/// before the function is put to use, any other when it is first entered; until that one is ready the interpreter runs it. Like every compiled method, this is shared by all engines that run the same
/// bytecode, so it keeps nothing of the engine that asked for it.
/// </summary>
[RequiresDynamicCode("Emits IL; callers check RuntimeFeature.IsDynamicCodeSupported.")]
internal sealed class SplitCode
{
    private readonly SplitPlan _plan;

    /// <summary>Where the function is cut.</summary>
    internal SplitPlan Plan => _plan;

    /// <summary>Whether the call sites of its methods call frameless functions directly (<see cref="Translator.Translate(FunctionCode, Analysis, bool)"/>).</summary>
    internal bool Direct => _direct;

    private readonly bool _direct;

    private readonly ushort[] _rangeOf;
    private readonly CompiledCode?[] _ranges;
    private readonly int[] _asked;

    // The ranges a function runs through are asked for soon after each other. It refers to the code it was made from, so it is not kept.
    private readonly WeakReference<Analysis> _analysis;

    // The guesses the whole function was planned with: a range compiled later makes the same ones.
    private readonly GuessPlan _guesses;

    internal SplitCode(FunctionCode code, Analysis a, SplitPlan plan, bool direct)
    {
        _guesses = a.Guesses;
        _plan = plan;
        _direct = direct;
        _analysis = new WeakReference<Analysis>(a);
        _rangeOf = new ushort[a.Ops.Length];
        for (int pc = 0; pc < _rangeOf.Length; pc++)
        {
            _rangeOf[pc] = (ushort)SplitPlan.RangeOf(plan.Starts, pc);
        }

        _ranges = new CompiledCode?[plan.Starts.Length];
        _asked = new int[plan.Starts.Length];
    }

    /// <summary>
    /// Compiles the ranges the interpreter has already run, the first one always, side by side, and calls <paramref name="ready"/> when all
    /// are there. A function put to use with only some of them leaves for the interpreter at each of the others until that one is compiled,
    /// and every compiled caller with it.
    /// </summary>
    internal void CompileWarm(FunctionCode code, Analysis a, bool background, Action ready)
    {
        var warm = new List<int>();
        for (int range = 0; range < _ranges.Length; range++)
        {
            if (range == 0 || HasRun(code, a, range))
            {
                _asked[range] = 1;
                warm.Add(range);
            }
        }

        int left = warm.Count;
        for (int i = 1; i < warm.Count; i++)
        {
            int range = warm[i];
            if (background)
            {
                ThreadPool.QueueUserWorkItem(_ => One(range));
            }
            else
            {
                One(range);
            }
        }

        One(0);

        void One(int range)
        {
            try
            {
                Compile(code, a, range);
            }
            // As in Request: the range just stays interpreted.
            catch (Exception e) when (background && e is not OutOfMemoryException and not CutCheck.Fault)
            {
            }

            if (Interlocked.Decrement(ref left) == 0)
            {
                ready();
            }
        }
    }

    /// <summary>Each range, for the profiler: the instructions it holds, from the first to before the last given, and its method, null while the interpreter still runs them.</summary>
    internal IEnumerable<(int From, int To, CompiledCode? Method)> Ranges()
    {
        for (int range = 0; range < _ranges.Length; range++)
        {
            yield return (_plan.Starts[range], range + 1 < _ranges.Length ? _plan.Starts[range + 1] : _rangeOf.Length, Volatile.Read(ref _ranges[range]));
        }
    }

    /// <summary>Whether the interpreter has run a property or global access in the range: it makes a site's cache when it first gets there.</summary>
    private bool HasRun(FunctionCode code, Analysis a, int range)
    {
        int end = range + 1 < _ranges.Length ? _plan.Starts[range + 1] : a.Ops.Length;
        for (int pc = _plan.Starts[range]; pc < end; pc++)
        {
            Instr ins = a.Ops[pc];
            int cache = ins.Op switch
            {
                Op.GetProp or Op.GetMethod or Op.SetProp or Op.LoadGlobal or Op.DefineField => ins.B,
                Op.StoreGlobal => ins.B >> 1,
                _ => -1,
            };
            if (cache >= 0 && code.Caches[cache] is not null)
            {
                return true;
            }
        }

        return false;
    }

    internal JsValue Run(Agent ag, Frame f, int entry)
    {
        if (entry < 0)
        {
            return Vm.Jit.Exit();
        }

        while (true)
        {
            int range = _rangeOf[entry];
            CompiledCode? code = Volatile.Read(ref _ranges[range]) ?? Request(ag, f.Code, range);
            if (code is null)
            {
                Profiling.Exit(f, ProfileExit.PartNotCompiled);
                return Vm.Jit.Exit();
            }

            JsValue result = code(ag, f, entry);
            if (!Vm.Jit.IsContinue(result))
            {
                return result;
            }

            entry = f.Pc;
        }
    }

    /// <summary>Has a range translated, once; the code of the running frame is the same bytecode the plan was made from.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private CompiledCode? Request(Agent ag, FunctionCode code, int range)
    {
        if (Interlocked.Exchange(ref _asked[range], 1) != 0)
        {
            return null;
        }

        if (!_analysis.TryGetTarget(out Analysis? a))
        {
            a = Analysis.Of(code)!;
            a.Guesses = _guesses;
            _analysis.SetTarget(a);
        }

        if (!ag.CompileInBackground)
        {
            Compile(code, a, range);
            return _ranges[range];
        }

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                Compile(code, a, range);
            }
            // An exception escaping a pool thread ends the process; the range just stays interpreted.
            catch (Exception e) when (e is not OutOfMemoryException and not CutCheck.Fault)
            {
            }
        });
        return null;
    }

    private void Compile(FunctionCode code, Analysis a, int range)
    {
        CompiledCode compiled = Translator.Translate(code, a, _plan, range, _direct);
        compiled(null!, null!, -1);
        Volatile.Write(ref _ranges[range], compiled);
    }
}
