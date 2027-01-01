// BUILT-INS CALLED FROM COMPILED CODE WITHOUT SPAN OR BOOKKEEPING.
//
// The ordinary call of a built-in (NativeFunction.Call) names the running built-in and its receiver on the agent, for a stack trace that
// is almost never taken, puts the arguments in a span and goes through a delegate. A compiled call site that saw one of the built-ins
// below while it was interpreted calls its short form, which takes the arguments as they are.
//
// THE RULE: a short form answers, or declines (No0 to No3) before it has changed or charged anything. The call then goes on as it always
// did, with the built-in named. So a short form never throws, never runs script and never polls: errors, limits, stop requests, guards
// and proxies all belong to the ordinary form, and traces, step counts and bills need no special case.
//
// What may charge is asked first: Agent.TryCharge and TryAlloc spend exactly what Charge and Alloc would, or nothing when those would
// poll or stop. Reading a long string or flattening a rope charges, so ropes that are not flat yet and long texts are declined.
//
// The site has counted the step and the call before: its number is part of the record log.
using System.Numerics;
using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma;

internal sealed partial class Agent
{
    /// <summary><see cref="Charge"/> when that does not end the chunk; else false, and nothing is spent.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryCharge(long units)
    {
        long left = Fuel - units;
        if (left < 0)
        {
            return false;
        }

        Fuel = left;
        return true;
    }
}

internal static partial class Builtins
{
    internal static class ShortForms
    {
        /// <summary>Whether compiled code may call the built-in's own form directly for this many arguments.</summary>
        internal static bool Takes(KnownBuiltin known, int argc) => known switch
        {
            KnownBuiltin.None or KnownBuiltin.FunctionCall or KnownBuiltin.ReflectSet => false,
            KnownBuiltin.Trim => argc == 0,
            KnownBuiltin.ObjectIs or KnownBuiltin.MapSet or KnownBuiltin.WeakMapSet => argc == 2,
            KnownBuiltin.ReflectGet => argc is 2 or 3,
            _ => argc == 1,
        };

        // The ordinary call.
        private static JsValue No0(NativeFunction fn, Agent ag, JsValue self) => fn.CallCounted(ag, self, []);

        private static JsValue No1(NativeFunction fn, Agent ag, JsValue self, JsValue a0) => fn.CallCounted(ag, self, [a0]);

        private static JsValue No2(NativeFunction fn, Agent ag, JsValue self, JsValue a0, JsValue a1) => fn.CallCounted(ag, self, [a0, a1]);

        private static JsValue No3(NativeFunction fn, Agent ag, JsValue self, JsValue a0, JsValue a1, JsValue a2) => fn.CallCounted(ag, self, [a0, a1, a2]);

        // ---- values ----

        /// <summary>The characters of a string that can be had for nothing.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static string? Text(JsValue v) => v.Ref as string ?? (v.Ref as Rope)?.Flat;

        /// <summary>The same for a string that is compared or hashed, which a long one is charged for.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static string? ShortText(JsValue v) => Text(v) is { Length: < Agent.LongTextChars } s ? s : null;

        /// <summary>What <see cref="ReadData"/> returns when the ordinary call must read.</summary>
        private static JsValue Declined => JsValue.Tdz;

        private const int Same = 1;
        private const int Differ = 0;
        private const int Unknown = -1;

        /// <summary>Whether two values are the same, where <paramref name="a"/> is no number: Ops.SameValueNonNumber, or Unknown where that would charge.</summary>
        private static int Compare(JsValue a, JsValue b)
        {
            object? x = a.Ref;
            object? y = b.Ref;
            if (x is null)
            {
                return y is null && a.SameSpecial(b) ? Same : Differ;
            }

            if (x is string or Rope)
            {
                if (y is not (string or Rope))
                {
                    return Differ;
                }

                if (Text(a) is not { } s || Text(b) is not { } t)
                {
                    return Unknown;
                }

                return ReferenceEquals(s, t) ? Same : s.Length != t.Length ? Differ : s.Length >= Agent.LongTextChars ? Unknown : string.Equals(s, t) ? Same : Differ;
            }

            return ReferenceEquals(x, y) || (x is BigInteger i && y is BigInteger j && i == j) ? Same : Differ;
        }

