using System.Numerics;
using System.Text;

namespace RecursiveAI.OneEcma;

/// <summary>Built-in objects needed by the core and by the conformance harness. Each family has a Setup method called from <see cref="FillArea"/>.</summary>
internal static partial class Builtins
{
    /// <summary><c>Function.prototype.apply</c> (ECMA-262 20.2.3.1), a field so the interpreter can recognise it (see <see cref="Op.ArgsForApply"/>).</summary>
    internal static readonly NativeFn FunctionApply = static (t, a, nt) =>
    {
        if (t.Ref is not JsObject f || !f.IsCallable)
        {
            throw Errors.Type("Function.prototype.apply was called on " + Ops.DisplayValue(t) + ", which is " + t.TypeOf + " and not a function");
        }

        JsValue arr = A(a, 1);
        return f.Call(A(a, 0), arr.IsNullish ? default : arr.IsLazyArguments ? Vm.LazyArgumentList(Agent.Current.Frame!) : Ops.ListFromArrayLike(arr));
    };

    /// <summary>
    /// Creates one area of the realm's built-ins (see <see cref="Area"/>). The steps inside an area keep the order the whole realm used to be
    /// built in, so the key order of every object is the same however the areas are reached. A step that adds to an object another area
    /// owns runs with the owner (hasOwn and groupBy with Object, isError with Error, try with Promise, the RegExp-based string methods with String).
    /// </summary>
    internal static void FillArea(Realm r, Area area)
    {
        switch (area)
        {
            case Area.Basics:
                JsObject g = r.Global;
                Realm.Value(g, "globalThis", JsValue.FromObject(g));
                Realm.Value(g, "undefined", default, PropFlags.None);
                Realm.Value(g, "NaN", JsValue.FromNumber(double.NaN), PropFlags.None);
                Realm.Value(g, "Infinity", JsValue.FromNumber(double.PositiveInfinity), PropFlags.None);
                break;
            case Area.Object:
                SetupObject(r);
                SetupObjectExtras(r);
                break;
            case Area.Function:
                SetupFunction(r);
                break;
            case Area.Errors:
                SetupErrors(r);
                SetupErrorExtras(r);
                break;
            case Area.Symbol:
                SetupSymbol(r);
                break;
            case Area.Iterators:
                SetupIterators(r);
                SetupIteratorDisposal(r);
                break;
            case Area.Array:
                SetupArray(r);
                break;
            case Area.String:
                SetupString(r);
                RegExpBuiltins.SetupStringMethods(r);
                IntlJs.SetupStringLocaleMethods(r);
                break;
            case Area.Number:
                SetupNumber(r);
                IntlJs.SetupNumberLocaleMethods(r);
                break;
            case Area.Boolean:
                SetupBoolean(r);
                break;
            case Area.BigInt:
                SetupBigInt(r);
                IntlJs.SetupBigIntLocaleMethods(r);
                break;
            case Area.Uri:
                SetupUriFunctions(r);
                break;
            case Area.Promise:
                SetupPromise(r);
                SetupPromiseExtras(r);
                break;
            case Area.Generators:
                SetupGenerators(r);
                break;
            case Area.Globals:
                SetupGlobals(r);
                break;
            case Area.MathJson:
                SetupMathJson(r);
                break;
            case Area.Collections:
                SetupCollections(r);
                break;
            case Area.Weak:
                SetupWeak(r);
                break;
            case Area.Disposal:
                SetupDisposal(r);
                break;
            case Area.Reflect:
                SetupReflect(r);
                break;
            case Area.Date:
                SetupDate(r);
                IntlJs.SetupDateLocaleMethods(r);
                Temporal.SetupDateExtras(r);
                break;
            case Area.Temporal:
                Temporal.Setup(r);
                break;
            case Area.Proxy:
                SetupProxy(r);
                break;
            case Area.BinaryData:
                BinaryData.Setup(r);
                break;
            case Area.Host:
                SetupHost(r);
                break;
            case Area.RegExp:
                RegExpBuiltins.Setup(r);
                break;
            case Area.Intl:
                IntlJs.Setup(r);
                break;
        }
    }

    private static JsValue A(ReadOnlySpan<JsValue> a, int i) => i < a.Length ? a[i] : default;

    // ---- property descriptors ----------------------------------------------------------------------------

    internal static PropertyDescriptor ToPropertyDescriptor(JsValue v)
    {
        if (v.Ref is not JsObject o)
        {
            throw Errors.Type("Property description must be an object: " + Ops.DisplayValue(v));
        }

        var d = new PropertyDescriptor();
        if (o.HasProperty("enumerable"))
        {
            d.HasEnumerable = true;
            d.Enumerable = Ops.ToBoolean(o.Get("enumerable"));
        }

        if (o.HasProperty("configurable"))
        {
            d.HasConfigurable = true;
            d.Configurable = Ops.ToBoolean(o.Get("configurable"));
        }

        if (o.HasProperty("value"))
        {
            d.HasValue = true;
            d.Value = o.Get("value");
        }

        if (o.HasProperty("writable"))
        {
            d.HasWritable = true;
            d.Writable = Ops.ToBoolean(o.Get("writable"));
        }

        if (o.HasProperty("get"))
        {
            JsValue gv = o.Get("get");
            if (!gv.IsUndefined && !Ops.IsCallable(gv))
            {
                throw Errors.Type("Getter must be a function: " + Ops.DisplayValue(gv));
            }

            d.HasGet = true;
            d.Get = gv;
        }

        if (o.HasProperty("set"))
        {
            JsValue sv = o.Get("set");
            if (!sv.IsUndefined && !Ops.IsCallable(sv))
            {
                throw Errors.Type("Setter must be a function: " + Ops.DisplayValue(sv));
            }

            d.HasSet = true;
            d.Set = sv;
        }

        if ((d.HasGet || d.HasSet) && (d.HasValue || d.HasWritable))
        {
            throw Errors.Type("Invalid property descriptor. Cannot both specify accessors and a value or writable attribute");
        }

        return d;
    }

