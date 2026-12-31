using System.Runtime.CompilerServices;
using RecursiveAI.OneEcma.Jit.Opt;

namespace RecursiveAI.OneEcma;

// What optimized code calls beside the helpers of the compiled tier.
internal static partial class Vm
{
    internal static partial class Jit
    {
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

        /// <summary>
        /// The same for a method whose native frame may be large, <paramref name="margin"/> being what it needs free. Above StackStop
        /// there is room for a frame of the usual size and the unchecked levels after it, so what is beyond that size is asked for on
        /// top. Only nearer the end of the stack is the runtime asked, which costs too much for every call.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static bool OptimizedRoomLarge(Agent ag, ScriptFunction fn, int margin)
        {
            nuint here = StackAddress.Current();
            return (here >= ag.StackStop && here - ag.StackStop >= (nuint)(margin - Agent.FrameMargin)) || LargeRoomSlow(ag, fn, margin);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool LargeRoomSlow(Agent ag, ScriptFunction fn, int margin)
        {
            // Sets StackStop where there is room for it, for the calls after this one.
            ag.FreeHostRoom(fn.Code);
            return ag.HasHostRoom(margin);
        }

        /// <summary>
        /// What the call of a leaf built into its caller bills, at its return: the step, the depth test and the frame, as
        /// <c>FreeCharge</c> does for a call and <c>FreeLeave</c> gives back; no activation is made, so the depth stays as it is.
        /// </summary>
        internal static void ChargeLeaf(Agent ag, ScriptFunction fn)
        {
            FreeCharge(ag, fn);
            FunctionCode code = fn.Code;
            if (code.Bank < Frame.MaxFreePerCode)
            {
                code.Bank++;
            }
        }

        /// <summary>The same for a sloppy function, which never reads <c>this</c>: see <c>FreeSloppyUnread</c>.</summary>
        internal static void ChargeSloppyLeaf(Agent ag, ScriptFunction fn, JsValue self)
        {
            ChargeLeaf(ag, fn);
            FreeSloppyUnread(fn, self);
        }

        // Ways out of optimized code. Not inlined: they are cold, and compiled into the method they would take of what the JIT has for it.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsValue ExitDeoptimized(Agent ag, OptData data, int point, JsValue[] values)
        {
            Deoptimize(ag, data, point, values);
            return Exit();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsValue ExitAtCall(Agent ag, OptData data, int point, JsValue[] values)
        {
            LeaveAtCall(ag, data, point, values);
            return Exit();
        }

        /// <summary>The same for a method that pools the values of its states: <see cref="OptData.ExitValues"/> picks this point's.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsValue ExitDeoptimizedPooled(Agent ag, OptData data, int point, JsValue[] pooled) =>
            ExitDeoptimized(ag, data, point, ValuesOfPoint(data, point, pooled));

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsValue ExitAtCallPooled(Agent ag, OptData data, int point, JsValue[] pooled) =>
            ExitAtCall(ag, data, point, ValuesOfPoint(data, point, pooled));

        private static JsValue[] ValuesOfPoint(OptData data, int point, JsValue[] pooled)
        {
            int[] map = data.ExitValues![point];
            var values = new JsValue[map.Length];
            for (int i = 0; i < map.Length; i++)
            {
                if (map[i] >= 0)
                {
                    values[i] = pooled[map[i]];
                }
            }

            return values;
        }

        // The equality operators, for what a test in place leaves to them: not inlined, being rare where they are called.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static bool EqCold(JsValue a, JsValue b) => Eq(a, b);

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static bool NeCold(JsValue a, JsValue b) => Ne(a, b);

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static bool StrictEqCold(JsValue a, JsValue b) => StrictEq(a, b);

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static bool StrictNeCold(JsValue a, JsValue b) => StrictNe(a, b);

        // A value of a frame state, into the array of a way out (see <c>Emission.Store</c>).
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Put(JsValue[] values, int index, JsValue value) => values[index] = value;

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void PutNumber(JsValue[] values, int index, double number) => values[index] = JsValue.FromNumber(number);

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void PutEnv(JsValue[] values, int index, Env env) => values[index] = EnvValue(env);

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void PutBit(JsValue[] values, int index, int bit) => values[index] = BooleanOfBit(bit);

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void PutObject(JsValue[] values, int index, ScriptFunction function) => values[index] = OfObject(function);

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void PutConstant(JsValue[] values, int index, OptData data, int constant) => values[index] = (JsValue)data.Constants[constant];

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
