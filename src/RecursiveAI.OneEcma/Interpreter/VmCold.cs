using System.Numerics;
using System.Runtime.CompilerServices;
using RecursiveAI.OneEcma.Syntax;

namespace RecursiveAI.OneEcma;

internal static partial class Vm
{
    /// <summary>
    /// The operations that are rare in hot code and never change the running frame. They live outside <see cref="Run{TTrace}"/> so that the
    /// dispatch loop stays small enough for the compiler to keep its registers and inline its helpers; the loop passes its registers in and
    /// takes the new stack pointer and program counter back. Its .NET frame is large: an operation that script code can recurse through
    /// (a conversion, a getter, a constructor) reaches less deep from here than from the loop.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (int Sp, int Pc) RunCold(Agent ag, Frame f, JsValue[] st, FunctionCode fc, Instr ins, int sp, int pc)
    {
        Instr[] code = fc.Ops;
        switch (ins.Op)
        {
                case Op.Swap:
                    (st[sp - 1], st[sp - 2]) = (st[sp - 2], st[sp - 1]);
                    break;
                case Op.InitLocalTdz:
                    for (int i = 0; i < ins.B; i++)
                    {
                        st[ins.A + i] = JsValue.Tdz;
                    }

                    break;
                case Op.ChargeEnv:
                    ag.Alloc(ins.A);
                    break;
                case Op.CopyScope:
                    f.Env = f.Env!.Copy();
                    break;
                case Op.JmpNullishUndef:
                    if (st[sp - 1].IsNullish)
                    {
                        st[sp - 1] = default;
                        pc = ins.A;
                    }

                    break;
                case Op.JmpNullishUndef2:
                    if (st[sp - 2].IsNullish)
                    {
                        sp -= 1;
                        st[sp - 1] = default;
                        pc = ins.A;
                    }

                    break;
                case Op.TryEnter:
                    (f.Handlers ??= new List<Handler>(2)).Add(new Handler { Pc = ins.A, Sp = sp - ins.B, Env = f.Env });
                    break;
                case Op.TryLeave:
                    f.Handlers!.RemoveAt(f.Handlers.Count - 1);
                    break;
                case Op.Dup2:
                    st[sp] = st[sp - 2];
                    st[sp + 1] = st[sp - 1];
                    sp += 2;
                    break;
                case Op.DupUnder:
                    st[sp] = st[sp - 2];
                    sp++;
                    break;
                case Op.Rot3:
                    {
                        JsValue a = st[sp - 3];
                        st[sp - 3] = st[sp - 2];
                        st[sp - 2] = st[sp - 1];
                        st[sp - 1] = a;
                        break;
                    }

                case Op.Rot4:
                    {
                        JsValue a = st[sp - 4];
                        st[sp - 4] = st[sp - 3];
                        st[sp - 3] = st[sp - 2];
                        st[sp - 2] = st[sp - 1];
                        st[sp - 1] = a;
                        break;
                    }

                case Op.ThrowConstAssignLocal:
                    if (st[ins.A].IsTdz)
                    {
                        throw Errors.Reference("Cannot access '" + fc.Names[ins.B] + "' before initialization");
                    }

                    throw Errors.Type("Assignment to constant variable.");
                case Op.ThrowConstAssign:
                    {
                        Env e = f.Env!;
                        for (int h = ins.A; h > 0; h--)
                        {
                            e = e.Parent!;
                        }

                        if (e.Slots[ins.B].IsTdz)
                        {
                            throw Errors.Reference("Cannot access '" + e.Info!.Names[ins.B] + "' before initialization");
                        }

                        throw Errors.Type("Assignment to constant variable.");
                    }

                case Op.LoadImport:
                    {
                        Env e = f.Env!;
                        for (int h = ins.A; h > 0; h--)
                        {
                            e = e.Parent!;
                        }

                        st[sp++] = ModuleLoader.ReadImport(e.Slots[ins.B], e.Info!.Names[ins.B]);
                        break;
                    }

                case Op.GlobalUnbound:
                    st[sp++] = JsValue.FromBoolean(!f.Realm.GlobalLexicals.ContainsKey(fc.Names[ins.A]) && !f.Realm.Global.HasProperty(new PropertyKey(fc.Names[ins.A])));
                    break;
                case Op.TypeofGlobal:
                    st[sp++] = JsValue.FromString(TypeofGlobal(f, fc.Names[ins.A]));
                    break;
                case Op.DeclareGlobals:
                    DeclareGlobals(f.Realm, (GlobalDeclsView)fc.Tables[ins.A]);
                    break;
                case Op.InitGlobalLexical:
                    f.Realm.GlobalLexicals[fc.Names[ins.A]].Value = st[--sp];
                    break;
                case Op.DefineGlobalFunction:
                    DefineGlobalFunction(f.Realm, fc.Names[ins.A], st[--sp]);
                    break;
                case Op.LoadDyn:
                    st[sp++] = LoadDynamic(f, fc.Names[ins.A], out _, false);
                    break;
                case Op.LoadDynCall:
                    {
                        JsValue v = LoadDynamic(f, fc.Names[ins.A], out JsValue thisV, true);
                        st[sp++] = v;
                        st[sp++] = thisV;
                        break;
                    }

                case Op.StoreDyn:
                    StoreDynamic(f, fc.Names[ins.A], st[--sp], ins.B != 0, false);
                    break;
                case Op.ResolveDynRef:
                    st[sp++] = new JsValue(new DynRefBox { R = ResolveDynamic(f, fc.Names[ins.A]) }, 0);
                    break;
                case Op.GetDynRef:
                    st[sp - 1] = LoadFromDyn(((DynRefBox)st[sp - 1].Ref!).R, fc.Names[ins.A], out _, false, fc.Strict);
                    break;
                case Op.PutDynRef:
                    {
                        JsValue pv = st[--sp];
                        var box = (DynRefBox)st[--sp].Ref!;
                        StoreToDyn(f, box.R, fc.Names[ins.A], pv, (ins.B & 1) != 0, false);
                        if ((ins.B & 2) != 0)
                        {
                            st[sp++] = pv;
                        }

                        break;
                    }

                case Op.StoreVarDyn:
                    // B.3.3.3: the copy of a block function goes to the variable environment, past block and with scopes.
                    StoreDynamic(f, fc.Names[ins.A], st[--sp], false, false, true);
                    break;
                case Op.InitDyn:
                    StoreDynamic(f, fc.Names[ins.A], st[--sp], false, true);
                    break;
                case Op.TypeofDyn:
                    st[sp++] = JsValue.FromString(TypeofDynamic(f, fc.Names[ins.A]));
                    break;
                case Op.DeleteDyn:
                    st[sp++] = JsValue.FromBoolean(DeleteDynamic(f, fc.Names[ins.A]));
                    break;
                case Op.DeclareEvalVar:
                    DeclareEvalVars(f, (GlobalDeclsView)fc.Tables[ins.A], ins.B == 1);
                    break;
                case Op.PushWith:
                    f.Env = new Env(f.Env, Ops.ToObject(st[--sp]));
                    break;
                case Op.CreateArguments:
                    st[sp++] = JsValue.FromObject(CreateArguments(f, ins.A < 0 ? null : (int[])fc.Tables[ins.A]));
                    break;
                case Op.LazyArguments:
                    st[sp++] = LazyArguments(f, ins.A == 1);
                    break;
                case Op.ArgsLength:
                    st[sp - 1] = ArgumentsLength(f, st[sp - 1]);
                    break;
                case Op.ArgsElem:
                    {
                        JsValue k = st[--sp];
                        st[sp - 1] = ArgumentsElement(f, st[sp - 1], k);
                        break;
                    }

                case Op.ArgsForApply:
                    // The stack holds the method, its receiver, the first argument and the marker.
                    if (st[sp - 1].IsLazyArguments && !(st[sp - 4].Ref is NativeFunction { Fn: var apply } && ReferenceEquals(apply, Builtins.FunctionApply)))
                    {
                        st[sp - 1] = JsValue.FromObject(MaterializeArguments(f));
                    }

                    break;
                case Op.ArgsObject:
                    // The binding may have been assigned another value since, which is what was loaded then.
                    if (st[sp - 1].IsLazyArguments)
                    {
                        st[sp - 1] = JsValue.FromObject(MaterializeArguments(f));
                    }

                    break;
                case Op.CollectRest:
                    {
                        var arr = new JsArray(f.Realm.ArrayPrototype, Math.Max(f.ArgCount - ins.A, 0));
                        for (int i = ins.A; i < f.ArgCount; i++)
                        {
                            arr.Push(f.ArgArr![f.ArgOff + i]);
                        }

                        st[sp++] = JsValue.FromObject(arr);
                        break;
                    }

                case Op.LoadNewTarget:
                    st[sp++] = f.Context.NewTarget is { } nt ? JsValue.FromObject(nt) : default;
                    break;
                case Op.LoadFunction:
                    st[sp++] = f.Context.Func is { } thisFn ? JsValue.FromObject(thisFn) : default;
                    break;

                // ---- properties ----
                case Op.DeleteProp:
                    {
                        JsValue o = st[sp - 1];
                        st[sp - 1] = JsValue.FromBoolean(DeleteMember(o, new PropertyKey(fc.Names[ins.A]), ins.B != 0));
                        break;
                    }

                case Op.DeleteElem:
                    {
                        JsValue k = st[--sp];
                        JsValue o = st[sp - 1];
                        if (o.IsNullish)
                        {
                            throw Errors.Type("Cannot convert undefined or null to object");
                        }

                        st[sp - 1] = JsValue.FromBoolean(DeleteMember(o, Ops.ToPropertyKey(k), ins.B != 0));
                        break;
                    }

                case Op.GetSuper:
                    st[sp++] = SuperGet(f, new PropertyKey(fc.Names[ins.A]));
                    break;
                case Op.SuperRefElem:
                    st[sp - 1] = new JsValue(new SuperRefBox { Base = SuperBase(f, out _), Key = st[sp - 1] }, 0);
                    break;
                case Op.GetSuperElem:
                    st[sp - 1] = SuperGetRef((SuperRefBox)st[sp - 1].Ref!, f);
                    break;
                case Op.SetSuper:
                    SuperSet(f, new PropertyKey(fc.Names[ins.A]), st[sp - 1], fc.Strict);
                    break;
                case Op.SetSuperElem:
                    {
                        JsValue v = st[--sp];
                        SuperSetRef((SuperRefBox)st[sp - 1].Ref!, f, v, fc.Strict);
                        st[sp - 1] = v;
                        break;
                    }

                case Op.SetSuperStrict:
                    SuperSet(f, new PropertyKey(fc.Names[ins.A]), st[sp - 1], true);
                    break;
                case Op.SetSuperElemStrict:
                    {
                        JsValue v = st[--sp];
                        SuperSetRef((SuperRefBox)st[sp - 1].Ref!, f, v, true);
                        st[sp - 1] = v;
                        break;
                    }

                case Op.ToPropKey:
                    {
                        JsValue k = st[sp - 1];
                        if (ins.B == 1 && st[sp - 2].IsNullish)
                        {
                            // The base is checked before the key is converted (ECMA-262 13.15.2 / 6.2.5.5 GetValue order).
                            throw Errors.Type("Cannot read properties of " + (st[sp - 2].IsNull ? "null" : "undefined") + KeySuffix("reading", k));
                        }

                        if (!k.IsString && !k.IsNumber && !k.IsSymbol)
                        {
                            st[sp - 1] = Ops.ToPropertyKey(k).ToValue();
                        }

                        break;
                    }

                case Op.PrivateGet:
                    {
                        JsValue pn = st[--sp];
                        st[sp - 1] = PrivateGet(st[sp - 1], (PrivateName)pn.Ref!);
                        break;
                    }

                case Op.PrivateSet:
                    {
                        JsValue v = st[--sp];
                        JsValue pn = st[--sp];
                        PrivateSet(st[sp - 1], (PrivateName)pn.Ref!, v);
                        st[sp - 1] = v;
                        break;
                    }

                case Op.PrivateIn:
                    {
                        JsValue o = st[--sp];
                        JsValue pn = st[sp - 1];
                        if (o.Ref is not JsObject po)
                        {
                            throw Errors.Type("Cannot use 'in' operator to search for '#" + ((PrivateName)pn.Ref!).Description.TrimStart('#') + "' in " + Ops.DisplayValue(o));
                        }

                        st[sp - 1] = JsValue.FromBoolean(po.PrivateHas((PrivateName)pn.Ref!));
                        break;
                    }

                case Op.In:
                    {
                        JsValue o = st[--sp];
                        JsValue k = st[sp - 1];
                        if (o.Ref is not JsObject io)
                        {
                            throw InNonObject(k, o);
                        }

                        st[sp - 1] = JsValue.FromBoolean(io.HasProperty(Ops.ToPropertyKey(k)));
                        break;
                    }

                case Op.InstanceOf:
                    {
                        JsValue c = st[--sp];
                        st[sp - 1] = JsValue.FromBoolean(Ops.InstanceOf(st[sp - 1], c));
                        break;
                    }

                // ---- literals ----
                case Op.ArrayPushHole:
                    {
                        var arr = (JsArray)st[sp - 1].Ref!;
                        if (arr.Dense is not null && arr.Count == arr.Length)
                        {
                            if (arr.Count == arr.Dense.Length)
                            {
                                arr.GrowDense(Math.Max(4L, arr.Count * 2L));
                            }

                            arr.Dense[arr.Count++] = JsValue.Hole;
                            arr.Length++;
                        }
                        else
                        {
                            arr.Length++;
                        }

                        break;
                    }

                case Op.ArraySpread:
                    {
                        JsValue it = st[--sp];
                        SpreadInto((JsArray)st[sp - 1].Ref!, it, ins.A == 1, fc.NameAt(ins.B));
                        break;
                    }

                case Op.DefineFieldComputed:
                    {
                        JsValue v = st[--sp];
                        JsValue k = st[--sp];
                        ((JsObject)st[sp - 1].Ref!).DefineLiteralProperty(Ops.ToPropertyKey(k), v);
                        break;
                    }

                case Op.SetProtoLiteral:
                    {
                        JsValue v = st[--sp];
                        if (v.IsObject || v.IsNull)
                        {
                            ((JsObject)st[sp - 1].Ref!).SetPrototypeOf(v.AsObject);
                        }

                        break;
                    }

                case Op.DefineMethodOp:
                    {
                        JsValue fnv = st[--sp];
                        PropertyKey key;
                        if (ins.A >= 0)
                        {
                            key = new PropertyKey(fc.Names[ins.A]);
                        }
                        else
                        {
                            key = Ops.ToPropertyKey(st[--sp]);
                        }

                        DefineMethod((JsObject)st[sp - 1].Ref!, key, (ScriptFunction)fnv.Ref!, ins.B);
                        break;
                    }

                case Op.CopyDataProps:
                    {
                        JsValue src = st[--sp];
                        CopyDataProperties((JsObject)st[sp - 1].Ref!, src, null);
                        break;
                    }

                case Op.ObjectRest:
                    {
                        JsValue keys = st[--sp];
                        var rest = new JsObject(f.Realm.ObjectPrototype);
                        List<PropertyKey> ex = KeyLists.Rent();
                        foreach (JsValue kv in ((JsArray)keys.Ref!).Dense!.AsSpan(0, ((JsArray)keys.Ref!).Count))
                        {
                            ex.Add(Ops.ToPropertyKey(kv));
                        }

                        CopyDataProperties(rest, st[sp - 1], ex);
                        KeyLists.Return(ex);
                        st[sp - 1] = JsValue.FromObject(rest);
                        break;
                    }

                case Op.NewRegExp:
                    st[sp++] = RegExpHook.Create(f.Realm, fc.Names[ins.A], fc.Names[ins.B]);
                    break;
                case Op.TemplateObject:
                    st[sp++] = JsValue.FromObject(f.Realm.GetTemplateObject((TemplateSite)fc.Tables[ins.A]));
                    break;
                case Op.SetFnNameArg:
                    SetFunctionNameFromKey(st[sp - 1], f.ArgArr![f.ArgOff], 0);
                    break;
                case Op.SetFnNameKey:
                    SetFunctionNameFromKey(st[sp - 1], st[sp - 2], ins.A);
                    break;
                case Op.NewPrivateName:
                    st[sp++] = new JsValue(new PrivateName(fc.Names[ins.A]), 0);
                    break;
                case Op.NewClass:
                    {
                        JsValue heritage = default;
                        if ((ins.B & 1) != 0)
                        {
                            heritage = st[--sp];
                        }

                        NewClass(f, fc.Functions[ins.A], (ins.B & 1) != 0, heritage, out JsObject ctor, out JsObject proto);
                        st[sp++] = JsValue.FromObject(ctor);
                        st[sp++] = JsValue.FromObject(proto);
                        break;
                    }

                case Op.DefineClassField:
                    {
                        JsValue init = st[--sp];
                        JsValue key = st[--sp];
                        var ctor = (ScriptFunction)st[--sp].Ref!;
                        DefineClassField(ctor, key, init, ins.A);
                        break;
                    }

                case Op.AddPrivateMethod:
                    {
                        JsValue fnv = st[--sp];
                        JsValue pn = st[--sp];
                        var ctor = (ScriptFunction)st[--sp].Ref!;
                        AddPrivateMethod(ctor, (PrivateName)pn.Ref!, (ScriptFunction)fnv.Ref!, ins.A);
                        break;
                    }

                case Op.RunStaticBlock:
                    {
                        JsValue fnv = st[--sp];
                        JsValue ctor = st[--sp];
                        var blk = (ScriptFunction)fnv.Ref!;
                        blk.HomeObject = (JsObject)ctor.Ref!;
                        blk.Call(ctor, default);
                        break;
                    }

                // ---- operators ----
                case Op.Exp:
                    {
                        JsValue b = st[--sp];
                        st[sp - 1] = Ops.Arith(BinaryOp.Exponent, st[sp - 1], b);
                        break;
                    }

                case Op.Neg:
                    {
                        JsValue a = st[sp - 1];
                        if (a.IsNumber)
                        {
                            st[sp - 1] = JsValue.FromNumber(-a.Num);
                        }
                        else
                        {
                            JsValue n = Ops.ToNumeric(a);
                            st[sp - 1] = n.IsNumber ? JsValue.FromNumber(-n.Num) : JsValue.FromBigInt(BigMath.Neg((BigInteger)n.Ref!));
                        }

                        break;
                    }

                case Op.BitNot:
                    {
                        JsValue n = Ops.ToNumeric(st[sp - 1]);
                        st[sp - 1] = n.IsNumber ? JsValue.FromNumber(~Ops.ToInt32(n.Num)) : JsValue.FromBigInt(BigMath.Neg((BigInteger)n.Ref!) - 1);
                        break;
                    }

                case Op.Typeof:
                    st[sp - 1] = JsValue.FromString(st[sp - 1].TypeOf);
                    break;
                case Op.ToStringOp:
                    if (!st[sp - 1].IsString)
                    {
                        st[sp - 1] = JsValue.FromString(Ops.ToStr(st[sp - 1]));
                    }

                    break;
                case Op.RequireObjectCoercible:
                    Ops.RequireObjectCoercible(st[sp - 1]);
                    break;
                case Op.TemplateConcat:
                    {
                        JsValue b = st[--sp];
                        st[sp - 1] = Ops.Concat(st[sp - 1], b);
                        break;
                    }

                // ---- control ----
                case Op.ThrowError:
                    throw ins.A switch
                    {
                        1 => Errors.Reference(fc.Names[ins.B]),
                        2 => Errors.Syntax(fc.Names[ins.B]),
                        3 => Errors.Range(fc.Names[ins.B]),
                        _ => Errors.Type(fc.Names[ins.B]),
                    };
                case Op.CallSpread:
                    {
                        JsValue[] args = ArgsFromArray(st[--sp]);
                        int bs = sp - 2;
                        JsValue fv = st[bs];
                        JsValue r = CallValue(fv, st[bs + 1], args, fc.NameAt(ins.B));
                        sp = bs;
                        st[sp++] = r;
                        break;
                    }

                case Op.NewSpread:
                    {
                        JsValue[] args = ArgsFromArray(st[--sp]);
                        int bs = sp - 1;
                        JsValue cv = st[bs];
                        if (cv.Ref is not JsObject co || !co.IsConstructor)
                        {
                            throw Errors.Type(fc.NameAt(ins.B) + " is not a constructor");
                        }

                        JsValue r = co.Construct(args, co);
                        sp = bs;
                        st[sp++] = r;
                        break;
                    }

                case Op.SetPropStrict:
                    {
                        JsValue v = st[--sp];
                        Ops.SetV(st[sp - 1], new PropertyKey(fc.Names[ins.A]), v, true);
                        st[sp - 1] = v;
                        break;
                    }

                case Op.SetElemStrict:
                    {
                        JsValue v = st[--sp];
                        JsValue k = st[--sp];
                        SetElem(st[sp - 1], k, v, true);
                        st[sp - 1] = v;
                        break;
                    }

                case Op.SuperCallSpreadOn:
                    {
                        JsValue spread = st[--sp];
                        st[sp - 1] = SuperCall(f, st[sp - 1].Ref as JsObject, ArgsFromArray(spread));
                        break;
                    }

                case Op.SuperCallSpread:
                    st[sp - 1] = SuperCall(f, ArgsFromArray(st[sp - 1]));
                    break;
                case Op.ImportCallOp:
                    {
                        JsValue opts = ins.A == 1 ? st[--sp] : default;
                        st[sp - 1] = ModuleLoader.DynamicImport(f, st[sp - 1], opts);
                        break;
                    }

                case Op.ImportMeta:
                    st[sp++] = JsValue.FromObject(ModuleLoader.ImportMeta(f));
                    break;
                case Op.NewArrayLit:
                    ag.Alloc(48);
                    st[sp++] = JsValue.FromObject(LiteralSources.NewArray(ag, f.Realm, ins.A));
                    break;
                case Op.GetIteratorLit:
                    {
                        if (LiteralSources.TryOpen(ag, f.Realm, (JsArray)st[sp - 1].Ref!, out ArrayIteratorObject? own, out JsValue next))
                        {
                            st[sp - 1] = JsValue.FromObject(own);
                            st[sp++] = next;
                            break;
                        }

                        goto case Op.GetIterator;
                    }

                case Op.IterCloseLit:
                    LiteralSources.Close(f.Realm, (JsObject)st[sp - 2 - ins.B].Ref!, st[ins.A].IsTrue);
                    break;
                case Op.GetIterator:
                    {
                        JsValue iterable = st[sp - 1];
                        IteratorRecord rec;
                        if (ins.A == 1)
                        {
                            string asyncText = fc.NameAt(ins.B);
                            if (asyncText.Length > 0 && asyncText[0] == '\u0003'
                                && (iterable.IsNullish || !(Ops.IsCallable(Ops.GetV(iterable, new PropertyKey(WellKnown.AsyncIterator))) || Ops.IsCallable(Ops.GetV(iterable, new PropertyKey(WellKnown.Iterator))))))
                            {
                                throw Errors.Type(asyncText[1..]);
                            }

                            rec = Ops.GetIterator(iterable, true);
                        }
                        else
                        {
                            JsValue m = iterable.IsNullish ? default : Ops.GetV(iterable, new PropertyKey(WellKnown.Iterator));
                            if (!Ops.IsCallable(m))
                            {
                                throw Errors.Type(IterErrorText(iterable, fc.NameAt(ins.B)));
                            }

                            // What GetIteratorFromMethod does, without the record: the two parts live on the stack.
                            if (Ops.Call(m, iterable).Ref is not JsObject io)
                            {
                                throw Errors.Type("Result of the Symbol.iterator method is not an object");
                            }

                            st[sp - 1] = JsValue.FromObject(io);
                            st[sp] = io.Get("next");
                            sp++;
                            break;
                        }

                        st[sp - 1] = JsValue.FromObject(rec.Iterator);
                        st[sp++] = rec.Next;
                        break;
                    }

                case Op.IterNext:
                    {
                        if (--ag.Fuel < 0)
                        {
                            ag.Tick();
                        }

                        var it = (JsObject)st[sp - 2].Ref!;
                        if (Builtins.TryStepDense(st[sp - 1], it, out JsValue element))
                        {
                            st[sp++] = element;
                            break;
                        }

                        JsValue r = Ops.Call(st[sp - 1], JsValue.FromObject(it));
                        if (r.Ref is not JsObject ro)
                        {
                            throw Errors.Type("Iterator result " + Ops.DisplayValue(r) + " is not an object");
                        }

                        if (Ops.ToBoolean(ro.Get("done")))
                        {
                            pc = ins.A;
                        }
                        else
                        {
                            st[sp++] = ro.Get("value");
                        }

                        break;
                    }

                case Op.IterStep:
                    {
                        if (st[ins.A].IsTrue)
                        {
                            st[sp++] = default;
                            break;
                        }

                        var it = (JsObject)st[sp - 2].Ref!;
                        if (Builtins.TryStepDense(st[sp - 1], it, out JsValue element))
                        {
                            st[sp++] = element;
                            break;
                        }

                        JsValue r;
                        JsException? abrupt = null;
                        try
                        {
                            r = Ops.Call(st[sp - 1], JsValue.FromObject(it));
                            if (r.Ref is not JsObject ro)
                            {
                                throw Errors.Type("Iterator result " + Ops.DisplayValue(r) + " is not an object");
                            }

                            if (Ops.ToBoolean(ro.Get("done")))
                            {
                                st[ins.A] = JsValue.True;
                                st[sp++] = default;
                            }
                            else
                            {
                                st[sp++] = ro.Get("value");
                            }
                        }
                        catch (Exception e) when (Unwind.Note(e, ref abrupt))
                        {
                            throw; // the filter declines: never reached
                        }
                        finally
                        {
                            if (abrupt is not null)
                            {
                                st[ins.A] = JsValue.True;
                            }
                        }

                        break;
                    }

                case Op.IterRest:
                    {
                        var arr = new JsArray(f.Realm.ArrayPrototype);
                        if (!st[ins.A].IsTrue)
                        {
                            var rec = new IteratorRecord((JsObject)st[sp - 2].Ref!, st[sp - 1]);
                            try
                            {
                                while (Ops.IteratorStepValue(rec, out JsValue v))
                                {
                                    ag.Tick();
                                    arr.Push(v);
                                }
                            }
                            finally
                            {
                                st[ins.A] = JsValue.True;
                            }
                        }

                        st[sp++] = JsValue.FromObject(arr);
                        break;
                    }

                case Op.IterClose:
                    Ops.IteratorClose((JsObject)st[sp - 2 - ins.B].Ref!);
                    break;
                case Op.IterCloseIfNotDone:
                    if (!st[ins.A].IsTrue)
                    {
                        Ops.IteratorClose((JsObject)st[sp - 2 - ins.B].Ref!);
                    }

                    break;
                case Op.IterCloseSilent:
                    if (ins.A < 0 || !st[ins.A].IsTrue)
                    {
                        Ops.IteratorCloseSilently(new IteratorRecord((JsObject)st[sp - 3].Ref!, st[sp - 2]));
                    }

                    break;
                case Op.ForInStart:
                    st[sp - 1] = new JsValue(ForInState.Start(ag, st[sp - 1]), 0);
                    break;
                case Op.ForInNext:
                    {
                        if (--ag.Fuel < 0)
                        {
                            ag.Tick();
                        }

                        var fi = (ForInState)st[sp - 1].Ref!;
                        if (fi.Next(out string? key))
                        {
                            st[sp++] = JsValue.FromString(key!);
                        }
                        else
                        {
                            pc = ins.A;
                            st[sp - 1] = default;
                            fi.Release(ag);
                        }

                        break;
                    }

                case Op.AsyncIterNextStart:
                    {
                        var it = (JsObject)st[sp - 2].Ref!;
                        st[sp++] = Ops.Call(st[sp - 2], JsValue.FromObject(it));
                        break;
                    }

                case Op.AsyncIterResult:
                    {
                        JsValue r = st[sp - 1];
                        if (r.Ref is not JsObject ro)
                        {
                            throw Errors.Type("Iterator result " + Ops.DisplayValue(r) + " is not an object");
                        }

                        if (Ops.ToBoolean(ro.Get("done")))
                        {
                            sp--;
                            pc = ins.A;
                        }
                        else
                        {
                            st[sp - 1] = ro.Get("value");
                        }

                        break;
                    }

                case Op.ThrowIfNotObject:
                    if (!st[--sp].IsObject)
                    {
                        throw Errors.Type("Iterator result " + Ops.DisplayValue(st[sp]) + " is not an object");
                    }

                    break;
                case Op.CheckObjectCoercibleDestructure:
                    if (st[sp - 1].IsNullish)
                    {
                        throw Errors.Type(DestructureError(st[sp - 1], ins.A < 0 ? null : fc.Names[ins.A], fc.Names[ins.B]));
                    }

                    break;

                // ---- generators and async ----
                case Op.Debugger:
                    break;

                // ---- explicit resource management (ECMA-262 7.5, 14.3.1) ----
                case Op.DisposeNew:
                    ag.Alloc(96);
                    st[sp++] = DisposeRecord.Wrap(new DisposeRecord());
                    break;
                case Op.DisposeAdd:
                    {
                        var site = (UsingSite)fc.Tables[ins.B >> 1];
                        ((DisposeRecord)st[ins.A].Ref!).Add(st[sp - 1], (ins.B & 1) != 0, site.Name, fc, site.Start, site.End);
                        break;
                    }

                case Op.SaveThrow:
                    st[sp - 1] = new JsValue(new PendingThrow(st[sp - 1], ag.Unwinding));
                    break;
                case Op.DisposeSetErr:
                    {
                        var rec = (DisposeRecord)st[ins.A].Ref!;
                        rec.HasError = true;
                        rec.Error = st[--sp];
                        rec.ErrorFrom = ag.Unwinding;
                        break;
                    }

                case Op.DisposeRun:
                    ((DisposeRecord)st[ins.A].Ref!).RunSync();
                    break;
                case Op.DisposeStep:
                    if (((DisposeRecord)st[ins.B].Ref!).Step(out JsValue disposeAwait))
                    {
                        st[sp++] = disposeAwait;
                    }
                    else
                    {
                        pc = ins.A;
                    }

                    break;
                case Op.DisposeCatch:
                    ((DisposeRecord)st[ins.A].Ref!).MergeAwaited(st[--sp], ag.Unwinding);
                    break;
                case Op.DisposeFinish:
                    ((DisposeRecord)st[ins.A].Ref!).ThrowIfError();
                    break;
            default:
                throw new InvalidOperationException("opcode " + ins.Op);
        }

        return (sp, pc);
    }