    internal static JsValue FromPropertyDescriptor(Realm r, in PropertyDescriptor d)
    {
        var o = r.NewObject();
        if (d.HasValue)
        {
            o.CreateDataProperty("value", d.Value);
        }

        if (d.HasWritable)
        {
            o.CreateDataProperty("writable", Ops.Bool(d.Writable));
        }

        if (d.HasGet)
        {
            o.CreateDataProperty("get", d.Get);
        }

        if (d.HasSet)
        {
            o.CreateDataProperty("set", d.Set);
        }

        if (d.HasEnumerable)
        {
            o.CreateDataProperty("enumerable", Ops.Bool(d.Enumerable));
        }

        if (d.HasConfigurable)
        {
            o.CreateDataProperty("configurable", Ops.Bool(d.Configurable));
        }

        return JsValue.FromObject(o);
    }

    // ---- Object ----------------------------------------------------------------------------------------------

    private static void SetupObject(Realm r)
    {
        JsObject proto = r.ObjectPrototype;
        NativeFunction ctor = r.Ctor("Object", 1, (t, a, nt) =>
        {
            if (nt is not null && !ReferenceEquals(nt, r.Intrinsics["%Object%"]))
            {
                return JsValue.FromObject(Ops.OrdinaryCreateFromConstructor(nt, static x => x.ObjectPrototype));
            }

            JsValue v = A(a, 0);
            return v.IsNullish ? JsValue.FromObject(r.NewObject()) : JsValue.FromObject(Ops.ToObject(v));
        }, proto);

        r.Method(ctor, "getPrototypeOf", 1, (t, a, nt) => { JsObject? p = Ops.ToObject(A(a, 0)).GetPrototypeOf(); return p is null ? JsValue.Null : JsValue.FromObject(p); }, KnownBuiltin.GetPrototypeOf);
        r.Method(ctor, "setPrototypeOf", 2, (t, a, nt) =>
        {
            JsValue o = Ops.RequireObjectCoercible(A(a, 0));
            JsValue p = A(a, 1);
            if (!p.IsObject && !p.IsNull)
            {
                throw Errors.Type("Object prototype may only be an Object or null: " + Ops.DisplayValue(p));
            }

            if (o.Ref is JsObject oo && !oo.SetPrototypeOf(p.AsObject))
            {
                throw oo is ProxyObject ? ProxyObject.Falsish("setPrototypeOf", "undefined") : Errors.Type(oo.IsExtensibleOp() ? "Cyclic __proto__ value" : "#<Object> is not extensible");
            }

            return o;
        });
        r.Method(ctor, "create", 2, (t, a, nt) =>
        {
            JsValue p = A(a, 0);
            if (!p.IsObject && !p.IsNull)
            {
                throw Errors.Type("Object prototype may only be an Object or null: " + Ops.DisplayValue(p));
            }

            var o = new JsObject(p.AsObject);
            if (!A(a, 1).IsUndefined)
            {
                DefineProperties(o, A(a, 1));
            }

            return JsValue.FromObject(o);
        });
        r.Method(ctor, "defineProperty", 3, (t, a, nt) =>
        {
            if (A(a, 0).Ref is not JsObject o)
            {
                throw Errors.Type("Object.defineProperty called on non-object");
            }

            PropertyKey k = Ops.ToPropertyKey(A(a, 1));
            o.DefinePropertyOrThrow(k, ToPropertyDescriptor(A(a, 2)));
            return A(a, 0);
        });
        r.Method(ctor, "defineProperties", 2, (t, a, nt) =>
        {
            if (A(a, 0).Ref is not JsObject o)
            {
                throw Errors.Type("Object.defineProperties called on non-object");
            }

            DefineProperties(o, A(a, 1));
            return A(a, 0);
        });
        r.Method(ctor, "getOwnPropertyDescriptor", 2, (t, a, nt) =>
        {
            JsObject o = Ops.ToObject(A(a, 0));
            return o.GetOwnProperty(Ops.ToPropertyKey(A(a, 1)), out PropertyDescriptor d) ? FromPropertyDescriptor(r, d) : default;
        });
        r.Method(ctor, "getOwnPropertyDescriptors", 1, (t, a, nt) =>
        {
            JsObject o = Ops.ToObject(A(a, 0));
            var res = r.NewObject();
            var keys = new List<PropertyKey>();
            o.OwnKeys(keys);
            foreach (PropertyKey k in keys)
            {
                if (o.GetOwnProperty(k, out PropertyDescriptor d))
                {
                    res.CreateDataProperty(k, FromPropertyDescriptor(r, d));
                }
            }

            return JsValue.FromObject(res);
        });
        r.Method(ctor, "getOwnPropertyNames", 1, (t, a, nt) => KeysArray(r, Ops.ToObject(A(a, 0)), false, true, 0));
        r.Method(ctor, "getOwnPropertySymbols", 1, (t, a, nt) => KeysArray(r, Ops.ToObject(A(a, 0)), true, false, 0));
        r.Method(ctor, "keys", 1, (t, a, nt) => KeysArray(r, Ops.ToObject(A(a, 0)), false, true, 1, true), KnownBuiltin.Keys);
        r.Method(ctor, "values", 1, (t, a, nt) => KeysArray(r, Ops.ToObject(A(a, 0)), false, true, 2, true));
        r.Method(ctor, "entries", 1, (t, a, nt) => KeysArray(r, Ops.ToObject(A(a, 0)), false, true, 3, true));
        r.Method(ctor, "assign", 2, (t, a, nt) =>
        {
            JsObject to = Ops.ToObject(A(a, 0));
            for (int i = 1; i < a.Length; i++)
            {
                if (a[i].IsNullish)
                {
                    continue;
                }

                JsObject from = Ops.ToObject(a[i]);
                if (from.PlainKeys is { } plain)
                {
                    AssignPlain(to, from, plain);
                    continue;
                }

                AssignKeys(to, from);
            }

            return JsValue.FromObject(to);
        });
        r.Method(ctor, "is", 2, (t, a, nt) => Ops.Bool(Ops.SameValue(A(a, 0), A(a, 1))), KnownBuiltin.ObjectIs);
        r.Method(ctor, "preventExtensions", 1, (t, a, nt) =>
        {
            if (A(a, 0).Ref is JsObject o && !o.PreventExtensions())
            {
                throw o is ProxyObject ? ProxyObject.Falsish("preventExtensions", null) : Errors.Type("Cannot prevent extensions");
            }

            return A(a, 0);
        });
        r.Method(ctor, "isExtensible", 1, (t, a, nt) => Ops.Bool(A(a, 0).Ref is JsObject o && o.IsExtensibleOp()), KnownBuiltin.IsExtensible);
        r.Method(ctor, "freeze", 1, (t, a, nt) => SetIntegrity(A(a, 0), true));
        r.Method(ctor, "seal", 1, (t, a, nt) => SetIntegrity(A(a, 0), false));
        r.Method(ctor, "isFrozen", 1, (t, a, nt) => Ops.Bool(TestIntegrity(A(a, 0), true)));
        r.Method(ctor, "isSealed", 1, (t, a, nt) => Ops.Bool(TestIntegrity(A(a, 0), false)));
        r.Method(ctor, "fromEntries", 1, (t, a, nt) =>
        {
            Ops.RequireObjectCoercible(A(a, 0));
            var o = r.NewObject();
            IteratorRecord rec = Ops.GetIterator(A(a, 0));
            while (Ops.IteratorStepValue(rec, out JsValue e))
            {
                JsException? abrupt = null;
                try
                {
                    if (e.Ref is not JsObject eo)
                    {
                        throw Errors.Type("Iterator value " + Ops.DisplayValue(e) + " is not an entry object");
                    }

                    // 20.1.2.7.1 AddEntriesFromIterable step: both items are read before the key is converted.
                    JsValue ek = eo.Get("0");
                    JsValue ev = eo.Get("1");
                    o.CreateDataPropertyOrThrow(Ops.ToPropertyKey(ek), ev);
                }
                catch (Exception failure) when (Unwind.Note(failure, ref abrupt))
                {
                    throw; // the filter declines: never reached
                }
                finally
                {
                    if (abrupt is not null)
                    {
                        Ops.IteratorCloseSilently(rec);
                    }
                }
            }

            return JsValue.FromObject(o);
        });

        r.Method(proto, "hasOwnProperty", 1, (t, a, nt) =>
        {
            PropertyKey k = Ops.ToPropertyKey(A(a, 0));
            return Ops.Bool(Ops.ToObject(t).HasOwnProperty(k));
        }, KnownBuiltin.HasOwnProperty);
        r.Method(proto, "isPrototypeOf", 1, (t, a, nt) =>
        {
            if (A(a, 0).Ref is not JsObject v)
            {
                return JsValue.False;
            }

            JsObject o = Ops.ToObject(t);
            int links = 0;
            for (JsObject? p = v.GetPrototypeOf(); p is not null; p = p.GetPrototypeOf())
            {
                Agent.Link(ref links);
                if (ReferenceEquals(p, o))
                {
                    return JsValue.True;
                }
            }

            return JsValue.False;
        });
        r.Method(proto, "propertyIsEnumerable", 1, (t, a, nt) =>
        {
            PropertyKey k = Ops.ToPropertyKey(A(a, 0));
            return Ops.Bool(Ops.ToObject(t).PeekOwnProperty(k, out PropertyDescriptor d) && d.Enumerable);
        });
        r.Method(proto, "valueOf", 0, (t, a, nt) => JsValue.FromObject(Ops.ToObject(t)));
        r.Method(proto, "toLocaleString", 0, (t, a, nt) => Ops.Invoke(t, "toString", default));
        r.Method(proto, "toString", 0, (t, a, nt) => Ops.Str(ObjectToString(t)));
        r.Getter(proto, "__proto__", "__proto__", (t, a, nt) => { JsObject? p = Ops.ToObject(t).GetPrototypeOf(); return p is null ? JsValue.Null : JsValue.FromObject(p); }, (t, a, nt) =>
        {
            Ops.RequireObjectCoercible(t);
            JsValue p = A(a, 0);
            if ((p.IsObject || p.IsNull) && t.Ref is JsObject o && !o.SetPrototypeOf(p.AsObject))
            {
                throw Errors.Type("Cyclic __proto__ value");
            }

            return default;
        });
        r.Method(proto, "__defineGetter__", 2, (t, a, nt) =>
        {
            JsObject o = Ops.ToObject(t);
            if (!Ops.IsCallable(A(a, 1)))
            {
                throw Errors.Type("Object.prototype.__defineGetter__: Expecting function");
            }

            o.DefinePropertyOrThrow(Ops.ToPropertyKey(A(a, 0)), new PropertyDescriptor { Get = A(a, 1), HasGet = true, Enumerable = true, HasEnumerable = true, Configurable = true, HasConfigurable = true });
            return default;
        });
        r.Method(proto, "__defineSetter__", 2, (t, a, nt) =>
        {
            JsObject o = Ops.ToObject(t);
            if (!Ops.IsCallable(A(a, 1)))
            {
                throw Errors.Type("Object.prototype.__defineSetter__: Expecting function");
            }

            o.DefinePropertyOrThrow(Ops.ToPropertyKey(A(a, 0)), new PropertyDescriptor { Set = A(a, 1), HasSet = true, Enumerable = true, HasEnumerable = true, Configurable = true, HasConfigurable = true });
            return default;
        });
        r.Method(proto, "__lookupGetter__", 1, (t, a, nt) => LookupAccessor(t, A(a, 0), true));
        r.Method(proto, "__lookupSetter__", 1, (t, a, nt) => LookupAccessor(t, A(a, 0), false));
    }

