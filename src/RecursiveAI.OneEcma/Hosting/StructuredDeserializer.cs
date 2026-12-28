using RecursiveAI.OneEcma.Runtime;
using System.Numerics;

namespace RecursiveAI.OneEcma;

/// <summary>HTML StructuredDeserialize (HTML 2.7.4): rebuilds objects in a realm from the encoding of <see cref="StructuredFormat"/>.</summary>
internal sealed class StructuredDeserializer
{
    private readonly Agent _agent;
    private readonly Realm _realm;
    private readonly JsRealm? _jsRealm;
    private readonly StructuredCloneOptions _opt;
    private readonly SerializedValue _data;
    private readonly List<JsObject> _memory = [];
    private readonly List<JsObject> _transfers = [];
    private int _depth;

    private StructuredDeserializer(Agent agent, Realm realm, JsRealm? jsRealm, SerializedValue data, StructuredCloneOptions opt)
    {
        _agent = agent;
        _realm = realm;
        _jsRealm = jsRealm;
        _data = data;
        _opt = opt;
    }

    internal static JsValue Run(Agent agent, Realm realm, SerializedValue data, StructuredCloneOptions opt, bool arriving, JsRealm? jsRealm, out IReadOnlyList<JsObject> transferred)
    {
        var d = new StructuredDeserializer(agent, realm, jsRealm, data, opt);
        try
        {
            JsValue v = d.Read(arriving);
            transferred = d._transfers;
            return v;
        }
        catch (FormatException e)
        {
            throw StructuredSerializer.MakeError("The serialized data is damaged and could not be cloned.", e.Message, "the bytes were changed, cut short or were not written by this library");
        }
        catch (NotSupportedException e)
        {
            throw StructuredSerializer.MakeError("The serialized data could not be cloned.", e.Message, "read it with a newer version of the library");
        }
    }

    private JsValue Read(bool arriving)
    {
        ReadOnlySpan<byte> all = _data.Bytes.Span;
        StructuredFormat.CheckHeader(all);
        var r = new StructuredReader(all, StructuredFormat.HeaderLength);
        if (arriving)
        {
            foreach (SharedMemoryHandle h in _data.SharedMemory)
            {
                // This engine now sees memory another engine writes: its run can no longer be replayed alone.
                AtomicsBuiltin.ShareBlock(_agent, h.Block);
            }
        }

        // The transfer table: platform objects that moved with the message, received before the graph that refers to them.
        int tableCount = r.Count(1 << 20);
        var table = new List<JsObject>(tableCount);
        for (int i = 0; i < tableCount; i++)
        {
            HostObjectState state = ReadState(ref r);
            JsObject received = _opt.Host?.ReceiveTransfer(state, _jsRealm!)
                ?? throw StructuredSerializer.MakeError("A transferred " + state.Tag + " object could not be received.", "while cloning the transfer list", "give StructuredCloneOptions.Host that implements ReceiveTransfer for '" + state.Tag + "'");
            table.Add(received);
        }

        _transfers.AddRange(table);
        JsValue v = Value(ref r, table);
        if (!r.AtEnd)
        {
            throw r.Damaged("unexpected data after the value");
        }

        return v;
    }

    private HostObjectState ReadState(ref StructuredReader r)
    {
        string tag = r.String();
        int n = r.Count(1 << 28);
        byte[] payload = r.Take(n).ToArray();
        int nativeSlot = r.Count();
        object? native = null;
        if (nativeSlot > 0)
        {
            if (nativeSlot > _data.HostNatives.Count)
            {
                throw r.Damaged("a live host object is missing");
            }

            native = _data.HostNatives[nativeSlot - 1].Native;
        }

        return new HostObjectState(tag, payload, native);
    }

    private int Register(JsObject o)
    {
        _memory.Add(o);
        return _memory.Count - 1;
    }

