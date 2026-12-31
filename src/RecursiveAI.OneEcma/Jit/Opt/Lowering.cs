using System.Reflection;
using System.Reflection.Emit;

namespace RecursiveAI.OneEcma.Jit.Opt;

/// <summary>
/// The IL of the small operations optimized code is made of. Every guard branches to a label the caller gives, with nothing left on the
/// IL stack and nothing the script can observe done, so that the code there can give up the optimized method at that point.
/// A value in a local is read field by field (<c>ldloca</c> feeds only a field access), so that the JIT keeps the two fields in registers.
/// </summary>
internal sealed class Lowering(IlCode il)
{
    private const BindingFlags Members = BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    private Var? _bits;
    private Var? _reference;

    private Var Bits => _bits ??= il.DeclareLocal(typeof(ulong));

    private static readonly FieldInfo ValueRef = typeof(JsValue).GetField("Ref", Members)!;
    private static readonly FieldInfo ValueBits = typeof(JsValue).GetField("_bits", Members)!;
    private static readonly FieldInfo Slots = typeof(JsObject).GetField("Slots", Members)!;
    private static readonly MethodInfo DoubleOfBits = typeof(BitConverter).GetMethod(nameof(BitConverter.Int64BitsToDouble))!;

    /// <summary>The <c>Ref</c> field of the value in a local, on the IL stack.</summary>
    internal void Reference(Var value)
    {
        il.Emit(OpCodes.Ldloca, value);
        il.Emit(OpCodes.Ldfld, ValueRef);
    }

    /// <summary>The bits of the value in a local, on the IL stack.</summary>
    internal void ValueBitsOf(Var value)
    {
        il.Emit(OpCodes.Ldloca, value);
        il.Emit(OpCodes.Ldfld, ValueBits);
    }

    /// <summary><paramref name="to"/> = the object <paramref name="value"/> holds; to <paramref name="bail"/> when it holds none of the local's type.</summary>
    internal void ObjectOf(Var value, Var to, Target bail)
    {
        Reference(value);
        il.Emit(OpCodes.Isinst, to.LocalType);
        il.Emit(OpCodes.Stloc, to);
        il.Emit(OpCodes.Ldloc, to);
        il.Emit(OpCodes.Brfalse, bail);
    }

    /// <summary>
    /// With an array of values on the IL stack, leaves the address of one of them, bounds-checked as any array access. Written out
    /// rather than called: every call the JIT inlines adds locals, and a large method runs out of the number it will inline into.
    /// </summary>
    internal static void Element(IlCode il, int index)
    {
        il.Emit(OpCodes.Ldc_I4, index);
        il.Emit(OpCodes.Ldelema, typeof(JsValue));
    }

    private void SlotAddress(Var obj, int slot)
    {
        il.Emit(OpCodes.Ldloc, obj);
        il.Emit(OpCodes.Ldfld, Slots);
        Element(il, slot);
    }

    /// <summary><paramref name="to"/> = slot <paramref name="slot"/> of a guarded object. The array access stays bounds-checked.</summary>
    internal void LoadSlot(Var obj, int slot, Var to)
    {
        SlotAddress(obj, slot);
        Load(to);
    }

    /// <summary>
    /// <paramref name="to"/> = the value at the address on the IL stack. Field by field, and never as a whole element: for a value
    /// read whole out of an array the JIT sets aside a temporary of its own at every such place, all cleared on every entry.
    /// </summary>
    internal void Load(Var to)
    {
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Ldfld, ValueRef);
        _reference ??= il.DeclareLocal(typeof(object));
        il.Emit(OpCodes.Stloc, _reference);
        il.Emit(OpCodes.Ldfld, ValueBits);
        il.Emit(OpCodes.Stloc, Bits);
        il.Emit(OpCodes.Ldloca, to);
        il.Emit(OpCodes.Ldloc, _reference);
        il.Emit(OpCodes.Stfld, ValueRef);
        il.Emit(OpCodes.Ldloca, to);
        il.Emit(OpCodes.Ldloc, Bits);
        il.Emit(OpCodes.Stfld, ValueBits);
    }

    /// <summary>
    /// Stores a value at the address on the IL stack, field by field, as <see cref="JsValue.Copy"/> does: a value without a
    /// reference is written without the collector's write barrier.
    /// </summary>
    internal void Store(Var value)
    {
        Target plain = il.DefineLabel();
        Target done = il.DefineLabel();
        Reference(value);
        il.Emit(OpCodes.Brfalse, plain);
        il.Emit(OpCodes.Dup);
        Reference(value);
        il.Emit(OpCodes.Stfld, ValueRef);
        il.Emit(OpCodes.Br, done);
        il.MarkLabel(plain);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Stfld, ValueRef);
        il.MarkLabel(done);
        ValueBitsOf(value);
        il.Emit(OpCodes.Stfld, ValueBits);
    }

    /// <summary>The address of a slot of a guarded object, for a by-reference write.</summary>
    internal void SlotReference(Var obj, int slot) => SlotAddress(obj, slot);

    /// <summary>To <paramref name="bail"/> unless the bits of a value, on the IL stack, are a number's.</summary>
    internal void GuardNumberBits(Target bail)
    {
        il.Emit(OpCodes.Ldc_I4, JsValue.NumberShift);
        il.Emit(OpCodes.Shr_Un);
        il.Emit(OpCodes.Brfalse, bail);
    }

    /// <summary>With the bits of a number on the IL stack, leaves the double.</summary>
    internal void DoubleFromBits()
    {
        il.Emit(OpCodes.Ldc_I8, unchecked((long)JsValue.NumberKey));
        il.Emit(OpCodes.Xor);
        il.Emit(OpCodes.Call, DoubleOfBits);
    }
}