    private static JsValue LookupAccessor(JsValue t, JsValue key, bool getter)
    {
        JsObject o = Ops.ToObject(t);
        PropertyKey k = Ops.ToPropertyKey(key);
        int links = 0;
        for (JsObject? p = o; p is not null; p = p.GetPrototypeOf())
        {
            Agent.Link(ref links);
            if (p.PeekOwnProperty(k, out PropertyDescriptor d))
            {
                // A look that makes nothing does not have an accessor's functions. Only then is the property read again: a second read of
                // a proxy would call its trap again.
                if (d.IsAccessor && p.IsUnmadeAccessor(k))
                {
                    p.GetOwnProperty(k, out d);
                }

                return d.IsAccessor ? (getter ? d.Get : d.Set) : default;
            }
        }

        return default;
    }

    internal static string ObjectToString(JsValue t)
    {
        if (t.IsUndefined)
        {
            return "[object Undefined]";
        }

        if (t.IsNull)
        {
            return "[object Null]";
        }

        JsObject o = Ops.ToObject(t);
        if (o.ProxyTarget(out _, out bool revoked) && revoked)
        {
            throw Errors.Type("Cannot perform 'Object.prototype.toString' on a proxy that has been revoked");
        }

        string tag = Ops.IsArray(JsValue.FromObject(o)) ? "Array" : o switch
        {
            JsArguments => "Arguments",
            JsFunction => "Function",
            JsError => "Error",
            JsPrimitiveObject p when p.ClassName is "Boolean" or "Number" => p.ClassName,
            JsStringObject => "String",
            _ => o.ClassName is "Date" or "RegExp" ? o.ClassName : o.IsCallable ? "Function" : "Object",
        };
        JsValue tt = o.Get(new PropertyKey(WellKnown.ToStringTag));
        if (tt.IsString)
        {
            tag = tt.AsString;
        }

        // Billed whether or not the text is one of the kept ones, so what a script may run does not depend on it.
        Agent.AllocCopy(tag.Length + 9);
        return TagText(tag);
    }

