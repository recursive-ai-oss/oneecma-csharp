using System.Numerics;
using System.Runtime.CompilerServices;
using RecursiveAI.OneEcma.Syntax;

namespace RecursiveAI.OneEcma;

/// <summary>
/// What compiled code calls, and the calling convention between compiled code and the interpreter. Each operation does exactly what
/// the interpreter's case for it does, including what it bills.
/// </summary>
internal static partial class Vm
{
    /// <summary>What compiled code returns when the interpreter has to carry on with <see cref="Agent.Frame"/>.</summary>
    internal static partial class Jit
    {
        /// <summary>The reference of the value that means "exit"; no script value holds it.</summary>
        private static readonly object ExitMarker = new();

        private const MethodImplOptions Inline = MethodImplOptions.AggressiveInlining;

        [MethodImpl(Inline)]
        internal static JsValue Exit() => new(ExitMarker);

        [MethodImpl(Inline)]
        internal static bool IsExit(JsValue v) => ReferenceEquals(v.Ref, ExitMarker);

        /// <summary>The reference of the value that means "go on in another range of this function", at <see cref="Frame.Pc"/> (<see cref="RecursiveAI.OneEcma.Jit.SplitCode"/>).</summary>
        private static readonly object ContinueMarker = new();

        [MethodImpl(Inline)]
        internal static JsValue Continue() => new(ContinueMarker);

        [MethodImpl(Inline)]
        internal static bool IsContinue(JsValue v) => ReferenceEquals(v.Ref, ContinueMarker);

        [MethodImpl(Inline)]
        internal static bool IsNumber(JsValue v) => v.IsNumber;

        [MethodImpl(Inline)]
        internal static double Num(JsValue v) => JsValue.NumberOf(v);

        [MethodImpl(Inline)]
        internal static JsValue Box(double d) => JsValue.FromNumber(d);

        [MethodImpl(Inline)]
        internal static JsValue Boolean(bool b) => JsValue.FromBoolean(b);

        [MethodImpl(Inline)]
        internal static JsValue Undefined() => default;

        [MethodImpl(Inline)]
        internal static JsValue Null() => JsValue.Null;

        [MethodImpl(Inline)]
        internal static JsValue Const(FunctionCode fc, int i) => fc.Consts[i];

        [MethodImpl(Inline)]
        internal static void Fuel(Agent ag)
        {
            if (--ag.Fuel < 0)
            {
                ag.Tick();
            }
        }

        // ---- built-ins called directly ----
        // A site that saw one built-in with a short form (GuessKind.Builtin, CallOfBuiltin) asks whether the callee is that function again, charges
        // the call as the call helpers do, and calls the short form (Builtins/ShortForms.cs). When any answer is no, nothing has happened yet and
        // the call helper does all of it. The tests are branches in the emitted code (Translator.CallBuiltin): from helpers that return a bool or
        // null, .NET lays the arm for a failed guess in the way of the expected one, and tests twice.

        /// <summary>The function a cell guesses at; null once its realm is released.</summary>
        [MethodImpl(Inline)]
        internal static NativeFunction? GuessedBuiltin(FunctionCode fc, int cell) => fc.Guesses[cell].Builtin;

        /// <summary>One step and the call of a built-in, where neither has to look for a reason to stop.</summary>
        [MethodImpl(Inline)]
        internal static void CountBuiltin(Agent ag, NativeFunction fn)
        {
            ag.Fuel--;
            ag.NativeCalls++;
            Profiling.Builtin(ag, fn);
        }

        /// <summary>The same for <paramref name="fn"/> called through Function.prototype.call, <paramref name="call"/>: one step, two calls.</summary>
        [MethodImpl(Inline)]
        internal static void CountThrough(Agent ag, NativeFunction call, NativeFunction fn)
        {
            ag.Fuel--;
            ag.NativeCalls += 2;
            Profiling.Builtin(ag, call);
            Profiling.Builtin(ag, fn);
        }

        /// <summary>The question for stack that Function.prototype.call asks before it calls (<see cref="Agent.Descend"/>).</summary>
        internal static bool RoomThrough(Agent ag) => ag.CountsRoom();

        /// <summary>Whether the call the running compiled code is at was <c>f.call(...)</c> of a built-in it called directly.</summary>
        internal static bool CalledThrough(Agent ag) =>
            ag.Here() is { Code.GuessPlan: { } guesses } here && guesses.At(here.Pc, out int cell, out _) && guesses.KindOf(cell) == RecursiveAI.OneEcma.Jit.GuessKind.CallOfBuiltin;

        /// <summary><c>Array.isArray</c>, answered in place for an array, a string and a value without a reference.</summary>
        [MethodImpl(Inline)]
        internal static JsValue IsArrayInPlace(NativeFunction fn, Agent ag, JsValue self, JsValue a0)
        {
            object? r = a0.Ref;
            return r is JsArray ? JsValue.True : r is null or string ? JsValue.False : Builtins.ShortForms.IsArray(fn, ag, self, a0);
        }

        /// <summary><c>String(v)</c>, answered in place for a string.</summary>
        [MethodImpl(Inline)]
        internal static JsValue StringInPlace(NativeFunction fn, Agent ag, JsValue self, JsValue a0) =>
            a0.Ref is string ? a0 : Builtins.ShortForms.StringConstructor(fn, ag, self, a0);

