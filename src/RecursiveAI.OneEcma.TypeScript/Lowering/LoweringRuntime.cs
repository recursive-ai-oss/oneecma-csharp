using RecursiveAI.OneEcma;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Lowering;

/// <summary>
/// The two host functions lowered trees call (see <see cref="LoweringHooks.AccessGuardName"/> and <see cref="LoweringHooks.DecorateName"/>). They are part of
/// the lowering contract, so they live beside it: install them in every realm that runs lowered code.
/// </summary>
public static class LoweringRuntime
{
    /// <summary>Defines the access guard and decorator functions lowered trees call, as globals of <paramref name="realm"/>.</summary>
    public static void Install(JsRealm realm)
    {
        Define(realm, LoweringHooks.AccessGuardName, 4, (_, a) => Access(realm, a[0], a[1], a[2], a.Length > 3 ? (AccessMode)(int)a[3].AsNumber : AccessMode.Read));
        Define(realm, LoweringHooks.KeyGuardName, 4, (_, a) =>
        {
            Access(realm, a[0], a[1], a[2], a.Length > 3 ? (AccessMode)(int)a[3].AsNumber : AccessMode.Read);
            return a[1];
        });
        var initializers = new FieldInitializers(realm);
        Define(realm, LoweringHooks.DecoratedFieldName, 3, (_, a) => ApplyFieldInitializers(realm, initializers, a[0], a[1], a[2]));
        Define(realm, LoweringHooks.DecorateName, 3, (_, a) => Decorate(realm, initializers, a[0], a[1], a[2]));
    }

    private static void Define(JsRealm realm, string name, int length, HostFunction f) =>
        realm.DefineData(realm.Global, name, JsValue.FromObject(realm.NewFunction(name, length, f)), JsAttributes.Writable | JsAttributes.Configurable);

    // ---------- access guard ----------

    /// <summary>Returns <paramref name="obj"/> unchanged, or throws a TypeError when <paramref name="key"/> names a private/protected member the caller may not touch.</summary>
    private static JsValue Access(JsRealm realm, JsValue obj, JsValue key, JsValue caller, AccessMode mode = AccessMode.Read)
    {
        if (obj.AsObject is not { } o || !key.IsString)
        {
            return obj;
        }

        if (mode == AccessMode.Delete && o is JsHostObject { Target: IFixedShape shape })
        {
            throw realm.NewException("TypeError", shape.DeleteRefused(key.AsString));
        }

        string name = key.AsString;
        if (mode == AccessMode.Write && o is JsHostObject { Target: IFixedShape fixedShape } && !realm.OwnKeys(o, onlyEnumerable: false).Any(k => k.IsString && k.AsString == name))
        {
            // a new property would be invisible to the host, and assigning over a method would shadow it silently
            throw realm.NewException("TypeError", fixedShape.WriteRefused(name));
        }

        TypeSymbol? callerClass = ClassOf(caller);
        // a class constructor: its static members; otherwise walk the prototype chain, nearest declaring class wins
        if (ClassOf(obj) is { StaticSide: { } stat } own && Find(stat, name) is { } sm)
        {
            Check(realm, sm, own, callerClass, name, mode);
            return obj;
        }

        TypeSymbol? last = null;
        for (var p = o; p is not null; p = realm.GetPrototypeOf(p))
        {
            if (!TryGetConstructor(realm, p, out var ctor) || ClassOf(ctor) is not { } cls || ReferenceEquals(cls, last))
            {
                continue;
            }

            last = cls;
            if (Find(cls, name) is { } m)
            {
                Check(realm, m, cls, callerClass, name, mode);
                return obj;
            }
        }

        return obj;
    }

    // TryGetData declines an object that has not crossed to .NET yet on a recording engine; Get is logged and so can hand it over
    private static bool TryGetConstructor(JsRealm realm, JsObject prototype, out JsValue constructor)
    {
        if (!realm.TryGetData(prototype, "constructor", out constructor))
        {
            constructor = realm.Get(prototype, "constructor");
        }

        return !constructor.IsUndefined;
    }

    private static TypeSymbol? ClassOf(JsValue v) =>
        JsRealm.TryGetHostData(v, out var data) && data is TypeSymbol { Kind: TypeKind.Class } t ? t.Declaration : null;

    private static MemberSymbol? Find(TypeSymbol cls, string name) => cls.OwnMembers.FirstOrDefault(m => m.Name == name && !m.IsPrivateName);