    // Libraries ask for these on hot paths to tell kinds of values apart, so the texts of the built-in tags are not built again.
    private static string TagText(string tag) => tag switch
    {
        "Object" => "[object Object]",
        "Array" => "[object Array]",
        "Function" => "[object Function]",
        "String" => "[object String]",
        "Number" => "[object Number]",
        "Boolean" => "[object Boolean]",
        "Date" => "[object Date]",
        "RegExp" => "[object RegExp]",
        "Error" => "[object Error]",
        "Arguments" => "[object Arguments]",
        "Map" => "[object Map]",
        "Set" => "[object Set]",
        "WeakMap" => "[object WeakMap]",
        "WeakSet" => "[object WeakSet]",
        "Promise" => "[object Promise]",
        "Symbol" => "[object Symbol]",
        "BigInt" => "[object BigInt]",
        _ => "[object " + tag + "]",
    };

    private static void DefineProperties(JsObject o, JsValue props)
    {
        JsObject p = Ops.ToObject(props);
        var keys = new List<PropertyKey>();
        p.OwnKeys(keys);
        var descs = new List<(PropertyKey, PropertyDescriptor)>();
        foreach (PropertyKey k in keys)
        {
            if (p.GetOwnProperty(k, out PropertyDescriptor pd) && pd.Enumerable)
            {
                descs.Add((k, ToPropertyDescriptor(p.Get(k))));
            }
        }

        foreach ((PropertyKey k, PropertyDescriptor d) in descs)
        {
            o.DefinePropertyOrThrow(k, d);
        }
    }

    /// <summary>EnumerableOwnProperties (7.3.23) and own key listing. kind: 0 names/symbols, 1 keys, 2 values, 3 entries.</summary>
    private static JsValue KeysArray(Realm r, JsObject o, bool symbols, bool strings, int kind, bool enumerableOnly = false)
    {
        if (strings && o.PlainKeys is { } plain)
        {
            return PlainKeysArray(r, o, plain, kind);
        }

        var keys = new List<PropertyKey>();
        if (enumerableOnly)
        {
            GlobalContents.CollectEnumerationKeys(o, keys);
        }
        else
        {
            o.OwnKeys(keys);
        }

        var res = new JsArray(r.ArrayPrototype);
        foreach (PropertyKey k in keys)
        {
            if (k.IsSymbol ? !symbols : !strings)
            {
                continue;
            }

            if (enumerableOnly && !(o.PeekOwnProperty(k, out PropertyDescriptor d) && d.Enumerable))
            {
                continue;
            }

            switch (kind)
            {
                case 2:
                    res.Push(o.Get(k));
                    break;
                case 3:
                    res.Push(JsValue.FromObject(Ops.CreateArray([k.ToValue(), o.Get(k)])));
                    break;
                default:
                    res.Push(k.ToValue());
                    break;
            }
        }

        return JsValue.FromObject(res);
    }