    /// <summary>The instruction one of the older forms stands at.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Op Unfused(Op op) => RecursiveAI.OneEcma.Jit.Analysis.Plain(op);

    /// <summary>a + b where one is a text and the other a text or a number, into <paramref name="a"/>. False for the rest, which may call script.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool AddTexts(Agent ag, ref JsValue a, ref readonly JsValue b)
    {
        if (!a.IsString || !(b.IsString || b.IsNumber))
        {
            return false;
        }

        a = Ops.Concat(ag, a, b.IsString ? b : JsValue.FromString(Ops.NumberToStr(b.Num)));
        return true;
    }

    /// <summary>The rarer operators on two numbers, into <paramref name="a"/>. False for other operands, which may call script.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool RareArith(Op op, ref JsValue a, ref readonly JsValue b)
    {
        if (!a.IsNumber || !b.IsNumber)
        {
            return false;
        }

        a = JsValue.FromNumber(op switch
        {
            Op.Div => a.Num / b.Num,
            Op.Mod => Ops.Remainder(a.Num, b.Num),
            Op.BitXor => Ops.ToInt32(a.Num) ^ Ops.ToInt32(b.Num),
            Op.Shl => Ops.ToInt32(a.Num) << (Ops.ToInt32(b.Num) & 31),
            Op.Shr => Ops.ToInt32(a.Num) >> (Ops.ToInt32(b.Num) & 31),
            _ => Ops.ToUint32(a.Num) >> (Ops.ToInt32(b.Num) & 31),
        });
        return true;
    }