    private static void Check(JsRealm realm, MemberSymbol m, TypeSymbol declaring, TypeSymbol? caller, string name, AccessMode mode)
    {
        // readonly: the checker allows a write only to `this.x` in the declaring constructor, and `this` is never guarded, so any guarded write is out
        if (mode != AccessMode.Read && m.IsReadonly)
        {
            throw realm.NewException("TypeError", $"Cannot {(mode == AccessMode.Delete ? "delete" : "assign to")} '{name}' because it is a read-only property.");
        }

        if (m.Access == AccessLevel.Public)
        {
            return;
        }

        bool ok = caller is not null && (m.Access == AccessLevel.Private
            ? ReferenceEquals(caller, declaring)
            : DerivesFrom(caller, declaring));
        if (!ok)
        {
            string level = m.Access == AccessLevel.Private ? "private" : "protected";
            string where = m.Access == AccessLevel.Private ? $"within class '{declaring.Name}'" : $"within class '{declaring.Name}' and its subclasses";
            throw realm.NewException("TypeError", $"Property '{name}' is {level} and only accessible {where}.");
        }
    }

    private static bool DerivesFrom(TypeSymbol cls, TypeSymbol baseCls)
    {
        for (var t = cls; t is not null;)
        {
            if (ReferenceEquals(t.Declaration, baseCls))
            {
                return true;
            }

            t = t.BaseTypes.Count > 0 && t.BaseTypes[0].Kind == TypeKind.Class ? t.BaseTypes[0].Declaration : null;
        }

        return false;
    }

    // ---------- decorators ----------

    // The field initializers of each decorated class, in a WeakMap that no script can reach. The class holds its entry, so they die
    // with it, and classes whose initializers lead to further classes do not stall the .NET collector, as they would in a
    // ConditionalWeakTable. Its functions are taken when the runtime is installed, so what script does to WeakMap changes nothing.
    private sealed class FieldInitializers
    {
        private readonly JsRealm _realm;
        private readonly JsValue _map;
        private readonly JsValue _get;
        private readonly JsValue _set;

        internal FieldInitializers(JsRealm realm)
        {
            _realm = realm;
            _map = realm.Construct(realm.Get(realm.Global, "WeakMap"));
            _get = realm.Get(_map.AsObject!, "get");
            _set = realm.Get(_map.AsObject!, "set");
        }

        // Under each field name, an array of the functions in the order they run.
        internal List<JsValue>? Find(JsValue cls, string name)
        {
            if (_realm.Call(_get, _map, cls).AsObject is not { } names || _realm.Get(names, name).AsObject is not { } array)
            {
                return null;
            }

            int length = (int)_realm.ToNumber(_realm.Get(array, "length"));
            var functions = new List<JsValue>(length);
            for (int i = 0; i < length; i++)
            {
                // by name: a read by number would make the run unreplayable
                functions.Add(_realm.Get(array, i.ToString(System.Globalization.NumberFormatInfo.InvariantInfo)));
            }

            return functions;
        }

        internal void Add(JsValue cls, string name, List<JsValue> functions)
        {
            if (_realm.Call(_get, _map, cls).AsObject is not { } names)
            {
                names = _realm.NewObject(null);
                _realm.Call(_set, _map, cls, JsValue.FromObject(names));
            }

            var all = Find(cls, name) ?? [];
            all.AddRange(functions);
            _realm.DefineData(names, name, JsValue.FromObject(_realm.NewArray(all)));
        }
    }

    private static JsValue ApplyFieldInitializers(JsRealm realm, FieldInitializers initializers, JsValue self, JsValue nameV, JsValue value)
    {
        if (self.AsObject is not { } o || !nameV.IsString)
        {
            return value;
        }

        string name = nameV.AsString;
        for (var p = realm.GetPrototypeOf(o); p is not null; p = realm.GetPrototypeOf(p))
        {
            if (TryGetConstructor(realm, p, out var ctor) && ctor.AsObject is not null && initializers.Find(ctor, name) is { } fns)
            {
                foreach (var f in fns)
                {
                    value = realm.Call(f, self, value);
                }

                return value;
            }
        }

        return value;
    }