    private JsValue Value(ref StructuredReader r, List<JsObject> table)
    {
        _agent.Tick();
        byte tag = r.Byte();
        switch (tag)
        {
            case StructuredFormat.Undefined:
                return default;
            case StructuredFormat.Null:
                return JsValue.Null;
            case StructuredFormat.False:
                return JsValue.False;
            case StructuredFormat.True:
                return JsValue.True;
            case StructuredFormat.Number:
                return JsValue.FromNumber(r.Double());
            case StructuredFormat.String8:
            case StructuredFormat.String16:
                {
                    string s = r.StringBody(tag);
                    _agent.Alloc(40 + (2L * s.Length));
                    return JsValue.FromString(s);
                }

            case StructuredFormat.BigInt:
                {
                    BigInteger b = r.BigInt();
                    _agent.ChargeWork((b.GetByteCount() >> 3) + 1, true);
                    return JsValue.FromBigInt(b);
                }

            case StructuredFormat.Ref:
                {
                    int i = r.Count();
                    return i < _memory.Count ? JsValue.FromObject(_memory[i]) : throw r.Damaged("a reference points to an object that does not exist");
                }
        }

        if (++_depth <= _opt.MaxDepth && !_agent.HasUnnumberedRoom("a structured clone needed more stack than the host's thread had"))
        {
            throw StructuredSerializer.MakeError(StructuredSerializer.NoStackMessage(_depth), "while reading the serialized value", "clone on a thread with a larger stack, or lower EngineLimits.HostStackReserve");
        }

        if (_depth > _opt.MaxDepth)
        {
            throw StructuredSerializer.MakeError("Maximum structure depth exceeded: the data is nested more than " + _opt.MaxDepth.ToString(System.Globalization.NumberFormatInfo.InvariantInfo) + " levels deep and could not be cloned.", "while reading the serialized value", "raise StructuredCloneOptions.MaxDepth if the data is trusted");
        }

        try
        {
            return JsValue.FromObject(ObjectOf(ref r, tag, table));
        }
        finally
        {
            _depth--;
        }
    }

    private JsObject ObjectOf(ref StructuredReader r, byte tag, List<JsObject> table)
    {
        switch (tag)
        {
            case StructuredFormat.Object:
                {
                    JsObject o = _realm.NewObject();
                    Register(o);
                    Properties(ref r, o, table);
                    return o;
                }

            case StructuredFormat.Array:
                {
                    var a = new JsArray(_realm.ArrayPrototype);
                    Register(a);
                    ulong len = r.Varint();
                    if (len > uint.MaxValue)
                    {
                        throw r.Damaged("an array length is out of range");
                    }

                    Properties(ref r, a, table);
                    a.Set("length", JsValue.FromNumber(len), JsValue.FromObject(a));
                    return a;
                }

            case StructuredFormat.Date:
                {
                    var d = new JsDate(_realm.Intrinsics["%Date.prototype%"], r.Double());
                    _agent.Alloc(64);
                    Register(d);
                    return d;
                }

            case StructuredFormat.RegExp:
                {
                    string source = r.String();
                    string flags = r.String();
                    JsObject re = (JsObject)RegExpBuiltins.CreateLiteral(_realm, source, flags).Ref!;
                    Register(re);
                    return re;
                }

            case StructuredFormat.Map:
            case StructuredFormat.Set:
                {
                    bool isMap = tag == StructuredFormat.Map;
                    JsObject c;
                    OrderedTable t;
                    if (isMap)
                    {
                        var m = new JsMap(_realm.Intrinsics["%Map.prototype%"]);
                        c = m;
                        t = m.Table;
                    }
                    else
                    {
                        var s = new JsSet(_realm.Intrinsics["%Set.prototype%"]);
                        c = s;
                        t = s.Table;
                    }

                    Register(c);
                    int n = r.Count(1 << 28);
                    for (int i = 0; i < n; i++)
                    {
                        JsValue k = OrderedTable.Canonicalize(Value(ref r, table));
                        t.Set(k, isMap ? Value(ref r, table) : default);
                    }

                    return c;
                }

            case StructuredFormat.Error:
                return ErrorObject(ref r, table);
            case StructuredFormat.ArrayBuffer:
                {
                    int len = r.Count(int.MaxValue);
                    long maxPlus = (long)r.Varint();
                    long max = maxPlus - 1;
                    if (max > JsRealm.MaxSafeByteLength || (max >= 0 && max < len))
                    {
                        throw r.Damaged("a buffer's maximum length is smaller than its length");
                    }

                    ReadOnlySpan<byte> bytes = r.Take(len);
                    // A host's buffer can say more than a block can hold, and its copy says the same; resizing that far fails.
                    JsArrayBuffer b = JsArrayBuffer.Allocate(_realm.Intrinsics["%ArrayBuffer.prototype%"], len, Math.Min(max, JsArrayBuffer.MaxBlockBytes));
                    b.MaxByteLength = max;
                    bytes.CopyTo(b.Data);
                    Register(b);
                    return b;
                }

            case StructuredFormat.SharedArrayBuffer:
                {
                    int slot = r.Count();
                    long max = (long)r.Varint() - 1;
                    if (slot >= _data.SharedMemory.Count)
                    {
                        throw r.Damaged("shared memory is missing from the serialized value");
                    }

                    JsArrayBuffer b = JsArrayBuffer.OverBlock(_realm.Intrinsics["%SharedArrayBuffer.prototype%"], _data.SharedMemory[slot].Block, max);
                    Register(b);
                    return b;
                }

            case StructuredFormat.TypedArray:
                return TypedArrayView(ref r, table);
            case StructuredFormat.DataView:
                {
                    var dv = new JsDataView(_realm.Intrinsics["%DataView.prototype%"]);
                    Register(dv);
                    dv.Buffer = BufferOf(ref r, table);
                    dv.ByteOffset = r.Count();
                    dv.FixedLength = r.Count() - 1;
                    if (dv.IsOutOfBounds)
                    {
                        throw r.Damaged("a DataView lies outside its buffer");
                    }

                    return dv;
                }

            case StructuredFormat.BooleanObject:
                {
                    JsObject o = Ops.ToObject(r.Byte() == 1 ? JsValue.True : JsValue.False);
                    Register(o);
                    return o;
                }

            case StructuredFormat.NumberObject:
                {
                    JsObject o = Ops.ToObject(JsValue.FromNumber(r.Double()));
                    Register(o);
                    return o;
                }

            case StructuredFormat.BigIntObject:
                {
                    JsObject o = Ops.ToObject(JsValue.FromBigInt(r.BigInt()));
                    Register(o);
                    return o;
                }

            case StructuredFormat.StringObject:
                {
                    JsObject o = Ops.ToObject(JsValue.FromString(r.String()));
                    Register(o);
                    return o;
                }

            case StructuredFormat.HostObject:
                {
                    HostObjectState state = ReadState(ref r);
                    JsObject? made;
                    try
                    {
                        made = _opt.Host?.Deserialize(state, _jsRealm!);
                    }
                    catch (Exception e) when (Faults.NoteHost(e, "structured clone host"))
                    {
                        throw; // the filter declines: never reached
                    }

                    JsObject o = made
                        ?? throw StructuredSerializer.MakeError("A " + state.Tag + " object could not be cloned.", "while reading the serialized value", "give StructuredCloneOptions.Host that implements Deserialize for '" + state.Tag + "'");
                    Register(o);
                    return o;
                }

            case StructuredFormat.TransferredHostObject:
                {
                    int slot = r.Count();
                    if (slot >= table.Count)
                    {
                        throw r.Damaged("a transferred object is missing from the transfer table");
                    }

                    Register(table[slot]);
                    return table[slot];
                }

            default:
                throw r.Damaged("an unknown record 0x" + tag.ToString("x2", System.Globalization.NumberFormatInfo.InvariantInfo));
        }
    }

