using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma;

// What optimized code calls beside the helpers of the compiled tier.
internal static partial class Vm
{
    internal static partial class Jit
    {
        /// <summary>A slot of an object whose shape was tested; the array access is bounds-checked as any other.</summary>
        [MethodImpl(Inline)]
        internal static ref JsValue SlotOf(JsObject o, int slot) => ref o.Slots[slot];

        [MethodImpl(Inline)]
        internal static JsValue OfObject(ScriptFunction fn) => JsValue.FromObject(fn);

        [MethodImpl(Inline)]
        internal static JsValue BooleanOfBit(int bit) => JsValue.FromBoolean(bit != 0);

        /// <summary>The same reference and bits.</summary>
        [MethodImpl(Inline)]
        internal static bool SameBits(JsValue a, JsValue b) => ReferenceEquals(a.Ref, b.Ref) && a.Bits == b.Bits;

        /// <summary>The stack test of a method with inlined calls, on every entry.</summary>
        [MethodImpl(Inline)]
        internal static bool OptimizedRoom(Agent ag, ScriptFunction fn) => StackAddress.Current() >= ag.StackStop || ag.FreeHostRoom(fn.Code);

        /// <summary>The same for a method whose native frame is large.</summary>
        internal static bool OptimizedRoomLarge(Agent ag, ScriptFunction fn, int frame) => ag.HasHostRoom(Math.Max(frame, Agent.CompiledMargin(fn.Code)));

        /// <summary>Whether a stress run's guard fails now: every <c>StressEvery</c>-th time.</summary>
        internal static bool StressFails(Agent ag)
        {
            var opt = ag.Opt;
            if (opt is null || opt.StressEvery == 0 || --opt.StressCount > 0)
            {
                return false;
            }

            opt.StressCount = opt.StressEvery;
            return true;
        }

        /// <summary>Whether <paramref name="v"/> is of one of the <paramref name="types"/> (<see cref="RecursiveAI.OneEcma.Jit.Opt.TypeSet"/>).</summary>
        internal static bool IsOfType(JsValue v, int types) => (types & (int)TypeOfValue(v)) != 0;

        private static RecursiveAI.OneEcma.Jit.Opt.TypeSet TypeOfValue(JsValue v)
        {
            if (v.IsNumber)
            {
                return RecursiveAI.OneEcma.Jit.Opt.TypeSet.Number;
            }

            return v.Ref switch
            {
                null => v.IsUndefined ? RecursiveAI.OneEcma.Jit.Opt.TypeSet.Undefined
                    : v.IsNull ? RecursiveAI.OneEcma.Jit.Opt.TypeSet.Null
                    : v.IsBoolean ? RecursiveAI.OneEcma.Jit.Opt.TypeSet.Boolean
                    : RecursiveAI.OneEcma.Jit.Opt.TypeSet.None,
                string or Rope => RecursiveAI.OneEcma.Jit.Opt.TypeSet.String,
                JsSymbol => RecursiveAI.OneEcma.Jit.Opt.TypeSet.Symbol,
                System.Numerics.BigInteger => RecursiveAI.OneEcma.Jit.Opt.TypeSet.BigInt,
                JsArray => RecursiveAI.OneEcma.Jit.Opt.TypeSet.Array,
                JsObject o => o.IsCallable ? RecursiveAI.OneEcma.Jit.Opt.TypeSet.Function : RecursiveAI.OneEcma.Jit.Opt.TypeSet.Object,
                _ => RecursiveAI.OneEcma.Jit.Opt.TypeSet.None,
            };
        }
    }
}
