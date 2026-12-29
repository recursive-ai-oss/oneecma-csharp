using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Reflection.Emit;

namespace RecursiveAI.OneEcma.Jit.Opt;

/// <summary>A local of a method being written down.</summary>
internal sealed record Var(int Index, Type LocalType);

/// <summary>A place in it to jump to.</summary>
internal readonly record struct Target(int Index);

/// <summary>
/// The IL of an optimized method, written down before there is any: opcodes with numbers, locals, jump targets and members of the
/// engine's own types. Nothing of a running engine can be in it, which has two uses. It is the whole of what the method depends on, so
/// two that are equal are one method, whichever engine or realm asks, and only the first is compiled; and it can be assembled on any
/// thread.
/// </summary>
internal sealed class IlCode : IEquatable<IlCode>
{
    private enum Operand : byte
    {
        None,
        Int,
        Byte,
        Long,
        Double,
        Local,
        Target,
        Type,
        Field,
        Method,
        Mark,
        Try,
        Catch,
        EndTry,
    }

    private readonly record struct Line(OpCode Op, Operand Operand, long Number, object? Member);

    private readonly List<Line> _lines = [];
    private readonly List<Type> _locals = [];
    private readonly int _arity;
    private int _targets;
    private HashCode _hasher;
    private int? _hash;

    /// <summary>A method of the frameless form for <paramref name="arity"/> parameters.</summary>
    internal IlCode(int arity) => _arity = arity;

    internal Var DeclareLocal(Type type)
    {
        _locals.Add(type);
        _hasher.Add(type);
        return new Var(_locals.Count - 1, type);
    }

    internal Target DefineLabel() => new(_targets++);

    private void Add(OpCode op, Operand operand, long number = 0, object? member = null)
    {
        _lines.Add(new Line(op, operand, number, member));
        _hasher.Add(op.Value);
        _hasher.Add(number);
        _hasher.Add(member);
    }

    internal void MarkLabel(Target target) => Add(OpCodes.Nop, Operand.Mark, target.Index);

    // Set while inside a try block, which only a jump can leave: a return there stores its value and leaves for the return after the block.
    private (Var Value, Target Return)? _guarded;

    internal void BeginTry(Var result, Target ret)
    {
        Add(OpCodes.Nop, Operand.Try);
        _guarded = (result, ret);
    }

    internal void BeginCatch(Type type) => Add(OpCodes.Nop, Operand.Catch, 0, type);

    internal void EndTry()
    {
        Add(OpCodes.Nop, Operand.EndTry);
        _guarded = null;
    }

    internal void Emit(OpCode op)
    {
        if (op == OpCodes.Ret && _guarded is { } g)
        {
            Emit(OpCodes.Stloc, g.Value);
            Emit(OpCodes.Leave, g.Return);
            return;
        }

        Add(op, Operand.None);
    }

    internal void Emit(OpCode op, int v) => Add(op, Operand.Int, v);

    internal void Emit(OpCode op, byte v) => Add(op, Operand.Byte, v);

    internal void Emit(OpCode op, long v) => Add(op, Operand.Long, v);

    internal void Emit(OpCode op, double v) => Add(op, Operand.Double, BitConverter.DoubleToInt64Bits(v));

    internal void Emit(OpCode op, Var local) => Add(op, Operand.Local, local.Index);

    internal void Emit(OpCode op, Target target) => Add(op, Operand.Target, target.Index);

    internal void Emit(OpCode op, Type type) => Add(op, Operand.Type, 0, type);

    internal void Emit(OpCode op, FieldInfo field) => Add(op, Operand.Field, 0, field);

    internal void Emit(OpCode op, MethodInfo method) => Add(op, Operand.Method, 0, method);

    public bool Equals(IlCode? other) => other is not null && _arity == other._arity && _targets == other._targets
        && _locals.SequenceEqual(other._locals) && _lines.SequenceEqual(other._lines);

    public override bool Equals(object? obj) => Equals(obj as IlCode);

    public override int GetHashCode() => _hash ??= _hasher.ToHashCode();

    /// <summary>The method, or null when it is one the JIT would not optimize.</summary>
    [RequiresDynamicCode("Emits IL.")]
    internal DynamicMethod? Assemble(string name)
    {
        var parameters = new Type[4 + _arity];
        Array.Fill(parameters, typeof(JsValue));
        (parameters[0], parameters[1], parameters[2]) = (typeof(OptData), typeof(Agent), typeof(ScriptFunction));
        var method = new DynamicMethod(name, typeof(JsValue), parameters, typeof(IlCode).Module, skipVisibility: true);
        var il = new Emitter(method.GetILGenerator()) { LimitsLocals = false };
        LocalBuilder[] locals = [.. _locals.Select(il.DeclareLocal)];
        var targets = new Label[_targets];
        for (int i = 0; i < targets.Length; i++)
        {
            targets[i] = il.DefineLabel();
        }

        foreach (Line line in _lines)
        {
            switch (line.Operand)
            {
                case Operand.None:
                    il.Emit(line.Op);
                    break;
                case Operand.Int:
                    il.Emit(line.Op, (int)line.Number);
                    break;
                case Operand.Byte:
                    il.Emit(line.Op, (byte)line.Number);
                    break;
                case Operand.Long:
                    il.Emit(line.Op, line.Number);
                    break;
                case Operand.Double:
                    il.Emit(line.Op, BitConverter.Int64BitsToDouble(line.Number));
                    break;
                case Operand.Local:
                    il.Emit(line.Op, locals[line.Number]);
                    break;
                case Operand.Target:
                    il.Emit(line.Op, targets[line.Number]);
                    break;
                case Operand.Type:
                    il.Emit(line.Op, (Type)line.Member!);
                    break;
                case Operand.Field:
                    il.Emit(line.Op, (FieldInfo)line.Member!);
                    break;
                case Operand.Method:
                    il.Emit(line.Op, (MethodInfo)line.Member!);
                    break;
                case Operand.Try:
                    il.BeginExceptionBlock();
                    break;
                case Operand.Catch:
                    il.BeginCatchBlock((Type)line.Member!);
                    break;
                case Operand.EndTry:
                    il.EndExceptionBlock();
                    break;
                default:
                    il.MarkLabel(targets[line.Number]);
                    break;
            }
        }

        return il.JitOptimizes ? method : null;
    }
}
