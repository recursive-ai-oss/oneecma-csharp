using System.Reflection.Emit;
using RecursiveAI.OneEcma.Jit;
using RecursiveAI.OneEcma.Syntax;

namespace RecursiveAI.OneEcma.Jit
{
    // INSTRUCTIONS THAT THE INTERPRETER RUNS ON A FRAME, IN A FUNCTION WITHOUT ONE.
    //
    // With a frame, compiled code writes its operands to the frame and runs the interpreter's own handler (Analysis.Shared). A frameless
    // function has no frame, so each of these has a helper that takes its operands as values and does what the handler does, in the same
    // order, with the position set first: what a script sees, what is billed and where an error is thrown are the same.

    internal sealed partial class Translator
    {
        /// <summary>Emits an instruction that <see cref="Analysis.SharedFree"/> takes and <see cref="FreeInstruction"/> does not; false for the others.</summary>
        private bool FreeShared(int pc, Instr ins, Kind[] s)
        {
            int d = s.Length;
            if (!Analysis.FreeHelper(ins.Op))
            {
                return false;
            }

            BoxNumbers(s, d);
            Position(pc);
            switch (ins.Op)
            {
                case Op.ToStringOp:
                    Operand(d - 1);
                    Call(nameof(Vm.Jit.FreeToString));
                    StoreValue(d - 1);
                    break;
                case Op.RequireObjectCoercible:
                    Operand(d - 1);
                    Call(nameof(Vm.Jit.FreeRequireObjectCoercible));
                    break;
                case Op.ThrowIfNotObject:
                    Operand(d - 1);
                    Call(nameof(Vm.Jit.FreeThrowIfNotObject));
                    break;
                case Op.TemplateConcat or Op.InstanceOf or Op.Exp:
                    Operand(d - 2);
                    Operand(d - 1);
                    Call(ins.Op switch
                    {
                        Op.TemplateConcat => nameof(Vm.Jit.FreeConcat),
                        Op.InstanceOf => nameof(Vm.Jit.FreeInstanceOf),
                        _ => nameof(Vm.Jit.FreeExp),
                    });
                    StoreValue(d - 2);
                    break;
                case Op.TypeofGlobal or Op.TemplateObject:
                    _il.Emit(OpCodes.Ldarg_2);
                    _il.Emit(OpCodes.Ldloc, _fc);
                    Int(ins.A);
                    Call(ins.Op == Op.TypeofGlobal ? nameof(Vm.Jit.FreeTypeofGlobal) : nameof(Vm.Jit.FreeTemplateObject));
                    StoreValue(d);
                    break;
                case Op.NewRegExp:
                    _il.Emit(OpCodes.Ldarg_2);
                    _il.Emit(OpCodes.Ldloc, _fc);
                    Int(ins.A);
                    Int(ins.B);
                    Call(nameof(Vm.Jit.FreeNewRegExp));
                    StoreValue(d);
                    break;
                case Op.ToPropKey:
                    Operand(ins.B == 1 ? d - 2 : d - 1);
                    Operand(d - 1);
                    Int(ins.B);
                    Call(nameof(Vm.Jit.FreeToPropKey));
                    StoreValue(d - 1);
                    break;
                case Op.ArrayPushHole:
                    Operand(d - 1);
                    Call(nameof(Vm.Jit.FreeArrayPushHole));
                    break;
                case Op.CopyDataProps or Op.SetProtoLiteral:
                    Operand(d - 2);
                    Operand(d - 1);
                    Call(ins.Op == Op.CopyDataProps ? nameof(Vm.Jit.FreeCopyDataProps) : nameof(Vm.Jit.FreeSetProtoLiteral));
                    break;
                case Op.ObjectRest:
                    _il.Emit(OpCodes.Ldarg_2);
                    Operand(d - 2);
                    Operand(d - 1);
                    Call(nameof(Vm.Jit.FreeObjectRest));
                    StoreValue(d - 2);
                    break;
                case Op.ArraySpread:
                    Operand(d - 2);
                    Operand(d - 1);
                    Int(ins.A);
                    _il.Emit(OpCodes.Ldloc, _fc);
                    Int(ins.B);
                    Call(nameof(Vm.Jit.FreeArraySpread));
                    break;
                case Op.DefineFieldComputed:
                    Operand(d - 3);
                    Operand(d - 2);
                    Operand(d - 1);
                    Call(nameof(Vm.Jit.FreeDefineFieldComputed));
                    break;
                case Op.DefineMethodOp:
                    Operand(ins.A >= 0 ? d - 2 : d - 3);
                    Operand(ins.A >= 0 ? d - 1 : d - 2);
                    Operand(d - 1);
                    _il.Emit(OpCodes.Ldloc, _fc);
                    Int(ins.A);
                    Int(ins.B);
                    Call(nameof(Vm.Jit.FreeDefineMethod));
                    break;
                case Op.SetFnNameKey:
                    Operand(d - 1);
                    Operand(d - 2);
                    Int(ins.A);
                    Call(nameof(Vm.Jit.FreeSetFunctionName));
                    break;
                case Op.CollectRest:
                    _il.Emit(OpCodes.Ldarg_2);
                    Span();
                    Int(ins.A);
                    Call(nameof(Vm.Jit.FreeCollectRest));
                    StoreValue(d);
                    break;
                case Op.NewArrayLit:
                    _il.Emit(OpCodes.Ldarg_1);
                    _il.Emit(OpCodes.Ldarg_2);
                    Int(ins.A);
                    Call(nameof(Vm.Jit.FreeNewArrayLit));
                    StoreValue(d);
                    break;
                case Op.CallSpread:
                    Operand(d - 3);
                    Operand(d - 2);
                    Operand(d - 1);
                    _il.Emit(OpCodes.Ldloc, _fc);
                    Int(ins.B);
                    Call(nameof(Vm.Jit.FreeCallSpread));
                    StoreValue(d - 3);
                    break;
                case Op.NewSpread:
                    Operand(d - 2);
                    Operand(d - 1);
                    _il.Emit(OpCodes.Ldloc, _fc);
                    Int(ins.B);
                    Call(nameof(Vm.Jit.FreeNewSpread));
                    StoreValue(d - 2);
                    break;
                case Op.GetIterator:
                    Operand(d - 1);
                    _il.Emit(OpCodes.Ldloc, _fc);
                    Int(ins.B);
                    Result(d);
                    Call(nameof(Vm.Jit.FreeGetIterator));
                    StoreValue(d - 1);
                    break;
                case Op.GetIteratorLit:
                    _il.Emit(OpCodes.Ldarg_1);
                    _il.Emit(OpCodes.Ldarg_2);
                    Operand(d - 1);
                    _il.Emit(OpCodes.Ldloc, _fc);
                    Int(ins.B);
                    Result(d);
                    Call(nameof(Vm.Jit.FreeGetIteratorLit));
                    StoreValue(d - 1);
                    break;
                case Op.IterNext:
                    _il.Emit(OpCodes.Ldarg_1);
                    Operand(d - 2);
                    Operand(d - 1);
                    Call(nameof(Vm.Jit.FreeIterNext));
                    StoreValue(d);
                    Operand(d);
                    Call(nameof(Vm.Jit.IsExit));
                    _il.Emit(OpCodes.Brtrue, _labels[ins.A]);
                    break;
                case Op.IterStep or Op.IterRest:
                    _il.Emit(OpCodes.Ldarg_1);
                    if (ins.Op == Op.IterRest)
                    {
                        _il.Emit(OpCodes.Ldarg_2);
                    }

                    Operand(d - 2);
                    Operand(d - 1);
                    _il.Emit(OpCodes.Ldloca, _locals[ins.A]!);
                    Call(ins.Op == Op.IterStep ? nameof(Vm.Jit.FreeIterStep) : nameof(Vm.Jit.FreeIterRest));
                    StoreValue(d);
                    break;
                case Op.IterClose:
                    Operand(d - 2 - ins.B);
                    Call(nameof(Vm.Jit.FreeIterClose));
                    break;
                case Op.IterCloseIfNotDone:
                    Operand(d - 2 - ins.B);
                    _il.Emit(OpCodes.Ldloc, _locals[ins.A]!);
                    Call(nameof(Vm.Jit.FreeIterCloseIfNotDone));
                    break;
                case Op.IterCloseLit:
                    _il.Emit(OpCodes.Ldarg_2);
                    Operand(d - 2 - ins.B);
                    _il.Emit(OpCodes.Ldloc, _locals[ins.A]!);
                    Call(nameof(Vm.Jit.FreeIterCloseLit));
                    break;
                case Op.IterCloseSilent:
                    Operand(d - 3);
                    Operand(d - 2);
                    if (ins.A < 0)
                    {
                        Call(nameof(Vm.Jit.FreeIterCloseSilent));
                    }
                    else
                    {
                        _il.Emit(OpCodes.Ldloc, _locals[ins.A]!);
                        Call(nameof(Vm.Jit.FreeIterCloseSilentIfNotDone));
                    }

                    break;
                default:
                    throw new InvalidOperationException("No frameless form of " + ins.Op + ".");
            }

            return true;
        }

