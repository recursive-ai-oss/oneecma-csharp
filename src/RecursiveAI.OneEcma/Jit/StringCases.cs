using System.Reflection;
using System.Reflection.Emit;

namespace RecursiveAI.OneEcma.Jit;

// A SWITCH OVER STRINGS AS ONE JUMP.
//
// The bytecode compiler writes a switch as one group per case, in source order: LoadLocal value, PushConst label, JmpIfStrictEq body.
// Groups that follow each other on the same local, with string constants as labels, are translated together: by length, then by the
// character that tells the labels of that length apart best, then one comparison with the only label left. A string constant has no
// side effect and no two different texts are equal, so asking in another order cannot be seen; of two cases with the same text the
// first wins. A label that does not fit (a number, null, a variable or a call) ends the run and is translated by itself; a later run
// of strings is one jump again.
//
// Comparing strings charges nothing below Agent.LongTextChars, so labels of that length stay out. A value that is a rope is charged for
// by the first string case that looks at it, and flattened by the first label of its length: CaseText does both at the first case.
//
// The texts are part of the compiled method, so they are part of its key (CodeCache.Key), found by the same Analysis.CaseText.

internal sealed partial class Analysis
{
    /// <summary>Consecutive cases of a switch whose labels are strings.</summary>
    internal sealed class StringCases
    {
        /// <summary>The first instruction, and the one after the last.</summary>
        internal int Start;
        internal int End;

        /// <summary>The local that holds the value of the switch.</summary>
        internal int Local;

        /// <summary>Each text once, with the target of the first case that has it.</summary>
        internal List<(string Text, int Target)> Labels = [];
    }

    /// <summary>Longer runs are taken in pieces: a run is never cut, and the JIT optimizes no method of more than 2,000 blocks (SplitPlan).</summary>
    private const int MaxCases = 128;

    private Dictionary<int, StringCases>? _cases;
    private bool[] _insideCases = [];

    /// <summary>The runs of string cases, by their first instruction.</summary>
    private Dictionary<int, StringCases> Cases => _cases ??= FindCases();

    internal StringCases? CasesAt(int pc) => Cases.GetValueOrDefault(pc);

    /// <summary>Whether a cut before <paramref name="pc"/> would go through a run of cases.</summary>
    internal bool InsideCases(int pc) => Cases.Count > 0 && _insideCases[pc];

    /// <summary>The text when the instruction at <paramref name="pc"/> pushes the label of a case that compiled code may compare in place, else null.</summary>
    internal static string? CaseText(FunctionCode code, int pc) =>
        code.Ops[pc].Op == Op.PushConst && pc + 1 < code.Ops.Length && code.Ops[pc + 1].Op == Op.JmpIfStrictEq
            && code.Consts[code.Ops[pc].A].Ref is string { Length: < Agent.LongTextChars } text ? text : null;

    private Dictionary<int, StringCases> FindCases()
    {
        var found = new Dictionary<int, StringCases>();
        _insideCases = new bool[Ops.Length];
        for (int pc = 0; pc + 2 < Ops.Length; pc++)
        {
            // A local that always holds a number equals no string: nothing to gain.
            if (Stack[pc] is null || Ops[pc].Op != Op.LoadLocal || Locals[Ops[pc].A] != Kind.Any)
            {
                continue;
            }

            var run = new StringCases { Start = pc, End = pc, Local = Ops[pc].A };
            var seen = new HashSet<string>();
            for (int at = pc; at + 2 < Ops.Length && Ops[at].Op == Op.LoadLocal && Ops[at].A == run.Local && (at == pc || !IsTarget[at])
                && !IsTarget[at + 1] && !IsTarget[at + 2] && run.Labels.Count < MaxCases && CaseText(_code, at + 1) is { } text; at += 3)
            {
                if (seen.Add(text))
                {
                    run.Labels.Add((text, Ops[at + 2].A));
                }

                run.End = at + 3;
            }

            if (run.End > pc)
            {
                found.Add(pc, run);
                Array.Fill(_insideCases, true, pc + 1, run.End - pc - 1);
                pc = run.End - 1;
            }
        }

        return found;
    }
}

internal sealed partial class Translator
{
    private static readonly MethodInfo TextLength = typeof(string).GetProperty(nameof(string.Length))!.GetMethod!;
    private static readonly MethodInfo TextChar = typeof(string).GetProperty("Chars")!.GetMethod!;
    private static readonly MethodInfo TextEquals = typeof(string).GetMethod("op_Equality")!;

    /// <summary>The text a switch is about, and the length or character it is told apart by.</summary>
    private LocalBuilder? _subject;
    private LocalBuilder? _mark;