    /// <summary><c>Object.keys</c>, <c>values</c> and <c>entries</c> of a plain object: nothing can run or change while the list is made.</summary>
    private static JsValue PlainKeysArray(Realm r, JsObject o, string[] keys, int kind)
    {
        // A list of names is the same for every object of the shape until its holder writes to it, which copies it.
        if (kind <= 1 && o.Shape.SharedKeyValues(keys) is { } names)
        {
            return JsValue.FromObject(JsArray.FromConstants(r.ArrayPrototype, names));
        }

        var res = new JsArray(r.ArrayPrototype, keys.Length);
        for (int i = 0; i < keys.Length; i++)
        {
            JsValue item = kind switch
            {
                2 => o.Slots[i],
                3 => JsValue.FromObject(Ops.CreateArray([JsValue.FromString(keys[i]), o.Slots[i]])),
                _ => JsValue.FromString(keys[i]),
            };
            JsValue.Copy(ref res.Writable[i], item);
        }

        res.Count = keys.Length;
        res.Length = (uint)keys.Length;
        return JsValue.FromObject(res);
    }

    /// <summary>
    /// <c>Object.assign</c> (ECMA-262 20.1.2.1) from a plain source. The key list is the source's at the start; a setter on the target may
    /// change the source, after which each remaining key is asked for again.
    /// </summary>
    private static void AssignPlain(JsObject to, JsObject from, string[] keys)
    {
        Shape shape = from.Shape;
        // An empty {} about to take more properties than its first slot array holds gets its slots once, not by doubling.
        if (keys.Length > 4 && to.Slots.Length == 0 && to.Shape.Proto is ObjectPrototypeObject && to.GetType() == typeof(JsObject))
        {
            to.Slots = new JsValue[keys.Length];
        }

        for (int i = 0; i < keys.Length; i++)
        {
            var key = new PropertyKey(keys[i]);
            JsValue value;
            if (ReferenceEquals(from.Shape, shape))
            {
                value = from.Slots[i];
            }
            else if (from.PeekOwnProperty(key, out PropertyDescriptor d) && d.Enumerable)
            {
                value = from.Get(key);
            }
            else
            {
                continue;
            }

            if (!Vm.TrySetOrdinary(to, key, value))
            {
                to.SetOrThrow(key, value);
            }
        }
    }

    // 20.1.2.1 step 3.a.iii for any other source. An ordinary object with nothing left to make keeps each own data property in
    // its shape and slots, so one lookup says whether it is there, whether it is enumerable and what [[Get]] returns.
    private static void AssignKeys(JsObject to, JsObject from)
    {
        List<PropertyKey> keys = KeyLists.Rent();
        from.OwnKeys(keys);
        bool ordinary = from.GetType() == typeof(JsObject) && !from.Lazy && !from.OverridesGet;
        foreach (PropertyKey k in keys)
        {
            JsValue value;
            int slot = -1;
            PropFlags flags = 0;
            if (ordinary)
            {
                slot = from.Shape.Lookup(k, out flags);
            }

            if (slot >= 0 && (flags & PropFlags.Accessor) == 0)
            {
                if ((flags & PropFlags.Enumerable) == 0)
                {
                    continue;
                }

                value = from.Slots[slot];
            }
            else if (from.PeekOwnProperty(k, out PropertyDescriptor d) && d.Enumerable)
            {
                value = from.Get(k);
            }
            else
            {
                continue;
            }

            if (!Vm.TrySetOrdinary(to, k, value))
            {
                to.SetOrThrow(k, value);
            }
        }

        KeyLists.Return(keys);
    }

    private static JsValue SetIntegrity(JsValue v, bool frozen)
    {
        if (v.Ref is not JsObject o)
        {
            return v;
        }

        if (!o.PreventExtensions())
        {
            throw o is ProxyObject ? ProxyObject.Falsish("preventExtensions", null) : Errors.Type("Cannot prevent extensions");
        }

        var keys = new List<PropertyKey>();
        o.OwnKeys(keys);
        foreach (PropertyKey k in keys)
        {
            PropertyDescriptor nd = new() { HasConfigurable = true, Configurable = false };
            if (frozen && o.PeekOwnProperty(k, out PropertyDescriptor cur) && !cur.IsAccessor)
            {
                nd.HasWritable = true;
                nd.Writable = false;
            }
            else if (frozen && !o.HasOwnProperty(k))
            {
                continue;
            }

            o.DefinePropertyOrThrow(k, nd);
        }

        return v;
    }

    private static bool TestIntegrity(JsValue v, bool frozen)
    {
        if (v.Ref is not JsObject o)
        {
            return true;
        }

        if (o.IsExtensibleOp())
        {
            return false;
        }

        var keys = new List<PropertyKey>();
        o.OwnKeys(keys);
        foreach (PropertyKey k in keys)
        {
            if (o.PeekOwnProperty(k, out PropertyDescriptor d) && (d.Configurable || (frozen && d.IsData && d.Writable)))
            {
                return false;
            }
        }

        return true;
    }

    // ---- Function ------------------------------------------------------------------------------------------------