    private void Properties(ref StructuredReader r, JsObject o, List<JsObject> table)
    {
        while (r.Peek() != StructuredFormat.End)
        {
            _agent.Tick();
            string key = r.String();
            JsValue v = Value(ref r, table);
            o.CreateDataProperty(key, v);
        }

        r.Byte();
    }

    private JsArrayBuffer BufferOf(ref StructuredReader r, List<JsObject> table)
    {
        JsValue v = Value(ref r, table);
        return v.Ref as JsArrayBuffer ?? throw r.Damaged("a view's buffer is not a buffer");
    }

    private JsTypedArray TypedArrayView(ref StructuredReader r, List<JsObject> table)
    {
        if (!StructuredFormat.TryKind(r.Byte(), out ElementKind kind))
        {
            throw r.Damaged("an unknown typed array kind");
        }

        // The view takes its place in the memory before its buffer, as the serializer numbered it.
        var ta = new JsTypedArray(_realm.Intrinsics["%" + ElementIo.Names[(int)kind] + ".prototype%"], kind);
        Register(ta);
        ta.Buffer = BufferOf(ref r, table);
        ta.ByteOffset = r.Count();
        ta.FixedLength = r.Count() - 1;
        if (ta.IsOutOfBounds || ta.ByteOffset % ta.ElementSize != 0 || (ta.FixedLength < 0 && (ta.Buffer.ByteLength - ta.ByteOffset) % ta.ElementSize != 0))
        {
            throw r.Damaged("a typed array lies outside its buffer");
        }

        return ta;
    }

    private JsError ErrorObject(ref StructuredReader r, List<JsObject> table)
    {
        int nameCode = r.Byte();
        if (nameCode >= StructuredFormat.ErrorNames.Length)
        {
            throw r.Damaged("an unknown error type");
        }

        byte flags = r.Byte();
        string? message = (flags & 1) != 0 ? r.String() : null;
        string? stack = (flags & 2) != 0 ? r.String() : null;
        JsError e = _realm.NewError(StructuredFormat.ErrorNames[nameCode], message);
        Register(e);
        if (stack is not null)
        {
            e.DefineDirect("stack", JsValue.FromString(stack), PropFlags.Hidden);
            e.StackPending = false;
        }

        if ((flags & 4) != 0)
        {
            e.DefineDirect("cause", Value(ref r, table), PropFlags.Hidden);
        }

        return e;
    }
}