        /// <summary>
        /// <c>s.charCodeAt(i)</c> with its step, or -1 and nothing: where the code unit is there, the call is one step and not counted as a call of a
        /// built-in, as in the interpreter.
        /// </summary>
        [MethodImpl(Inline)]
        internal static int CharCodeInPlace(Agent ag, JsValue self, JsValue at)
        {
            if (self.Ref is string s && at.IsNumber && at.Num is >= 0 and var i && i < s.Length && ag.Fuel > 0)
            {
                ag.Fuel--;
                return s[(int)i];
            }

            return CharCodeOther(ag, self, at);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int CharCodeOther(Agent ag, JsValue self, JsValue at)
        {
            if (ag.Fuel <= 0 || !at.IsNumber)
            {
                return -1;
            }

            // Before the read: a rope may be flattened for it, and that bill can end the run. When there is no such unit nothing was read.
            ag.Fuel--;
            if (TryCharCode(self.Ref, at.Num, out char unit))
            {
                return unit;
            }

            ag.Fuel++;
            return -1;
        }

        // ---- operators ----

        /// <summary>The text of a value a switch compares with the string cases in [start, end), when it is a rope and one of them has its length; else null.</summary>
        [MethodImpl(Inline)]
        internal static string? CaseText(JsValue v, FunctionCode fc, int start, int end) => v.Ref is Rope rope ? RopeCaseText(rope, fc, start, end) : null;

        // The first comparison charges for the text; only one with a label of the same length needs its characters.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string? RopeCaseText(Rope rope, FunctionCode fc, int start, int end)
        {
            rope.Bill();
            for (int label = start + 1; label < end; label += 3)
            {
                if (((string)fc.Consts[fc.Ops[label].A].Ref!).Length == rope.Length)
                {
                    return rope.Flatten();
                }
            }

            return null;
        }

        [MethodImpl(Inline)]
        internal static JsValue Add(FunctionCode fc, int pc, Agent ag, JsValue a, JsValue b) => JsValue.Numeric(a) && JsValue.Numeric(b) ? JsValue.FromNumber(JsValue.NumberOf(a) + JsValue.NumberOf(b)) : AddSeen(fc, pc, ag, a, b);

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsValue AddSeen(FunctionCode fc, int pc, Agent ag, JsValue a, JsValue b)
        {
            if (Agent.Current.Opt is not null)
            {
                fc.SawTypes(pc, a, b);
            }

            return AddSlow(ag, a, b);
        }

        internal static JsValue AddSlow(Agent ag, JsValue a, JsValue b)
        {
            if (a.IsString && b.IsString)
            {
                return Ops.Concat(ag, a, b);
            }

            return a.IsString && b.IsNumber ? Ops.Concat(ag, a, JsValue.FromString(Ops.NumberToStr(b.Num))) : Ops.Add(a, b);
        }

        [MethodImpl(Inline)]
        internal static JsValue Sub(FunctionCode fc, int pc, JsValue a, JsValue b) => JsValue.Numeric(a) && JsValue.Numeric(b) ? JsValue.FromNumber(JsValue.NumberOf(a) - JsValue.NumberOf(b)) : SubSlow(fc, pc, a, b);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static JsValue SubSlow(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            if (Agent.Current.Opt is not null)
            {
                fc.SawTypes(pc, a, b);
            }

            return Ops.Arith(BinaryOp.Subtract, a, b);
        }

        [MethodImpl(Inline)]
        internal static JsValue Mul(FunctionCode fc, int pc, JsValue a, JsValue b) => JsValue.Numeric(a) && JsValue.Numeric(b) ? JsValue.FromNumber(JsValue.NumberOf(a) * JsValue.NumberOf(b)) : MulSlow(fc, pc, a, b);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static JsValue MulSlow(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            if (Agent.Current.Opt is not null)
            {
                fc.SawTypes(pc, a, b);
            }

            return Ops.Arith(BinaryOp.Multiply, a, b);
        }

        [MethodImpl(Inline)]
        internal static JsValue Div(FunctionCode fc, int pc, JsValue a, JsValue b) => JsValue.Numeric(a) && JsValue.Numeric(b) ? JsValue.FromNumber(JsValue.NumberOf(a) / JsValue.NumberOf(b)) : DivSlow(fc, pc, a, b);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static JsValue DivSlow(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            if (Agent.Current.Opt is not null)
            {
                fc.SawTypes(pc, a, b);
            }

            return Ops.Arith(BinaryOp.Divide, a, b);
        }

        [MethodImpl(Inline)]
        internal static JsValue Mod(FunctionCode fc, int pc, JsValue a, JsValue b) => JsValue.Numeric(a) && JsValue.Numeric(b) ? JsValue.FromNumber(Ops.Remainder(JsValue.NumberOf(a), JsValue.NumberOf(b))) : ModSlow(fc, pc, a, b);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static JsValue ModSlow(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            if (Agent.Current.Opt is not null)
            {
                fc.SawTypes(pc, a, b);
            }

            return Ops.Arith(BinaryOp.Remainder, a, b);
        }

        [MethodImpl(Inline)]
        internal static double Remainder(double a, double b) => Ops.Remainder(a, b);

        [MethodImpl(Inline)]
        internal static JsValue BitAnd(FunctionCode fc, int pc, JsValue a, JsValue b) => JsValue.Numeric(a) && JsValue.Numeric(b) ? JsValue.FromNumber(Ops.ToInt32(JsValue.NumberOf(a)) & Ops.ToInt32(JsValue.NumberOf(b))) : BitAndSlow(fc, pc, a, b);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static JsValue BitAndSlow(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            if (Agent.Current.Opt is not null)
            {
                fc.SawTypes(pc, a, b);
            }

            return Ops.Arith(BinaryOp.BitwiseAnd, a, b);
        }

        [MethodImpl(Inline)]
        internal static JsValue BitOr(FunctionCode fc, int pc, JsValue a, JsValue b) => JsValue.Numeric(a) && JsValue.Numeric(b) ? JsValue.FromNumber(Ops.ToInt32(JsValue.NumberOf(a)) | Ops.ToInt32(JsValue.NumberOf(b))) : BitOrSlow(fc, pc, a, b);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static JsValue BitOrSlow(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            if (Agent.Current.Opt is not null)
            {
                fc.SawTypes(pc, a, b);
            }

            return Ops.Arith(BinaryOp.BitwiseOr, a, b);
        }

        [MethodImpl(Inline)]
        internal static JsValue BitXor(FunctionCode fc, int pc, JsValue a, JsValue b) => JsValue.Numeric(a) && JsValue.Numeric(b) ? JsValue.FromNumber(Ops.ToInt32(JsValue.NumberOf(a)) ^ Ops.ToInt32(JsValue.NumberOf(b))) : BitXorSlow(fc, pc, a, b);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static JsValue BitXorSlow(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            if (Agent.Current.Opt is not null)
            {
                fc.SawTypes(pc, a, b);
            }

            return Ops.Arith(BinaryOp.BitwiseXor, a, b);
        }

        [MethodImpl(Inline)]
        internal static JsValue Shl(FunctionCode fc, int pc, JsValue a, JsValue b) => JsValue.Numeric(a) && JsValue.Numeric(b) ? JsValue.FromNumber(Ops.ToInt32(JsValue.NumberOf(a)) << (Ops.ToInt32(JsValue.NumberOf(b)) & 31)) : ShlSlow(fc, pc, a, b);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static JsValue ShlSlow(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            if (Agent.Current.Opt is not null)
            {
                fc.SawTypes(pc, a, b);
            }

            return Ops.Arith(BinaryOp.ShiftLeft, a, b);
        }

        [MethodImpl(Inline)]
        internal static JsValue Shr(FunctionCode fc, int pc, JsValue a, JsValue b) => JsValue.Numeric(a) && JsValue.Numeric(b) ? JsValue.FromNumber(Ops.ToInt32(JsValue.NumberOf(a)) >> (Ops.ToInt32(JsValue.NumberOf(b)) & 31)) : ShrSlow(fc, pc, a, b);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static JsValue ShrSlow(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            if (Agent.Current.Opt is not null)
            {
                fc.SawTypes(pc, a, b);
            }

            return Ops.Arith(BinaryOp.ShiftRight, a, b);
        }

        [MethodImpl(Inline)]
        internal static JsValue UShr(FunctionCode fc, int pc, JsValue a, JsValue b) => JsValue.Numeric(a) && JsValue.Numeric(b) ? JsValue.FromNumber((uint)Ops.ToInt32(JsValue.NumberOf(a)) >> (Ops.ToInt32(JsValue.NumberOf(b)) & 31)) : UShrSlow(fc, pc, a, b);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static JsValue UShrSlow(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            if (Agent.Current.Opt is not null)
            {
                fc.SawTypes(pc, a, b);
            }

            return Ops.Arith(BinaryOp.UnsignedShiftRight, a, b);
        }

        [MethodImpl(Inline)]
        internal static bool Eq(JsValue a, JsValue b) => JsValue.Numeric(a) && JsValue.Numeric(b) ? JsValue.NumberOf(a) == JsValue.NumberOf(b)
            : (ReferenceEquals(a.Ref, b.Ref) && (a.Ref is null ? JsValue.BothNullish(a, b) : a.Ref is not Rope)) || EqOther(a, b);

        [MethodImpl(Inline)]
        internal static bool Ne(JsValue a, JsValue b) => !Eq(a, b);

        [MethodImpl(Inline)]
        internal static bool StrictEq(JsValue a, JsValue b) => JsValue.Numeric(a) && JsValue.Numeric(b) ? JsValue.NumberOf(a) == JsValue.NumberOf(b)
            : ReferenceEquals(a.Ref, b.Ref) ? (a.Ref is null ? JsValue.SamePayload(a, b) : a.Ref is not Rope || SameRope(a.Ref))
            : a.Ref is not null && b.Ref is not null && a.Ref.GetType() != typeof(JsObject) && StrictEqOther(a.Ref, b.Ref);

        /// <summary>A rope compared with itself is made flat, and billed for it.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool SameRope(object rope)
        {
            ((Rope)rope).Flatten();
            return true;
        }

        /// <summary>=== of two values with different references.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool StrictEqOther(object a, object b)
        {
            if (a is string x)
            {
                return b is string y ? x.Length == y.Length && Ops.StringsEqual(x, y) : b is Rope && Ops.TextsEqual(x, b);
            }

            if (a is Rope)
            {
                return b is string or Rope && Ops.TextsEqual(a, b);
            }

            return a is BigInteger m && b is BigInteger n && m == n;
        }

        /// <summary>== of what is not two numbers.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static bool EqOther(JsValue a, JsValue b)
        {
            if (a.Ref is string x && b.Ref is string y)
            {
                return x.Length == y.Length && Ops.StringsEqual(x, y);
            }

            if (JsValue.Nullish(a))
            {
                return b.Ref is null ? JsValue.Nullish(b) : IsHtmlDda(b.Ref);
            }

            if (JsValue.Nullish(b))
            {
                return a.Ref is not null && IsHtmlDda(a.Ref);
            }

            return Ops.LooseEquals(a, b);
        }

        // ---- what the tests written in place call (Translator, "equality and typeof written in place") ----

        // The strings typeof gives, as in JsValue.TypeOf: the same objects.
        internal static readonly string StringName = "string";
        internal static readonly string NumberName = "number";
        internal static readonly string BooleanName = "boolean";
        internal static readonly string UndefinedName = "undefined";
        internal static readonly string FunctionName = "function";
        internal static readonly string ObjectName = "object";
        internal static readonly string SymbolName = "symbol";
        internal static readonly string BigIntName = "bigint";

        /// <summary>Whether a string or rope has the text of constant <paramref name="i"/>.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static bool SameText(object text, FunctionCode fc, int i)
        {
            object constant = fc.Consts[i].Ref!;
            return text is string flat ? Ops.StringsEqual(flat, (string)constant) : Ops.TextsEqual(text, constant);
        }

        /// <summary>== of a value that is no string with the string that is constant <paramref name="i"/>.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static bool EqText(JsValue v, FunctionCode fc, int i)
        {
            return Ops.LooseEquals(v, fc.Consts[i]);
        }

        [MethodImpl(Inline)]
        internal static bool IsText(object? r) => r is string or Rope;

        /// <summary>Whether an object, or any other value with a reference, equals null and is undefined to typeof (ECMA-262 B.3.6).</summary>
        [MethodImpl(Inline)]
        internal static bool IsHtmlDda(object r) => r.GetType() != typeof(JsObject) && r is not (string or ScriptFunction or JsArray) && IsOtherHtmlDda(r);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool IsOtherHtmlDda(object r)
        {
            return r is JsObject { IsHtmlDda: true };
        }

        /// <summary>typeof is "object", for a value with a reference.</summary>
        [MethodImpl(Inline)]
        internal static bool IsTypeObject(object r) => r.GetType() == typeof(JsObject) || r is JsArray || (r is not (string or ScriptFunction) && IsOtherTypeObject(r));

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool IsOtherTypeObject(object r)
        {
            return r is JsObject o && o.TypeOfName == ObjectName;
        }

        [MethodImpl(Inline)]
        internal static bool IsTypeFunction(object? r) => r is ScriptFunction || (r is not null && r.GetType() != typeof(JsObject) && r is not string && IsOtherTypeFunction(r));

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool IsOtherTypeFunction(object r)
        {
            return r is JsObject o && o.TypeOfName == FunctionName;
        }

        [MethodImpl(Inline)]
        internal static bool IsTypeSymbol(object? r) => r is JsSymbol;

        [MethodImpl(Inline)]
        internal static bool IsTypeBigInt(object? r) => r is BigInteger;

        [MethodImpl(Inline)]
        internal static bool StrictNe(JsValue a, JsValue b) => !StrictEq(a, b);

        [MethodImpl(Inline)]
        internal static bool Lt(FunctionCode fc, int pc, JsValue a, JsValue b) => JsValue.Numeric(a) && JsValue.Numeric(b) ? JsValue.NumberOf(a) < JsValue.NumberOf(b) : LtSlow(fc, pc, a, b);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool LtSlow(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            if (Agent.Current.Opt is not null)
            {
                fc.SawTypes(pc, a, b);
            }

            return Ops.LessThan(a, b, true) == 1;
        }

        [MethodImpl(Inline)]
        internal static bool Gt(FunctionCode fc, int pc, JsValue a, JsValue b) => JsValue.Numeric(a) && JsValue.Numeric(b) ? JsValue.NumberOf(a) > JsValue.NumberOf(b) : GtSlow(fc, pc, a, b);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool GtSlow(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            if (Agent.Current.Opt is not null)
            {
                fc.SawTypes(pc, a, b);
            }

            return Ops.LessThan(b, a, false) == 1;
        }

        [MethodImpl(Inline)]
        internal static bool Le(FunctionCode fc, int pc, JsValue a, JsValue b) => JsValue.Numeric(a) && JsValue.Numeric(b) ? JsValue.NumberOf(a) <= JsValue.NumberOf(b) : LeSlow(fc, pc, a, b);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool LeSlow(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            if (Agent.Current.Opt is not null)
            {
                fc.SawTypes(pc, a, b);
            }

            return Ops.LessThan(b, a, false) == 0;
        }

        [MethodImpl(Inline)]
        internal static bool Ge(FunctionCode fc, int pc, JsValue a, JsValue b) => JsValue.Numeric(a) && JsValue.Numeric(b) ? JsValue.NumberOf(a) >= JsValue.NumberOf(b) : GeSlow(fc, pc, a, b);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool GeSlow(FunctionCode fc, int pc, JsValue a, JsValue b)
        {
            if (Agent.Current.Opt is not null)
            {
                fc.SawTypes(pc, a, b);
            }

            return Ops.LessThan(a, b, true) == 0;
        }

        [MethodImpl(Inline)]
        internal static bool Truthy(JsValue v) => JsValue.Truthy(v);

        [MethodImpl(Inline)]
        internal static bool TruthyNumber(double d) => d < 0 || d > 0;

        [MethodImpl(Inline)]
        internal static bool IsNullish(JsValue v) => JsValue.Nullish(v);

        [MethodImpl(Inline)]
        internal static bool IsUndefined(JsValue v) => v.IsUndefined;

        internal static double ToNumber(JsValue v) => Ops.ToNumber(v);

        internal static JsValue Neg(JsValue a)
        {
            if (a.IsNumber)
            {
                return JsValue.FromNumber(-a.Num);
            }

            JsValue n = Ops.ToNumeric(a);
            return n.IsNumber ? JsValue.FromNumber(-n.Num) : JsValue.FromBigInt(BigMath.Neg((BigInteger)n.Ref!));
        }

        internal static JsValue ToNumeric(JsValue a) => a.IsNumber ? a : Ops.ToNumeric(a);

        internal static JsValue Inc(JsValue a) => a.IsNumber ? JsValue.FromNumber(a.Num + 1) : JsValue.FromBigInt(BigMath.Step((BigInteger)a.Ref!, 1));

        internal static JsValue Dec(JsValue a) => a.IsNumber ? JsValue.FromNumber(a.Num - 1) : JsValue.FromBigInt(BigMath.Step((BigInteger)a.Ref!, -1));

        internal static void DefineField(FunctionCode fc, JsValue o, JsValue v, int name, int cache) => Vm.DefineField((JsObject)o.Ref!, fc.Names[name], v, fc.Cache(cache));

        internal static JsValue Typeof(JsValue v) => JsValue.FromString(v.TypeOf);

        internal static double BitNotNumber(double d) => ~Ops.ToInt32(d);

        internal static JsValue BitNot(JsValue v)
        {
            JsValue n = Ops.ToNumeric(v);
            return n.IsNumber ? JsValue.FromNumber(~Ops.ToInt32(n.Num)) : JsValue.FromBigInt(BigMath.Neg((BigInteger)n.Ref!) - 1);
        }

        internal static JsValue In(JsValue key, JsValue o) =>
            o.Ref is JsObject target ? JsValue.FromBoolean(target.HasProperty(Ops.ToPropertyKey(key))) : throw InNonObject(key, o);

        internal static void CheckDestructure(JsValue v, FunctionCode fc, int source, int key)
        {
            if (v.IsNullish)
            {
                throw Errors.Type(DestructureError(v, source < 0 ? null : fc.Names[source], fc.Names[key]));
            }
        }

        /// <summary>The next key of a <c>for-in</c>, or <see cref="Exit"/> when there is none.</summary>
        internal static JsValue ForInNext(Agent ag, JsValue state)
        {
            Fuel(ag);
            return ForInGoOn(ag, state);
        }

        /// <summary><see cref="ForInNext"/> without its step.</summary>
        internal static JsValue ForInGoOn(Agent ag, JsValue state)
        {
            var walk = (ForInState)state.Ref!;
            if (walk.Next(out string? key))
            {
                return JsValue.FromString(key!);
            }

            // As in the interpreter: the slot that holds it is popped next.
            walk.Release(ag);
            return Exit();
        }

        // ---- bindings and scopes ----

        internal static void CheckLocal(JsValue v, FunctionCode fc, int name)
        {
            if (v.IsTdz)
            {
                Uninitialized(fc.Names[name]);
            }
        }

        private static void Uninitialized(string name) => throw Errors.Reference("Cannot access '" + name + "' before initialization");

        [MethodImpl(Inline)]
        internal static JsValue Tdz() => JsValue.Tdz;

        internal static JsValue LoadSlot(Frame f, int hops, int slot) => SlotRef(f.Env!, hops, slot);

        internal static JsValue LoadSlotChecked(Frame f, int hops, int slot)
        {
            Env e = f.Env!;
            for (; hops > 0; hops--)
            {
                e = e.Parent!;
            }

            JsValue v = e.Slots[slot];
            if (v.IsTdz)
            {
                Uninitialized(e.Info!.Names[slot]);
            }

            return v;
        }

        [MethodImpl(Inline)]
        internal static void StoreSlot(Frame f, int hops, int slot, JsValue v) => JsValue.Copy(ref SlotRef(f.Env!, hops, slot), v);

        internal static void StoreSlotChecked(Frame f, int hops, int slot, JsValue v)
        {
            Env e = f.Env!;
            for (; hops > 0; hops--)
            {
                e = e.Parent!;
            }

            if (e.Slots[slot].IsTdz)
            {
                Uninitialized(e.Info!.Names[slot]);
            }

            JsValue.Copy(ref e.Slots[slot], v);
        }

        internal static JsValue LoadGlobal(Frame f, FunctionCode fc, int name, int cache) => Vm.LoadGlobal(f.Realm, fc.Names[name], fc.Cache(cache));

        internal static void StoreGlobal(Frame f, FunctionCode fc, int name, JsValue v, int operand) => Vm.StoreGlobal(f.Realm, fc.Names[name], v, fc.Cache(operand >> 1), (operand & 1) != 0);

        internal static void PushScope(Frame f, FunctionCode fc, int scope) => f.Env = Env.Obtain(f.Env, fc.Scopes[scope]);

        internal static void PopScope(Frame f) => f.Env = Env.Leave(f.Env!);

        internal static void CopyScope(Frame f) => f.Env = f.Env!.Copy();

        internal static JsValue LoadArg(Frame f, int i) => i < f.ArgCount ? f.ArgArr![f.ArgOff + i] : default;

        internal static JsValue LoadThis(Frame f)
        {
            JsValue t = f.Context.This;
            if (t.IsTdz)
            {
                throw Errors.Reference("Must call super constructor in derived class before accessing 'this' or returning from derived constructor");
            }

            return t;
        }

        internal static JsValue MakeClosure(Frame f, FunctionCode fc, int i) => JsValue.FromObject(Vm.MakeClosure(f, fc.Functions[i]));

        internal static void ChargeEnv(Agent ag, int bytes) => ag.Alloc(bytes);

        // ---- objects ----

        internal static JsValue GetProp(Agent ag, FunctionCode fc, JsValue o, int name, int cache)
        {
            if (o.Ref is JsObject obj)
            {
                PropCache c = fc.Cache(cache);
                if (ReferenceEquals(obj.Shape, c.Shape))
                {
                    if (c.Holder is null)
                    {
                        return obj.Slots[c.Slot];
                    }

                    if (ReferenceEquals(c.Holder.Shape, c.HolderShape))
                    {
                        return c.Holder.Slots[c.Slot];
                    }
                }

                return GetPropSlow(ag, obj, o, fc.Names[name], c);
            }

            return GetPropOfPrimitive(ag, fc, o, name, cache);
        }

        /// <summary><see cref="GetProp"/> of "length": an array's is its own data property, which no shape lists and no cache holds.</summary>
        [MethodImpl(Inline)]
        internal static JsValue GetLength(Agent ag, FunctionCode fc, JsValue o, int name, int cache) =>
            o.Ref is JsArray array ? JsValue.FromNumber(array.Length) : GetProp(ag, fc, o, name, cache);

        private static JsValue GetPropOfPrimitive(Agent ag, FunctionCode fc, JsValue o, int name, int cache) => o.Ref switch
        {
            string or Rope => GetStringProp(ag.Realm, o, fc.Names[name], fc.Cache(cache)),
            _ => Ops.GetV(o, new PropertyKey(fc.Names[name])),
        };

        internal static void SetProp(FunctionCode fc, JsValue o, JsValue v, int name, int cache)
        {
            if (o.Ref is JsObject obj && !obj.SlowWrite)
            {
                PropCache c = fc.Cache(cache);
                if (ReferenceEquals(obj.Shape, c.Shape) && c.Holder is null)
                {
                    JsValue.Copy(ref obj.Slots[c.Slot], v);
                    return;
                }

                SetPropSlow(obj, fc.Names[name], v, c, fc.Strict);
            }
            else
            {
                Ops.SetV(o, new PropertyKey(fc.Names[name]), v, fc.Strict);
            }
        }

        /// <summary><see cref="GetElem"/> with the element of a dense array read in the calling method, for optimized code.</summary>
        [MethodImpl(Inline)]
        internal static JsValue ElementInPlace(FunctionCode fc, int pc, JsValue o, JsValue k, Agent ag)
        {
            if (o.Ref is JsArray { Dense: { } dense } arr && k.IsNumber)
            {
                double d = k.Num;
                uint i = (uint)d;
                if (i == d && i < (uint)arr.Count)
                {
                    JsValue v = dense[i];
                    if (!v.IsHole)
                    {
                        return v;
                    }
                }
            }

            return GetElem(fc, pc, o, k, ag);
        }

        internal static JsValue GetElem(FunctionCode fc, int pc, JsValue o, JsValue k, Agent ag)
        {
            if (o.Ref is JsArray { Dense: { } dense } arr && k.IsNumber)
            {
                double d = k.Num;
                uint i = (uint)d;
                if (i == d && i < (uint)arr.Count)
                {
                    JsValue v = dense[i];
                    if (!v.IsHole)
                    {
                        return v;
                    }
                }
            }
            else if (o.Ref is JsTypedArray ta && k.IsNumber)
            {
                return ta.GetByNumber(k.Num);
            }

            if ((o.Ref is not JsArray || !k.IsNumber) && ag.Opt is not null)
            {
                fc.SawTypes(pc, o, k);
            }

            return Vm.GetElem(o, k, ag);
        }

        internal static void SetElem(FunctionCode fc, int pc, JsValue o, JsValue k, JsValue v)
        {
            if ((o.Ref is not JsArray || !k.IsNumber) && Agent.Current.Opt is not null)
            {
                fc.SawTypes(pc, o, k);
            }

            Vm.SetElem(o, k, v, fc.Strict);
        }

        internal static JsValue NewObject(Agent ag, Frame f, int slots)
        {
            ag.Alloc(64);
            return JsValue.FromObject(NewLiteral(f.Realm, slots));
        }

        internal static JsValue NewArray(Agent ag, Frame f, int capacity)
        {
            ag.Alloc(48);
            return JsValue.FromObject(new JsArray(f.Realm.ArrayPrototype, capacity));
        }

        /// <summary>A store into a frame, without the write barrier for a value that holds no reference.</summary>
        [MethodImpl(Inline)]
        internal static void Store(JsValue[] st, int i, JsValue v) => JsValue.Copy(ref st[i], v);

        /// <summary>A store on a way back to the interpreter, which is rare: a call, so that it takes little of the method's size.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void StoreCold(JsValue[] st, int i, JsValue v) => JsValue.Copy(ref st[i], v);

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void StoreNumberCold(JsValue[] st, int i, double d) => st[i] = JsValue.FromNumber(d);

        [MethodImpl(Inline)]
        internal static ulong NumberBits(double d) => JsValue.NumberBits(d);

        /// <summary>
        /// A number local taken over from a frame. One that nothing reads again may never have been written, and then holds no number.
        /// </summary>
        [MethodImpl(Inline)]
        internal static double NumberOrZero(JsValue v) => JsValue.Numeric(v) ? JsValue.NumberOf(v) : 0;

        internal static void ArrayPush(JsValue array, JsValue v) => ((JsArray)array.Ref!).Push(v);

        /// <summary>Runs an instruction the interpreter keeps outside its loop; the operands are in the frame.</summary>
        internal static int Shared(Agent ag, Frame f, int pc, int sp)
        {
            FunctionCode fc = f.Code;
            return RunCold(ag, f, f.Stack, fc, fc.Ops[pc], sp, pc + 1).Pc;
        }

        /// <summary><c>super(...)</c> with the arguments in the frame.</summary>
        internal static int SuperCall(Agent ag, Frame f, int pc, int sp)
        {
            Instr ins = f.Code.Ops[pc];
            JsValue[] args;
            if (ins.A < 0)
            {
                args = new JsValue[f.ArgCount];
                Array.Copy(f.ArgArr!, f.ArgOff, args, 0, f.ArgCount);
            }
            else
            {
                args = new JsValue[ins.A];
                Array.Copy(f.Stack, sp - ins.A, args, 0, ins.A);
                sp -= ins.A;
            }

            f.Stack[sp] = Vm.SuperCall(f, args);
            return pc + 1;
        }

        /// <summary>The parent constructor, taken before the arguments of <c>super(...)</c> run.</summary>
        internal static int SuperConstructor(Agent ag, Frame f, int pc, int sp)
        {
            f.Stack[sp] = SuperConstructorOf(f);
            return pc + 1;
        }

        /// <summary><c>super(...)</c> on that constructor, which is under the arguments.</summary>
        internal static int SuperCallOn(Agent ag, Frame f, int pc, int sp)
        {
            Vm.SuperCallOn(f, f.Stack, sp, f.Code.Ops[pc].A);
            return pc + 1;
        }

        internal static void TryEnter(Frame f, int handler, int sp) => (f.Handlers ??= new List<Handler>(2)).Add(new Handler { Pc = handler, Sp = sp, Env = f.Env });

        internal static void TryLeave(Frame f) => f.Handlers!.RemoveAt(f.Handlers.Count - 1);

        // ---- calls ----

        /// <summary>A compiled call site's note of its callee, for the optimizing tier (<see cref="FunctionCode.NotesCalls"/>).</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void NoteCall(FunctionCode fc, int pc, object? callee, object? receiver)
        {
            if (--fc.CallNotesLeft <= 0)
            {
                fc.CallsSettled = true;
            }

            if (callee is ScriptFunction sf)
            {
                fc.SawCall(pc, sf.Code);
            }
            else if (callee is NativeFunction native)
            {
                fc.SawCall(pc, native, receiver);
            }
        }

        /// <summary>The callee, receiver and arguments are in the caller's frame from <paramref name="bs"/>, and its position is the call.</summary>
        // Compiled into FramedCallN and FramedNewN (Frameless.g.cs), so that a call from script to script takes no more .NET frames than
        // it did when the call site called this itself: how deep script gets through built-ins on a small stack depends on it.
        [MethodImpl(Inline)]
        internal static JsValue Call(Agent ag, Frame f, int bs, int argc)
        {
            JsValue[] st = f.Stack;
            JsValue fv = st[bs];
            if (fv.Ref is ScriptFunction sf)
            {
                if (sf.Code.Free is not null && ReferenceEquals(sf.Realm, ag.Realm))
                {
                    // The site's own test failed on the number of arguments (Frameless.cs).
                    f.Sp = bs;
                    return FreeAdapted(ag, sf, st[bs + 1], new ReadOnlySpan<JsValue>(st, bs + 2, argc));
                }

                Fuel(ag);
                if (ag.CallDepth >= ag.Limits.MaxCallDepth)
                {
                    throw Errors.Range("Maximum call stack size exceeded");
                }

                return Invoke(ag, f, PrepareFrame(ag, sf, st[bs + 1], st, bs + 2, argc, null), bs);
            }

            if (fv.Ref is NativeFunction nfn)
            {
                Fuel(ag);
                JsValue cv = st[bs + 1];
                JsValue c0 = argc == 1 ? st[bs + 2] : default;
                if (ReferenceEquals(nfn.Fn, Builtins.CharCodeAt) && argc == 1 && c0.IsNumber && TryCharCode(cv.Ref, c0.Num, out char unit))
                {
                    return JsValue.FromNumber(unit);
                }

                return nfn.Call(ag, cv, new ReadOnlySpan<JsValue>(st, bs + 2, argc));
            }

            if (fv.Ref is JsObject fo && fo.IsCallable)
            {
                Fuel(ag);
                return fo.Call(st[bs + 1], new ReadOnlySpan<JsValue>(st, bs + 2, argc));
            }

            throw Errors.NotAFunction(f.Code.NameAt(f.Code.Ops[f.Pc].B));
        }

        /// <summary>
        /// A call site of the plain form (CodeCache): <see cref="Call"/> as a method of its own, so that the site is a call and nothing more.
        /// A call that reaches a frameless function from here goes through the adapter; the caller's code counts them, and gets the form
        /// that calls such functions directly when there have been enough.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsValue PlainCall(Agent ag, Frame f, int bs, int argc)
        {
            FunctionCode code = f.Code;
            if (code.AdaptedCalls != 0 && f.Stack[bs].Ref is ScriptFunction { Code.Free: not null })
            {
                WantDirect(ag, code);
            }

            return Call(ag, f, bs, argc);
        }

        /// <summary><see cref="Construct"/> for a site of the plain form.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsValue PlainConstruct(Agent ag, Frame f, int bs, int argc) => Construct(ag, f, bs, argc);

        /// <summary>The constructor and arguments are in the caller's frame from <paramref name="bs"/>, and its position is the <c>new</c>.</summary>
        [MethodImpl(Inline)]
        internal static JsValue Construct(Agent ag, Frame f, int bs, int argc)
        {
            JsValue[] st = f.Stack;
            JsValue cv = st[bs];
            if (cv.Ref is ScriptFunction sf && sf.IsConstructor)
            {
                Fuel(ag);
                if (ag.CallDepth >= ag.Limits.MaxCallDepth)
                {
                    throw Errors.Range("Maximum call stack size exceeded");
                }

                return Invoke(ag, f, PrepareFrame(ag, sf, default, st, bs + 1, argc, sf), bs);
            }

            if (cv.Ref is JsObject co && co.IsConstructor)
            {
                return co.Construct(new ReadOnlySpan<JsValue>(st, bs + 1, argc), co);
            }

            throw Errors.Type(f.Code.NameAt(f.Code.Ops[f.Pc].B) + " is not a constructor");
        }

        /// <summary>
        /// Enters a callee from compiled code. When the callee is not compiled, or the host stack is running low, the prepared frame is left
        /// current and every compiled caller returns to the interpreter, which uses no host stack for script calls.
        /// </summary>
        private static JsValue Invoke(Agent ag, Frame caller, Frame callee, int bs)
        {
            caller.Sp = bs;
            callee.Caller = caller;
            callee.Depth = ++ag.CallDepth;
            ag.Frame = callee;
            SetRealm(ag, callee.Realm);
            CompiledCode? code = Compiled(ag, callee.Code);
            if (code is null)
            {
                Profiling.Exit(caller, ProfileExit.CalleeNotCompiled, callee.Code);
                return Exit();
            }

            if (!ag.HasHostRoom(Agent.CompiledMargin(callee.Code)))
            {
                Profiling.Exit(caller, ProfileExit.NoHostStack, callee.Code);
                ag.Short = true;
                return Exit();
            }

            JsValue r;
            Profiling.Tier(callee, compiled: true);
            try
            {
                r = code(ag, callee, 0);
            }
            catch (JsException e) when (callee.Handlers is { Count: > 0 })
            {
                // Caught here, before the .NET stack of the compiled callers is lost with what they hold.
                Catch(ag, callee, e);
                Profiling.Exit(callee, ProfileExit.Caught);
                Profiling.Exit(caller, ProfileExit.CalleeLeft, callee.Code);
                return Exit();
            }

            if (!IsExit(r))
            {
                ag.CallDepth--;
                ag.Frame = caller;
                SetRealm(ag, caller.Realm);
                Frame.Recycle(callee);
            }
            else
            {
                Profiling.Exit(caller, ProfileExit.CalleeLeft, callee.Code);
            }

            return r;
        }

        /// <summary>Unwinds to the innermost handler of <paramref name="f"/>, as the interpreter does, leaving it to run the handler.</summary>
        private static void Catch(Agent ag, Frame f, JsException e)
        {
            Settle(ag, e);
            JsValue thrown = e.Value;
            ag.Unwinding = e.Site.IsNone ? ThrowPoint.At(ag.Frame) : e.Site;
            ag.CurrentNative = null;
            for (Frame above = ag.Frame!; !ReferenceEquals(above, f); above = above.Caller!)
            {
                ag.CallDepth--;
                above.State = FrameState.Completed;
            }

            List<Handler> handlers = f.Handlers!;
            Handler h = handlers[^1];
            handlers.RemoveAt(handlers.Count - 1);
            f.Env = h.Env;
            f.Stack[h.Sp] = thrown;
            f.Sp = h.Sp + 1;
            f.Pc = h.Pc;
            ag.Frame = f;
            ag.Realm = f.Realm;
        }

        internal static JsValue Return(Frame f, JsValue rv)
        {
            if (f.IsConstruct)
            {
                f.Handlers?.Clear();
                rv = ConstructResult(f, rv);
            }

            f.State = FrameState.Completed;
            return rv;
        }
    }

