namespace RecursiveAI.OneEcma;

/// <summary>An Array Iterator (23.1.5.1): the array-like, the next index and the kind (1 keys, 2 values, 3 entries).</summary>
internal sealed class ArrayIteratorObject : JsObject
{
    internal JsObject? Target;
    internal long Index;
    internal int Kind;

    /// <summary>The literal this iterator walks when both are the engine's own to use again (<see cref="LiteralSources"/>).</summary>
    internal JsArray? Literal;

    internal ArrayIteratorObject(JsObject proto)
        : base(proto)
    {
    }
}

internal static partial class Builtins
{
    private static void SetupIterators(Realm r)
    {
        r.IteratorPrototype = r.NewObject();
        r.Method(r.IteratorPrototype, WellKnown.Iterator, "[Symbol.iterator]", 0, (t, a, nt) => t);
        r.AsyncIteratorPrototype = r.NewObject();
        r.Method(r.AsyncIteratorPrototype, WellKnown.AsyncIterator, "[Symbol.asyncIterator]", 0, (t, a, nt) => t);
        r.ArrayIteratorPrototype = new JsObject(r.IteratorPrototype);
        r.Method(r.ArrayIteratorPrototype, "next", 0, ArrayIteratorNextFn);
        r.ArrayIteratorPrototype.DefineDirect(new PropertyKey(WellKnown.ToStringTag), Ops.Str("Array Iterator"), PropFlags.Configurable);
        r.Intrinsics["%ArrayIteratorPrototype%"] = r.ArrayIteratorPrototype;
        IteratorHelpers.Setup(r);
    }

    // One delegate object, so the engine can tell that %ArrayIteratorPrototype%.next is still the built-in one.
    private static readonly NativeFn ArrayIteratorNextFn = ArrayIteratorNext;

    /// <summary>
    /// True when iterating an array with <paramref name="iteratorMethod"/> (the value of its @@iterator) can have no effect a script could see
    /// besides producing the elements: the method is the original <c>Array.prototype.values</c> and <c>%ArrayIteratorPrototype%.next</c> is still
    /// the original data property. Then a caller that has the array in hand may read its elements directly instead of stepping an iterator
    /// (ECMA-262 23.1.5.2.1 reads the length and an element per step and makes the result objects itself).
    /// </summary>
    internal static bool ArrayIterationIsUnchanged(Realm r, JsValue iteratorMethod)
    {
        if (!ReferenceEquals(iteratorMethod.Ref, r.ArrayProtoValues.Ref))
        {
            return false;
        }

        return r.ArrayIteratorPrototype.GetOwnProperty(new PropertyKey("next"), out PropertyDescriptor d)
            && !d.IsAccessor && d.Value.Ref is NativeFunction nf && ReferenceEquals(nf.Fn, ArrayIteratorNextFn);
    }

    /// <summary>
    /// One step of an array iterator over an element an array holds in its dense store, without the result object that
    /// <c>next()</c> would make for the loop to read and drop. Nothing can observe the difference: reading such an element runs no
    /// code and cannot throw. Anything else (a hole, the end, another <c>next</c> or target) is left to the call.
    /// </summary>
    internal static bool TryStepDense(JsValue next, JsObject iterator, out JsValue value)
    {
        if (iterator is ArrayIteratorObject { Target: JsArray { IsDense: true } array, Kind: not IterEntries } it
            && next.Ref is NativeFunction nf && ReferenceEquals(nf.Fn, ArrayIteratorNextFn) && it.Index < array.Count)
        {
            int i = (int)it.Index;
            value = it.Kind == IterKeys ? Ops.Num(i) : array.Items[i];
            if (!value.IsHole)
            {
                it.Index = i + 1;
                return true;
            }
        }

        value = default;
        return false;
    }

    /// <summary>%ArrayIteratorPrototype%.next (23.1.5.2.1), the body of the CreateArrayIterator closure (23.1.5.1).</summary>
    private static JsValue ArrayIteratorNext(JsValue t, ReadOnlySpan<JsValue> a, JsObject? nt)
    {
        if (t.Ref is not ArrayIteratorObject it)
        {
            throw Errors.Type("Method Array Iterator.prototype.next called on incompatible receiver " + Ops.DisplayValue(t));
        }

        // Held here: a length getter that exhausts this iterator clears it.
        JsObject? target = it.Target;
        if (target is null)
        {
            return JsValue.FromObject(Ops.CreateIterResult(default, true));
        }

        // The index is read before the length: a length getter may advance this iterator.
        long i = it.Index;
        long len = target is JsTypedArray ita ? BinaryData.IteratedLength(ita) : Ops.LengthOfArrayLike(target);
        if (i >= len)
        {
            it.Target = null;
            return JsValue.FromObject(Ops.CreateIterResult(default, true));
        }

        it.Index = i + 1;
        if (it.Kind == IterKeys)
        {
            return JsValue.FromObject(Ops.CreateIterResult(Ops.Num(i), false));
        }

        JsValue v = ArrayAlgo.Get(target, i);
        return JsValue.FromObject(Ops.CreateIterResult(it.Kind == IterValues ? v : JsValue.FromObject(Ops.CreateArray([Ops.Num(i), v])), false));
    }

    private static JsValue MakeArrayIterator(Realm r, JsValue t, int kind)
    {
        JsObject o = Ops.ToObject(t);
        return JsValue.FromObject(new ArrayIteratorObject(r.ArrayIteratorPrototype) { Target = o, Kind = kind });
    }
}
