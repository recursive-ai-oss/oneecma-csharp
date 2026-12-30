using System.Runtime.CompilerServices;
using RecursiveAI.OneEcma.Syntax;

namespace RecursiveAI.OneEcma;

// The helpers that compiled code of an engine with the optimizing tier on calls: they do what the plain ones do, and on the way to the
// slow path note the operand types. They are apart so that with the tier off compiled code pays nothing for it, neither the position
// and code passed along nor the test.
internal static partial class Vm
{
    internal static partial class Jit
    {
        [MethodImpl(Inline)]
        internal static JsValue AddNoting(FunctionCode fc, int pc, Agent ag, JsValue a, JsValue b) => JsValue.Numeric(a) && JsValue.Numeric(b) ? JsValue.FromNumber(JsValue.NumberOf(a) + JsValue.NumberOf(b)) : AddSeen(fc, pc, ag, a, b);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static JsValue AddSeen(FunctionCode fc, int pc, Agent ag, JsValue a, JsValue b)
        {
            if (fc.NotesTypes)
            {
                fc.SawTypes(pc, a, b);
            }

            return AddSlow(ag, a, b);
        }

        [MethodImpl(Inline)]
        internal static JsValue SubNoting(FunctionCode fc, int pc, JsValue a, JsValue b) => JsValue.Numeric(a) && JsValue.Numeric(b) ? JsValue.FromNumber(JsValue.NumberOf(a) - JsValue.NumberOf(b)) : SubSeen(fc, pc, a, b);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static JsValue SubSeen(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            if (fc.NotesTypes)
            {
                fc.SawTypes(pc, a, b);
            }

            return Ops.Arith(BinaryOp.Subtract, a, b);
        }

        [MethodImpl(Inline)]
        internal static JsValue MulNoting(FunctionCode fc, int pc, JsValue a, JsValue b) => JsValue.Numeric(a) && JsValue.Numeric(b) ? JsValue.FromNumber(JsValue.NumberOf(a) * JsValue.NumberOf(b)) : MulSeen(fc, pc, a, b);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static JsValue MulSeen(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            if (fc.NotesTypes)
            {
                fc.SawTypes(pc, a, b);
            }

            return Ops.Arith(BinaryOp.Multiply, a, b);
        }

        [MethodImpl(Inline)]
        internal static JsValue DivNoting(FunctionCode fc, int pc, JsValue a, JsValue b) => JsValue.Numeric(a) && JsValue.Numeric(b) ? JsValue.FromNumber(JsValue.NumberOf(a) / JsValue.NumberOf(b)) : DivSeen(fc, pc, a, b);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static JsValue DivSeen(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            if (fc.NotesTypes)
            {
                fc.SawTypes(pc, a, b);
            }

            return Ops.Arith(BinaryOp.Divide, a, b);
        }

        [MethodImpl(Inline)]
        internal static JsValue ModNoting(FunctionCode fc, int pc, JsValue a, JsValue b) => JsValue.Numeric(a) && JsValue.Numeric(b) ? JsValue.FromNumber(Ops.Remainder(JsValue.NumberOf(a), JsValue.NumberOf(b))) : ModSeen(fc, pc, a, b);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static JsValue ModSeen(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            if (fc.NotesTypes)
            {
                fc.SawTypes(pc, a, b);
            }

            return Ops.Arith(BinaryOp.Remainder, a, b);
        }

        [MethodImpl(Inline)]
        internal static JsValue BitAndNoting(FunctionCode fc, int pc, JsValue a, JsValue b) => JsValue.Numeric(a) && JsValue.Numeric(b) ? JsValue.FromNumber(Ops.ToInt32(JsValue.NumberOf(a)) & Ops.ToInt32(JsValue.NumberOf(b))) : BitAndSeen(fc, pc, a, b);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static JsValue BitAndSeen(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            if (fc.NotesTypes)
            {
                fc.SawTypes(pc, a, b);
            }

            return Ops.Arith(BinaryOp.BitwiseAnd, a, b);
        }

        [MethodImpl(Inline)]
        internal static JsValue BitOrNoting(FunctionCode fc, int pc, JsValue a, JsValue b) => JsValue.Numeric(a) && JsValue.Numeric(b) ? JsValue.FromNumber(Ops.ToInt32(JsValue.NumberOf(a)) | Ops.ToInt32(JsValue.NumberOf(b))) : BitOrSeen(fc, pc, a, b);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static JsValue BitOrSeen(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            if (fc.NotesTypes)
            {
                fc.SawTypes(pc, a, b);
            }

            return Ops.Arith(BinaryOp.BitwiseOr, a, b);
        }

        [MethodImpl(Inline)]
        internal static JsValue BitXorNoting(FunctionCode fc, int pc, JsValue a, JsValue b) => JsValue.Numeric(a) && JsValue.Numeric(b) ? JsValue.FromNumber(Ops.ToInt32(JsValue.NumberOf(a)) ^ Ops.ToInt32(JsValue.NumberOf(b))) : BitXorSeen(fc, pc, a, b);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static JsValue BitXorSeen(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            if (fc.NotesTypes)
            {
                fc.SawTypes(pc, a, b);
            }

            return Ops.Arith(BinaryOp.BitwiseXor, a, b);
        }

