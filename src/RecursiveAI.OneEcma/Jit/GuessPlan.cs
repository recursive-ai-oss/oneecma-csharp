namespace RecursiveAI.OneEcma.Jit;

/// <summary>What compiled code guesses at a site. Part of the key of a compiled method.</summary>
internal enum GuessKind : byte
{
    None,

    /// <summary>A call of one built-in: its function in <see cref="Guess.Builtin"/>; the constant is its <see cref="KnownBuiltin"/>.</summary>
    Builtin,

    /// <summary>
    /// <c>f.call(...)</c> of one built-in f: two cells, each as for <see cref="Builtin"/>, Function.prototype.call in the first and f in the second.
    /// </summary>
    CallOfBuiltin,
}

/// <summary>
/// Where the compiled forms of a function guess, what kind of guess each is, and the numbers they compile in. It holds no reference to
/// anything of an engine: the shapes and functions go into the cells of <see cref="FunctionCode.Guesses"/>, one or more per guess, at the
/// position the plan gives them. So the plan is as shareable as the bytecode, and it is part of the key the methods are shared by
/// (<see cref="CodeCache"/>): the same key means the same kinds and constants at the same sites and positions.
/// </summary>
internal sealed class GuessPlan
{
    /// <summary>No guess anywhere.</summary>
    internal static readonly GuessPlan None = new([], [], []);

    // One entry per cell, in the order of the instructions.
    private readonly int[] _pcs;
    private readonly GuessKind[] _kinds;
    private readonly int[] _constants;

    private GuessPlan(int[] pcs, GuessKind[] kinds, int[] constants) => (_pcs, _kinds, _constants) = (pcs, kinds, constants);

    /// <summary>How many cells the table has.</summary>
    internal int Count => _pcs.Length;

    /// <summary>The first cell of the instruction at <paramref name="pc"/> and how many follow each other there; false when it guesses nothing.</summary>
    internal bool At(int pc, out int cell, out int count)
    {
        cell = Array.BinarySearch(_pcs, pc);
        count = 0;
        if (cell < 0)
        {
            return false;
        }

        while (cell > 0 && _pcs[cell - 1] == pc)
        {
            cell--;
        }

        while (cell + count < _pcs.Length && _pcs[cell + count] == pc)
        {
            count++;
        }

        return true;
    }

    internal GuessKind KindOf(int cell) => _kinds[cell];

    /// <summary>The number compiled in for a cell: a slot, a built-in. What it means is the kind's business.</summary>
    internal int ConstantOf(int cell) => _constants[cell];

    /// <summary>Two words per cell, for the key of <see cref="CodeCache"/>. The position in the table is the order.</summary>
    internal void AddTo(Span<long> words)
    {
        for (int i = 0; i < _pcs.Length; i++)
        {
            words[2 * i] = (uint)_pcs[i] | ((long)_kinds[i] << 32);
            words[(2 * i) + 1] = _constants[i];
        }
    }

    /// <summary>
    /// What this engine guesses for <paramref name="code"/>, from what its caches hold now, with the cells to go with it. On the engine's
    /// own thread: a pool thread must not read the caches of a running script twice and get two answers.
    /// </summary>
    internal static GuessPlan Of(FunctionCode code, out Guess[] cells)
    {
        var found = new Builder();
        for (int pc = 0; pc < code.Ops.Length; pc++)
        {
            Find(code, pc, code.Ops[pc], found);
        }

        return found.Build(out cells);
    }

    /// <summary>
    /// Adds the guesses of one instruction: a case per kind of site, with <c>found.Add</c> once per cell, in the order the code is to ask
    /// them. <paramref name="ins"/> may be a fused instruction; the translator sees the plain one.
    /// </summary>
    private static void Find(FunctionCode code, int pc, Instr ins, Builder found)
    {
        if (ins.Op == Op.Call && code.SeenBuiltins is { } seen)
        {
            FindBuiltin(pc, ins.A, seen[pc], found);
        }
    }

    private static void FindBuiltin(int pc, int argc, object? seen, Builder found)
    {
        if (seen is NativeFunction fn && Builtins.ShortForms.Takes(fn.Known, argc))
        {
            found.Add(pc, GuessKind.Builtin, (int)fn.Known, new Guess { Builtin = fn });
        }
        else if (seen is CallOfBuiltin c && c.Builtin.Known != KnownBuiltin.CharCodeAt && Builtins.ShortForms.Takes(c.Builtin.Known, argc - 1))
        {
            found.Add(pc, GuessKind.CallOfBuiltin, (int)KnownBuiltin.FunctionCall, new Guess { Builtin = c.Call });
            found.Add(pc, GuessKind.CallOfBuiltin, (int)c.Builtin.Known, new Guess { Builtin = c.Builtin });
        }
    }

    /// <summary>Set by a test on the thread its engines run on: the cells made there are empty and match nothing, so that every guess fails.</summary>
    [ThreadStatic]
    internal static bool GuessWrong;

    private sealed class Builder
    {
        private readonly List<int> _pcs = [];
        private readonly List<GuessKind> _kinds = [];
        private readonly List<int> _constants = [];
        private readonly List<Guess> _cells = [];

        internal void Add(int pc, GuessKind kind, int constant, in Guess cell)
        {
            _pcs.Add(pc);
            _kinds.Add(kind);
            _constants.Add(constant);
            _cells.Add(cell);
        }

        internal GuessPlan Build(out Guess[] cells)
        {
            cells = GuessWrong ? new Guess[_cells.Count] : [.. _cells];
            return cells.Length == 0 ? None : new GuessPlan([.. _pcs], [.. _kinds], [.. _constants]);
        }
    }
}
