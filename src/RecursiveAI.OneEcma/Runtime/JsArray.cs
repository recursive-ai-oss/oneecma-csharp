using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma;

/// <summary>
/// The Array exotic object (ECMA-262 10.4.2). Elements live in a dense store while they all have default
/// attributes and the array is not sparse; otherwise they move to ordinary string-keyed properties.
/// </summary>
internal sealed class JsArray : JsObject
{
    // The dense store, null once the elements are ordinary properties. Private so that nothing outside this class can write
    // to a store without going through Writable: an array made from a literal of constants shares its store with every other
    // array from that literal, in every realm that runs the code, until its first write.
    private JsValue[]? _dense;
    internal int Count;
    internal uint Length;
    internal bool LengthWritable
    {
        get => !LengthFrozen;
        set => LengthFrozen = !value;
    }

    /// <summary>An empty array with a ready-made shape (the array prototype of a host-defined realm, whose properties are created on demand).</summary>
    internal JsArray(Shape shape)
        : base(shape)
    {
        _dense = [];
    }

    internal JsArray(JsObject? proto, int capacity = 0)
        : base(proto)
    {
        if (capacity == 0)
        {
            _dense = [];
        }
        else
        {
            Agent.CurrentOrNull?.Alloc(capacity * (long)ElementBytes);
            _dense = new JsValue[capacity];
        }
    }

    private JsArray(JsObject? proto, JsValue[] constants)
        : base(proto)
    {
        _dense = constants;
        ElementsShared = true;
        Count = constants.Length;
        Length = (uint)constants.Length;
    }

    /// <summary>
    /// The array of a literal whose elements are all constants. It reads <paramref name="constants"/>, which must never be written,
    /// and copies them before its first write. The store is billed as if it were the array's own, so that an allocation limit is
    /// reached at the same place whether or not the literal was compiled this way.
    /// </summary>
    internal static JsArray FromConstants(JsObject? proto, JsValue[] constants)
    {
        Agent.CurrentOrNull?.Alloc(constants.Length * (long)ElementBytes);
        return new JsArray(proto, constants);
    }

    /// <summary>
    /// An array that reads <paramref name="store"/>, which must never be written, and copies it before its first write, as
    /// <see cref="FromConstants"/> does. For a caller that has already billed the store.
    /// </summary>
    internal static JsArray OverShared(JsObject? proto, JsValue[] store) => new(proto, store);

    /// <summary>Whether the elements are in the dense store.</summary>
    internal bool IsDense => _dense is not null;

