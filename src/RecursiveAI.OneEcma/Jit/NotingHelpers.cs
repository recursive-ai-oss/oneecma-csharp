using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma;

// The helpers that compiled code of an engine with the optimizing tier on calls: they note the operand types that are not both numbers
// and then do what the plain ones do. They are apart so that with the tier off compiled code pays nothing for it, neither the position
// and code passed along nor the test.
internal static partial class Vm
{
    internal static partial class Jit
    {
        [MethodImpl(Inline)]
        private static void Note(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            if (!(JsValue.Numeric(a) && JsValue.Numeric(b)))
            {
                NoteTypes(fc, pc, a, b);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void NoteTypes(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            if (fc.NotesTypes)
            {
                fc.SawTypes(pc, a, b);
            }
        }

        [MethodImpl(Inline)]
        internal static JsValue AddNoting(FunctionCode fc, int pc, Agent ag, JsValue a, JsValue b)
        {
            Note(fc, pc, a, b);
            return Add(ag, a, b);
        }

        [MethodImpl(Inline)]
        internal static JsValue SubNoting(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            Note(fc, pc, a, b);
            return Sub(a, b);
        }

        [MethodImpl(Inline)]
        internal static JsValue MulNoting(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            Note(fc, pc, a, b);
            return Mul(a, b);
        }

        [MethodImpl(Inline)]
        internal static JsValue DivNoting(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            Note(fc, pc, a, b);
            return Div(a, b);
        }

        [MethodImpl(Inline)]
        internal static JsValue ModNoting(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            Note(fc, pc, a, b);
            return Mod(a, b);
        }

        [MethodImpl(Inline)]
        internal static JsValue BitAndNoting(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            Note(fc, pc, a, b);
            return BitAnd(a, b);
        }

        [MethodImpl(Inline)]
        internal static JsValue BitOrNoting(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            Note(fc, pc, a, b);
            return BitOr(a, b);
        }

        [MethodImpl(Inline)]
        internal static JsValue BitXorNoting(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            Note(fc, pc, a, b);
            return BitXor(a, b);
        }

        [MethodImpl(Inline)]
        internal static JsValue ShlNoting(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            Note(fc, pc, a, b);
            return Shl(a, b);
        }

        [MethodImpl(Inline)]
        internal static JsValue ShrNoting(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            Note(fc, pc, a, b);
            return Shr(a, b);
        }

        [MethodImpl(Inline)]
        internal static JsValue UShrNoting(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            Note(fc, pc, a, b);
            return UShr(a, b);
        }

        [MethodImpl(Inline)]
        internal static bool LtNoting(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            Note(fc, pc, a, b);
            return Lt(a, b);
        }

        [MethodImpl(Inline)]
        internal static bool GtNoting(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            Note(fc, pc, a, b);
            return Gt(a, b);
        }

        [MethodImpl(Inline)]
        internal static bool LeNoting(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            Note(fc, pc, a, b);
            return Le(a, b);
        }

        [MethodImpl(Inline)]
        internal static bool GeNoting(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            Note(fc, pc, a, b);
            return Ge(a, b);
        }

        internal static JsValue GetElemNoting(FunctionCode fc, int pc, JsValue o, JsValue k, Agent ag)
        {
            if ((o.Ref is not JsArray || !k.IsNumber) && fc.NotesTypes)
            {
                fc.SawTypes(pc, o, k);
            }

            return GetElem(o, k, ag);
        }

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
