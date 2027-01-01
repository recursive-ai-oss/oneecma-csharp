using System.Runtime.CompilerServices;
using RecursiveAI.OneEcma.Syntax;

namespace RecursiveAI.OneEcma;

internal static partial class Vm
{
    // ---- resume ---------------------------------------------------------------------------------

    private static bool ResumeSetup(Frame f, ref int sp, ref int pc, out JsValue thrown)
    {
        thrown = default;
        FrameState s = f.State;
        f.State = FrameState.Running;
        JsValue sent = f.Sent;
        JsValue[] st = f.Stack;
        Instr[] code = f.Code.Ops;
        switch (s)
        {
            case FrameState.SuspendedStart:
                return true;
            case FrameState.Awaiting:
                if (code[pc - 1].Op == Op.YieldStar)
                {
                    pc--;
                    f.Mode = f.Mode == ResumeMode.Throw ? ResumeMode.Throw : ResumeMode.Next;
                    st[sp - 1] = sent;
                    f.AwaitedInStar = true;
                    f.ModeSpent = false;
                    return true;
                }

                f.ModeSpent = f.Mode != ResumeMode.Next;
                if (f.Mode == ResumeMode.Throw)
                {
                    thrown = sent;
                    return false;
                }

                st[sp++] = sent;
                return true;
            default:
                {
                    Instr op = code[pc - 1];
                    f.ModeSpent = op.Op != Op.YieldStar && f.Mode != ResumeMode.Next;
                    if (op.Op == Op.YieldStar)
                    {
                        pc--;
                        st[sp - 1] = sent;
                        return true;
                    }

                    switch (f.Mode)
                    {
                        case ResumeMode.Throw:
                            thrown = sent;
                            return false;
                        case ResumeMode.Return:
                            st[sp++] = sent;
                            pc = op.A;
                            return true;
                        default:
                            st[sp++] = sent;
                            return true;
                    }
                }
        }
    }

    private static JsObject NewLiteral(Realm realm, int slots)
    {
        var o = new JsObject(realm.ObjectPrototype);
        if (slots > 0)
        {
            o.Slots = new JsValue[slots];
        }

        return o;
    }