    /// <summary>The dense store, for reading; empty when there is none. A write through <see cref="Writable"/> may replace it.</summary>
    internal ReadOnlySpan<JsValue> Items
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _dense;
    }

    /// <summary>The dense store, for writing: this array's own. Only for an array that <see cref="IsDense"/>.</summary>
    internal JsValue[] Writable
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => ElementsShared ? Unshare() : _dense!;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private JsValue[] Unshare()
    {
        // Billed when the array was made.
        _dense = _dense!.AsSpan().ToArray();
        ElementsShared = false;
        return _dense;
    }

    /// <summary>Takes <paramref name="store"/>, which the caller gives up, as the dense store.</summary>
    internal void Adopt(JsValue[] store)
    {
        _dense = store;
        ElementsShared = false;
    }

    /// <summary>Bytes one dense element occupies (a <see cref="JsValue"/>); the unit the allocation budget is charged in.</summary>
    internal const int ElementBytes = 16;

    /// <summary>Largest element count a .NET array can hold; a bigger request is an invalid array length.</summary>
    internal const int MaxDenseCapacity = 0x7FFFFFC7;

    /// <summary>
    /// An array stays dense for any index below this, however its elements are filled: programs that compute often fill a small array
    /// from the top, and as string-keyed properties every later access would cost many times more. The most one write can reserve is
    /// this many elements, 2 KB.
    /// </summary>
    private const uint AlwaysDense = 128;

    /// <summary>
    /// Reallocates the dense store to hold <paramref name="capacity"/> elements. The new size is charged to the allocation budget
    /// first, so one huge request ends in a memory-limit report instead of allocating; a request .NET cannot satisfy is a
    /// RangeError (ECMA-262 10.4.2.2: invalid array length) or, if the allocator itself fails, a memory-limit report.
    /// </summary>
    internal void GrowDense(long capacity)
    {
        Agent ag = Agent.Current;
        ag.Alloc(capacity * ElementBytes);
        if (capacity > MaxDenseCapacity)
        {
            throw Errors.Range("Invalid array length");
        }

        try
        {
            JsValue[]? before = _dense;
            Array.Resize(ref _dense, (int)capacity);
            ElementsShared &= ReferenceEquals(before, _dense);
        }
        catch (OutOfMemoryException)
        {
            throw ag.Limit(LimitKind.Memory, "Execution ran out of memory growing an array to " + capacity.ToString(System.Globalization.NumberFormatInfo.InvariantInfo) + " elements");
        }
    }

    internal override string ClassName => "Array";

    internal override bool IsPlainStorage => false;

    private static readonly PropertyKey LengthKey = "length";

    internal static JsArray FromList(JsObject? proto, IReadOnlyList<JsValue> items)
    {
        // Not billed here: callers either charged for the list they built or are host code copying values it already holds.
        var a = new JsArray(proto);
        JsValue[] store = items.Count == 0 ? [] : new JsValue[items.Count];
        for (int i = 0; i < items.Count; i++)
        {
            store[i] = items[i];
        }

        a.Adopt(store);
        a.Count = items.Count;
        a.Length = (uint)items.Count;
        return a;
    }

    /// <summary>Appends at the end (dense fast path used by literals and spread).</summary>
    internal void Push(JsValue v)
    {
        if (_dense is not null && Count == Length && Extensible && LengthWritable && !Guarded)
        {
            if (Count == _dense.Length)
            {
                GrowDense(Math.Max(4L, Count * 2L));
            }

            Writable[Count++] = v;
            Length++;
            return;
        }

        CreateDataPropertyOrThrow(new PropertyKey(Length.ToString(System.Globalization.NumberFormatInfo.InvariantInfo)), v);
    }

    /// <summary>
    /// Stores the element that follows the dense ones and lies below the length. The array must have a dense store, be extensible and
    /// have a prototype chain that cannot intercept an index.
    /// </summary>
    internal void FillNext(JsValue v)
    {
        if (Count == _dense!.Length)
        {
            GrowDense(Math.Max(4L, Count * 2L));
        }

        Writable[Count++] = v;
    }

    /// <summary>Reads element i if it is present in the dense store.</summary>
    internal bool TryGetDense(uint i, out JsValue v)
    {
        if (_dense is not null && i < (uint)Count)
        {
            v = _dense[i];
            return !v.IsHole;
        }

        v = default;
        return false;
    }

    private void ToSlow()
    {
        if (_dense is null)
        {
            return;
        }

        JsValue[] d = _dense;
        int n = Count;
        // Billed in one step before anything changes, so a limit cannot leave the array half converted.
        ChargeNewProperties(n);
        _dense = null;
        ElementsShared = false;
        Count = 0;
        for (int i = 0; i < n; i++)
        {
            if (!d[i].IsHole)
            {
                AddProperty(new PropertyKey(((uint)i).ToString(System.Globalization.NumberFormatInfo.InvariantInfo)), d[i], PropFlags.Default);
            }
        }
    }

    internal override bool GetOwnProperty(PropertyKey key, out PropertyDescriptor desc)
    {
        if (key.Ref is string s)
        {
            if (s == "length")
            {
                desc = PropertyDescriptor.Data(JsValue.FromNumber(Length), LengthWritable ? PropFlags.Writable : PropFlags.None);
                return true;
            }

            if (_dense is not null && PropertyKey.TryParseIndex(s, out uint i))
            {
                if (i < (uint)Count && !_dense[i].IsHole)
                {
                    desc = PropertyDescriptor.Data(_dense[i], PropFlags.Default);
                    return true;
                }

                desc = default;
                return false;
            }
        }

        return base.GetOwnProperty(key, out desc);
    }

    internal override bool TryGetOwn(PropertyKey key, JsValue receiver, out JsValue value)
    {
        if (key.Ref is string s)
        {
            if (s == "length")
            {
                value = JsValue.FromNumber(Length);
                return true;
            }

            if (_dense is not null && PropertyKey.TryParseIndex(s, out uint i))
            {
                if (i < (uint)Count && !_dense[i].IsHole)
                {
                    value = _dense[i];
                    return true;
                }

                value = default;
                return false;
            }
        }

        return base.TryGetOwn(key, receiver, out value);
    }

    internal override bool DefineOwnProperty(PropertyKey key, in PropertyDescriptor desc)
    {
        if (key.Ref is string s)
        {
            if (s == "length")
            {
                return SetLength(desc);
            }

            if (PropertyKey.TryParseIndex(s, out uint idx))
            {
                AskBeforeChange(JsMutationKind.DefineProperty, key);
                if (idx >= Length && !LengthWritable)
                {
                    return false;
                }

                if (_dense is not null)
                {
                    bool plain = !desc.IsAccessor && (!desc.HasWritable || desc.Writable) && (!desc.HasEnumerable || desc.Enumerable) && (!desc.HasConfigurable || desc.Configurable);
                    // Beyond the small indexes, and what is reserved already, the dense store grows over a gap only while it stays at least about
                    // one slot in nine used, so a script writing x[2^k] cannot make it reserve gigabytes.
                    bool exists = idx < (uint)Count && !_dense[idx].IsHole;
                    bool full = desc.HasValue && desc.HasWritable && desc.HasEnumerable && desc.HasConfigurable;
                    if (plain && (exists || full) && (exists || Extensible) && (idx < AlwaysDense || idx < (uint)_dense.Length || idx - (uint)Count <= 16u + ((uint)Count / 8u)))
                    {
                        if (exists)
                        {
                            if (desc.HasValue)
                            {
                                Writable[idx] = desc.Value;
                            }
                        }
                        else
                        {
                            if (idx >= (uint)_dense.Length)
                            {
                                GrowDense(Math.Max(idx + 1L, Math.Max(4L, _dense.Length * 2L)));
                            }

                            JsValue[] dense = Writable;
                            for (int j = Count; j < (int)idx; j++)
                            {
                                dense[j] = JsValue.Hole;
                            }

                            dense[idx] = desc.Value;
                            Count = Math.Max(Count, (int)idx + 1);
                        }

                        if (idx >= Length)
                        {
                            Length = idx + 1;
                        }

                        return true;
                    }

                    ToSlow();
                }

                if (!OrdinaryDefineOwnProperty(key, desc))
                {
                    return false;
                }

                if (idx >= Length)
                {
                    Length = idx + 1;
                }

                return true;
            }
        }

        return base.DefineOwnProperty(key, desc);
    }

    /// <summary>ArraySetLength (10.4.2.4).</summary>
    private bool SetLength(in PropertyDescriptor desc)
    {
        if (!desc.HasValue)
        {
            if ((desc.HasConfigurable && desc.Configurable) || (desc.HasEnumerable && desc.Enumerable) || desc.IsAccessor)
            {
                return false;
            }

            if (desc.HasWritable)
            {
                if (desc.Writable && !LengthWritable)
                {
                    return false;
                }

                if (!desc.Writable && LengthWritable)
                {
                    AskBeforeChange(JsMutationKind.DefineProperty, LengthKey);
                    LengthWritable = false;
                }
            }

            return true;
        }

        uint newLen = Ops.ToUint32(desc.Value);
        double numberLen = Ops.ToNumber(desc.Value);
        if (newLen != numberLen)
        {
            throw Errors.Range("Invalid array length");
        }

        bool newWritable = !desc.HasWritable || desc.Writable;
        if ((desc.HasConfigurable && desc.Configurable) || (desc.HasEnumerable && desc.Enumerable) || desc.IsAccessor)
        {
            return false;
        }

        if (newLen == Length)
        {
            if (desc.HasWritable && desc.Writable && !LengthWritable)
            {
                return false;
            }

            if (desc.HasWritable && !desc.Writable && LengthWritable)
            {
                AskBeforeChange(JsMutationKind.DefineProperty, LengthKey);
                LengthWritable = false;
            }

            return true;
        }

        if (!LengthWritable)
        {
            return false;
        }

        AskBeforeChange(JsMutationKind.DefineProperty, LengthKey);
        if (newLen > Length)
        {
            Length = newLen;
            if (!newWritable)
            {
                LengthWritable = false;
            }

            return true;
        }

        bool ok = true;
        if (_dense is not null)
        {
            if (newLen < (uint)Count)
            {
                Array.Clear(Writable, (int)newLen, Count - (int)newLen);
                Count = (int)newLen;
            }

            Length = newLen;
        }
        else
        {
            var keys = new List<PropertyKey>();
            Shape.CollectKeys(keys);
            var idxs = new List<uint>();
            foreach (PropertyKey k in keys)
            {
                if (k.TryGetIndex(out uint i) && i >= newLen)
                {
                    idxs.Add(i);
                }
            }

            idxs.Sort();
            Length = Math.Max(Length, newLen);
            for (int j = idxs.Count - 1; j >= 0; j--)
            {
                if (!OrdinaryDelete(new PropertyKey(idxs[j].ToString(System.Globalization.NumberFormatInfo.InvariantInfo))))
                {
                    Length = idxs[j] + 1;
                    ok = false;
                    break;
                }
            }

            if (ok)
            {
                Length = newLen;
            }
        }

        if (!newWritable)
        {
            LengthWritable = false;
        }

        return ok;
    }

    internal override bool Delete(PropertyKey key)
    {
        if (key.Ref is string s)
        {
            if (s == "length")
            {
                return false;
            }

            if (_dense is not null && PropertyKey.TryParseIndex(s, out uint i))
            {
                AskBeforeChange(JsMutationKind.DeleteProperty, key);
                if (i < (uint)Count)
                {
                    Writable[i] = JsValue.Hole;
                }

                return true;
            }
        }

        return base.Delete(key);
    }

    internal override void OwnKeys(List<PropertyKey> keys)
    {
        var all = new List<PropertyKey>(Shape.LiveCount);
        Shape.CollectKeys(all);
        if (_dense is not null)
        {
            for (int i = 0; i < Count; i++)
            {
                if (!_dense[i].IsHole)
                {
                    keys.Add(new PropertyKey(((uint)i).ToString(System.Globalization.NumberFormatInfo.InvariantInfo)));
                }
            }

            keys.Add(LengthKey);
            AppendOrdered(all, keys);
            return;
        }

        var ordered = new List<PropertyKey>(all.Count + 1);
        AppendOrdered(all, ordered);
        int n = 0;
        while (n < ordered.Count && ordered[n].TryGetIndex(out _))
        {
            n++;
        }

        keys.AddRange(ordered.GetRange(0, n));
        keys.Add(LengthKey);
        keys.AddRange(ordered.GetRange(n, ordered.Count - n));
    }

    internal override bool IsArrayExotic() => true;
}
