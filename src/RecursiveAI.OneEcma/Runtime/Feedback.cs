using System.Numerics;
using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma;

// Type and call-target feedback for an optimizing compiler: what the interpreter and compiled code have seen at a site.
// Shapes at named property sites are not here: the inline caches already hold them (FunctionCode.Caches), and nothing is
// gathered twice. Arithmetic, comparison and element sites record only what leaves their fast path, so the fast path costs
// nothing: a site with nothing recorded has seen numbers (or dense arrays with number keys), or has not run.
// Feedback is a hint. Code that relies on it guards it, so a missing or stale entry costs speed and never correctness. It
// is invisible to script: nothing is charged, logged or thrown.

/// <summary>The types of values seen.</summary>
[Flags]
internal enum ValueTypes : byte
{
    None = 0,
    Number = 1,
    String = 2,
    Boolean = 4,
    Undefined = 8,
    Null = 16,
    Object = 32,
    Symbol = 64,
    BigInt = 128,
}

/// <summary>What element sites were given as receivers, apart from a dense array read or written with a number key.</summary>
[Flags]
internal enum ReceiverKinds : byte
{
    None = 0,

    /// <summary>An array with element storage, given a key that is not a number.</summary>
    Array = 1,

    /// <summary>An array that keeps its elements as ordinary properties.</summary>
    SparseArray = 2,
    TypedArray = 4,
    String = 8,
    Object = 16,

    /// <summary>A number, boolean, symbol, BigInt, undefined or null.</summary>
    Primitive = 32,
}

/// <summary>The script functions a call or <c>new</c> site has gone to.</summary>
internal sealed class CallSite
{
    internal const int MaxTargets = 4;

    /// <summary>In the order first seen, filled from the start. Cleared when the site becomes megamorphic.</summary>
    internal readonly FunctionCode?[] Targets = new FunctionCode?[MaxTargets];

    /// <summary>More than <see cref="MaxTargets"/> functions were seen.</summary>
    internal bool Megamorphic;

    /// <summary>The site has also called something that is not a script function (a built-in, a host function, a bound function).</summary>
    internal bool Native;

    internal void Saw(FunctionCode code)
    {
        if (Megamorphic)
        {
            return;
        }

        for (int i = 0; i < MaxTargets; i++)
        {
            if (ReferenceEquals(Targets[i], code))
            {
                return;
            }

            if (Targets[i] is null)
            {
                Targets[i] = code;
                return;
            }
        }

        Megamorphic = true;
        Array.Clear(Targets);
    }
}

internal sealed partial class FunctionCode
{
    // By position, each made when first needed. The low byte of Types is the left operand or the receiver, the high byte the
    // right operand or the key.
    private ushort[]? _types;
    private CallSite?[]? _calls;

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal void SawTypes(int pc, in JsValue left, in JsValue right) =>
        (_types ??= new ushort[Ops.Length])[pc] |= (ushort)((int)TypeOf(left) | ((int)TypeOf(right) << 8));

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal void SawType(int pc, in JsValue operand) => (_types ??= new ushort[Ops.Length])[pc] |= (ushort)TypeOf(operand);

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal void SawElement(int pc, in JsValue receiver, in JsValue key)
    {
        ReceiverKinds kind = receiver.Ref switch
        {
            JsArray a => a.Dense is null ? ReceiverKinds.SparseArray : ReceiverKinds.Array,
            JsTypedArray => ReceiverKinds.TypedArray,
            string or Rope => ReceiverKinds.String,
            JsObject => ReceiverKinds.Object,
            _ => ReceiverKinds.Primitive,
        };
        (_types ??= new ushort[Ops.Length])[pc] |= (ushort)((int)kind | ((int)TypeOf(key) << 8));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal void SawCall(int pc, FunctionCode target) => CallSiteAt(pc).Saw(target);

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal void SawNativeCall(int pc) => CallSiteAt(pc).Native = true;

    private CallSite CallSiteAt(int pc) => (_calls ??= new CallSite?[Ops.Length])[pc] ??= new CallSite();

    /// <summary>Drops what was recorded: call targets may belong to a realm that is being released.</summary>
    internal void ForgetFeedback()
    {
        _types = null;
        _calls = null;
    }

    // ---- reading ---------------------------------------------------------------------------------------------------

    /// <summary>The left (or only) operand's types at an arithmetic or relational site, beyond number with number.</summary>
    internal ValueTypes LeftTypes(int pc) => _types is { } t ? (ValueTypes)(byte)t[pc] : ValueTypes.None;

    internal ValueTypes RightTypes(int pc) => _types is { } t ? (ValueTypes)(t[pc] >> 8) : ValueTypes.None;

    internal ReceiverKinds Receivers(int pc) => _types is { } t ? (ReceiverKinds)(byte)t[pc] : ReceiverKinds.None;

    internal ValueTypes KeyTypes(int pc) => RightTypes(pc);

    internal CallSite? CallsAt(int pc) => _calls?[pc];

    /// <summary>
    /// The inline cache of the named property or global site at <paramref name="pc"/>; null when the instruction has none or has
    /// not run. A cache that exists and holds no shape, walk or cell has only seen what it cannot remember.
    /// </summary>
    internal PropCache? PropertyAt(int pc)
    {
        Instr ins = Ops[pc];
        int index = ins.Op switch
        {
            Op.GetProp or Op.GetMethod or Op.SetProp or Op.SetPropStrict or Op.LoadGlobal or Op.DefineField => ins.B,
            Op.StoreGlobal => ins.B >> 1,
            _ => -1,
        };
        return index >= 0 && index < Caches.Length ? Caches[index] : null;
    }

    private static ValueTypes TypeOf(in JsValue v) =>
        v.IsNumber ? ValueTypes.Number
        : v.Ref switch
        {
            string or Rope => ValueTypes.String,
            JsObject => ValueTypes.Object,
            JsSymbol => ValueTypes.Symbol,
            BigInteger => ValueTypes.BigInt,
            _ => v.IsUndefined ? ValueTypes.Undefined : v.IsNull ? ValueTypes.Null : ValueTypes.Boolean,
        };
}