    // ---- globals ----------------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static JsValue LoadGlobal(Realm r, string name, PropCache c)
    {
        // The hit on a data property of the global object, kept apart so that it does not pay for entering the method below.
        return c.Cell is null && c.GlobalObject is { } g && ReferenceEquals(g, r.Global) && ReferenceEquals(g.Shape, c.Shape) && g.Shape.Version == c.GlobalVersion
            && r.GlobalLexicalCount == c.GlobalLexicalCount && c.Slot >= 0
            ? g.Slots[c.Slot]
            : LoadGlobalSlow(r, name, c);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static JsValue LoadGlobalSlow(Realm r, string name, PropCache c)
    {
        if (c.Cell is { } cell)
        {
            if (cell.Value.IsTdz)
            {
                throw Errors.Reference("Cannot access '" + name + "' before initialization");
            }

            return cell.Value;
        }

        // A hit on the global object's own property: the same shape and version mean the same slot and kind, and an unchanged count of lexical
        // bindings means nothing shadows it. Reads skip the hash lookups. A negative slot (its complement) is an accessor's.
        if (c.GlobalObject is { } cg && ReferenceEquals(cg, r.Global) && ReferenceEquals(cg.Shape, c.Shape) && cg.Shape.Version == c.GlobalVersion && r.GlobalLexicalCount == c.GlobalLexicalCount)
        {
            int at = c.Slot;
            return at >= 0 ? cg.Slots[at] : CallGetter(cg, ~at, JsValue.FromObject(cg));
        }

        if (r.GlobalLexicals.Count > 0 && r.GlobalLexicals.TryGetValue(name, out Cell? lc))
        {
            c.Cell = lc;
            if (lc.Value.IsTdz)
            {
                throw Errors.Reference("Cannot access '" + name + "' before initialization");
            }

            return lc.Value;
        }

        JsObject g = r.Global;
        var key = new PropertyKey(name);
        // A global object with exotic [[GetOwnProperty]] (named properties that override built-ins) is asked through its internal methods.
        PropFlags fl = default;
        int slot = g.OverridesGet ? -1 : g.Shape.Lookup(key, out fl);
        if (slot >= 0)
        {
            bool accessor = (fl & PropFlags.Accessor) != 0;
            if (!g.OverridesGet && !g.Lazy)
            {
                c.GlobalObject = g;
                c.Shape = g.Shape;
                c.GlobalVersion = g.Shape.Version;
                c.GlobalLexicalCount = r.GlobalLexicalCount;
                c.Slot = accessor ? ~slot : slot;
            }

            return accessor ? CallGetter(g, slot, JsValue.FromObject(g)) : g.Slots[slot];
        }

        if (g.HasProperty(key))
        {
            return g.Get(key);
        }

        throw Errors.Reference(name + " is not defined");
    }

    /// <summary>Reads an accessor property found on the receiver itself: the call its [[Get]] would make.</summary>
    private static JsValue CallGetter(JsObject holder, int slot, JsValue receiver)
    {
        var accessor = (AccessorPair)holder.Slots[slot].Ref!;
        return accessor.Getter is { } getter ? getter.Call(receiver, default) : holder.ReadWithoutGetter(slot, accessor, receiver);
    }

    private static void StoreGlobal(Realm r, string name, JsValue v, PropCache c, bool strict)
    {
        // The hits of LoadGlobal, for a binding that takes the value as it is: a lexical binding that is not const, or a writable data
        // property of the global object itself that a write may go straight to.
        if (c.Cell is { } cell)
        {
            if (!cell.IsConst && !cell.Value.IsTdz)
            {
                cell.Value = v;
                return;
            }
        }
        else if (c.GlobalObject is { } cg && ReferenceEquals(cg, r.Global) && ReferenceEquals(cg.Shape, c.Shape) && cg.Shape.Version == c.GlobalVersion
            && r.GlobalLexicalCount == c.GlobalLexicalCount && !cg.SlowWrite)
        {
            JsValue.Copy(ref cg.Slots[c.Slot], v);
            return;
        }

        if (r.GlobalLexicals.TryGetValue(name, out Cell? lc))
        {
            if (lc.Value.IsTdz)
            {
                throw Errors.Reference("Cannot access '" + name + "' before initialization");
            }

            if (lc.IsConst)
            {
                throw Errors.Type("Assignment to constant variable.");
            }

            lc.Value = v;
            c.Cell = lc;
            return;
        }

        JsObject g = r.Global;
        var key = new PropertyKey(name);
        if (strict && !g.HasProperty(key))
        {
            throw Errors.Reference(name + " is not defined");
        }

        if (!g.Set(key, v, JsValue.FromObject(g)) && strict)
        {
            throw Errors.Type(Ops.SetFailureMessage(g, key));
        }

        RememberGlobalStore(r, g, key, c);
    }

    /// <summary>After a write the general way: remembers where the property is, if the next write may go straight there.</summary>
    private static void RememberGlobalStore(Realm r, JsObject g, PropertyKey key, PropCache c)
    {
        if (g.OverridesGet || g.Lazy || g.SlowWrite || !g.IsPlainStorage || !ReferenceEquals(g, r.Global))
        {
            return;
        }

        int slot = g.Shape.Lookup(key, out PropFlags flags);
        if (slot >= 0 && (flags & (PropFlags.Accessor | PropFlags.Writable)) == PropFlags.Writable)
        {
            c.GlobalObject = g;
            c.Shape = g.Shape;
            c.GlobalVersion = g.Shape.Version;
            c.GlobalLexicalCount = r.GlobalLexicalCount;
            c.Slot = slot;
        }
    }

    private static string TypeofGlobal(Realm r, string name)
    {
        if (r.GlobalLexicals.TryGetValue(name, out Cell? lc))
        {
            if (lc.Value.IsTdz)
            {
                throw Errors.Reference("Cannot access '" + name + "' before initialization");
            }

            return lc.Value.TypeOf;
        }

        var key = new PropertyKey(name);
        return r.Global.HasProperty(key) ? r.Global.Get(key).TypeOf : "undefined";
    }

    /// <summary>GlobalDeclarationInstantiation (16.1.7).</summary>
    private static void DeclareGlobals(Realm r, GlobalDeclsView d)
    {
        if (d.IsEmpty)
        {
            return;
        }

        JsObject g = r.Global;
        foreach ((string name, bool _) in d.Lexicals)
        {
            if (r.GlobalLexicals.ContainsKey(name))
            {
                throw Errors.Syntax("Identifier '" + name + "' has already been declared");
            }

            if (g.PeekOwnProperty(name, out PropertyDescriptor pd) && !pd.Configurable)
            {
                throw Errors.Syntax("Identifier '" + name + "' has already been declared");
            }
        }

        foreach (string name in d.Vars.Concat(d.Functions))
        {
            if (r.GlobalLexicals.ContainsKey(name))
            {
                throw Errors.Syntax("Identifier '" + name + "' has already been declared");
            }
        }

        foreach (string name in d.Functions)
        {
            if (g.PeekOwnProperty(name, out PropertyDescriptor pd))
            {
                if (!pd.Configurable && !(pd.IsData && pd.Writable && pd.Enumerable))
                {
                    throw Errors.Type("Cannot redefine property: " + name);
                }
            }
            else if (!g.IsExtensibleOp())
            {
                throw Errors.Type("Cannot define global function '" + name + "': object is not extensible");
            }
        }

        foreach (string name in d.Vars)
        {
            if (!g.HasOwnProperty(name) && !g.IsExtensibleOp())
            {
                throw Errors.Type("Cannot define global variable '" + name + "': object is not extensible");
            }
        }

        foreach (string name in d.Functions.Concat(d.AnnexB.Where(n => !r.GlobalLexicals.ContainsKey(n) && (g.HasOwnProperty(n) || g.IsExtensibleOp()))))
        {
            if (!g.HasOwnProperty(name))
            {
                g.DefinePropertyOrThrow(name, PropertyDescriptor.Data(default, PropFlags.Writable | PropFlags.Enumerable));
            }
        }

        foreach (string name in d.Vars)
        {
            if (!g.HasOwnProperty(name))
            {
                g.DefinePropertyOrThrow(name, PropertyDescriptor.Data(default, PropFlags.Writable | PropFlags.Enumerable));
            }
        }

        foreach ((string name, bool isConst) in d.Lexicals)
        {
            r.GlobalLexicals[name] = new Cell { Value = JsValue.Tdz, IsConst = isConst };
        }
    }

    private static void DefineGlobalFunction(Realm r, string name, JsValue fn)
    {
        JsObject g = r.Global;
        PropertyDescriptor d = g.PeekOwnProperty(name, out PropertyDescriptor ex) && !ex.Configurable
            ? new PropertyDescriptor { Value = fn, HasValue = true }
            : PropertyDescriptor.Data(fn, PropFlags.Writable | PropFlags.Enumerable);
        g.DefinePropertyOrThrow(name, d);
        g.SetOrThrow(name, fn, true);
    }

    // ---- dynamic (by-name) lookup: with, direct eval, eval code -----------------------------------

    private enum DynKind
    {
        None,
        Slot,
        Cell,
        With,
        GlobalLex,
        GlobalObj,
    }

    private struct DynRef
    {
        internal DynKind Kind;
        internal Env? Env;
        internal int Slot;
        internal Cell? Cell;
        internal JsObject? Obj;
    }

    private static bool BlockedByUnscopables(JsObject o, PropertyKey key)
    {
        JsValue u = o.Get(new PropertyKey(WellKnown.Unscopables));
        return u.Ref is JsObject uo && Ops.ToBoolean(uo.Get(key));
    }

    private static DynRef ResolveDynamic(Frame f, string name, bool fromVarEnv = false)
    {
        var key = new PropertyKey(name);
        int links = 0;
        for (Env? e = f.Env; e is not null; e = e.Parent)
        {
            Agent.Link(ref links);
            if (fromVarEnv && e.Info is not { IsFunctionVarScope: true })
            {
                continue;
            }

            fromVarEnv = false;
            if (e.WithObject is { } w)
            {
                if (w.HasProperty(key) && !BlockedByUnscopables(w, key))
                {
                    return new DynRef { Kind = DynKind.With, Obj = w };
                }

                continue;
            }

            if (e.Info is not null)
            {
                int i = e.Info.IndexOf(name);
                if (i >= 0)
                {
                    return new DynRef { Kind = DynKind.Slot, Env = e, Slot = i };
                }
            }

            if (e.Extra is not null && e.Extra.TryGetValue(name, out Cell? c))
            {
                return new DynRef { Kind = DynKind.Cell, Cell = c };
            }
        }

        Realm r = f.Realm;
        if (r.GlobalLexicals.TryGetValue(name, out Cell? lc))
        {
            return new DynRef { Kind = DynKind.GlobalLex, Cell = lc };
        }

        if (r.Global.HasProperty(key))
        {
            return new DynRef { Kind = DynKind.GlobalObj, Obj = r.Global };
        }

        return default;
    }

    private static JsValue LoadDynamic(Frame f, string name, out JsValue thisV, bool forCall) => LoadFromDyn(ResolveDynamic(f, name), name, out thisV, forCall, f.Code.Strict);

    /// <summary>The reference of a by-name lookup, resolved once so that a later read or write uses the same binding (ECMA-262 6.2.5 Reference Record).</summary>
    private sealed class DynRefBox
    {
        internal DynRef R;
    }

    private static JsValue LoadFromDyn(DynRef d, string name, out JsValue thisV, bool forCall, bool strict = false)
    {
        thisV = default;
        switch (d.Kind)
        {
            case DynKind.Slot:
                {
                    JsValue v = d.Env!.Slots[d.Slot];
                    if (v.IsTdz)
                    {
                        throw Errors.Reference("Cannot access '" + name + "' before initialization");
                    }

                    return ModuleLoader.ReadImport(v, name);
                }

            case DynKind.With:
                {
                    var key = new PropertyKey(name);
                    if (forCall)
                    {
                        thisV = JsValue.FromObject(d.Obj!);
                    }

                    if (!d.Obj!.HasProperty(key))
                    {
                        // 9.1.1.2.6 GetBindingValue step 3: the binding vanished during the lookup (an @@unscopables getter deleted it).
                        return strict ? throw Errors.Reference(name + " is not defined") : default;
                    }

                    return d.Obj.Get(key);
                }

            case DynKind.Cell:
            case DynKind.GlobalLex:
                if (d.Cell!.Value.IsTdz)
                {
                    throw Errors.Reference("Cannot access '" + name + "' before initialization");
                }

                return d.Cell.Value;
            case DynKind.GlobalObj:
                return d.Obj!.Get(new PropertyKey(name));
            default:
                throw Errors.Reference(name + " is not defined");
        }
    }

    private static void StoreDynamic(Frame f, string name, JsValue v, bool strict, bool init, bool fromVarEnv = false) =>
        StoreToDyn(f, ResolveDynamic(f, name, fromVarEnv), name, v, strict, init);

    private static void StoreToDyn(Frame f, DynRef d, string name, JsValue v, bool strict, bool init)
    {
        switch (d.Kind)
        {
            case DynKind.Slot:
                {
                    byte kind = d.Env!.Info!.Kinds[d.Slot];
                    if (!init)
                    {
                        if (d.Env.Slots[d.Slot].IsTdz)
                        {
                            throw Errors.Reference("Cannot access '" + name + "' before initialization");
                        }

                        if (kind is ScopeInfo.KConst or ScopeInfo.KImport || (kind == ScopeInfo.KFuncName && strict))
                        {
                            throw Errors.Type("Assignment to constant variable.");
                        }

                        if (kind == ScopeInfo.KFuncName)
                        {
                            return;
                        }
                    }

                    d.Env.Slots[d.Slot] = v;
                    return;
                }

            case DynKind.With:
                {
                    var key = new PropertyKey(name);
                    // 9.1.1.2.5 SetMutableBinding step 2: HasProperty is observable (a proxy trap) even in sloppy code.
                    if (!d.Obj!.HasProperty(key) && strict)
                    {
                        throw Errors.Reference(name + " is not defined");
                    }

                    if (!d.Obj!.Set(key, v, JsValue.FromObject(d.Obj)) && strict)
                    {
                        throw Errors.Type(Ops.SetFailureMessage(d.Obj, key));
                    }

                    return;
                }

            case DynKind.Cell:
            case DynKind.GlobalLex:
                if (!init && d.Cell!.Value.IsTdz)
                {
                    throw Errors.Reference("Cannot access '" + name + "' before initialization");
                }

                if (!init && d.Cell!.IsConst)
                {
                    throw Errors.Type("Assignment to constant variable.");
                }

                d.Cell!.Value = v;
                return;
            case DynKind.GlobalObj:
                if (!d.Obj!.Set(new PropertyKey(name), v, JsValue.FromObject(d.Obj)) && strict)
                {
                    throw Errors.Type(Ops.SetFailureMessage(d.Obj, new PropertyKey(name)));
                }

                return;
            default:
                if (strict)
                {
                    throw Errors.Reference(name + " is not defined");
                }

                f.Realm.Global.Set(new PropertyKey(name), v, JsValue.FromObject(f.Realm.Global));
                return;
        }
    }

    private static string TypeofDynamic(Frame f, string name)
    {
        DynRef d = ResolveDynamic(f, name);
        if (d.Kind == DynKind.None)
        {
            return "undefined";
        }

        return LoadDynamic(f, name, out _, false).TypeOf;
    }

    private static bool DeleteDynamic(Frame f, string name)
    {
        DynRef d = ResolveDynamic(f, name);
        switch (d.Kind)
        {
            case DynKind.None:
                return true;
            case DynKind.With:
            case DynKind.GlobalObj:
                return d.Obj!.Delete(new PropertyKey(name));
            case DynKind.Cell:
                int links = 0;
                for (Env? e = f.Env; e is not null; e = e.Parent)
                {
                    Agent.Link(ref links);
                    if (e.Extra is not null && e.Extra.TryGetValue(name, out Cell? c) && ReferenceEquals(c, d.Cell))
                    {
                        if (!c.Deletable)
                        {
                            return false;
                        }

                        e.Extra.Remove(name);
                        return true;
                    }
                }

                return false;
            default:
                return false;
        }
    }

    /// <summary>EvalDeclarationInstantiation (19.2.1.3) for sloppy direct and indirect eval.</summary>
    private static void DeclareEvalVars(Frame f, GlobalDeclsView d, bool ownLexicalEnv)
    {
        var names = d.Vars.Concat(d.Functions).Concat(d.AnnexB).ToList();
        Env? varEnv = null;
        // Our own lexical environment (if any) is the first on the chain; the variable environment is the nearest function/module scope.
        int links = 0;
        for (Env? e = f.Env; e is not null; e = e.Parent)
        {
            Agent.Link(ref links);
            if (e.Info is { IsFunctionVarScope: true })
            {
                varEnv = e;
                break;
            }
        }

        // 3.d: a var name may not collide with a lexical binding between the eval and its variable environment.
        for (Env? e = f.Env; e is not null && !ReferenceEquals(e, varEnv); e = e.Parent)
        {
            if (e.Info is null or { IsCatchPatternScope: true })
            {
                continue;
            }

            foreach (string n in names)
            {
                int i = e.Info.IndexOf(n);
                if (i >= 0 && e.Info.Kinds[i] is ScopeInfo.KLet or ScopeInfo.KConst && !(ownLexicalEnv && f.Env == e))
                {
                    throw Errors.Syntax("Identifier '" + n + "' has already been declared");
                }
            }
        }

        // 10.2.11 step 29: a sloppy function keeps its top-level lexical declarations in an environment of their own between the
        // body and the variable environment, so the walk above also passes over them.
        if (varEnv?.Info is { } vi)
        {
            foreach (string n in names)
            {
                int i = vi.IndexOf(n);
                if (i >= 0 && vi.Kinds[i] is ScopeInfo.KLet or ScopeInfo.KConst)
                {
                    throw Errors.Syntax("Identifier '" + n + "' has already been declared");
                }
            }
        }

        // 19.2.1.3 step 3.d: eval in a parameter expression runs with the parameter environment as its lexical environment
        // and the function environment as its variable environment, so any name the parameter environment holds (a parameter
        // or the arguments object) collides with a var of the same name.
        if (varEnv?.Info is { IsParamScope: true })
        {
            foreach (string n in names)
            {
                if (varEnv.Info.IndexOf(n) >= 0)
                {
                    throw Errors.Syntax("Identifier '" + n + "' has already been declared");
                }
            }
        }

        if (varEnv is null)
        {
            Realm r = f.Realm;
            foreach (string n in d.Vars.Concat(d.Functions))
            {
                if (r.GlobalLexicals.ContainsKey(n))
                {
                    throw Errors.Syntax("Identifier '" + n + "' has already been declared");
                }
            }

            foreach (string n in d.Functions)
            {
                if (r.Global.PeekOwnProperty(n, out PropertyDescriptor pd))
                {
                    if (!pd.Configurable && !(pd.IsData && pd.Writable && pd.Enumerable))
                    {
                        throw Errors.Type("Cannot redefine property: " + n);
                    }
                }
                else if (!r.Global.IsExtensibleOp())
                {
                    throw Errors.Type("Cannot define global function '" + n + "'");
                }
            }

            // 19.2.1.3 step 10 / 9.1.1.4.15 CanDeclareGlobalVar: a var that is not also a function needs an own property or an extensible global.
            foreach (string n in d.Vars)
            {
                if (!d.Functions.Contains(n) && !r.Global.HasOwnProperty(n) && !r.Global.IsExtensibleOp())
                {
                    throw Errors.Type("Cannot define global variable '" + n + "'");
                }
            }

            // 9.1.1.4.18 CreateGlobalFunctionBinding step 5: a missing or configurable property is replaced by a writable,
            // enumerable data property; eval makes it configurable too (D is true).
            foreach (string n in d.Functions)
            {
                if (!r.Global.PeekOwnProperty(n, out PropertyDescriptor existing) || existing.Configurable)
                {
                    r.Global.DefinePropertyOrThrow(n, PropertyDescriptor.Data(default, PropFlags.Default));
                }
            }

            foreach (string n in names)
            {
                if (!r.Global.HasOwnProperty(n) && r.Global.IsExtensibleOp() && !(d.AnnexB.Contains(n) && r.GlobalLexicals.ContainsKey(n)))
                {
                    r.Global.DefinePropertyOrThrow(n, PropertyDescriptor.Data(default, PropFlags.Default));
                }
            }

            return;
        }

        foreach (string n in names)
        {
            if (varEnv.Info!.IndexOf(n) >= 0)
            {
                continue;
            }

            Dictionary<string, Cell> added = varEnv.EnsureExtra();
            if (!added.ContainsKey(n))
            {
                added[n] = new Cell { Deletable = true };
            }
        }
    }

    // ---- arguments object -----------------------------------------------------------------------------

    private static JsArguments CreateArguments(Frame f, int[]? map)
    {
        ChargeArguments(f.ArgCount, map is not null);
        if (map is not null)
        {
            f.Env?.MarkCaptured();
        }

        return NewArguments(f.Func!, ArgumentsOf(f), map, f.Env);
    }

    // 10.4.4.6/7: the object, a slot and a key string per argument, and the mapping when mapped.
    private static long ArgumentsBytes(int n, bool mapped) => 200 + (n * 72L) + (mapped ? n * 4L : 0);

    private static void ChargeArguments(int n, bool mapped) => Agent.Current.Alloc(ArgumentsBytes(n, mapped));

    private static ReadOnlySpan<JsValue> ArgumentsOf(Frame f) => f.ArgCount == 0 ? default : new ReadOnlySpan<JsValue>(f.ArgArr, f.ArgOff, f.ArgCount);

    private static JsArguments NewArguments(ScriptFunction fn, ReadOnlySpan<JsValue> args, int[]? map, Env? env)
    {
        Realm r = fn.Realm;
        int n = args.Length;
        JsArguments a = new(r.ObjectPrototype);
        if (map is not null)
        {
            a.MapEnv = env;
            a.Map = new int[n];
            for (int i = 0; i < n; i++)
            {
                a.Map[i] = i < map.Length ? map[i] : -1;
            }
        }

        // length, the elements, @@iterator and callee: sized once, or the slots would be copied several times while they are added.
        a.Slots = new JsValue[n + 3];
        a.AddProperty("length", JsValue.FromNumber(n), PropFlags.Hidden);
        for (int i = 0; i < n; i++)
        {
            a.AddProperty(new PropertyKey(Ops.NumberToStr(i)), args[i], PropFlags.Default);
        }

        a.AddProperty(new PropertyKey(WellKnown.Iterator), r.ArrayProtoValues, PropFlags.Hidden);
        if (fn.Code.Strict || map is null)
        {
            a.DefineAccessorDirect("callee", r.ThrowTypeError, r.ThrowTypeError, PropFlags.None);
        }
        else
        {
            a.AddProperty("callee", JsValue.FromObject(fn), PropFlags.Hidden);
        }

        return a;
    }

    /// <summary>
    /// Entry of a function that makes its arguments object on demand. It bills what making it would, the parameter environment a mapped
    /// one holds included, so both modes stop at the same limit. That environment is held only once the object is made.
    /// </summary>
    private static JsValue LazyArguments(Frame f, bool mapped)
    {
        ChargeArguments(f.ArgCount, mapped);
        if (mapped)
        {
            f.ArgsEnv = f.Env;
            f.Env?.ChargeAsCaptured();
        }

        return JsValue.LazyArguments;
    }

    private static JsArguments MaterializeArguments(Frame f)
    {
        if (f.ArgsObject is null)
        {
            // A mapped object outlives the call with the environment it reads its elements from.
            f.ArgsEnv?.MarkCaptured();
            f.ArgsObject = NewArguments(f.Func!, ArgumentsOf(f), f.Code.LazyArgumentsMap, f.ArgsEnv);
        }

        return f.ArgsObject;
    }

    /// <summary>The value of argument <paramref name="i"/> (in range) while there is no object: a mapped one is the parameter's.</summary>
    private static JsValue LazyArgument(Frame f, int i) =>
        f.Code.LazyArgumentsMap is { } map && i < map.Length && map[i] >= 0 ? f.ArgsEnv!.Slots[map[i]] : f.ArgArr![f.ArgOff + i];

    private static JsValue ArgumentsLength(Frame f, JsValue value)
    {
        if (value.IsLazyArguments)
        {
            if (f.ArgsObject is null)
            {
                return JsValue.FromNumber(f.ArgCount);
            }

            value = JsValue.FromObject(f.ArgsObject);
        }

        return Ops.GetV(value, new PropertyKey("length"));
    }

    private static JsValue ArgumentsElement(Frame f, JsValue value, JsValue k)
    {
        if (value.IsLazyArguments)
        {
            if (f.ArgsObject is null && k.IsNumber)
            {
                double d = k.Num;
                if (d >= 0 && d < f.ArgCount && d == (int)d)
                {
                    return LazyArgument(f, (int)d);
                }
            }

            // Anything else is a property of the object or of its prototypes.
            value = JsValue.FromObject(MaterializeArguments(f));
        }

        return GetElem(value, k);
    }

    /// <summary>CreateListFromArrayLike over an arguments object that was never made, billed as that would be.</summary>
    internal static JsValue[] LazyArgumentList(Frame f)
    {
        if (f.ArgsObject is { } made)
        {
            return Ops.ListFromArrayLike(JsValue.FromObject(made));
        }

        int n = f.ArgCount;
        if (n > 10_000_000)
        {
            throw Errors.Range("Invalid array length");
        }

        Agent.Current.Alloc(n * 16L);
        var list = new JsValue[n];
        for (int i = 0; i < n; i++)
        {
            list[i] = LazyArgument(f, i);
        }

        return list;
    }

    /// <summary>A literal property. The site remembers the shape step it took, so the next object skips the lookup.</summary>
    private static void DefineField(JsObject o, string name, JsValue v, PropCache c)
    {
        Shape before = o.Shape;
        if (ReferenceEquals(before, c.Shape) && o.Extensible)
        {
            o.AppendProperty(c.HolderShape!, v);
            return;
        }

        o.DefineLiteralProperty(new PropertyKey(name), v);
        Shape after = o.Shape;
        if (!before.IsDictionary && !after.IsDictionary && after.Count == before.Count + 1)
        {
            c.Shape = before;
            c.HolderShape = after;
        }
    }

    // ---- property access slow paths --------------------------------------------------------------------

    /// <summary>Prototype walks a site may record before it settles on the general path.</summary>
    private const int MaxChainFills = 16;

    /// <summary>Further walks a site that has used up <see cref="MaxChainFills"/> may record when none it holds applies.</summary>
    private const int MaxRerecords = 16;

    /// <summary>Receiver shapes one site keeps prototype walks for.</summary>
    private const int MaxChainHits = 4;

    /// <summary>Whether a walk the site recorded shows that no prototype of a receiver of <paramref name="shape"/> has the key, which the receiver lacks itself.</summary>
    private static bool IsAbsentPast(PropCache c, Shape shape, string name)
    {
        for (ChainHit? past = c.Chain; past is not null; past = past.Older)
        {
            if (!past.Found && past.ValidPast(shape, name, out _))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Remembers an accessor the receiver has itself, from the second time a site needs it, as for a prototype walk.</summary>
    private static void RememberOwnAccessor(PropCache c, Shape receiver, int slot)
    {
        if (c.ChainFills < MaxChainFills && c.ChainFills++ > 0)
        {
            Remember(c, new ChainHit { ReceiverId = receiver.Id, ReceiverVersion = receiver.Version, Slot = slot, IsAccessor = true, Own = true });
        }
    }

    /// <summary>Adds <paramref name="hit"/> to the site's walks, dropping the one it replaces and the oldest beyond the limit.</summary>
    private static void Remember(PropCache c, ChainHit hit)
    {
        hit.Older = c.Chain;
        c.Chain = hit;
        ChainHit last = hit;
        for (int kept = 1; last.Older is { } next;)
        {
            if (next.ReceiverId == hit.ReceiverId || kept == MaxChainHits)
            {
                last.Older = next.Older;
            }
            else
            {
                last = next;
                kept++;
            }
        }
    }

    /// <summary>
    /// Walks the prototypes of <paramref name="obj"/> (which has no own <paramref name="key"/>) once and remembers the walk in the site's
    /// cache: where the property was found, when that is an ordinary, settled object, or that no object on the chain has it. Returns null when
    /// the read has to take the general path: an exotic object on the way, a hit behind an object whose deferred contents a lookup can create
    /// (see <see cref="LookupsSettle"/>), or a site that keeps seeing new shapes.
    /// </summary>
    private static ChainHit? TryCacheChainHit(JsObject obj, PropertyKey key, string name, PropCache c, out JsObject? holder)
    {
        holder = null;
        if (name.Length > 0 && name[0] is >= '0' and <= '9')
        {
            return null;
        }

        // A site that keeps meeting new shapes pays for the walk only so many times. After that, the walks it has recorded still
        // answer for any receiver that lacks the key and has the same prototypes.
        if (c.ChainFills >= MaxChainFills)
        {
            for (ChainHit? past = c.Chain; past is not null; past = past.Older)
            {
                if (past.ValidPast(obj.Shape, name, out holder))
                {
                    return past;
                }
            }

            // None holds here. A prototype changes shape while a page loads (a built-in one does once enough of its methods have
            // been used), which leaves every earlier walk past it stale for good, so a site may record a few more.
            if (c.Rerecords >= MaxRerecords)
            {
                return null;
            }

            c.Rerecords++;
        }
        else if (c.ChainFills++ == 0)
        {
            // Most sites on a loading page run once: the walk is recorded from the second time a site needs it.
            return null;
        }

        var seen = new List<JsObject>(4);
        bool deferred = false;
        for (JsObject? p = obj.Shape.Proto; p is not null; p = p.Shape.Proto)
        {
            if (seen.Count >= 8 || p.OverridesGet || !(p.IsPlainStorage || (p is JsArray && name != "length")))
            {
                return null;
            }

            // A deferred object lists all its keys, or takes a new shape when it creates them, so a miss on it can be remembered.
            deferred |= p.Lazy && !LookupsSettle(p);
            seen.Add(p);
            int slot = p.Shape.Lookup(key, out PropFlags fl);
            if (slot < 0)
            {
                continue;
            }

            if (deferred)
            {
                return null;
            }

            bool accessor = (fl & PropFlags.Accessor) != 0;
            if (accessor && name == "caller")
            {
                // The legacy Function caller extension answers for the receiver, so the read is not a plain getter call.
                return null;
            }

            var hit = new ChainHit
            {
                ReceiverId = obj.Shape.Id,
                ReceiverVersion = obj.Shape.Version,
                Found = true,
                Slot = slot,
                IsAccessor = accessor,
            };
            hit.Watch(obj.Shape, seen.Count);
            holder = p;
            Remember(c, hit);
            return hit;
        }

        var miss = new ChainHit { ReceiverId = obj.Shape.Id, ReceiverVersion = obj.Shape.Version };
        miss.Watch(obj.Shape, seen.Count);
        Remember(c, miss);
        return miss;
    }

    /// <summary>
    /// Whether what a lookup of an object deferred this way answers stays true while its shape and version do: it holds functions not
    /// made yet (built-in prototypes, interface prototypes), and a lookup that finds one has made it. A read remembered past such an
    /// object leaves it deferred, which saves its shapes; most prototypes of a host are only ever looked through.
    /// </summary>
    private static bool LookupsSettle(JsObject o) => o.Shape.Pending is MethodTable;

    private static JsValue ReadChainHit<TRead>(Agent ag, ChainHit hit, JsObject? holder, JsValue receiver)
        where TRead : struct, IGetterCall
    {
        if (holder is null)
        {
            if (!hit.Own)
            {
                return default;
            }

            holder = (JsObject)receiver.Ref!;
        }

        JsValue v = holder.Slots[hit.Slot];
        if (!hit.IsAccessor)
        {
            return v;
        }

        var pair = (AccessorPair)v.Ref!;
        JsObject? getter = pair.Getter;
        if (getter is NativeFunction native)
        {
            // Built-in and host getters skip the virtual call and the second thread-static read of the general path. They count as
            // a level of nesting all the same: the same read through an empty cache goes the general way, and the count at any
            // moment must not depend on which way was taken, or a replay could reach the bound elsewhere.
            ag.Descend();
            try
            {
                return native.Call(ag, receiver, default);
            }
            finally
            {
                ag.Ascend();
            }
        }

        return getter is not null ? TRead.Call(ag, getter, receiver) : holder.ReadWithoutGetter(hit.Slot, pair, receiver);
    }

    /// <summary>
    /// What a property read does with the getter it finds through a cached walk of the prototypes. A type argument and not a
    /// parameter, so that the reads of compiled code, which always call it, carry nothing for the loop's sake.
    /// </summary>
    private interface IGetterCall
    {
        static abstract JsValue Call(Agent ag, JsObject getter, JsValue receiver);
    }

    private struct CallsGetter : IGetterCall
    {
        public static JsValue Call(Agent ag, JsObject getter, JsValue receiver) => getter.Call(receiver, default);
    }

    /// <summary>A getter the loop can run is handed back in <see cref="Agent.Entering"/> and not called.</summary>
    private struct EntersGetter : IGetterCall
    {
        public static JsValue Call(Agent ag, JsObject getter, JsValue receiver)
        {
            if (getter is ScriptFunction script && RunsInLoop(ag, script))
            {
                ag.Entering = script;
                return default;
            }

            return getter.Call(receiver, default);
        }
    }

    /// <summary>
    /// Whether the interpreter may answer a read by running <paramref name="fn"/> as a frame of the running loop instead of calling
    /// it through <see cref="CallFunction"/>. A frameless form is cheaper still and is left to that call, except in a traced run, which
    /// does not use one. An async or generator function does not end with the value of the call, and a class constructor cannot be
    /// called: those take the call too.
    /// </summary>
    internal static bool RunsInLoop(Agent ag, ScriptFunction fn) =>
        !fn.IsClassConstructor && fn.Code is { IsAsync: false, IsGenerator: false } && (fn.Code.Free is null || ag.Trace is not null);

    /// <summary>
    /// A property read of the interpreter loop that its caches did not answer. Returns the frame of a getter or a Proxy "get" trap
    /// that the loop is to run next, whose return value is the result of the read; otherwise null, with the result in
    /// <paramref name="value"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Frame? ReadInLoop(Agent ag, Frame caller, JsObject obj, JsValue receiver, string name, PropCache c, out JsValue value)
    {
        if (obj is ProxyObject proxy)
        {
            var key = new PropertyKey(name);
            if (proxy.GetForLoop(ag, key, receiver, out value, out JsObject target, out JsObject handler) is not { } trap)
            {
                return null;
            }

            // The proxy's level of nesting is held until the frame returns or is unwound, and given back here if it is never entered.
            bool entered = false;
            try
            {
                Frame frame = EnterAccessor(ag, caller, trap, JsValue.FromObject(handler), [JsValue.FromObject(target), key.ToValue(), receiver]);
                frame.TrapTarget = target;
                entered = true;
                return frame;
            }
            finally
            {
                if (!entered)
                {
                    ag.Ascend();
                }
            }
        }

        value = GetPropSlow<EntersGetter>(ag, obj, receiver, name, c);
        if (ag.Entering is not { } getter)
        {
            return null;
        }

        // Set as the read's last act, so nothing has run since.
        ag.Entering = null;
        return EnterAccessor(ag, caller, getter, receiver, default);
    }

    /// <summary>
    /// What <see cref="CallFunction"/> and the callee's <see cref="Run"/> do before the first instruction, with their checks (stop
    /// requests, the numbered question about the host stack, the call depth, the bill for the frame), for a callee that becomes the
    /// running frame of the loop that is running <paramref name="caller"/>.
    /// </summary>
    private static Frame EnterAccessor(Agent ag, Frame caller, ScriptFunction fn, in JsValue thisValue, ReadOnlySpan<JsValue> args)
    {
        ag.ThrowIfAsking();
        if (ag.NativeDepth >= ag.Limits.MaxNativeDepth)
        {
            throw ag.NativeDepthReached();
        }

        if (!ag.HasStack())
        {
            throw Agent.StackRanOut();
        }

        if (ag.CallDepth >= ag.Limits.MaxCallDepth)
        {
            throw RefuseAccessor(ag, caller, fn, thisValue, args);
        }

        Frame f = PrepareAccessor(ag, caller, fn, thisValue, args);
        f.Depth = ++ag.CallDepth;
        f.IsAccessor = true;
        ag.NativeDepth++;

        return f;
    }

    /// <summary>Makes the frame of a getter or a trap and makes it the running one.</summary>
    private static Frame PrepareAccessor(Agent ag, Frame caller, ScriptFunction fn, in JsValue thisValue, ReadOnlySpan<JsValue> args)
    {
        Frame f = PrepareFrame(ag, fn, thisValue, [], 0, args.Length, null);
        if (!args.IsEmpty)
        {
            JsValue[] own = f.OwnArgs is { } kept && kept.Length >= args.Length ? kept : f.OwnArgs = new JsValue[args.Length];
            JsValue.CopyInto(args, own);
            f.ArgArr = own;
        }

        f.Caller = caller;
        ag.Frame = f;
        SetRealm(ag, f.Realm);
        return f;
    }

    /// <summary>
    /// The RangeError for a getter or a trap past <see cref="EngineLimits.MaxCallDepth"/>. As when it is called through
    /// <see cref="CallFunction"/>, the error is made with the callee's frame on top, so its trace begins in the function that was not
    /// entered, and it is thrown at the read in the caller, which is the running frame again.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static JsException RefuseAccessor(Agent ag, Frame caller, ScriptFunction fn, in JsValue thisValue, ReadOnlySpan<JsValue> args)
    {
        Frame f = PrepareAccessor(ag, caller, fn, thisValue, args);
        f.Depth = ag.CallDepth + 1;
        JsException refused = Errors.Range("Maximum call stack size exceeded");
        ag.Frame = caller;
        SetRealm(ag, caller.Realm);
        return refused;
    }

    /// <summary>Gives back what a getter's or a trap's frame holds, as it leaves the stack without a result.</summary>
    private static void LeaveAccessor(Agent ag, Frame done)
    {
        done.IsAccessor = false;
        ag.NativeDepth--;
        if (done.TrapTarget is not null)
        {
            done.TrapTarget = null;
            ag.Ascend();
        }
    }

    /// <summary>The same for a frame that returned <paramref name="result"/> to <paramref name="caller"/>, with the checks of a trap's result.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void FinishAccessor(Agent ag, Frame done, Frame caller, JsValue result)
    {
        done.IsAccessor = false;
        ag.NativeDepth--;
        if (done.TrapTarget is not { } target)
        {
            return;
        }

        done.TrapTarget = null;
        try
        {
            FunctionCode code = caller.Code;
            ProxyObject.CheckGet(target, new PropertyKey(code.Names[code.Ops[caller.Pc].A]), result);
        }
        finally
        {
            ag.Ascend();
        }
    }

    /// <summary>
    /// A read the site's newest entry does not answer. The other shapes the site remembers are looked at here, apart from the rest,
    /// so that a site that sees a few shapes pays for a small method and not for the large one.
    /// </summary>
    private static JsValue GetPropSlow<TRead>(Agent ag, JsObject obj, JsValue receiver, string name, PropCache c)
        where TRead : struct, IGetterCall
    {
        if (c.Others is { } others && !obj.OverridesGet)
        {
            Shape shape = obj.Shape;
            long id = shape.Id;
            for (int i = 0; i < others.Length; i++)
            {
                ref PropHit other = ref others[i];
                if (other.ShapeId == id)
                {
                    if (other.HolderShapeId == 0)
                    {
                        return obj.Slots[other.Slot];
                    }

                    if (shape.Proto is { } holder && holder.Shape.Id == other.HolderShapeId)
                    {
                        return holder.Slots[other.Slot];
                    }

                    break;
                }
            }
        }

        return GetPropMiss<TRead>(ag, obj, receiver, name, c);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static JsValue GetPropMiss<TRead>(Agent ag, JsObject obj, JsValue receiver, string name, PropCache c)
        where TRead : struct, IGetterCall
    {
        Profiling.Miss(name, write: false);

        // A shape does not list everything an object has: an array's length, the indices of arrays, String objects and platform
        // collections, and the mapped values of an arguments object are held elsewhere. An object that shares a shape with one of
        // these must never put an answer for such a name in the cache, where it would be given without a look at the object.
        if (obj is JsArray array && name == "length")
        {
            return JsValue.FromNumber(array.Length);
        }

        if (name.Length > 0 && name[0] is >= '0' and <= '9')
        {
            return obj.Get(new PropertyKey(name), receiver);
        }

        if (!obj.OverridesGet)
        {
            Shape shape = obj.Shape;
            for (ChainHit? hit = c.Chain; hit is not null; hit = hit.Older)
            {
                if (hit.Valid(shape, out JsObject? holder))
                {
                    return ReadChainHit<TRead>(ag, hit, holder, receiver);
                }
            }

            // A site that has met more shapes than it records asks what the interface remembers before it looks anything up.
            if (c.ChainFills >= MaxChainFills && obj is JsHostObject host && host.TryGetRemembered(name, receiver, out JsValue remembered))
            {
                return remembered;
            }

            var key = new PropertyKey(name);
            int slot = shape.Lookup(key, out PropFlags fl);
            if (slot >= 0)
            {
                if ((fl & PropFlags.Accessor) == 0)
                {
                    // A lookup can finish a deferred object, which gives it an ordinary shape with the same slots.
                    c.Fill(obj.Shape, slot, null, null);
                    return obj.Slots[slot];
                }

                // An object's own getter, such as a module's exports defined with Object.defineProperty, or a Window's attributes and
                // unforgeable members. The slot is already found, so no second lookup. A lazy object may keep a placeholder in the
                // slot, and only its own [[Get]] makes the property.
                if (obj is JsHostObject || (obj.IsPlainStorage && !obj.Lazy))
                {
                    RememberOwnAccessor(c, obj.Shape, slot);
                    return CallGetter(obj, slot, receiver);
                }
            }
            else if (obj.IsPlainStorage || (obj is JsArray && name != "length"))
            {
                // A dictionary receiver grows without changing identity, so only an ordinary one can use the one-step form.
                shape = obj.Shape;

                // A site that has used up its walks mostly reads names that are nowhere (props.key, props.ref) from objects of many
                // shapes: a recorded walk that found nothing past these prototypes answers before the first of them is asked.
                if (c.ChainFills >= MaxChainFills && IsAbsentPast(c, shape, name))
                {
                    return default;
                }

                // A "length" found on a prototype would answer for an array of the same shape, so only a checked walk may remember it.
                if (name != "length" && !shape.IsDictionary && shape.Proto is { OverridesGet: false } p && p.Shape.Lookup(key, out PropFlags pf) is var ps && ps >= 0 && (pf & PropFlags.Accessor) == 0)
                {
                    c.Fill(shape, ps, p, p.Shape);
                    return p.Slots[ps];
                }

                if (TryCacheChainHit(obj, key, name, c, out JsObject? holder) is { } found)
                {
                    return ReadChainHit<TRead>(ag, found, holder, receiver);
                }
            }

            return obj.Get(key, receiver);
        }

        // An array index is the proxy's own to answer (child windows), so a name that could be one takes the whole [[Get]].
        if (obj is JsWindowProxy { Observer: null, Guard: null, Window: JsHostObject { OverridesGet: false, Lazy: false } window } && !(name.Length > 0 && char.IsAsciiDigit(name[0])))
        {
            return GetThroughWindowProxy(ag, window, receiver, name, c);
        }

        return obj.Get(new PropertyKey(name), receiver);
    }

    /// <summary>
    /// A read through a WindowProxy (<c>window.x</c>) of what the Window has itself. A data property is remembered under the Window's shape,
    /// which answers for the Window and for any proxy that stands for an object of that shape. The read counts the level of nesting the
    /// proxy's [[Get]] counts, so that a limit is met at the same call however the read is made.
    /// </summary>
    private static JsValue GetThroughWindowProxy(Agent ag, JsHostObject window, JsValue receiver, string name, PropCache c)
    {
        ag.Descend();
        try
        {
            if (ReferenceEquals(window.Shape, c.Shape) && c.Holder is null)
            {
                return window.Slots[c.Slot];
            }

            for (ChainHit? hit = c.Chain; hit is not null; hit = hit.Older)
            {
                if (hit.Own && hit.ReceiverId == window.Shape.Id)
                {
                    return CallGetter(window, hit.Slot, receiver);
                }
            }

            var key = new PropertyKey(name);
            int slot = window.Shape.Lookup(key, out PropFlags fl);
            if (slot < 0)
            {
                return window.Get(key, receiver);
            }

            if ((fl & PropFlags.Accessor) != 0)
            {
                RememberOwnAccessor(c, window.Shape, slot);
                return CallGetter(window, slot, receiver);
            }

            c.Fill(window.Shape, slot, null, null);
            return window.Slots[slot];
        }
        finally
        {
            ag.Ascend();
        }
    }

    /// <summary>
    /// GetValue on a string primitive (ECMA-262 6.2.5.5 with ToObject, 10.4.3.5): <c>length</c> is answered without flattening a rope,
    /// and a data method found on <c>String.prototype</c> is cached per site against that prototype's shape.
    /// </summary>
    private static JsValue GetStringProp(Realm realm, JsValue str, string name, PropCache c)
    {
        if (name == "length")
        {
            return Ops.Num(str.Ref is string s ? s.Length : ((Rope)str.Ref!).Length);
        }

        JsObject sp = realm.StringPrototype;
        if (ReferenceEquals(c.Holder, sp) && ReferenceEquals(c.HolderShape, sp.Shape))
        {
            return sp.Slots[c.Slot];
        }

        if (!sp.Shape.IsDictionary && !(name.Length > 0 && name[0] is >= '0' and <= '9'))
        {
            int slot = sp.Shape.Lookup(new PropertyKey(name), out PropFlags fl);
            if (slot >= 0 && (fl & PropFlags.Accessor) == 0)
            {
                c.Shape = null;
                c.Holder = sp;
                c.HolderShape = sp.Shape;
                c.Slot = slot;
                return sp.Slots[slot];
            }
        }

        return Ops.GetV(str, new PropertyKey(name));
    }

    private static void SetPropSlow(JsObject obj, string name, JsValue v, PropCache c, bool strict)
    {
        if (c.Others is { } others)
        {
            Shape current = obj.Shape;
            long id = current.Id;
            for (int i = 0; i < others.Length; i++)
            {
                ref PropHit other = ref others[i];
                if (other.ShapeId == id)
                {
                    JsValue.Copy(ref obj.Slots[other.Slot], v);
                    return;
                }
            }
        }

        SetPropMiss(obj, name, v, c, strict);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void SetPropMiss(JsObject obj, string name, JsValue v, PropCache c, bool strict)
    {
        Profiling.Miss(name, write: true);

        Shape shape = obj.Shape;
        for (ChainHit? hit = c.Chain; hit is not null; hit = hit.Older)
        {
            if (hit.Own || !hit.Valid(shape, out JsObject? holder))
            {
                continue;
            }

            if (hit.IsAccessor)
            {
                // An array has its own length, whatever a setter its shape would let through says.
                if (obj is JsArray && name == "length")
                {
                    break;
                }

                var pair = (AccessorPair)holder!.Slots[hit.Slot].Ref!;
                if ((pair.Setter ?? holder.MakeSetter(hit.Slot, pair)) is { } setter)
                {
                    setter.Call(JsValue.FromObject(obj), new ReadOnlySpan<JsValue>(in v));
                    return;
                }
            }
            else if (obj.Extensible && (!obj.Lazy || obj is ScriptFunction) && obj.IsPlainStorage && shape.Added(name, hit.NextId) is { } next)
            {
                // The walk says nothing on the chain stops the add; whether this object accepts one is its own state.
                obj.ChargeNewProperty();
                obj.AppendProperty(next, v);
                return;
            }
        }

        var key = new PropertyKey(name);
        int slot = shape.Lookup(key, out PropFlags fl);
        if (slot >= 0)
        {
            // An error's stack may still be waiting to be formatted: only its own [[Set]] knows that a write ends that.
            if ((fl & (PropFlags.Accessor | PropFlags.Writable)) == PropFlags.Writable && obj is not JsError)
            {
                c.Fill(obj.Shape, slot, null, null);
                JsValue.Copy(ref obj.Slots[slot], v);
                return;
            }
        }
        else if (TryAssignThroughChain(obj, key, v, c))
        {
            return;
        }

        if (!obj.Set(key, v, JsValue.FromObject(obj)) && strict)
        {
            throw Errors.Type(Ops.SetFailureMessage(obj, key));
        }
    }

    /// <summary>
    /// OrdinarySet (10.1.9.2) for a key the object lacks, when the prototype chain has no such key or has it as a writable data property
    /// (either way a data property is created on the object), or has an accessor with a setter (it is called). Returns false when the
    /// general path has to decide. A site cache, when given, remembers the walk.
    /// </summary>
    private static bool TryAssignThroughChain(JsObject obj, PropertyKey key, JsValue v, PropCache? c)
    {
        if (!obj.IsPlainStorage)
        {
            return false;
        }

        // A computed write has no site to remember a walk at. The shapes remember the commonest one instead: an ordinary object that
        // takes a key others of its shape have taken, under one prototype that lacks the key and ends the chain.
        Shape before = obj.Shape;
        bool plain = c is null && obj.GetType() == typeof(JsObject);
        if (plain && before.Assigned(key) is { } next && before.Proto is { } above && next.IsClearAbove(above.Shape)
            && IsOrdinaryPrototype(above) && obj.Extensible && !obj.Lazy)
        {
            obj.ChargeNewProperty();
            obj.AppendProperty(next, v);
            return true;
        }

        // An array holds its index keys and length outside its shape, so it cannot be asked about them through the shape.
        bool arraysAllowed = key.Ref is string name && name != "length" && !(name.Length > 0 && name[0] is >= '0' and <= '9');
        int walked = 0;
        bool absent = true;
        for (JsObject? p = before.Proto; p is not null; p = p.Shape.Proto)
        {
            if (p.OverridesSet || (!p.IsPlainStorage && !(arraysAllowed && p is JsArray)))
            {
                return false;
            }

            walked++;
            int slot = p.Shape.Lookup(key, out PropFlags fl);
            if (slot < 0)
            {
                continue;
            }

            // ECMA-262 10.1.9.2 step 2: a writable data property up the chain lets the object take its own, and whatever is further up
            // is not asked. Making it read-only, an accessor or absent gives its holder another shape or version, so a remembered walk
            // notices. An Error object formats a pending "stack" when it is asked for the property, which only the general path does.
            if ((fl & (PropFlags.Accessor | PropFlags.Writable)) == PropFlags.Writable && p is not JsError)
            {
                absent = false;
                break;
            }

            // A function's "prototype" that is not created yet is marked as an accessor with no pair in its slot: the general
            // path creates it and finds the data property it is.
            if ((fl & PropFlags.Accessor) == 0 || p.Slots[slot].Ref is not AccessorPair pair || (pair.Setter ?? p.MakeSetter(slot, pair)) is not { } setter)
            {
                return false;
            }

            if (CanRemember(c, walked) && (!p.Lazy || LookupsSettle(p)))
            {
                RememberWalk(c!, new ChainHit { ReceiverId = before.Id, ReceiverVersion = before.Version, Found = true, Slot = slot, IsAccessor = true }, before, walked);
            }

            Agent.Links(walked);
            setter.Call(JsValue.FromObject(obj), new ReadOnlySpan<JsValue>(in v));
            return true;
        }

        if (!obj.Extensible)
        {
            return false;
        }

        Agent.Links(walked);
        bool wasLazy = obj.Lazy;
        obj.ChargeNewProperty();
        obj.AddProperty(key, v, PropFlags.Default);
        // An object that was completed by this add did not just take one shape step; one that stayed deferred did.
        if (CanRemember(c, walked) && (!wasLazy || obj.Lazy) && !before.IsDictionary && !obj.Shape.IsDictionary)
        {
            RememberWalk(c!, new ChainHit { ReceiverId = before.Id, NextId = obj.Shape.Id }, before, walked);
        }

        if (plain && absent && !wasLazy && walked == 1 && !before.IsDictionary && !obj.Shape.IsDictionary && before.Proto is { } only
            && only.Shape.Proto is null && IsOrdinaryPrototype(only))
        {
            obj.Shape.NoteClearAbove(only.Shape);
        }

        return true;
    }

    /// <summary>A prototype whose own properties are what its shape lists and whose [[Set]] is the ordinary one.</summary>
    private static bool IsOrdinaryPrototype(JsObject p) => !p.OverridesSet && (p.GetType() == typeof(JsObject) || p is ObjectPrototypeObject);

    /// <summary>Whether an assignment site records this walk. Like a read it starts with the second one, so code that runs once records nothing.</summary>
    private static bool CanRemember(PropCache? c, int walked) => c is not null && c.ChainFills < MaxChainFills && walked <= 8 && c.ChainFills++ > 0;

    /// <summary>Records <paramref name="hit"/> with the first <paramref name="walked"/> prototypes of its receiver shape as they are now.</summary>
    private static void RememberWalk(PropCache c, ChainHit hit, Shape receiver, int walked)
    {
        hit.Watch(receiver, walked);
        Remember(c, hit);
    }

    /// <summary>
    /// Ordinary [[Set]] (10.1.9) with the object itself as receiver, on an existing writable data property or one the chain lets through.
    /// Returns false, having done nothing, when the general path has to decide.
    /// </summary>
    internal static bool TrySetOrdinary(JsObject obj, PropertyKey key, JsValue v)
    {
        if (obj.SlowWrite || !obj.IsPlainStorage || obj is JsError)
        {
            return false;
        }

        int slot = obj.Shape.Lookup(key, out PropFlags fl);
        if (slot < 0)
        {
            return TryAssignThroughChain(obj, key, v, null);
        }

        if ((fl & (PropFlags.Accessor | PropFlags.Writable)) != PropFlags.Writable)
        {
            return false;
        }

        JsValue.Copy(ref obj.Slots[slot], v);
        return true;
    }

    /// <summary>charCodeAt on a string or rope with an index in range.</summary>
    internal static bool TryCharCode(object? text, double index, out char code)
    {
        if (text is string s && index >= 0 && index < s.Length)
        {
            code = s[(int)index];
            return true;
        }

        if (text is Rope rope && index >= 0 && index < rope.Length)
        {
            code = rope.CharAt((int)index);
            return true;
        }

        code = default;
        return false;
    }

    /// <summary><c>o[k]</c>. The dense element and the string read by name are answered here; the rest is in methods of its own, so
    /// that their locals add nothing to the cost of entering this one.</summary>
    /// <param name="o">The base value.</param>
    /// <param name="k">The key value, not yet converted.</param>
    /// <param name="ag">The running agent where the caller has it at hand, so that it is not looked up again.</param>
    internal static JsValue GetElem(JsValue o, JsValue k, Agent? ag = null)
    {
        if (k.IsNumber)
        {
            if (o.Ref is JsArray { IsDense: true } arr)
            {
                double d = k.Num;
                uint i = (uint)d;
                if (i == d && i < (uint)arr.Count)
                {
                    JsValue v = arr.Items[(int)i];
                    if (!v.IsHole)
                    {
                        return v;
                    }
                }
            }

            return GetElemIndex(o, k, ag);
        }

        // A string read by a name made at run time, such as "length" or "charCodeAt" out of a table.
        if (k.Ref is string name && o.Ref is string or Rope)
        {
            return GetPrimitiveNamed(o, name, ag);
        }

        return GetElemKeyed(o, k, ag);
    }

    /// <summary>A number key that is not a present element of a dense array.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static JsValue GetElemIndex(JsValue o, JsValue k, Agent? ag)
    {
        double d = k.Num;
        if (o.Ref is JsArray arr)
        {
            uint i = (uint)d;
            // A hole, or an index past the elements: a dense array keeps no index among its other properties, so with nothing
            // on the prototype chain to answer the read is undefined.
            if (i == d && i != uint.MaxValue && arr.IsDense && ArrayAlgo.ChainIndexFree(arr))
            {
                return default;
            }
        }
        else if (o.Ref is JsTypedArray ta)
        {
            // Every Number key is a canonical numeric index: out of range reads give undefined without touching the prototype chain.
            return ta.GetByNumber(d);
        }
        else if (o.Ref is JsLegacyHostObject lh)
        {
            // Web IDL 3.9.1: a supported index is answered by the host's indexed getter without building a key string.
            uint i = (uint)d;
            if (i == d && i != uint.MaxValue && lh.TryGetIndexedFast(i, out JsValue iv))
            {
                return iv;
            }
        }
        else if (o.Ref is string s)
        {
            uint i = (uint)d;
            if (i == d)
            {
                if (i < (uint)s.Length)
                {
                    return JsValue.FromString(Ops.CharStr(s[(int)i]));
                }

                // Past the end. With no index on the prototypes the read is undefined, and no key need be made to find that out.
                if (ArrayAlgo.StringChainIndexFree(Ops.CurrentRealm.StringPrototype))
                {
                    return default;
                }
            }
        }
        else if (o.Ref is Rope rope)
        {
            uint i = (uint)d;
            if (i == d)
            {
                if (i < (uint)rope.Length)
                {
                    return JsValue.FromString(Ops.CharStr(rope.CharAt((int)i)));
                }

                if (ArrayAlgo.StringChainIndexFree(Ops.CurrentRealm.StringPrototype))
                {
                    rope.Bill();
                    return default;
                }
            }
        }

        return GetElemKeyed(o, k, ag);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static JsValue GetElemKeyed(JsValue o, JsValue k, Agent? ag)
    {
        if (o.Ref is JsObject obj)
        {
            // The key is made once and serves the whole read.
            PropertyKey key = Ops.ToPropertyKey(k);

            // An arguments object keeps mapped values outside its slots, so only objects whose slots are the whole truth are asked here.
            if (!obj.OverridesGet && (obj.IsPlainStorage || obj is JsArray) && (k.Ref is string or Rope || k.IsNumber))
            {
                // A platform object's member or absent name, remembered: the read is made without asking the object first.
                if (obj is JsHostObject host && key.Ref is string text && host.TryGetRemembered(text, o, out JsValue member))
                {
                    BillSecondLookup(k);
                    return member;
                }

                int slot = obj.Shape.Lookup(key, out PropFlags fl);
                if (slot >= 0 && (fl & PropFlags.Accessor) == 0)
                {
                    return obj.Slots[slot];
                }

                BillSecondLookup(k);
                if (slot < 0 && obj.GetType() == typeof(JsObject))
                {
                    // Such an object has just said all it has of its own, so the walk starts at its prototype.
                    return obj.GetInherited(key, o);
                }
            }

            return obj.Get(key, o);
        }

        if (o.IsNullish)
        {
            throw Errors.Type("Cannot read properties of " + (o.IsNull ? "null" : "undefined") + KeySuffix("reading", k));
        }

        return k.Ref is string name ? GetPrimitiveNamed(o, name, ag) : Ops.GetV(o, Ops.ToPropertyKey(k));
    }

    /// <summary>
    /// <c>value[name]</c> on a primitive, with what a named read of it has: <c>length</c> of a string at once, and a data property of
    /// the value's prototype remembered against that prototype's shape. The key is not known at the site, so the realm remembers it.
    /// Everything else takes the ordinary lookup.
    /// </summary>
    private static JsValue GetPrimitiveNamed(JsValue value, string name, Agent? ag)
    {
        Realm realm = (ag ?? Agent.Current).Realm;
        JsObject proto;
        var rope = value.Ref as Rope;
        if (rope is not null || value.Ref is string)
        {
            if (name == "length")
            {
                rope?.Bill();
                return Ops.Num(rope?.Length ?? ((string)value.Ref!).Length);
            }

            proto = realm.StringPrototype;
        }
        else
        {
            proto = Ops.ProtoForPrimitive(value);
        }

        if (name.Length > 0 && realm.PrimitiveReads is { } reads)
        {
            ref PrimitiveRead read = ref reads[PrimitiveReadIndex(name)];
            if (read.ShapeId == proto.Shape.Id && read.Name == name)
            {
                rope?.Bill();
                return proto.Slots[read.Slot];
            }
        }

        return FillPrimitiveRead(value, name, realm, proto, rope);
    }

    private static int PrimitiveReadIndex(string name) => (name.Length + (name[0] * 5) + (name[^1] * 3)) & (PrimitiveRead.Count - 1);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static JsValue FillPrimitiveRead(JsValue value, string name, Realm realm, JsObject proto, Rope? rope)
    {
        // A name that starts with a digit may be an index of a string, and a very long one is charged as it is made a key: neither is
        // remembered.
        if (name.Length is > 0 and < Agent.LongTextChars && name[0] is not (>= '0' and <= '9'))
        {
            // As for a named site: the shape of an ordinary object changes with every change to which properties it has and of what
            // kind, so the slot stays right while the shape is the same. A dictionary's does not.
            Shape shape = proto.Shape;
            if (!shape.IsDictionary)
            {
                int slot = shape.Lookup(new PropertyKey(name), out PropFlags flags);
                if (slot >= 0 && (flags & PropFlags.Accessor) == 0)
                {
                    PrimitiveRead[] reads = realm.PrimitiveReads ??= new PrimitiveRead[PrimitiveRead.Count];
                    reads[PrimitiveReadIndex(name)] = new PrimitiveRead(name, shape.Id, slot);
                    rope?.Bill();
                    return proto.Slots[slot];
                }
            }
        }

        return Ops.GetV(value, Ops.ToPropertyKey(JsValue.FromString(name)));
    }

    /// <summary>The " (reading 'key')" part of the message. A key object is never converted (that would run script code): plain objects print as #&lt;Object&gt;, others leave the part out.</summary>
    private static string KeySuffix(string verb, JsValue k)
    {
        string text;
        if (k.Ref is JsObject ko)
        {
            if (ko.GetType() != typeof(JsObject) || ko.Shape.Lookup("toString", out _) >= 0)
            {
                return string.Empty;
            }

            text = "#<Object>";
        }
        else
        {
            text = k.IsSymbol ? k.ToString() : Ops.ToStr(k);
        }

        return " (" + verb + " '" + text + "')";
    }

    internal static void SetElem(JsValue o, JsValue k, JsValue v, bool strict)
    {
        if (o.Ref is JsArray arr && k.IsNumber && arr.IsDense && !arr.Guarded)
        {
            double d = k.Num;
            uint i = (uint)d;
            if (i == d)
            {
                if (i < (uint)arr.Count && !arr.Items[(int)i].IsHole)
                {
                    JsValue.Copy(ref arr.Writable[i], v);
                    return;
                }

                // A hole is a missing property like a new element: the prototype chain is asked first (10.1.9.2).
                if (i < (uint)arr.Count && arr.Extensible && ArrayAlgo.ChainIndexFree(arr))
                {
                    JsValue.Copy(ref arr.Writable[i], v);
                    return;
                }

                // 10.1.9.2 OrdinarySetWithOwnDescriptor: a new element still consults the prototype chain for a setter or a read-only key.
                if (i == (uint)arr.Count && i == arr.Length && arr.Extensible && arr.LengthWritable && ArrayAlgo.ChainIndexFree(arr))
                {
                    arr.Push(v);
                    return;
                }

                // The same for filling an array made with its length, front to back: without this each write turns the index into a string.
                if (i == (uint)arr.Count && i < arr.Length && arr.Extensible && ArrayAlgo.ChainIndexFree(arr))
                {
                    arr.FillNext(v);
                    return;
                }
            }
        }

        if (o.Ref is JsTypedArray tarr && k.IsNumber)
        {
            tarr.SetByNumber(k.Num, v);
            return;
        }

        if (o.Ref is JsLegacyHostObject lh && k.IsNumber)
        {
            double d = k.Num;
            uint i = (uint)d;
            if (i == d && i != uint.MaxValue && lh.TrySetIndexedFast(i, v))
            {
                return;
            }
        }

        if (o.Ref is JsObject obj && (k.Ref is string or Rope || k.IsNumber))
        {
            // A name put together at run time may still be a rope. The key is made once, for whichever way the write goes.
            PropertyKey key = Ops.ToPropertyKey(k);
            if (!TrySetOrdinary(obj, key, v))
            {
                BillSecondLookup(k);
                Ops.SetV(o, key, v, strict);
            }

            return;
        }

        if (o.IsNullish)
        {
            throw Errors.Type("Cannot set properties of " + (o.IsNull ? "null" : "undefined") + KeySuffix("setting", k));
        }

        Ops.SetV(o, Ops.ToPropertyKey(k), v, strict);
    }

    /// <summary>A computed name that has to be looked up again is billed by its length again, as making its key was.</summary>
    private static void BillSecondLookup(JsValue k)
    {
        if (k.Ref is string { Length: >= Agent.LongTextChars } s)
        {
            Agent.ChargeText(s.Length >> 4);
        }
    }

    private static bool DeleteMember(JsValue o, PropertyKey key, bool strict)
    {
        if (o.IsNullish)
        {
            throw Errors.Type("Cannot convert undefined or null to object");
        }

        JsObject obj = Ops.ToObject(o);
        bool ok = obj.Delete(key);
        if (!ok && strict)
        {
            throw obj is ProxyObject ? ProxyObject.Falsish("deleteProperty", Ops.KeyText(key)) : Errors.Type("Cannot delete property '" + Ops.KeyText(key) + "' of " + Ops.ObjectLabel(obj));
        }

        return ok;
    }

    private static JsObject? SuperBase(Frame f, out JsValue thisV)
    {
        ThisContext tf = f.Context;
        thisV = tf.This;
        if (thisV.IsTdz)
        {
            throw Errors.Reference("Must call super constructor in derived class before accessing 'this' or returning from derived constructor");
        }

        JsObject home = tf.Func?.HomeObject ?? throw Errors.Syntax("'super' keyword unexpected here");
        return home.GetPrototypeOf();
    }

    /// <summary>The reference made by <c>super[expr]</c> (13.3.7.3 MakeSuperPropertyReference): the base is fixed when the reference is made, the key is converted once, on first use.</summary>
    private sealed class SuperRefBox
    {
        internal JsObject? Base;
        internal JsValue Key;
        internal bool KeyConverted;

        internal PropertyKey ResolveKey()
        {
            if (!KeyConverted)
            {
                PropertyKey k = Ops.ToPropertyKey(Key);
                Key = k.ToValue();
                KeyConverted = true;
                return k;
            }

            return Ops.ToPropertyKey(Key);
        }
    }

    private static JsValue SuperGetRef(SuperRefBox r, Frame f)
    {
        PropertyKey key = r.ResolveKey();
        if (r.Base is null)
        {
            throw Errors.Type("Cannot read properties of null (reading '" + Ops.KeyText(key) + "')");
        }

        return r.Base.Get(key, f.Context.This);
    }

    private static void SuperSetRef(SuperRefBox r, Frame f, JsValue v, bool strict)
    {
        PropertyKey key = r.ResolveKey();
        if (r.Base is null)
        {
            throw Errors.Type("Cannot set properties of null (setting '" + Ops.KeyText(key) + "')");
        }

        if (!r.Base.Set(key, v, f.Context.This) && strict)
        {
            throw Errors.Type(Ops.SetFailureMessage(r.Base, key));
        }
    }

    private static JsValue SuperGet(Frame f, PropertyKey key)
    {
        JsObject? p = SuperBase(f, out JsValue thisV);
        if (p is null)
        {
            throw Errors.Type("Cannot read properties of null (reading '" + Ops.KeyText(key) + "')");
        }

        return p.Get(key, thisV);
    }

    private static void SuperSet(Frame f, PropertyKey key, JsValue v, bool strict)
    {
        JsObject? p = SuperBase(f, out JsValue thisV);
        if (p is null)
        {
            throw Errors.Type("Cannot set properties of null (setting '" + Ops.KeyText(key) + "')");
        }

        if (!p.Set(key, v, thisV) && strict)
        {
            throw Errors.Type(Ops.SetFailureMessage(p, key));
        }
    }

    private static JsValue PrivateGet(JsValue o, PrivateName pn)
    {
        if (o.Ref is JsObject obj && obj.Privates is { } d && d.TryGetValue(pn, out PrivateElement? e))
        {
            if (e.Kind == 0 || e.Kind == 1)
            {
                return e.Value;
            }

            if (e.Getter is null)
            {
                throw Errors.Type("'" + pn.Description + "' was defined without a getter");
            }

            return e.Getter.Call(o, default);
        }

        throw Errors.Type("Cannot read private member " + pn.Description + " from an object whose class did not declare it");
    }

    private static void PrivateSet(JsValue o, PrivateName pn, JsValue v)
    {
        if (o.Ref is JsObject obj && obj.Privates is { } d && d.TryGetValue(pn, out PrivateElement? e))
        {
            switch (e.Kind)
            {
                case 0:
                    e.Value = v;
                    return;
                case 1:
                    throw Errors.Type("Private method '" + pn.Description + "' is not writable");
                default:
                    if (e.Setter is null)
                    {
                        throw Errors.Type("'" + pn.Description + "' was defined without a setter");
                    }

                    e.Setter.Call(o, [v]);
                    return;
            }
        }

        throw Errors.Type("Cannot write private member " + pn.Description + " to an object whose class did not declare it");
    }

    // ---- literals and classes ----------------------------------------------------------------------------

    private static void SpreadInto(JsArray target, JsValue iterable, bool inCall, string text)
    {
        JsValue m = iterable.IsNullish ? default : Ops.GetV(iterable, new PropertyKey(WellKnown.Iterator));
        if (!Ops.IsCallable(m))
        {
            if (inCall && iterable.IsNullish)
            {
                // V8 words a nullish spread argument of a call as a failed property read.
                throw Errors.Type(text + " is not iterable (cannot read property " + (iterable.IsNull ? "null" : "undefined") + ")");
            }

            throw Errors.Type(inCall ? "Spread syntax requires ...iterable[Symbol.iterator] to be a function" : text.Length > 0 && text[0] == '\u0003' ? text[1..] : text + " is not iterable");
        }

        Agent ag = Agent.Current;
        if (iterable.Ref is JsArray source && Builtins.ArrayIterationIsUnchanged(ag.Realm, m))
        {
            // The array's own iterator, unchanged: the steps of 23.1.5.2.1 without the iterator and its result objects. Nothing runs between
            // steps except a getter on a hole, so the length is read again each time just as the iterator reads it.
            if (source.IsDense && source.Count == source.Length)
            {
                ArrayAlgo.Reserve(target, (long)target.Count + source.Count);
            }

            for (long i = 0; i < source.Length; i++)
            {
                JsValue element = source.TryGetDense((uint)i, out JsValue dense) ? dense : ArrayAlgo.Get(source, i);
                ag.Tick();
                target.Push(element);
            }

            return;
        }

        IteratorRecord rec = Ops.GetIteratorFromMethod(iterable, m);
        while (Ops.IteratorStepValue(rec, out JsValue v))
        {
            ag.Tick();
            target.Push(v);
        }
    }

    private static JsArray ConstantArray(Realm realm, FunctionCode code, int table) =>
        JsArray.FromConstants(realm.ArrayPrototype, (JsValue[])code.Tables[table]);

    private static void ArrayPushHole(JsArray arr)
    {
        if (arr.IsDense && arr.Count == arr.Length)
        {
            if (arr.Count == arr.Items.Length)
            {
                arr.GrowDense(Math.Max(4L, arr.Count * 2L));
            }

            arr.Writable[arr.Count++] = JsValue.Hole;
            arr.Length++;
        }
        else
        {
            arr.Length++;
        }
    }

    private static JsValue ObjectRest(Realm r, JsValue source, JsArray keys)
    {
        var rest = new JsObject(r.ObjectPrototype);
        List<PropertyKey> excluded = KeyLists.Rent();
        foreach (JsValue kv in keys.Items[..keys.Count])
        {
            excluded.Add(Ops.ToPropertyKey(kv));
        }

        CopyDataProperties(rest, source, excluded);
        KeyLists.Return(excluded);
        return JsValue.FromObject(rest);
    }

    // GetIteratorFromMethod without the record: the iterator and its next method are kept apart, as operands.
    private static JsObject OpenIterator(JsValue iterable, string text)
    {
        JsValue m = iterable.IsNullish ? default : Ops.GetV(iterable, new PropertyKey(WellKnown.Iterator));
        if (!Ops.IsCallable(m))
        {
            throw Errors.Type(IterErrorText(iterable, text));
        }

        return Ops.Call(m, iterable).Ref as JsObject ?? throw Errors.Type("Result of the Symbol.iterator method is not an object");
    }

    // One turn of for-of: false when the iterator is done.
    private static bool TryIterNext(JsObject iterator, JsValue next, out JsValue value)
    {
        if (Builtins.TryStepDense(next, iterator, out value))
        {
            return true;
        }

        JsValue r = Ops.Call(next, JsValue.FromObject(iterator));
        if (r.Ref is not JsObject result)
        {
            throw Errors.Type("Iterator result " + Ops.DisplayValue(r) + " is not an object");
        }

        if (Ops.ToBoolean(result.Get("done")))
        {
            return false;
        }

        value = result.Get("value");
        return true;
    }

    // One element of an array pattern; `done` is set when the iterator ends or fails, so that it is not closed afterwards.
    private static JsValue IterStep(Agent ag, JsObject iterator, JsValue next, ref JsValue done)
    {
        if (done.IsTrue)
        {
            return default;
        }

        JsException? abrupt = null;
        try
        {
            if (TryIterNext(iterator, next, out JsValue value))
            {
                return value;
            }

            done = JsValue.True;
            return default;
        }
        catch (Exception e) when (Unwind.Note(e, ref abrupt))
        {
            throw; // the filter declines: never reached
        }
        finally
        {
            if (abrupt is not null)
            {
                done = JsValue.True;
            }
        }
    }

    // The rest element of an array pattern.
    private static JsValue IterRest(Agent ag, Realm r, JsObject iterator, JsValue next, ref JsValue done)
    {
        var arr = new JsArray(r.ArrayPrototype);
        if (!done.IsTrue)
        {
            var rec = new IteratorRecord(iterator, next);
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
                done = JsValue.True;
            }
        }

        return JsValue.FromObject(arr);
    }

    internal static void CopyDataProperties(JsObject target, JsValue source, List<PropertyKey>? excluded)
    {
        if (source.IsNullish)
        {
            return;
        }

        JsObject from = Ops.ToObject(source);
        if (from.PlainKeys is { } plain && target.GetType() == typeof(JsObject) && target.Extensible && !target.Lazy)
        {
            foreach (string name in plain)
            {
                ChargeLongKey(name);
            }

            CopyPlain(target, from, plain, excluded);
            return;
        }

        List<PropertyKey> keys = KeyLists.Rent();
        from.OwnKeys(keys);
        foreach (PropertyKey k in keys)
        {
            if (k.Ref is string name)
            {
                ChargeLongKey(name);
            }

            if (excluded is not null && excluded.Contains(k))
            {
                continue;
            }

            if (from.PeekOwnProperty(k, out PropertyDescriptor d) && d.Enumerable)
            {
                target.CreateDataPropertyOrThrow(k, from.Get(k, JsValue.FromObject(from)));
            }
        }

        KeyLists.Return(keys);
    }

    // Copying a property hashes its key, and no built-in need be involved in a spread or a rest.
    private static void ChargeLongKey(string name)
    {
        if (name.Length >= Agent.LongTextChars)
        {
            Agent.ChargeText(name.Length >> 4);
        }
    }

    /// <summary>CopyDataProperties (7.3.25) between plain objects, where no step can run script.</summary>
    private static void CopyPlain(JsObject target, JsObject from, string[] keys, List<PropertyKey>? excluded)
    {
        Shape shape = from.Shape;
        if (excluded is null && keys.Length > 0 && target.Shape.Count == 0 && !target.Shape.IsDictionary && ReferenceEquals(target.Shape.Proto, shape.Proto)
            && AllDefault(shape))
        {
            // An empty object with the same prototype ends up with exactly the source's shape, billed as the adds would be.
            target.ChargeNewProperties(keys.Length);
            if (target.Slots.Length < keys.Length)
            {
                target.Slots = new JsValue[keys.Length];
            }

            Array.Copy(from.Slots, target.Slots, keys.Length);
            target.Shape = shape;
            return;
        }

        for (int i = 0; i < keys.Length; i++)
        {
            var key = new PropertyKey(keys[i]);
            if (excluded is not null && excluded.Contains(key))
            {
                continue;
            }

            if (target.Shape.Lookup(key, out _) < 0)
            {
                target.ChargeNewProperty();
                target.AddProperty(key, from.Slots[i], PropFlags.Default);
            }
            else
            {
                target.CreateDataPropertyOrThrow(key, from.Slots[i]);
            }
        }
    }

    private static bool AllDefault(Shape shape)
    {
        for (Shape? s = shape; s is not null && s.Parent is not null; s = s.Parent)
        {
            if (s.Flags != PropFlags.Default)
            {
                return false;
            }
        }

        return true;
    }

    private static void DefineMethod(JsObject target, PropertyKey key, ScriptFunction fn, int flags)
    {
        fn.HomeObject = target;
        bool enumerable = (flags & 1) != 0;
        PropFlags pf = PropFlags.Configurable | (enumerable ? PropFlags.Enumerable : 0);
        PropertyDescriptor d;
        if ((flags & 2) != 0)
        {
            d = new PropertyDescriptor { Get = JsValue.FromObject(fn), HasGet = true, HasEnumerable = true, HasConfigurable = true, Enumerable = enumerable, Configurable = true };
        }
        else if ((flags & 4) != 0)
        {
            d = new PropertyDescriptor { Set = JsValue.FromObject(fn), HasSet = true, HasEnumerable = true, HasConfigurable = true, Enumerable = enumerable, Configurable = true };
        }
        else
        {
            d = PropertyDescriptor.Data(JsValue.FromObject(fn), pf | PropFlags.Writable);
        }

        target.DefinePropertyOrThrow(key, d);
    }

    private static void SetFunctionNameFromKey(JsValue fn, JsValue key, int prefixKind)
    {
        if (fn.Ref is not JsObject f)
        {
            return;
        }

        string name = key.Ref is JsSymbol s ? (s.Description is null ? string.Empty : "[" + s.Description + "]") : Ops.ToStr(key);
        if (prefixKind == 1)
        {
            name = "get " + name;
        }
        else if (prefixKind == 2)
        {
            name = "set " + name;
        }

        if (prefixKind != 0 || key.Ref is JsSymbol)
        {
            Agent.AllocCopy(name.Length); // a name made for this function, not the key itself
        }

        if (f.GetOwnProperty("name", out PropertyDescriptor d) && d.Value.IsString && d.Value.AsString.Length > 0 && prefixKind == 0 && f is ScriptFunction { Code.IsClassMember: true })
        {
            return;
        }

        f.DefineDirect("name", JsValue.FromString(name), PropFlags.Configurable);
    }

    private static void NewClass(Frame f, FunctionCode code, bool hasHeritage, JsValue heritage, out JsObject ctor, out JsObject proto)
    {
        Realm r = f.Realm;
        JsObject? protoParent = r.ObjectPrototype;
        JsObject ctorParent = r.FunctionPrototype;
        if (hasHeritage)
        {
            if (heritage.IsNull)
            {
                protoParent = null;
            }
            else if (!Ops.IsConstructor(heritage))
            {
                throw Errors.Type("Class extends value " + Ops.DisplayValue(heritage) + " is not a constructor or null");
            }
            else
            {
                var h = (JsObject)heritage.Ref!;
                JsValue pp = h.Get("prototype");
                if (!pp.IsObject && !pp.IsNull)
                {
                    throw Errors.Type("Class extends value does not have valid prototype property " + Ops.DisplayValue(pp));
                }

                protoParent = pp.AsObject;
                ctorParent = h;
            }
        }

        proto = new JsObject(protoParent);
        var fn = new ScriptFunction(r, code, f.Env, ctorParent, true, readOnlyPrototype: true)
        {
            HomeObject = proto,
            Module = f.Func?.Module ?? f.Owner as ModuleRecord,
        };
        fn.Slots[2] = JsValue.FromObject(proto);
        proto.DefineDirect("constructor", JsValue.FromObject(fn), PropFlags.Hidden);
        ctor = fn;
    }

    private static void DefineClassField(ScriptFunction ctor, JsValue key, JsValue init, int flags)
    {
        bool isStatic = (flags & 1) != 0;
        bool isPrivate = (flags & 2) != 0;
        var initFn = init.Ref as ScriptFunction;
        if (initFn is not null)
        {
            initFn.HomeObject = isStatic ? ctor : (JsObject)ctor.Slots[2].Ref!;
        }

        if (isStatic)
        {
            JsValue v = initFn is null ? default : initFn.Call(JsValue.FromObject(ctor), (flags & 8) != 0 ? [key] : default);
            if (isPrivate)
            {
                ctor.PrivateFieldAdd((PrivateName)key.Ref!, v);
            }
            else
            {
                if ((flags & 8) != 0)
                {
                    NameFieldValue(v, key);
                }

                ctor.CreateDataPropertyOrThrow(Ops.ToPropertyKey(key), v);
            }

            return;
        }

        ctor.Fields ??= [];
        ctor.Fields.Add(isPrivate
            ? new ClassFieldDef { Private = (PrivateName)key.Ref!, Init = initFn }
            : new ClassFieldDef { Key = Ops.ToPropertyKey(key), Init = initFn, NameFromKey = (flags & 8) != 0 ? key : null });
    }

    /// <summary>NamedEvaluation of a computed field's initializer (15.7.10), for the functions, where naming afterwards cannot be told apart.</summary>
    internal static void NameFieldValue(JsValue value, JsValue key)
    {
        // A class was named as it was defined (SetFnNameArg), and may have given itself another name since.
        if (value.Ref is not ScriptFunction { IsClassConstructor: true })
        {
            SetFunctionNameFromKey(value, key, 0);
        }
    }

    private static void AddPrivateMethod(ScriptFunction ctor, PrivateName pn, ScriptFunction fn, int flags)
    {
        bool isStatic = (flags & 1) != 0;
        fn.HomeObject = isStatic ? ctor : (JsObject)ctor.Slots[2].Ref!;
        if (isStatic)
        {
            ctor.PrivateAddMethod(new PrivateMethodDef { Name = pn, Method = (flags & 6) == 0 ? fn : null, Getter = (flags & 2) != 0 ? fn : null, Setter = (flags & 4) != 0 ? fn : null });
            return;
        }

        ctor.PrivateMethods ??= [];
        PrivateMethodDef? def = ctor.PrivateMethods.Find(m => ReferenceEquals(m.Name, pn));
        if (def is null)
        {
            def = new PrivateMethodDef { Name = pn };
            ctor.PrivateMethods.Add(def);
        }

        if ((flags & 2) != 0)
        {
            def.Getter = fn;
        }
        else if ((flags & 4) != 0)
        {
            def.Setter = fn;
        }
        else
        {
            def.Method = fn;
        }
    }

    private static JsValue ConstructResult(Frame f, JsValue rv)
    {
        if (rv.IsObject)
        {
            return rv;
        }

        if (f.Func!.IsDerived)
        {
            // 10.2.2 [[Construct]] steps 9-13: the callee context has been removed by now, so these errors belong to the caller's realm.
            Realm callerRealm = f.Caller?.Realm ?? Agent.Current.Realm;
            if (!rv.IsUndefined)
            {
                throw Errors.In(callerRealm, "TypeError", "Derived constructors may only return object or undefined");
            }

            if (f.Context.This.IsTdz)
            {
                throw Errors.In(callerRealm, "ReferenceError", "Must call super constructor in derived class before accessing 'this' or returning from derived constructor");
            }
        }

        return f.Context.This;
    }

    private static JsValue[] ArgsFromArray(JsValue arr)
    {
        var a = (JsArray)arr.Ref!;
        var r = new JsValue[a.Count];
        for (int i = 0; i < r.Length; i++)
        {
            JsValue v = a.Items[i];
            r[i] = v.IsHole ? default : v;
        }

        return r;
    }

    // Worded as Node words it: functions by the name they were made with, and the class as the function holding the super call.
    private static JsException NotASuperConstructor(Frame f, JsObject? parent)
    {
        string what = parent switch
        {
            null => "null",
            ScriptFunction s => s.Code.Name.Length > 0 ? s.Code.Name : "null",
            NativeFunction n => n.InitialName.Length > 0 ? n.InitialName : "null",
            BoundFunction => "function () { [native code] }",
            FunctionPrototypeObject => "null",
            _ => Ops.DisplayValue(JsValue.FromObject(parent)),
        };
        string name = f.Code.Kind != FunctionKind.Eval && f.Func is { Code.Name.Length: > 0 } running ? running.Code.Name : "anonymous class";
        return Errors.Type("Super constructor " + what + " of " + name + " is not a constructor");
    }

    private static JsValue CallValue(JsValue fv, JsValue thisV, JsValue[] args, string text)
    {
        if (fv.Ref is JsObject o && o.IsCallable)
        {
            Agent.Current.Tick();
            return o.Call(thisV, args);
        }

        throw Errors.NotAFunction(text);
    }

    /// <summary>GetSuperConstructor (13.3.7.2), as a value the arguments are evaluated on top of.</summary>
    internal static JsValue SuperConstructorOf(Frame f) => f.Context.Func!.GetPrototypeOf() is { } parent ? JsValue.FromObject(parent) : JsValue.Null;

    /// <summary>super(...) on the constructor that <see cref="Op.SuperConstructor"/> left under the arguments; returns the new stack top.</summary>
    internal static int SuperCallOn(Frame f, JsValue[] st, int sp, int argc)
    {
        var args = new JsValue[argc];
        sp -= argc;
        Array.Copy(st, sp, args, 0, argc);
        st[sp - 1] = SuperCall(f, st[sp - 1].Ref as JsObject, args);
        return sp;
    }

    private static JsValue SuperCall(Frame f, JsValue[] args) => SuperCall(f, f.Context.Func!.GetPrototypeOf(), args);

    private static JsValue SuperCall(Frame f, JsObject? sc, JsValue[] args)
    {
        ThisContext tf = f.Context;
        ScriptFunction func = tf.Func!;
        if (sc is null || !sc.IsConstructor)
        {
            throw NotASuperConstructor(f, sc);
        }

        JsValue result = sc.Construct(args, tf.NewTarget!);
        if (!tf.This.IsTdz)
        {
            throw Errors.Reference("Super constructor may only be called once");
        }

        tf.This = result;
        InitializeInstanceElements((JsObject)result.Ref!, func);
        return result;
    }

    private static ScriptFunction MakeClosure(Frame f, FunctionCode code)
    {
        ScriptFunction fn = NewClosure(f.Realm, code.Detached ? f.Func!.Env : f.Env, code);
        if (code.UsesOuterThis)
        {
            fn.OuterThis = f.DetachContext();
        }

        fn.Module = f.Func?.Module ?? f.Owner as ModuleRecord;
        return fn;
    }

    // Everything but `this` and the module, which a frameless function has elsewhere.
    private static ScriptFunction NewClosure(Realm r, Env? env, FunctionCode code)
    {
        if (code.Unobservable && code.LastClosure is { } last && last.TryGetTarget(out ScriptFunction? same)
            && ReferenceEquals(same.Env, env) && ReferenceEquals(same.Realm, r))
        {
            // Billed as a new one, so the bill does not depend on when the collector ran.
            Agent.CurrentOrNull?.Alloc(ScriptFunction.ClosureBytes);
            return same;
        }

        JsObject proto = code.IsGenerator ? (code.IsAsync ? r.AsyncGeneratorFunctionPrototype : r.GeneratorFunctionPrototype) : code.IsAsync ? r.AsyncFunctionPrototype : r.FunctionPrototype;
        bool hasProto = code.IsGenerator || (code.Kind == FunctionKind.Normal && !code.IsAsync);
        // Only a plain function gets the deferred prototype; generators fill the slot at once below.
        var fn = code.Kind == FunctionKind.Arrow ? new ScriptFunction(r, code, env, proto)
            : hasProto && !code.IsGenerator ? new ScriptFunction(r, code, env, proto, code.PlainSlots ??= [JsValue.FromNumber(code.Length), JsValue.FromString(code.Name), default])
            : new ScriptFunction(r, code, env, proto, hasProto);
        if (code.IsGenerator)
        {
            fn.Slots[2] = JsValue.FromObject(new JsObject(code.IsAsync ? r.AsyncGeneratorPrototype : r.GeneratorPrototype));
        }

        if (code.Unobservable)
        {
            if (code.LastClosure is { } held)
            {
                held.SetTarget(fn);
            }
            else
            {
                code.LastClosure = new WeakReference<ScriptFunction>(fn);
            }
        }

        return fn;
    }

    // The text names the expression in the source (V8 prints it); a parameter pattern has none, so V8 names the value instead.
    private static string IterErrorText(JsValue v, string text) =>
        text.Length > 0 && text[0] == '\u0003' ? text[1..] : text == "\u0002" ? Ops.KindText(v) + " is not iterable (cannot read property Symbol(Symbol.iterator))" : text + " is not iterable";

    private static string DestructureError(JsValue v, string? firstKey, string text)
    {
        string what = v.IsNull ? "null" : "undefined";
        if (text == "\u0001" && firstKey is not null)
        {
            return "Cannot read properties of " + what + " (reading '" + firstKey + "')";
        }

        return firstKey is null
            ? "Cannot destructure '" + text + "' as it is " + what + "."
            : "Cannot destructure property '" + firstKey + "' of '" + text + "' as it is " + what + ".";
    }

    private static int EvalFlagsFor(Frame f) => f.Code.Strict ? 1 : 0;

    private static Frame PrepareDirectEval(Agent ag, Frame f, string src, JsValue argument, int flags)
    {
        Builtins.EnsureCanCompile(f.Realm, CompileStringsKind.DirectEval, [], src, src, [argument]);
        var names = new List<string>();
        int links = 0;
        for (Env? e = f.Env; e is not null; e = e.Parent)
        {
            Agent.Link(ref links);
            if (e.Info is not null)
            {
                foreach (string n in e.Info.Names)
                {
                    if (n.StartsWith('#'))
                    {
                        names.Add(n[1..]);
                    }
                }
            }
        }

        var opts = new ParseOptions
        {
            Goal = ParseGoal.Eval,
            Strict = (flags & 1) != 0,
            AllowNewTarget = (flags & 2) != 0 || f.Code.AllowsNewTarget,
            AllowSuperProperty = (flags & 4) != 0 || f.Code.AllowsSuperProperty,
            AllowSuperCall = (flags & 8) != 0 || f.Code.AllowsSuperCall,
            InClassFieldInitializer = (flags & 16) != 0 || f.Code.InFieldInit,
            PrivateNames = names,
            FileName = f.EvalOrigin(),
            LazyBodies = true,
            LazySourceMinLength = ag.TreeThreshold(src.Length),
        };
        ParseResult pr = JsParser.Parse(src, opts);
        if (pr.HasErrors)
        {
            throw Errors.Syntax(pr.Diagnostics[0].Headline);
        }

        FunctionCode code = Compiler.CompileEval(pr.Program, pr.Source, true);
        code.AllowsNewTarget = opts.AllowNewTarget;
        code.AllowsSuperProperty = opts.AllowSuperProperty;
        code.AllowsSuperCall = opts.AllowSuperCall;
        code.InFieldInit = opts.InClassFieldInitializer;
        return new Frame(code, f.Realm)
        {
            Env = f.Env,
            Context = f.DetachContext(),
            Func = f.Func,
            ArgArr = null,
        };
    }
}