    private static void SetupFunction(Realm r)
    {
        JsObject proto = r.FunctionPrototype;
        NativeFunction ctor = r.Ctor("Function", 1, (t, a, nt) => DynamicFunction(r, a, nt, "function"), proto);
        r.Method(proto, "call", 1, (t, a, nt) =>
        {
            if (t.Ref is not JsObject f || !f.IsCallable)
            {
                throw Errors.Type("Function.prototype.call called on non-function");
            }

            return f.Call(A(a, 0), a.Length > 1 ? a[1..] : default);
        }, KnownBuiltin.FunctionCall);
        r.Method(proto, "apply", 2, FunctionApply);
        r.Method(proto, "bind", 1, (t, a, nt) =>
        {
            if (t.Ref is not JsObject target || !target.IsCallable)
            {
                throw Errors.Type("Bind must be called on a function");
            }

            var bound = new BoundFunction(r, target, A(a, 0), a.Length > 1 ? a[1..].ToArray() : [], target.GetPrototypeOf());
            double len = 0;
            if (target.HasOwnProperty("length"))
            {
                JsValue lv = target.Get("length");
                if (lv.IsNumber)
                {
                    len = double.IsPositiveInfinity(lv.Num) ? double.PositiveInfinity : double.IsNegativeInfinity(lv.Num) ? 0 : Math.Max(0, Math.Truncate(lv.Num) - Math.Max(0, a.Length - 1));
                    if (double.IsNaN(lv.Num))
                    {
                        len = 0;
                    }
                }
            }

            bound.DefineDirect("length", JsValue.FromNumber(len), PropFlags.Configurable);
            JsValue nv = target.Get("name");
            // Joined as a rope: a name per link of a chain of bound functions, each written out, would take memory quadratic in its length.
            bound.DefineDirect("name", Ops.Concat(Ops.Str("bound "), nv.IsString ? nv : Ops.Str(string.Empty)), PropFlags.Configurable);
            return JsValue.FromObject(bound);
        });
        r.Method(proto, "toString", 0, (t, a, nt) =>
        {
            if (t.Ref is JsObject o && o.IsCallable)
            {
                return Ops.Copied(Ops.FunctionText(o));
            }

            throw Errors.Type("Function.prototype.toString requires that 'this' be a Function");
        });
        r.Method(proto, WellKnown.HasInstance, "[Symbol.hasInstance]", 1, (t, a, nt) => Ops.Bool(Ops.OrdinaryHasInstance(t, A(a, 0))), PropFlags.None);
        r.ThrowTypeError = new NativeFunction(r, string.Empty, 0, (t, a, nt) => throw Errors.Type("'caller', 'callee', and 'arguments' properties may not be accessed on strict mode functions or the arguments objects for calls to them"));
        ((NativeFunction)r.ThrowTypeError).IsThrowTypeError = true;
        r.ThrowTypeError.DefineDirect("length", JsValue.FromNumber(0), PropFlags.None);
        r.ThrowTypeError.DefineDirect("name", Ops.Str(string.Empty), PropFlags.None);
        r.ThrowTypeError.PreventExtensions();
        proto.DefineAccessorDirect("caller", r.ThrowTypeError, r.ThrowTypeError, PropFlags.Configurable);
        proto.DefineAccessorDirect("arguments", r.ThrowTypeError, r.ThrowTypeError, PropFlags.Configurable);
        _ = ctor;
    }

    // CreateDynamicFunction (20.2.1.1.1): an object is first offered to HostGetCodeForEval, and only an object the host does not
    // claim is converted with ToString. A claimed object's own toString is never run.
    private static string DynamicSourceString(Realm r, JsValue argument) => CodeForEval(r, argument) ?? Ops.ToStr(argument);

    /// <summary>CreateDynamicFunction (20.2.1.1.1) for Function, GeneratorFunction, AsyncFunction and AsyncGeneratorFunction.</summary>
    internal static JsValue DynamicFunction(Realm r, ReadOnlySpan<JsValue> a, JsObject? newTarget, string kind)
    {
        var ps = new StringBuilder();
        var parameterStrings = new List<string>();
        for (int i = 0; i < a.Length - 1; i++)
        {
            if (i > 0)
            {
                ps.Append(',');
            }

            string one = DynamicSourceString(r, a[i]);
            parameterStrings.Add(one);
            ps.Append(one);
        }

        string body = a.Length > 0 ? DynamicSourceString(r, a[^1]) : string.Empty;
        string prefix = kind switch { "generator" => "function*", "async" => "async function", "asyncGenerator" => "async function*", _ => "function" };
        string src = prefix + " anonymous(" + ps + "\n) {\n" + body + "\n}";
        // 20.2.1.1.1 step: HostEnsureCanCompileStrings, after the arguments became strings and before anything is parsed.
        // The host gets the arguments themselves as well.
        EnsureCanCompile(r, kind switch { "generator" => CompileStringsKind.GeneratorFunction, "async" => CompileStringsKind.AsyncFunction, "asyncGenerator" => CompileStringsKind.AsyncGeneratorFunction, _ => CompileStringsKind.Function }, parameterStrings, body, src, a.ToArray());
        // 20.2.1.1.1: the parameters and the body must each be valid on their own, and the assembled text must be exactly one
        // function made of the two (no "}) , (function(){" tricks). The body is the longest part by far and is read once: in a
        // function that starts and ends where the pieces were joined it is the same text in the same context, and the parameters
        // can only add to what is wrong with it. It is parsed alone only to word the error.
        CheckAlone("(" + prefix + " (" + ps + "\n) {\n})");
        Syntax.ParseResult pr = Syntax.JsParser.Parse("(" + src + ")", new Syntax.ParseOptions { FileName = r.Agent.EvalOrigin() ?? "<anonymous>", LazyBodies = true, LazySourceMinLength = r.Agent.TreeThreshold(src.Length) });
        int braceAt = 1 + prefix.Length + " anonymous(".Length + ps.Length + "\n) ".Length;
        if (pr.HasErrors
            || pr.Program.Body.Count != 1
            || pr.Program.Body[0] is not Syntax.ExpressionStatement { Expression: Syntax.FunctionNode fn }
            || fn.Start != 1
            || fn.Body.Start != braceAt
            || fn.Body.End != 1 + src.Length)
        {
            CheckAlone("(" + prefix + " () {\n" + body + "\n})");
            throw Errors.Syntax(pr.HasErrors ? pr.Diagnostics[0].Headline : "Unexpected token '}'");
        }

        FunctionCode code = Compiler.CompileScript(pr.Program, pr.Source, dynamicFunction: true);
        var frame = new Frame(code, r) { Env = null, This = JsValue.FromObject(r.GlobalThis), Func = null };
        JsValue fv = Vm.RunEntry(r.Agent, frame);
        if (fv.Ref is ScriptFunction sf)
        {
            // The text of a dynamic function is the CreateDynamicFunction source, without the wrapping parentheses.
            sf.Code.StackName = "eval";
            sf.Code.SrcStart = 1;
            sf.Code.SrcEnd = 1 + src.Length;
            if (newTarget is not null && !ReferenceEquals(newTarget, r.Intrinsics.GetValueOrDefault("%" + (kind == "function" ? "Function" : kind) + "%")))
            {
                JsObject proto = Ops.GetPrototypeFromConstructor(newTarget, rr => kind switch
                {
                    "generator" => rr.GeneratorFunctionPrototype,
                    "async" => rr.AsyncFunctionPrototype,
                    "asyncGenerator" => rr.AsyncGeneratorFunctionPrototype,
                    _ => rr.FunctionPrototype,
                });
                sf.SetPrototypeOf(proto);
            }
        }

        return fv;
    }

