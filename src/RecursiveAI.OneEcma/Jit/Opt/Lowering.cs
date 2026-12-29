using System.Reflection;
using System.Reflection.Emit;

namespace RecursiveAI.OneEcma.Jit.Opt;

/// <summary>
/// The IL of the small operations optimized code is made of. Every guard branches to a label the caller gives, with nothing left on the
/// IL stack and nothing the script can observe done, so that the code there can give up the optimized method at that point.
/// A value is read and written field by field (<c>ldloca</c> feeds only a field access): a slot just written is written in two halves,
/// and reading it back as one 16-byte value stalls the processor, and the JIT keeps two fields in registers.
/// </summary>
internal sealed class Lowering(Emitter il)
{
    private const BindingFlags Members = BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    private static readonly FieldInfo ValueRef = typeof(JsValue).GetField("Ref", Members)!;
    private static readonly FieldInfo ValueBits = typeof(JsValue).GetField("_bits", Members)!;
    private static readonly MethodInfo SlotOf = typeof(Vm.Jit).GetMethod("SlotOf", Members)!;
    private static readonly MethodInfo DoubleOfBits = typeof(BitConverter).GetMethod(nameof(BitConverter.Int64BitsToDouble))!;

    private LocalBuilder? _bits;
    private LocalBuilder? _reference;

    private LocalBuilder Bits => _bits ??= il.DeclareLocal(typeof(ulong));

    /// <summary>The <c>Ref</c> field of the value in a local, on the IL stack.</summary>
    internal void Reference(LocalBuilder value)
    {
        il.Emit(OpCodes.Ldloca, value);
        il.Emit(OpCodes.Ldfld, ValueRef);
    }

    /// <summary>The bits of the value in a local, on the IL stack.</summary>
    internal void ValueBitsOf(LocalBuilder value)
    {
        il.Emit(OpCodes.Ldloca, value);
        il.Emit(OpCodes.Ldfld, ValueBits);
    }

    /// <summary><paramref name="to"/> = the object <paramref name="value"/> holds; to <paramref name="bail"/> when it holds none of the local's type.</summary>
    internal void ObjectOf(LocalBuilder value, LocalBuilder to, Label bail)
    {
        Reference(value);
        il.Emit(OpCodes.Isinst, to.LocalType);
        il.Emit(OpCodes.Stloc, to);
        il.Emit(OpCodes.Ldloc, to);
        il.Emit(OpCodes.Brfalse, bail);
    }

    private void SlotAddress(LocalBuilder obj, int slot)
    {
        il.Emit(OpCodes.Ldloc, obj);
        il.Emit(OpCodes.Ldc_I4, slot);
        il.Emit(OpCodes.Call, SlotOf);
    }

    /// <summary><paramref name="to"/> = slot <paramref name="slot"/> of a guarded object. The array access stays bounds-checked.</summary>
    internal void LoadSlot(LocalBuilder obj, int slot, LocalBuilder to)
    {
        SlotAddress(obj, slot);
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

    /// <summary>The address of a slot of a guarded object, for a by-reference write.</summary>
    internal void SlotReference(LocalBuilder obj, int slot) => SlotAddress(obj, slot);

    /// <summary>To <paramref name="bail"/> unless the bits of a value, on the IL stack, are a number's.</summary>
    internal void GuardNumberBits(Label bail)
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
