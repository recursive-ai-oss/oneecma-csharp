using System.Reflection;
using System.Reflection.Emit;

namespace RecursiveAI.OneEcma.Jit;

/// <summary>
/// The IL of one method, counted as it is written: the .NET JIT decides by its size whether to optimize it, and counts exactly this
/// (dotnet/runtime v10.0.0 src/coreclr/jit/compiler.cpp:3713-3717, fgbasic.cpp:933-936).
/// Without a generator it only counts.
/// </summary>
internal sealed class Emitter(ILGenerator? il)
{
    private const int MaxBytes = 60_000;
    private const int MaxInstructions = 20_000;
    private const int MaxBlocks = 2_000;
    private const int MaxLocals = 2_000;
    private const int MaxReferences = 8_000;

    private int _instructions;
    private int _blocks;
    private int _locals;

    internal int Offset { get; private set; }

    /// <summary>Instructions that read or write a local or an argument.</summary>
    internal int References { get; private set; }

    /// <summary>
    /// About how many locals the JIT ends up with: three for a JsValue (itself and its two fields), for one of its own at every call that
    /// returns one, and one for each other call, which it mostly inlines. Over 1,024 it leaves values in memory.
    /// </summary>
    internal int JitLocals { get; private set; }

    /// <summary>Whether that count is a limit. A function short enough for the JIT to inline every helper stays in one piece.</summary>
    internal bool LimitsLocals { get; set; } = true;

    /// <summary>Whether the JIT optimizes the method. The blocks are counted a little high: labels and branches.</summary>
    internal bool JitOptimizes => Offset <= MaxBytes && _instructions <= MaxInstructions && References <= MaxReferences
        && _blocks <= MaxBlocks && _locals <= MaxLocals && (!LimitsLocals || JitLocals <= SplitPlan.MaxLocals);

    internal LocalBuilder DeclareLocal(Type type)
    {
        _locals++;
        JitLocals += type == typeof(JsValue) ? 3 : 1;
        return il is null ? new Counted(_locals - 1, type) : il.DeclareLocal(type);
    }

    /// <summary>Counts <paramref name="locals"/> more of the JIT's locals: those of a helper it compiles into the method.</summary>
    internal void Inlined(int locals) => JitLocals += locals;

    internal Label DefineLabel() => il is null ? default : il.DefineLabel();

    /// <summary>A try block; the label is where the code goes on after it.</summary>
    internal Label BeginExceptionBlock()
    {
        _blocks++;
        return il is null ? default : il.BeginExceptionBlock();
    }

    /// <summary>The generator ends the block before with a jump to the end.</summary>
    internal void BeginCatchBlock(Type type)
    {
        Count(OpCodes.Leave, 4);
        _blocks += 2;
        il?.BeginCatchBlock(type);
    }

    internal void EndExceptionBlock()
    {
        Count(OpCodes.Leave, 4);
        _blocks += 2;
        il?.EndExceptionBlock();
    }

    internal void MarkLabel(Label label) => il?.MarkLabel(label);

    internal void Emit(OpCode op)
    {
        Count(op, 0);
        il?.Emit(op);
    }

    internal void Emit(OpCode op, int v)
    {
        // The generator picks the shortest form of a constant (and of a local's number) itself.
        Count(op, v is >= -1 and <= 8 ? 0 : v is >= sbyte.MinValue and <= sbyte.MaxValue ? 1 : 4);
        il?.Emit(op, v);
    }

    /// <summary>An argument by its number.</summary>
    internal void Emit(OpCode op, byte v)
    {
        Count(op, 1);
        References++;
        il?.Emit(op, v);
    }

    internal void Emit(OpCode op, double v)
    {
        Count(op, 8);
        il?.Emit(op, v);
    }

    internal void Emit(OpCode op, long v)
    {
        Count(op, 8);
        il?.Emit(op, v);
    }

    internal void Emit(OpCode op, string text)
    {
        Count(op, 4);
        il?.Emit(op, text);
    }

    internal void Emit(OpCode op, LocalBuilder local)
    {
        Count(op, LocalOperand(op, local.LocalIndex));
        References++;
        il?.Emit(op, local);
    }

    internal void Emit(OpCode op, Type type)
    {
        Count(op, 4);
        il?.Emit(op, type);
    }

    internal void Emit(OpCode op, FieldInfo field)
    {
        Count(op, 4);
        il?.Emit(op, field);
    }

    internal void Emit(OpCode op, MethodInfo method)
    {
        Count(op, 4);
        JitLocals += method.ReturnType == typeof(JsValue) ? 3 : 1;
        il?.Emit(op, method);
    }

    internal void Emit(OpCode op, Label label)
    {
        Count(op, 4);
        _blocks += 2;
        il?.Emit(op, label);
    }

    internal void Emit(OpCode op, Label[] labels)
    {
        Count(op, 4 + (4 * labels.Length));
        _blocks++;
        il?.Emit(op, labels);
    }

    /// <summary>The generator writes the numbers 0 to 3 as part of the instruction, and up to 255 in one byte.</summary>
    private static int LocalOperand(OpCode op, int index) => index < 4 && op != OpCodes.Ldloca ? 0 : index < 256 ? 1 : 3;

    /// <summary>A local of a method that is only counted.</summary>
    private sealed class Counted(int index, Type type) : LocalBuilder
    {
        public override int LocalIndex => index;

        public override Type LocalType => type;

        public override bool IsPinned => false;
    }

    private void Count(OpCode op, int operand)
    {
        // The generator's long names of ldloc, ldloca and stloc become their short forms.
        Offset += (op == OpCodes.Ldloc || op == OpCodes.Stloc || op == OpCodes.Ldloca ? 1 : op.Size) + operand;
        _instructions++;
        if (op == OpCodes.Ldarg_1 || op == OpCodes.Ldarg_2 || op == OpCodes.Ldarg_3)
        {
            References++;
        }
    }
}