    private static void CheckAlone(string text)
    {
        Syntax.ParseResult parsed = Syntax.JsParser.Parse(text, new Syntax.ParseOptions { FileName = "<anonymous>" });
        if (parsed.HasErrors)
        {
            throw Errors.Syntax(parsed.Diagnostics[0].Headline);
        }
    }

    // ---- Error ------------------------------------------------------------------------------------------------------

    private static void SetupErrors(Realm r)
    {
        JsObject proto = r.NewObject();
        r.ErrorPrototype = proto;
        r.ErrorPrototypes["Error"] = proto;
        NativeFunction errorCtor = MakeErrorCtor(r, "Error", proto, null);
        Realm.Value(proto, "name", Ops.Str("Error"));
        Realm.Value(proto, "message", Ops.Str(string.Empty));
        r.Method(proto, "toString", 0, (t, a, nt) =>
        {
            if (t.Ref is not JsObject o)
            {
                throw Errors.Type("Error.prototype.toString requires that 'this' be an Object");
            }

            JsValue nv = o.Get("name");
            string name = nv.IsUndefined ? "Error" : Ops.ToStr(nv);
            JsValue mv = o.Get("message");
            string msg = mv.IsUndefined ? string.Empty : Ops.ToStr(mv);
            return name.Length == 0 ? Ops.Str(msg) : msg.Length == 0 ? Ops.Str(name) : Ops.Copied(name + ": " + msg);
        });
        Realm.Value(errorCtor, "stackTraceLimit", JsValue.FromNumber(10), PropFlags.Default);
        foreach (string n in new[] { "TypeError", "RangeError", "ReferenceError", "SyntaxError", "EvalError", "URIError" })
        {
            JsObject p = new(proto);
            r.ErrorPrototypes[n] = p;
            MakeErrorCtor(r, n, p, errorCtor);
            Realm.Value(p, "name", Ops.Str(n));
            Realm.Value(p, "message", Ops.Str(string.Empty));
        }

        JsObject ap = new(proto);
        r.ErrorPrototypes["AggregateError"] = ap;
        NativeFunction agg = new(r, "AggregateError", 2, (t, a, nt) =>
        {
            JsObject newTarget = nt ?? (JsObject)r.Intrinsics["%AggregateError%"];
            JsObject p = Ops.GetPrototypeFromConstructor(newTarget, rr => rr.ErrorPrototypes["AggregateError"]);
            var e = new JsError(p);
            InitErrorWithOptions(r, e, A(a, 1), A(a, 2), nt);
            List<JsValue> errs = Ops.IterableToList(A(a, 0), Ops.GetMethod(A(a, 0), new PropertyKey(WellKnown.Iterator)).IsUndefined ? throw Errors.Type(Ops.DisplayValue(A(a, 0)) + " is not iterable") : Ops.GetMethod(A(a, 0), new PropertyKey(WellKnown.Iterator)));
            e.DefineDirect("errors", JsValue.FromObject(Ops.CreateArray(errs)), PropFlags.Hidden);
            return JsValue.FromObject(e);
        }, true, errorCtor);
        agg.DefineDirect("prototype", JsValue.FromObject(ap), PropFlags.None);
        ap.DefineDirect("constructor", JsValue.FromObject(agg), PropFlags.Hidden);
        r.Global.DefineDirect("AggregateError", JsValue.FromObject(agg), PropFlags.Hidden);
        r.Intrinsics["%AggregateError%"] = agg;
        Realm.Value(ap, "name", Ops.Str("AggregateError"));
        Realm.Value(ap, "message", Ops.Str(string.Empty));
    }