        private void Operand(int d) => _il.Emit(OpCodes.Ldloc, ValueAt(d));

        /// <summary>The address of operand <paramref name="d"/>, for a helper that leaves a second result there.</summary>
        private void Result(int d)
        {
            Forget(d);
            _il.Emit(OpCodes.Ldloca, ValueAt(d));
        }
    }
}

namespace RecursiveAI.OneEcma
{
    internal static partial class Vm
    {
        internal static partial class Jit
        {
            internal static void FreeNoArguments(Act act) => act.Arguments = null;

            internal static JsValue FreeToString(JsValue v) => v.IsString ? v : JsValue.FromString(Ops.ToStr(v));

            internal static void FreeRequireObjectCoercible(JsValue v) => Ops.RequireObjectCoercible(v);

            internal static void FreeThrowIfNotObject(JsValue v)
            {
                if (!v.IsObject)
                {
                    throw Errors.Type("Iterator result " + Ops.DisplayValue(v) + " is not an object");
                }
            }

            internal static JsValue FreeConcat(JsValue a, JsValue b) => Ops.Concat(a, b);

            internal static JsValue FreeInstanceOf(JsValue value, JsValue target) => JsValue.FromBoolean(Ops.InstanceOf(value, target));

            internal static JsValue FreeExp(JsValue a, JsValue b) => Ops.Arith(BinaryOp.Exponent, a, b);