    /// <summary>Emits a run of string cases; returns the last instruction it covers.</summary>
    private int Cases(Analysis.StringCases run, Kind[] s)
    {
        LocalBuilder text = _subject ??= _il.DeclareLocal(typeof(string));
        Label none = _il.DefineLabel();
        Label flat = _il.DefineLabel();
        Label other = _il.DefineLabel();
        LocalBuilder value = _locals[run.Local]!;
        _il.Emit(OpCodes.Ldloc, value);
        _il.Emit(OpCodes.Ldfld, ValueRef);
        _il.Emit(OpCodes.Isinst, typeof(string));
        _il.Emit(OpCodes.Stloc, text);
        _il.Emit(OpCodes.Ldloc, text);
        _il.Emit(OpCodes.Brfalse, other);
        _il.MarkLabel(flat);

        // A target that expects operands of a wider kind gets them on the way.
        var ways = new Dictionary<int, Label>();
        var labels = new List<(string Text, Label To)>();
        foreach ((string label, int target) in run.Labels)
        {
            if (!ways.TryGetValue(target, out Label way))
            {
                ways[target] = way = Converts(s, target) ? _il.DefineLabel() : To(target);
            }

            labels.Add((label, way));
        }

        // The case of a repeated label is never taken, but it is a jump in the bytecode: when it leaves this method, the way out is there
        // for CutCheck to find like any other.
        for (int pc = run.Start + 2; pc < run.End; pc += 3)
        {
            _ = To(_a.Ops[pc].A);
        }

        _il.Emit(OpCodes.Ldloc, text);
        _il.Emit(OpCodes.Callvirt, TextLength);
        Choose([.. labels.GroupBy(l => l.Text.Length).OrderBy(g => g.Key).Select(g => (g.Key, g.ToList()))], none, ofLength: true);
        foreach ((int target, Label way) in ways)
        {
            if (Converts(s, target))
            {
                _il.MarkLabel(way);
                Goto(s, target);
            }
        }

        // No string, or one still to be put together, which charges and can stop the script, at the first case. Out of the way, after the
        // jumps: the runtime compiles this method without a profile and keeps the order it is written in.
        _il.MarkLabel(other);
        Position(run.Start + 2);
        _il.Emit(OpCodes.Ldloc, value);
        _il.Emit(OpCodes.Ldloc, _fc);
        Int(run.Start);
        Int(run.End);
        Call(nameof(Vm.Jit.CaseText));
        _il.Emit(OpCodes.Stloc, text);
        _il.Emit(OpCodes.Ldloc, text);
        _il.Emit(OpCodes.Brtrue, flat);
        _il.MarkLabel(none);
        return Fall(run.End - 1, run.End);
    }

    /// <summary>With a length or a character on the IL stack: goes to what is left to ask for it, or to <paramref name="none"/>.</summary>
    private void Choose((int Mark, List<(string Text, Label To)> Labels)[] groups, Label none, bool ofLength)
    {
        // Settled here: the only label with this character when that is all of it, and the empty text.
        static bool Settled(List<(string Text, Label To)> labels, bool ofLength) => labels.Count == 1 && labels[0].Text.Length == (ofLength ? 0 : 1);
        Label[] ways = [.. groups.Select(g => Settled(g.Labels, ofLength) ? g.Labels[0].To : _il.DefineLabel())];
        _mark ??= _il.DeclareLocal(typeof(int));
        _il.Emit(OpCodes.Stloc, _mark);
        Branches(groups, ways, 0, groups.Length, none);
        for (int i = 0; i < groups.Length; i++)
        {
            List<(string Text, Label To)> labels = groups[i].Labels;
            if (Settled(labels, ofLength))
            {
                continue;
            }

            _il.MarkLabel(ways[i]);
            _il.Emit(OpCodes.Ldloc, _subject!);
            if (labels.Count == 1)
            {
                _il.Emit(OpCodes.Ldstr, labels[0].Text);
                _il.Emit(OpCodes.Call, TextEquals);
                _il.Emit(OpCodes.Brtrue, labels[0].To);
                _il.Emit(OpCodes.Br, none);
                continue;
            }

            // The texts differ and are of one length, so some position has two characters or more.
            int at = Enumerable.Range(0, labels[0].Text.Length).MaxBy(p => labels.Select(l => l.Text[p]).Distinct().Count());
            Int(at);
            _il.Emit(OpCodes.Callvirt, TextChar);
            Choose([.. labels.GroupBy(l => l.Text[at]).OrderBy(g => g.Key).Select(g => ((int)g.Key, g.ToList()))], none, ofLength: false);
        }
    }

    /// <summary>Goes to the way of the group in [from, to) whose mark is in <see cref="_mark"/>: compares for a few, a jump table where they lie close, else halves.</summary>
    private void Branches((int Mark, List<(string Text, Label To)> Labels)[] groups, Label[] ways, int from, int to, Label none)
    {
        int count = to - from;
        int span = groups[to - 1].Mark - groups[from].Mark + 1;
        if (count > 3 && span > count * 8)
        {
            int half = (from + to) / 2;
            Label upper = _il.DefineLabel();
            _il.Emit(OpCodes.Ldloc, _mark!);
            Int(groups[half].Mark);
            _il.Emit(OpCodes.Bge, upper);
            Branches(groups, ways, from, half, none);
            _il.MarkLabel(upper);
            Branches(groups, ways, half, to, none);
            return;
        }

        if (count > 3)
        {
            var table = new Label[span];
            Array.Fill(table, none);
            for (int i = from; i < to; i++)
            {
                table[groups[i].Mark - groups[from].Mark] = ways[i];
            }

            _il.Emit(OpCodes.Ldloc, _mark!);
            Int(groups[from].Mark);
            _il.Emit(OpCodes.Sub);
            _il.Emit(OpCodes.Switch, table);
        }
        else
        {
            for (int i = from; i < to; i++)
            {
                _il.Emit(OpCodes.Ldloc, _mark!);
                Int(groups[i].Mark);
                _il.Emit(OpCodes.Beq, ways[i]);
            }
        }

        _il.Emit(OpCodes.Br, none);
    }
}