        [MethodImpl(Inline)]
        internal static JsValue ShlNoting(FunctionCode fc, int pc, JsValue a, JsValue b) => JsValue.Numeric(a) && JsValue.Numeric(b) ? JsValue.FromNumber(Ops.ToInt32(JsValue.NumberOf(a)) << (Ops.ToInt32(JsValue.NumberOf(b)) & 31)) : ShlSeen(fc, pc, a, b);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static JsValue ShlSeen(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            if (fc.NotesTypes)
            {
                fc.SawTypes(pc, a, b);
            }

            return Ops.Arith(BinaryOp.ShiftLeft, a, b);
        }

        [MethodImpl(Inline)]
        internal static JsValue ShrNoting(FunctionCode fc, int pc, JsValue a, JsValue b) => JsValue.Numeric(a) && JsValue.Numeric(b) ? JsValue.FromNumber(Ops.ToInt32(JsValue.NumberOf(a)) >> (Ops.ToInt32(JsValue.NumberOf(b)) & 31)) : ShrSeen(fc, pc, a, b);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static JsValue ShrSeen(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            if (fc.NotesTypes)
            {
                fc.SawTypes(pc, a, b);
            }

            return Ops.Arith(BinaryOp.ShiftRight, a, b);
        }

        [MethodImpl(Inline)]
        internal static JsValue UShrNoting(FunctionCode fc, int pc, JsValue a, JsValue b) => JsValue.Numeric(a) && JsValue.Numeric(b) ? JsValue.FromNumber((uint)Ops.ToInt32(JsValue.NumberOf(a)) >> (Ops.ToInt32(JsValue.NumberOf(b)) & 31)) : UShrSeen(fc, pc, a, b);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static JsValue UShrSeen(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            if (fc.NotesTypes)
            {
                fc.SawTypes(pc, a, b);
            }

            return Ops.Arith(BinaryOp.UnsignedShiftRight, a, b);
        }

        [MethodImpl(Inline)]
        internal static bool LtNoting(FunctionCode fc, int pc, JsValue a, JsValue b) => JsValue.Numeric(a) && JsValue.Numeric(b) ? JsValue.NumberOf(a) < JsValue.NumberOf(b) : LtSeen(fc, pc, a, b);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool LtSeen(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            if (fc.NotesTypes)
            {
                fc.SawTypes(pc, a, b);
            }

            return Ops.LessThan(a, b, true) == 1;
        }

        [MethodImpl(Inline)]
        internal static bool GtNoting(FunctionCode fc, int pc, JsValue a, JsValue b) => JsValue.Numeric(a) && JsValue.Numeric(b) ? JsValue.NumberOf(a) > JsValue.NumberOf(b) : GtSeen(fc, pc, a, b);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool GtSeen(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            if (fc.NotesTypes)
            {
                fc.SawTypes(pc, a, b);
            }

            return Ops.LessThan(b, a, false) == 1;
        }

        [MethodImpl(Inline)]
        internal static bool LeNoting(FunctionCode fc, int pc, JsValue a, JsValue b) => JsValue.Numeric(a) && JsValue.Numeric(b) ? JsValue.NumberOf(a) <= JsValue.NumberOf(b) : LeSeen(fc, pc, a, b);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool LeSeen(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            if (fc.NotesTypes)
            {
                fc.SawTypes(pc, a, b);
            }

            return Ops.LessThan(b, a, false) == 0;
        }

        [MethodImpl(Inline)]
        internal static bool GeNoting(FunctionCode fc, int pc, JsValue a, JsValue b) => JsValue.Numeric(a) && JsValue.Numeric(b) ? JsValue.NumberOf(a) >= JsValue.NumberOf(b) : GeSeen(fc, pc, a, b);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool GeSeen(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            if (fc.NotesTypes)
            {
                fc.SawTypes(pc, a, b);
            }

            return Ops.LessThan(a, b, true) == 0;
        }

        [MethodImpl(Inline)]
        internal static JsValue GetElemNoting(FunctionCode fc, int pc, JsValue o, JsValue k, Agent ag)
        {
            if ((o.Ref is not JsArray || !k.IsNumber) && fc.NotesTypes)
            {
                fc.SawTypes(pc, o, k);
            }

            return GetElem(o, k, ag);
        }

        [MethodImpl(Inline)]
        internal static void SetElemNoting(FunctionCode fc, int pc, JsValue o, JsValue k, JsValue v)
        {
            if ((o.Ref is not JsArray || !k.IsNumber) && fc.NotesTypes)
            {
                fc.SawTypes(pc, o, k);
            }

            SetElem(fc, o, k, v);
        }
    }
}