    private static void InitErrorWithOptions(Realm r, JsError e, JsValue message, JsValue options, JsObject? skipUntil)
    {
        string? msg = message.IsUndefined ? null : Ops.ToStr(message);
        r.InitError(e, msg, skipUntil);
        if (options.Ref is JsObject oo && oo.HasProperty("cause"))
        {
            e.DefineDirect("cause", oo.Get("cause"), PropFlags.Hidden);
        }
    }

    private static NativeFunction MakeErrorCtor(Realm r, string name, JsObject proto, JsObject? ctorProto)
    {
        NativeFunction f = null!;
        f = r.Ctor(name, 1, (t, a, nt) =>
        {
            JsObject newTarget = nt ?? f;
            JsObject p = Ops.GetPrototypeFromConstructor(newTarget, rr => rr.ErrorPrototypes[name]);
            var e = new JsError(p);
            InitErrorWithOptions(r, e, A(a, 0), A(a, 1), nt);
            return JsValue.FromObject(e);
        }, proto, ctorProto);
        return f;
    }

    // ---- Symbol -------------------------------------------------------------------------------------------------------

    private static void SetupSymbol(Realm r)
    {
        JsObject proto = r.NewObject();
        r.SymbolPrototype = proto;
        NativeFunction ctor = r.Ctor("Symbol", 0, (t, a, nt) =>
        {
            if (nt is not null)
            {
                throw Errors.Type("Symbol is not a constructor");
            }

            return JsValue.FromSymbol(new JsSymbol(A(a, 0).IsUndefined ? null : Ops.ToStr(A(a, 0))));
        }, proto);
        foreach ((string n, JsSymbol s) in new[]
        {
            ("asyncDispose", WellKnown.AsyncDispose), ("dispose", WellKnown.Dispose), ("asyncIterator", WellKnown.AsyncIterator), ("hasInstance", WellKnown.HasInstance), ("isConcatSpreadable", WellKnown.IsConcatSpreadable),
            ("iterator", WellKnown.Iterator), ("match", WellKnown.Match), ("matchAll", WellKnown.MatchAll), ("replace", WellKnown.Replace),
            ("search", WellKnown.Search), ("species", WellKnown.Species), ("split", WellKnown.Split), ("toPrimitive", WellKnown.ToPrimitive),
            ("toStringTag", WellKnown.ToStringTag), ("unscopables", WellKnown.Unscopables),
        })
        {
            Realm.Value(ctor, n, JsValue.FromSymbol(s), PropFlags.None);
        }

        r.Method(ctor, "for", 1, (t, a, nt) =>
        {
            string key = Ops.ToStr(A(a, 0));
            Agent ag = Agent.Current;
            if (!ag.SymbolRegistry.TryGetValue(key, out JsSymbol? s))
            {
                // GlobalSymbolRegistry (20.4.2.2): the entry holds the key string, the symbol, and a dictionary slot.
                ag.Alloc((key.Length * 2L) + Agent.SymbolRegistryEntryBytes);
                s = new JsSymbol(key) { RegistryKey = key };
                ag.SymbolRegistry[key] = s;
            }

            return JsValue.FromSymbol(s);
        });
        r.Method(ctor, "keyFor", 1, (t, a, nt) =>
        {
            if (A(a, 0).Ref is not JsSymbol s)
            {
                throw Errors.Type(Ops.DisplayValue(A(a, 0)) + " is not a symbol");
            }

            return s.RegistryKey is null ? default : Ops.Str(s.RegistryKey);
        });
        JsSymbol ThisSym(JsValue t) => t.Ref as JsSymbol ?? (t.Ref as JsPrimitiveObject)?.Value.Ref as JsSymbol ?? throw Errors.Type("Symbol.prototype method called on incompatible receiver " + Ops.DisplayValue(t));
        r.Method(proto, "toString", 0, (t, a, nt) => Ops.Copied(ThisSym(t).ToString()));
        r.Method(proto, "valueOf", 0, (t, a, nt) => JsValue.FromSymbol(ThisSym(t)));
        r.Getter(proto, "description", "description", (t, a, nt) => ThisSym(t).Description is { } d ? Ops.Str(d) : default);
        r.Method(proto, WellKnown.ToPrimitive, "[Symbol.toPrimitive]", 1, (t, a, nt) => JsValue.FromSymbol(ThisSym(t)), PropFlags.Configurable);
        proto.DefineDirect(new PropertyKey(WellKnown.ToStringTag), Ops.Str("Symbol"), PropFlags.Configurable);
    }

    // ---- Boolean, Number, BigInt ----------------------------------------------------------------------------------------

    private static void SetupBoolean(Realm r)
    {
        var bproto = new JsPrimitiveObject(r.ObjectPrototype, JsValue.False, "Boolean");
        r.BooleanPrototype = bproto;
        r.Ctor("Boolean", 1, (t, a, nt) =>
        {
            bool b = Ops.ToBoolean(A(a, 0));
            if (nt is null)
            {
                return Ops.Bool(b);
            }

            return JsValue.FromObject(new JsPrimitiveObject(Ops.GetPrototypeFromConstructor(nt, x => x.BooleanPrototype), Ops.Bool(b), "Boolean"));
        }, bproto);
        bool ThisBool(JsValue t) => t.IsBoolean ? t.IsTrue : t.Ref is JsPrimitiveObject { ClassName: "Boolean" } p ? p.Value.IsTrue : throw Errors.Type("Boolean.prototype.valueOf requires that 'this' be a Boolean");
        r.Method(bproto, "toString", 0, (t, a, nt) => Ops.Str(ThisBool(t) ? "true" : "false"));
        r.Method(bproto, "valueOf", 0, (t, a, nt) => Ops.Bool(ThisBool(t)));
    }
}