        /// <summary><c>Array.isArray</c>. A proxy is asked about its target, which throws when it is revoked: declined.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsValue IsArray(NativeFunction fn, Agent ag, JsValue self, JsValue a0)
        {
            object? r = a0.Ref;
            return r is JsArray ? JsValue.True : r is ProxyObject ? No1(fn, ag, self, a0) : JsValue.False;
        }

        /// <summary><c>Object.is</c>.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsValue ObjectIs(NativeFunction fn, Agent ag, JsValue self, JsValue a0, JsValue a1)
        {
            if (a0.IsNumber)
            {
                return JsValue.FromBoolean(Ops.SameValue(a0, a1));
            }

            int same = Compare(a0, a1);
            return same == Unknown ? No2(fn, ag, self, a0, a1) : JsValue.FromBoolean(same == Same);
        }

        // ---- objects ----

        /// <summary>For a plain object and a string key: the answer is in the shape. Deferred contents are left to the ordinary form.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsValue HasOwnProperty(NativeFunction fn, Agent ag, JsValue self, JsValue a0) =>
            self.Ref is JsObject o && o.GetType() == typeof(JsObject) && o.Shape.Pending is null && !o.Lazy && ShortText(a0) is { } k
                ? JsValue.FromBoolean(o.Shape.Has(new PropertyKey(k)))
                : No1(fn, ag, self, a0);

        /// <summary>Two kinds of object answer with more than a field: a proxy runs script, a window proxy asks its window.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsValue GetPrototypeOf(NativeFunction fn, Agent ag, JsValue self, JsValue a0)
        {
            if (a0.Ref is not JsObject o || o is ProxyObject or JsWindowProxy)
            {
                return No1(fn, ag, self, a0);
            }

            return o.Shape.Proto is { } p ? JsValue.FromObject(p) : JsValue.Null;
        }

        /// <summary><c>Object.isExtensible</c>: only a proxy runs anything.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsValue IsExtensible(NativeFunction fn, Agent ag, JsValue self, JsValue a0) =>
            a0.Ref is not JsObject o ? JsValue.False : o is ProxyObject ? No1(fn, ag, self, a0) : JsValue.FromBoolean(o.IsExtensibleOp());

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsValue Clz32(NativeFunction fn, Agent ag, JsValue self, JsValue a0) =>
            a0.IsNumber ? JsValue.FromNumber(BitOperations.LeadingZeroCount(Ops.ToUint32(a0))) : No1(fn, ag, self, a0);