    /// <summary>Makes <paramref name="realm"/> current; it almost always already is.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SetRealm(Agent ag, Realm realm)
    {
        if (!ReferenceEquals(ag.Realm, realm))
        {
            ag.Realm = realm;
        }
    }

    /// <summary>The compiled form of <paramref name="code"/>, compiling it once it has run often enough.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static CompiledCode? Compiled(Agent ag, FunctionCode code) =>
        code.Compiled ?? (code.Heat < ag.CompileThreshold && (++code.Heat >= ag.CompileThreshold || code.Heat == RecursiveAI.OneEcma.Jit.CodeCache.AdoptAt) ? TryCompile(ag, code) : null);

    /// <summary>
    /// Whether <paramref name="code"/> is on its way to being compiled: past a quarter of the threshold. What its calls go to is noted only then,
    /// since most code never gets that far and the notes take a reference per instruction.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool Warm(Agent ag, FunctionCode code) => code.Heat < ag.CompileThreshold && code.Heat >= ag.CompileThreshold >> 2;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static CompiledCode? TryCompile(Agent ag, FunctionCode code)
    {
        // Before any compiled form is looked for: an engine with the optimizing tier on needs forms that note their callees.
        code.NotesCalls = ag.Opt is not null;
        code.DeoptChecks = ag.DeoptEvery > 0;
        if (code.Heat < ag.CompileThreshold)
        {
            // Not hot yet, only old enough to look for what is compiled already.
            if (System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported)
            {
                RecursiveAI.OneEcma.Jit.CodeCache.Adopt(code);

                // Code taken over this early is still to be optimized.
                if (code.Compiled is not null && ag.Opt is { } early)
                {
                    ag.ArmOptimizer(early, code);
                }
            }

            return code.Compiled;
        }

        // Asked for once: a background compilation fills code.Compiled in when it is done.
        code.Heat = int.MaxValue;
        if (ag.Opt is { } opt)
        {
            ag.ArmOptimizer(opt, code);
        }

        if (System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported)
        {
            RecursiveAI.OneEcma.Jit.CodeCache.Request(code, ag.CompileInBackground);
        }

        return code.Compiled;
    }