    private static BinaryOp RareOperator(Op op) => op switch
    {
        Op.Div => BinaryOp.Divide,
        Op.Mod => BinaryOp.Remainder,
        Op.BitXor => BinaryOp.BitwiseXor,
        Op.Shl => BinaryOp.ShiftLeft,
        Op.Shr => BinaryOp.ShiftRight,
        _ => BinaryOp.UnsignedShiftRight,
    };

    /// <summary>The arguments of a <c>super(...)</c>: the <paramref name="count"/> under <paramref name="sp"/>, or all of the frame's own when it is negative.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static JsValue[] SuperArguments(Frame f, JsValue[] st, int sp, int count)
    {
        var args = new JsValue[count < 0 ? f.ArgCount : count];
        Array.Copy(count < 0 ? f.ArgArr! : st, count < 0 ? f.ArgOff : sp - count, args, 0, args.Length);
        return args;
    }

    /// <summary>StrictEquals for two values with references that are not the same one: only texts and BigInts can still be equal.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool SameRefs(ref readonly JsValue a, ref readonly JsValue b) => a.Ref is not JsObject && b.Ref is not JsObject && Ops.StrictEquals(a, b);

    /// <summary>The error for <c>in</c> on a value that is not an object (ECMA-262 13.10.1).</summary>
    private static JsException InNonObject(JsValue k, JsValue o) =>
        Errors.Type("Cannot use 'in' operator to search for '" + (k.IsSymbol ? k.ToString() : Ops.ToStr(k)) + "' in " + (o.IsString ? o.AsString : Ops.DisplayValue(o)));
}