            internal static JsValue FreeTypeofGlobal(ScriptFunction fn, FunctionCode fc, int name) => JsValue.FromString(TypeofGlobal(fn.Realm, fc.Names[name]));

            internal static JsValue FreeTemplateObject(ScriptFunction fn, FunctionCode fc, int site) =>
                JsValue.FromObject(fn.Realm.GetTemplateObject((TemplateSite)fc.Tables[site]));

            internal static JsValue FreeNewRegExp(ScriptFunction fn, FunctionCode fc, int pattern, int flags) =>
                RegExpHook.Create(fn.Realm, fc.Names[pattern], fc.Names[flags], fc.Literals);

            // With `check`, `target` is the base of a member expression, looked at before the key is converted.
            internal static JsValue FreeToPropKey(JsValue target, JsValue k, int check)
            {
                if (check == 1 && target.IsNullish)
                {
                    throw Errors.Type("Cannot read properties of " + (target.IsNull ? "null" : "undefined") + KeySuffix("reading", k));
                }

                return k.IsString || k.IsNumber || k.IsSymbol ? k : Ops.ToPropertyKey(k).ToValue();
            }

            internal static void FreeArrayPushHole(JsValue array) => ArrayPushHole((JsArray)array.Ref!);

            internal static void FreeCopyDataProps(JsValue target, JsValue source) => CopyDataProperties((JsObject)target.Ref!, source, null);

            internal static void FreeSetProtoLiteral(JsValue target, JsValue v)
            {
                if (v.IsObject || v.IsNull)
                {
                    ((JsObject)target.Ref!).SetPrototypeOf(v.AsObject);
                }
            }

            internal static JsValue FreeObjectRest(ScriptFunction fn, JsValue source, JsValue keys) => ObjectRest(fn.Realm, source, (JsArray)keys.Ref!);

            internal static void FreeArraySpread(JsValue target, JsValue iterable, int inCall, FunctionCode fc, int text) =>
                SpreadInto((JsArray)target.Ref!, iterable, inCall == 1, fc.NameAt(text));