    /// <summary>
    /// Runs compiled code for the current frame <paramref name="f"/> from <paramref name="entry"/> (its start or a loop header). The frame's
    /// position and stack pointer must be those of the entry. Returns the frame the interpreter continues with, its position and stack
    /// pointer set, or null when a frame entered from native code returned <paramref name="result"/>. <paramref name="returned"/> says the call completed
    /// and the frame given back is its caller, with the value pushed.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Frame? RunCompiled(Agent ag, Frame f, CompiledCode code, int entry, out JsValue result, out bool returned)
    {
        result = default;
        returned = false;
        if (!ag.HasHostRoom(Agent.CompiledMargin(f.Code)))
        {
            Profiling.Exit(f, ProfileExit.NoHostStack);
            ag.Short = true;
            return f;
        }

        Profiling.Tier(f, compiled: true);
        JsValue rv = code(ag, f, entry);
        if (Jit.IsExit(rv))
        {
            Profiling.Tier(f, compiled: false);
            return ag.Frame;
        }

        ag.CallDepth--;
        if (f.IsEntry)
        {
            ag.Frame = f.Caller;
            result = rv;
            return null;
        }

        Frame caller = f.Caller!;
        ag.Frame = caller;
        SetRealm(ag, caller.Realm);
        caller.Stack[caller.Sp++] = rv;
        caller.Pc++;
        Frame.Recycle(f);
        returned = true;
        return caller;
    }
}

/// <summary>A function translated to IL: runs the frame from instruction <paramref name="entry"/> and returns its completion value or the value <see cref="Vm.Jit.Exit"/> makes.</summary>
internal delegate JsValue CompiledCode(Agent ag, Frame f, int entry);