    private static JsValue Decorate(JsRealm realm, FieldInitializers initializers, JsValue cls, JsValue classDecs, JsValue specs)
    {
        var clsObj = cls.AsObject!;
        var metadata = JsValue.FromObject(realm.NewObject(null));
        var after = new List<JsValue>();
        JsValue Ctx(string kind, JsValue name, bool isStatic, bool isPrivate)
        {
            var c = realm.NewObject();
            realm.DefineData(c, "kind", JsValue.FromString(kind));
            realm.DefineData(c, "name", name);
            if (kind != "class")
            {
                realm.DefineData(c, "static", JsValue.FromBoolean(isStatic));
                realm.DefineData(c, "private", JsValue.FromBoolean(isPrivate));
            }

            realm.DefineData(c, "metadata", metadata);
            realm.DefineData(c, "addInitializer", JsValue.FromObject(realm.NewFunction("addInitializer", 1, (_, a) =>
            {
                after.Add(a[0]);
                return default;
            })));
            return JsValue.FromObject(c);
        }

        var objectCtor = realm.Get(realm.Global, "Object").AsObject!;
        JsValue Descriptor(JsObject target, JsValue key) => realm.Call(realm.Get(objectCtor, "getOwnPropertyDescriptor"), JsValue.FromObject(objectCtor), JsValue.FromObject(target), key);
        void Redefine(JsObject target, JsValue key, JsValue desc, string slot, JsValue fn)
        {
            var d = realm.NewObject();
            foreach (string k in new[] { "enumerable", "configurable", "writable", "get", "set", "value" })
            {
                var v = realm.Get(desc.AsObject!, k);
                if (!v.IsUndefined)
                {
                    realm.DefineData(d, k, v);
                }
            }

            realm.DefineData(d, slot, fn);
            realm.Call(realm.Get(objectCtor, "defineProperty"), JsValue.FromObject(objectCtor), JsValue.FromObject(target), key, JsValue.FromObject(d));
        }

        var specArr = specs.AsObject!;
        int n = (int)realm.ToNumber(realm.Get(specArr, "length"));
        for (int i = 0; i < n; i++)
        {
            var spec = realm.Get(specArr, JsValue.FromNumber(i)).AsObject!;
            string kind = realm.Get(spec, JsValue.FromNumber(0)).AsString;
            var key = realm.Get(spec, JsValue.FromNumber(1));
            bool isStatic = JsRealm.ToBoolean(realm.Get(spec, JsValue.FromNumber(2)));
            bool isPrivate = JsRealm.ToBoolean(realm.Get(spec, JsValue.FromNumber(3)));
            var decs = realm.Get(spec, JsValue.FromNumber(4)).AsObject!;
            int dn = (int)realm.ToNumber(realm.Get(decs, "length"));
            var target = isStatic ? clsObj : realm.Get(clsObj, "prototype").AsObject!;
            var ctx = Ctx(kind, key, isStatic, isPrivate);
            if (kind == "field")
            {
                var list = new List<JsValue>();
                for (int j = dn - 1; j >= 0; j--)
                {
                    var r = realm.Call(realm.Get(decs, JsValue.FromNumber(j)), default, default, ctx);
                    if (!isStatic && JsRealm.IsCallable(r))
                    {
                        list.Add(r);
                    }
                }

                if (list.Count > 0 && key.IsString)
                {
                    initializers.Add(cls, key.AsString, list);
                }

                continue;
            }

            var desc = isPrivate ? default : Descriptor(target, key);
            if (desc.IsUndefined)
            {
                for (int j = dn - 1; j >= 0; j--)
                {
                    realm.Call(realm.Get(decs, JsValue.FromNumber(j)), default, default, ctx);
                }

                continue;
            }

            if (kind == "accessor")
            {
                var getter = realm.Get(desc.AsObject!, "get");
                var setter = realm.Get(desc.AsObject!, "set");
                for (int j = dn - 1; j >= 0; j--)
                {
                    var pair = realm.NewObject();
                    realm.DefineData(pair, "get", getter);
                    realm.DefineData(pair, "set", setter);
                    var r = realm.Call(realm.Get(decs, JsValue.FromNumber(j)), default, JsValue.FromObject(pair), ctx);
                    if (r.AsObject is { } ro)
                    {
                        var g = realm.Get(ro, "get");
                        var s = realm.Get(ro, "set");
                        getter = g.IsUndefined ? getter : g;
                        setter = s.IsUndefined ? setter : s;
                    }
                }

                Redefine(target, key, desc, "get", getter);
                Redefine(target, key, Descriptor(target, key), "set", setter);
                continue;
            }

            string slot = kind == "method" ? "value" : kind == "getter" ? "get" : "set";
            var fn = realm.Get(desc.AsObject!, slot);
            for (int j = dn - 1; j >= 0; j--)
            {
                var r = realm.Call(realm.Get(decs, JsValue.FromNumber(j)), default, fn, ctx);
                if (JsRealm.IsCallable(r))
                {
                    fn = r;
                }
            }

            Redefine(target, key, desc, slot, fn);
        }

        var result = cls;
        var cdecs = classDecs.AsObject!;
        int cn = (int)realm.ToNumber(realm.Get(cdecs, "length"));
        var cctx = Ctx("class", realm.Get(clsObj, "name"), false, false);
        for (int j = cn - 1; j >= 0; j--)
        {
            var r = realm.Call(realm.Get(cdecs, JsValue.FromNumber(j)), default, result, cctx);
            if (JsRealm.IsCallable(r))
            {
                result = r;
            }
        }

        foreach (var f in after)
        {
            realm.Call(f, result);
        }

        return result;
    }
}