        /// <summary><c>Object.keys</c> of a plain object whose shape has the list of its keys (PlainKeysArray without the billing in it).</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsValue Keys(NativeFunction fn, Agent ag, JsValue self, JsValue a0)
        {
            if (a0.Ref is not JsObject o || o.PlainKeys is not { } keys || !ag.TryAlloc(keys.Length * (long)JsArray.ElementBytes))
            {
                return No1(fn, ag, self, a0);
            }

            if (o.Shape.SharedKeyValues(keys) is { } names)
            {
                return JsValue.FromObject(JsArray.OverShared(fn.Realm.ArrayPrototype, names));
            }

            var res = new JsArray(fn.Realm.ArrayPrototype);
            if (keys.Length > 0)
            {
                var items = new JsValue[keys.Length];
                for (int i = 0; i < items.Length; i++)
                {
                    items[i] = JsValue.FromString(keys[i]);
                }

                res.Adopt(items);
                res.Count = items.Length;
                res.Length = (uint)items.Length;
            }

            return JsValue.FromObject(res);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsValue ReflectGet(NativeFunction fn, Agent ag, JsValue self, JsValue a0, JsValue a1) =>
            ReadData(a0, a1) is { IsTdz: false } r ? r : No2(fn, ag, self, a0, a1);

        // The receiver matters to a getter only, and those are declined.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsValue ReflectGet(NativeFunction fn, Agent ag, JsValue self, JsValue a0, JsValue a1, JsValue a2) =>
            ReadData(a0, a1) is { IsTdz: false } r ? r : No3(fn, ag, self, a0, a1, a2);

        /// <summary>
        /// <c>Reflect.get</c> of a data property, found on plain objects and arrays only. An accessor would run, and every other kind of object
        /// may have its own way to read: Declined.
        /// </summary>
        private static JsValue ReadData(JsValue target, JsValue name)
        {
            object? k = name.Ref is JsSymbol ? name.Ref : ShortText(name);
            if (k is null)
            {
                return Declined;
            }

            var o = target.Ref as JsObject;
            if (o is null)
            {
                return Declined;
            }

            var key = name.Ref is JsSymbol symbol ? new PropertyKey(symbol) : new PropertyKey((string)k);
            for (int links = 0; links < 16; links++)
            {
                if (o is JsArray array)
                {
                    if (k is string s && (s == "length" || PropertyKey.TryParseIndex(s, out _)))
                    {
                        // An element or the length: only what is there and dense.
                        return s == "length" ? JsValue.FromNumber(array.Length)
                            : PropertyKey.TryParseIndex(s, out uint i) && array.TryGetDense(i, out JsValue item) ? item : Declined;
                    }
                }
                else if (o.GetType() != typeof(JsObject) && o is not ObjectPrototypeObject)
                {
                    return Declined;
                }

                Shape shape = o.Shape;
                if (o.Lazy || shape.Pending is not null || o.OverridesGet)
                {
                    return Declined;
                }

                int slot = shape.Lookup(key, out PropFlags flags);
                if (slot >= 0)
                {
                    return (flags & PropFlags.Accessor) != 0 ? Declined : o.Slots[slot];
                }

                if (shape.Proto is not { } next)
                {
                    return default;
                }

                o = next;
            }

            return Declined;
        }

        // ---- collections ----

        /// <summary>OrderedTable.Find; false when it cannot be answered for nothing.</summary>
        private static bool TryFind(OrderedTable table, JsValue key, out OrderedTable.Node? node)
        {
            node = null;
            if (key.Ref is string or Rope)
            {
                if (ShortText(key) is not { } text)
                {
                    return false;
                }

                key = JsValue.FromString(text);
            }

            if (table.IndexNow is { } index)
            {
                // Its string keys were hashed, so they are flat, and equal texts are both short.
                index.TryGetValue(key, out node);
                return true;
            }

            if (key.IsNumber)
            {
                for (OrderedTable.Node? e = table.First; e is not null; e = e.Next)
                {
                    if (e.Key.IsNumber && Ops.SameValueZero(e.Key, key))
                    {
                        node = e;
                        return true;
                    }
                }

                return true;
            }

            if (key.Ref is string word)
            {
                for (OrderedTable.Node? e = table.First; e is not null; e = e.Next)
                {
                    object? k = e.Key.Ref;
                    if (k is Rope rope && (k = rope.Flat) is null)
                    {
                        return false;
                    }

                    if (ReferenceEquals(k, word) || (k is string other && string.Equals(other, word)))
                    {
                        node = e;
                        return true;
                    }
                }

                return true;
            }

            if (key.Ref is not (null or BigInteger))
            {
                // An object or a symbol is itself only.
                for (OrderedTable.Node? e = table.First; e is not null; e = e.Next)
                {
                    if (ReferenceEquals(e.Key.Ref, key.Ref))
                    {
                        node = e;
                        return true;
                    }
                }

                return true;
            }

            for (OrderedTable.Node? e = table.First; e is not null; e = e.Next)
            {
                if (!e.Key.IsNumber)
                {
                    int same = Compare(e.Key, key);
                    if (same == Unknown)
                    {
                        return false;
                    }

                    if (same == Same)
                    {
                        node = e;
                        return true;
                    }
                }
            }

            return true;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsValue MapGet(NativeFunction fn, Agent ag, JsValue self, JsValue a0) =>
            self.Ref is JsMap m && TryFind(m.Table, a0, out OrderedTable.Node? n) ? n is null ? default : n.Value : No1(fn, ag, self, a0);

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsValue MapHas(NativeFunction fn, Agent ag, JsValue self, JsValue a0) =>
            self.Ref is JsMap m && TryFind(m.Table, a0, out OrderedTable.Node? n) ? JsValue.FromBoolean(n is not null) : No1(fn, ag, self, a0);

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsValue SetHas(NativeFunction fn, Agent ag, JsValue self, JsValue a0) =>
            self.Ref is JsSet s && TryFind(s.Table, a0, out OrderedTable.Node? n) ? JsValue.FromBoolean(n is not null) : No1(fn, ag, self, a0);

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsValue MapSet(NativeFunction fn, Agent ag, JsValue self, JsValue a0, JsValue a1)
        {
            if (self.Ref is not JsMap { Guarded: false } m || !TryFind(m.Table, a0, out OrderedTable.Node? n))
            {
                return No2(fn, ag, self, a0, a1);
            }

            if (n is not null)
            {
                n.Value = a1;
                return self;
            }

            // The entry that makes the table build its index hashes every key, which may flatten one.
            if (m.Table.AddBuildsIndex || !ag.TryAlloc(OrderedTable.EntryBytes))
            {
                return No2(fn, ag, self, a0, a1);
            }

            m.Table.Append(OrderedTable.Canonicalize(a0), a1);
            return self;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsValue WeakMapGet(NativeFunction fn, Agent ag, JsValue self, JsValue a0) =>
            self.Ref is JsWeakMap m ? CanBeHeldWeakly(a0) && m.Table.TryGetValue(a0.Ref!, out JsValue v) ? v : default : No1(fn, ag, self, a0);

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsValue WeakMapHas(NativeFunction fn, Agent ag, JsValue self, JsValue a0) =>
            self.Ref is JsWeakMap m ? JsValue.FromBoolean(CanBeHeldWeakly(a0) && m.Table.TryGetValue(a0.Ref!, out _)) : No1(fn, ag, self, a0);

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsValue WeakMapSet(NativeFunction fn, Agent ag, JsValue self, JsValue a0, JsValue a1)
        {
            if (self.Ref is not JsWeakMap { Guarded: false } m || !CanBeHeldWeakly(a0))
            {
                return No2(fn, ag, self, a0, a1);
            }

            if (!m.Table.TryGetValue(a0.Ref!, out _) && !ag.TryAlloc(OrderedTable.EntryBytes))
            {
                return No2(fn, ag, self, a0, a1);
            }

            m.Table.SetBilled(a0.Ref!, a1);
            return self;
        }

        // ---- strings ----

        /// <summary>Cost, or false.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool TryCost(Agent ag, int chars) => chars < 64 || ag.TryCharge(chars >> 5);

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsValue StringIndexOf(NativeFunction fn, Agent ag, JsValue self, JsValue a0) =>
            Text(self) is { } s && Text(a0) is { } what && TryCost(ag, s.Length)
                ? JsValue.FromNumber(s.AsSpan().IndexOf(what.AsSpan(), StringComparison.Ordinal))
                : No1(fn, ag, self, a0);

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsValue StringIncludes(NativeFunction fn, Agent ag, JsValue self, JsValue a0) =>
            Text(self) is { } s && Text(a0) is { } what && TryCost(ag, s.Length)
                ? JsValue.FromBoolean(s.AsSpan().IndexOf(what.AsSpan(), StringComparison.Ordinal) >= 0)
                : No1(fn, ag, self, a0);

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsValue StringStartsWith(NativeFunction fn, Agent ag, JsValue self, JsValue a0) =>
            Text(self) is { } s && Text(a0) is { } what && TryCost(ag, what.Length)
                ? JsValue.FromBoolean(s.AsSpan().StartsWith(what.AsSpan()))
                : No1(fn, ag, self, a0);

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsValue Trim(NativeFunction fn, Agent ag, JsValue self) =>
            Text(self) is { Length: < SliceRope.ShortestShared } s && TryTrimUnbilled(s, out string trimmed) && TryCost(ag, s.Length) ? JsValue.FromString(trimmed) : No0(fn, ag, self);

        /// <summary><c>String(v)</c>. An object would run its conversion, a symbol and a bigint are rare.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsValue StringConstructor(NativeFunction fn, Agent ag, JsValue self, JsValue a0)
        {
            if (a0.Ref is null)
            {
                return JsValue.FromString(Ops.ToStr(a0));
            }

            return Text(a0) is { } s ? JsValue.FromString(s) : No1(fn, ag, self, a0);
        }

        // ---- arrays ----

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsValue ArrayIndexOf(NativeFunction fn, Agent ag, JsValue self, JsValue a0) =>
            Search(ag, self, a0, false, out int at) ? JsValue.FromNumber(at) : No1(fn, ag, self, a0);

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsValue ArrayIncludes(NativeFunction fn, Agent ag, JsValue self, JsValue a0) =>
            Search(ag, self, a0, true, out int at) ? JsValue.FromBoolean(at >= 0) : No1(fn, ag, self, a0);

        /// <summary>
        /// <c>indexOf</c> and <c>includes</c> from the start of a dense array. The ordinary form ticks for every element it reads, twice in
        /// indexOf (HasProperty, Get); here the ticks are spent together, once the answer is known.
        /// </summary>
        private static bool Search(Agent ag, JsValue self, JsValue target, bool includes, out int at)
        {
            at = -1;
            if (self.Ref is not JsArray { IsDense: true } a || a.Count != a.Length || a.Count > Agent.LongTextChars)
            {
                return false;
            }

            ReadOnlySpan<JsValue> list = a.Items[..a.Count];
            int read = 0;
            foreach (ref readonly JsValue e in list)
            {
                read++;
                if (e.IsNumber)
                {
                    if (includes ? Ops.SameValueZero(e, target) : target.IsNumber && e.Num == target.Num)
                    {
                        at = read - 1;
                        break;
                    }

                    continue;
                }

                // A hole is looked for along the prototype chain.
                int same = e.IsHole ? Unknown : Compare(e, target);
                if (same == Unknown)
                {
                    return false;
                }

                if (same == Same)
                {
                    at = read - 1;
                    break;
                }
            }

            // indexOf reads an element that differs for both questions too.
            return ag.TryCharge(includes ? read : read * 2L);
        }

        /// <summary><c>push</c> of one value, under the conditions of the ordinary form's own shortcut.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsValue ArrayPush(NativeFunction fn, Agent ag, JsValue self, JsValue a0)
        {
            if (self.Ref is not JsArray { Guarded: false, IsDense: true, Extensible: true, LengthWritable: true } a || a.Count != a.Length || !IndexFreeChain(a))
            {
                return No1(fn, ag, self, a0);
            }

            int count = a.Count;
            if (count == a.Items.Length)
            {
                long capacity = Math.Max(4L, count * 2L);
                if (capacity > 1 << 16 || !ag.TryAlloc(capacity * JsArray.ElementBytes))
                {
                    return No1(fn, ag, self, a0);
                }

                var grown = new JsValue[capacity];
                a.Items.CopyTo(grown);
                a.Adopt(grown);
            }

            a.Writable[count] = a0;
            a.Count = count + 1;
            a.Length = (uint)(count + 1);
            return JsValue.FromNumber(count + 1);
        }

        /// <summary>Alg.ChainIndexFree for a short chain of the usual kinds; a long one costs fuel.</summary>
        private static bool IndexFreeChain(JsArray a)
        {
            JsObject? p = a.Proto;
            for (int links = 0; links < 8; links++)
            {
                if (p is null)
                {
                    return true;
                }

                if (p is JsArray { IsDense: false } or JsArray { Count: > 0 } || (p is not JsArray && p.GetType() != typeof(JsObject) && p is not ObjectPrototypeObject) || p.Shape.DigitKeys > 0)
                {
                    return false;
                }

                p = p.Proto;
            }

            return false;
        }

        /// <summary><c>Array(n)</c>, called without <c>new</c>.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsValue ArrayConstructor(NativeFunction fn, Agent ag, JsValue self, JsValue a0)
        {
            double n = a0.Num;
            if (!a0.IsNumber || !(n >= 0 && n <= uint.MaxValue) || n != (uint)n)
            {
                return No1(fn, ag, self, a0);
            }

            return JsValue.FromObject(new JsArray(fn.Realm.ArrayPrototype) { Length = (uint)n });
        }
    }
}