            internal static void FreeDefineFieldComputed(JsValue target, JsValue key, JsValue v) =>
                ((JsObject)target.Ref!).DefineLiteralProperty(Ops.ToPropertyKey(key), v);

            internal static void FreeDefineMethod(JsValue target, JsValue key, JsValue method, FunctionCode fc, int name, int flags) =>
                DefineMethod((JsObject)target.Ref!, name >= 0 ? new PropertyKey(fc.Names[name]) : Ops.ToPropertyKey(key), (ScriptFunction)method.Ref!, flags);

            internal static void FreeSetFunctionName(JsValue fn, JsValue key, int prefix) => SetFunctionNameFromKey(fn, key, prefix);

            internal static JsValue FreeCollectRest(ScriptFunction fn, ReadOnlySpan<JsValue> args, int from)
            {
                var arr = new JsArray(fn.Realm.ArrayPrototype, Math.Max(args.Length - from, 0));
                for (int i = from; i < args.Length; i++)
                {
                    arr.Push(args[i]);
                }

                return JsValue.FromObject(arr);
            }

            internal static JsValue FreeNewArrayLit(Agent ag, ScriptFunction fn, int source)
            {
                ag.Alloc(48);
                return JsValue.FromObject(LiteralSources.NewArray(ag, fn.Realm, source));
            }

            internal static JsValue FreeCallSpread(JsValue callee, JsValue self, JsValue args, FunctionCode fc, int text) =>
                CallValue(callee, self, ArgsFromArray(args), fc.NameAt(text));

            internal static JsValue FreeNewSpread(JsValue callee, JsValue args, FunctionCode fc, int text)
            {
                JsValue[] spread = ArgsFromArray(args);
                return callee.Ref is JsObject { IsConstructor: true } c ? c.Construct(spread, c) : throw Errors.Type(fc.NameAt(text) + " is not a constructor");
            }

            internal static JsValue FreeGetIterator(JsValue iterable, FunctionCode fc, int text, out JsValue next)
            {
                JsObject iterator = OpenIterator(iterable, fc.NameAt(text));
                next = iterator.Get("next");
                return JsValue.FromObject(iterator);
            }

            internal static JsValue FreeGetIteratorLit(Agent ag, ScriptFunction fn, JsValue source, FunctionCode fc, int text, out JsValue next) =>
                LiteralSources.TryOpen(ag, fn.Realm, (JsArray)source.Ref!, out ArrayIteratorObject? own, out next)
                    ? JsValue.FromObject(own)
                    : FreeGetIterator(source, fc, text, out next);

            /// <summary>The next value, or <see cref="Exit"/> when the iterator is done.</summary>
            internal static JsValue FreeIterNext(Agent ag, JsValue iterator, JsValue next)
            {
                Fuel(ag);
                return TryIterNext((JsObject)iterator.Ref!, next, out JsValue v) ? v : Exit();
            }

            internal static JsValue FreeIterStep(Agent ag, JsValue iterator, JsValue next, ref JsValue done) =>
                IterStep(ag, (JsObject)iterator.Ref!, next, ref done);

            internal static JsValue FreeIterRest(Agent ag, ScriptFunction fn, JsValue iterator, JsValue next, ref JsValue done) =>
                IterRest(ag, fn.Realm, (JsObject)iterator.Ref!, next, ref done);

            internal static void FreeIterClose(JsValue iterator) => Ops.IteratorClose((JsObject)iterator.Ref!);

            internal static void FreeIterCloseIfNotDone(JsValue iterator, JsValue done)
            {
                if (!done.IsTrue)
                {
                    Ops.IteratorClose((JsObject)iterator.Ref!);
                }
            }

            internal static void FreeIterCloseLit(ScriptFunction fn, JsValue iterator, JsValue done) =>
                LiteralSources.Close(fn.Realm, (JsObject)iterator.Ref!, done.IsTrue);

            internal static void FreeIterCloseSilent(JsValue iterator, JsValue next) =>
                Ops.IteratorCloseSilently(new IteratorRecord((JsObject)iterator.Ref!, next));

            internal static void FreeIterCloseSilentIfNotDone(JsValue iterator, JsValue next, JsValue done)
            {
                if (!done.IsTrue)
                {
                    FreeIterCloseSilent(iterator, next);
                }
            }
        }
    }
}
