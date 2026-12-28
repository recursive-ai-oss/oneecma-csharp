using RecursiveAI.OneEcma.Runtime;
using System.Numerics;
using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma;

/// <summary>
/// HTML StructuredSerializeInternal (HTML 2.7.3) over the engine's objects, writing the versioned encoding of <see cref="StructuredFormat"/>.
/// Recursion follows the value's nesting, so it is bounded by <see cref="StructuredCloneOptions.MaxDepth"/>.
/// </summary>
internal sealed class StructuredSerializer
{
    private readonly Agent _agent;
    private readonly StructuredCloneOptions _opt;
    private readonly bool _leaving;
    private readonly StructuredWriter _w = new();
    private readonly Dictionary<JsObject, int> _memory = new(ReferenceEqualityComparer.Instance);
    private int _next;
    private int _depth;
    private readonly List<SharedMemoryHandle> _shared = [];
    private readonly Dictionary<SharedBlock, int> _sharedIndex = new(ReferenceEqualityComparer.Instance);
    private readonly List<HostObjectState> _natives = [];
    private readonly Dictionary<JsObject, int> _transferIndex = new(ReferenceEqualityComparer.Instance);
    private readonly List<JsHostObject> _transferHosts = [];
    private readonly List<JsArrayBuffer> _transferBuffers = [];
    private readonly List<(byte Kind, string? Name, int Index)> _path = [];

    private const byte SegProp = 0;
    private const byte SegIndex = 1;
    private const byte SegMapKey = 2;
    private const byte SegMapValue = 3;
    private const byte SegSetItem = 4;
    private const byte SegCause = 5;

    private StructuredSerializer(Agent agent, StructuredCloneOptions opt, bool leaving)
    {
        _agent = agent;
        _opt = opt;
        _leaving = leaving;
    }

    internal static string NoStackMessage(int depth) =>
        "Not enough stack left on the thread: the value is nested " + depth.ToString(System.Globalization.NumberFormatInfo.InvariantInfo) + " levels deep and could not be cloned.";

    internal static SerializedValue Run(Agent agent, Realm realm, JsValue value, StructuredCloneOptions opt, bool leaving)
    {
        var s = new StructuredSerializer(agent, opt, leaving);
        return s.Serialize(value);
    }

    private SerializedValue Serialize(JsValue value)
    {
        // StructuredSerializeWithTransfer steps 1-2: the transfer list holds only transferable, distinct objects.
        if (_opt.Transfer is { } list)
        {
            foreach (JsObject t in list)
            {
                if (t is JsArrayBuffer b)
                {
                    if (b.Shared)
                    {
                        throw Fail(t, "a SharedArrayBuffer cannot be transferred: it is shared, not moved");
                    }

                    if (_transferBuffers.Contains(b))
                    {
                        throw FailText("Transfer list contains duplicate ArrayBuffer.", "list each object once");
                    }

                    _transferBuffers.Add(b);
                }
                else if (t is JsHostObject h && _opt.Host is not null)
                {
                    if (_transferIndex.ContainsKey(h))
                    {
                        throw FailText("Transfer list contains duplicate object.", "list each object once");
                    }

                    _transferIndex[h] = _transferHosts.Count;
                    _transferHosts.Add(h);
                }
                else
                {
                    throw Fail(t, "only an ArrayBuffer or a transferable platform object can be in the transfer list");
                }
            }
        }

        Value(value);

        // StructuredSerializeWithTransfer step 5: a buffer is looked at for being detached only now, after the value: what a getter threw
        // comes first, and a getter may have detached it. HTML detaches a transferred buffer without a key, so one that has a key is a
        // TypeError. All are checked before the first transfer step, so that nothing has moved when it throws.
        foreach (JsArrayBuffer b in _transferBuffers)
        {
            if (b.Detached)
            {
                throw FailText("An ArrayBuffer is detached and could not be cloned.", "the buffer in the transfer list was already transferred or detached; each buffer can be moved once");
            }

            if (!b.DetachKey.IsUndefined)
            {
                throw ArrayBuffers.NotDetachable();
            }
        }

        // StructuredSerializeWithTransfer step 6: the transfer steps run once the graph is serialized.
        var table = new List<HostObjectState>(_transferHosts.Count);
        foreach (JsHostObject h in _transferHosts)
        {
            HostObjectState state = _opt.Host!.Transfer(h) ?? throw Fail(h, "the host cannot transfer this object");
            table.Add(state);
        }

        var head = new StructuredWriter();
        head.Bytes(StructuredFormat.Magic);
        head.Byte(StructuredFormat.Version);
        head.Byte((byte)((_shared.Count > 0 ? 1 : 0) | (_natives.Count > 0 || table.Exists(static s => s.Native is not null) ? 2 : 0)));
        head.Varint((ulong)table.Count);
        var natives = new List<HostObjectState>(_natives);
        foreach (HostObjectState s in table)
        {
            WriteState(head, s, natives);
        }

        head.Bytes(_w.Written);

        foreach (JsArrayBuffer b in _transferBuffers)
        {
            b.Detach();
        }

        return new SerializedValue(head.Written.ToArray(), _shared, natives);
    }

    private static void WriteState(StructuredWriter w, HostObjectState s, List<HostObjectState> natives)
    {
        w.String(s.Tag);
        w.Varint((ulong)s.Payload.Length);
        w.Bytes(s.Payload.Span);
        if (s.Native is null)
        {
            w.Varint(0);
        }
        else
        {
            natives.Add(s);
            w.Varint((ulong)natives.Count);
        }
    }

    private void Value(JsValue v)
    {
        _agent.Tick();
        switch (v.Ref)
        {
            case null when v.IsUndefined:
                _w.Byte(StructuredFormat.Undefined);
                return;
            case JsSymbol:
                throw FailValue(v);
            case string or Rope:
                _w.String(v.AsString);
                return;
            case BigInteger b:
                _agent.ChargeWork((b.GetByteCount() >> 3) + 1, true);
                _w.Byte(StructuredFormat.BigInt);
                _w.BigInt(b);
                return;
            case JsObject o:
                Object(o);
                return;
        }

        if (v.IsNumber)
        {
            _w.Byte(StructuredFormat.Number);
            _w.Double(v.Num);
        }
        else if (v.IsNull)
        {
            _w.Byte(StructuredFormat.Null);
        }
        else
        {
            _w.Byte(v.IsTrue ? StructuredFormat.True : StructuredFormat.False);
        }
    }

    private void Object(JsObject o)
    {
        if (_memory.TryGetValue(o, out int seen))
        {
            _w.Byte(StructuredFormat.Ref);
            _w.Varint((ulong)seen);
            return;
        }

        if (o is ProxyObject || o.IsCallable)
        {
            throw Fail(o, o.IsCallable ? "functions cannot be cloned: send the data the function needs, or a name to look it up by" : "a Proxy cannot be cloned: copy it into a plain object first");
        }

        if (++_depth <= _opt.MaxDepth && !_agent.HasUnnumberedRoom("a structured clone needed more stack than the host's thread had"))
        {
            throw FailText(NoStackMessage(_depth), "clone on a thread with a larger stack, lower EngineLimits.HostStackReserve, or flatten the value");
        }

        if (_depth > _opt.MaxDepth)
        {
            throw FailText("Maximum structure depth exceeded: the value is nested more than " + _opt.MaxDepth.ToString(System.Globalization.NumberFormatInfo.InvariantInfo) + " levels deep and could not be cloned.", "flatten the value, or raise StructuredCloneOptions.MaxDepth");
        }

        try
        {
            if (_transferIndex.TryGetValue(o, out int transferSlot))
            {
                Register(o);
                _w.Byte(StructuredFormat.TransferredHostObject);
                _w.Varint((ulong)transferSlot);
                return;
            }

            switch (o)
            {
                case JsPrimitiveObject p:
                    PrimitiveObject(o, p);
                    break;
                case JsStringObject s:
                    Register(o);
                    _w.Byte(StructuredFormat.StringObject);
                    _w.String(s.Value);
                    break;
                case JsDate d:
                    Register(o);
                    _w.Byte(StructuredFormat.Date);
                    _w.Double(d.Tv);
                    break;
                case JsRegExp r:
                    Register(o);
                    _w.Byte(StructuredFormat.RegExp);
                    _w.String(r.Source);
                    _w.String(r.Flags);
                    break;
                case JsMap m:
                    Register(o);
                    _w.Byte(StructuredFormat.Map);
                    Collection(m.Table, true);
                    break;
                case JsSet s:
                    Register(o);
                    _w.Byte(StructuredFormat.Set);
                    Collection(s.Table, false);
                    break;
                case JsError e:
                    ErrorObject(e);
                    break;
                case JsArrayBuffer b:
                    Buffer(b);
                    break;
                case JsTypedArray ta:
                    TypedArrayView(ta);
                    break;
                case JsDataView dv:
                    DataViewObject(dv);
                    break;
                case JsHostObject h:
                    HostObject(h);
                    break;
                case JsArray a:
                    Register(o);
                    _w.Byte(StructuredFormat.Array);
                    _w.Varint(a.Length);
                    Properties(o);
                    break;
                default:
                    // HTML StructuredSerializeInternal: an exotic object is refused unless it is a realm's %Object.prototype%, which is copied as a plain object.
                    if (o.GetType() != typeof(JsObject) && o is not (JsArguments or ObjectPrototypeObject))
                    {
                        throw Fail(o, "this kind of object has internal state that cannot be cloned: convert it to plain data first");
                    }

                    Register(o);
                    _w.Byte(StructuredFormat.Object);
                    Properties(o);
                    break;
            }
        }
        finally
        {
            _depth--;
        }
    }

    private void Register(JsObject o) => _memory[o] = _next++;

    private void PrimitiveObject(JsObject o, JsPrimitiveObject p)
    {
        switch (o.ClassName)
        {
            case "Boolean":
                Register(o);
                _w.Byte(StructuredFormat.BooleanObject);
                _w.Byte(p.Value.IsTrue ? (byte)1 : (byte)0);
                break;
            case "Number":
                Register(o);
                _w.Byte(StructuredFormat.NumberObject);
                _w.Double(p.Value.Num);
                break;
            case "BigInt":
                Register(o);
                _w.Byte(StructuredFormat.BigIntObject);
                _w.BigInt((BigInteger)p.Value.Ref!);
                break;
            default:
                throw Fail(o, "a Symbol object cannot be cloned: use a string");
        }
    }

    /// <summary>The own enumerable string-keyed properties, in order, as (key, value) records ended by 0 (HTML: EnumerableOwnProperties then HasOwnProperty and Get).</summary>
    private void Properties(JsObject o)
    {
        var keys = new List<PropertyKey>();
        o.OwnKeys(keys);
        var names = new List<PropertyKey>(keys.Count);
        foreach (PropertyKey k in keys)
        {
            if (k.IsSymbol)
            {
                continue;
            }

            _agent.Tick();
            if (o.PeekOwnProperty(k, out PropertyDescriptor d) && d.Enumerable)
            {
                names.Add(k);
            }
        }

        foreach (PropertyKey k in names)
        {
            if (!o.HasOwnProperty(k))
            {
                continue;
            }

            JsValue v = o.Get(k);
            string key = k.String!;
            _path.Add(k.TryGetIndex(out uint idx) && o is JsArray ? (SegIndex, null, (int)Math.Min(idx, int.MaxValue)) : (SegProp, key, 0));
            _w.String(key);
            Value(v);
            _path.RemoveAt(_path.Count - 1);
        }

        _w.Byte(StructuredFormat.End);
    }

    private void Collection(OrderedTable table, bool isMap)
    {
        // The entries are copied first, so a getter or toString that runs while serializing cannot change what is written.
        List<OrderedTable.Node> nodes = table.Snapshot();
        _w.Varint((ulong)nodes.Count);
        for (int i = 0; i < nodes.Count; i++)
        {
            _path.Add((isMap ? SegMapKey : SegSetItem, null, i));
            Value(nodes[i].Key);
            _path.RemoveAt(_path.Count - 1);
            if (isMap)
            {
                _path.Add((SegMapValue, null, i));
                Value(nodes[i].Value);
                _path.RemoveAt(_path.Count - 1);
            }
        }
    }

    private void ErrorObject(JsError e)
    {
        Register(e);
        string name = "Error";
        JsValue n = e.Get("name");
        if (n.IsString && Array.IndexOf(StructuredFormat.ErrorNames, n.AsString) is var at and >= 0)
        {
            name = StructuredFormat.ErrorNames[at];
        }

        string? message = null;
        if (e.GetOwnProperty("message", out PropertyDescriptor md) && md.IsData)
        {
            message = Ops.ToStr(md.Value);
        }

        string? stack = null;
        if (e.GetOwnProperty("stack", out PropertyDescriptor sd) && sd.IsData && sd.Value.IsString)
        {
            stack = sd.Value.AsString;
        }

        bool hasCause = e.GetOwnProperty("cause", out PropertyDescriptor cd) && cd.IsData;
        _w.Byte(StructuredFormat.Error);
        _w.Byte((byte)Array.IndexOf(StructuredFormat.ErrorNames, name));
        _w.Byte((byte)((message is not null ? 1 : 0) | (stack is not null ? 2 : 0) | (hasCause ? 4 : 0)));
        if (message is not null)
        {
            _w.String(message);
        }

        if (stack is not null)
        {
            _w.String(stack);
        }

        if (hasCause)
        {
            _path.Add((SegCause, null, 0));
            Value(cd.Value);
            _path.RemoveAt(_path.Count - 1);
        }
    }

    private void Buffer(JsArrayBuffer b)
    {
        if (b.Shared)
        {
            if (!_opt.AllowSharedMemory)
            {
                throw Fail(b, "a SharedArrayBuffer cannot be stored: it only travels between running engines (serialize with AllowSharedMemory)");
            }

            Register(b);
            SharedBlock block = b.Block!;
            if (!_sharedIndex.TryGetValue(block, out int slot))
            {
                slot = _shared.Count;
                _shared.Add(new SharedMemoryHandle(block, b.MaxByteLength));
                _sharedIndex[block] = slot;
                if (_leaving)
                {
                    AtomicsBuiltin.ShareBlock(_agent, block);
                }
            }

            _w.Byte(StructuredFormat.SharedArrayBuffer);
            _w.Varint((ulong)slot);
            _w.Varint((ulong)(b.MaxByteLength + 1));
            return;
        }

        if (b.Detached)
        {
            throw FailText("An ArrayBuffer is detached and could not be cloned.", "the buffer was transferred or detached; clone it before that, or keep a copy");
        }

        Register(b);
        int len = b.ByteLength;
        _agent.ChargeWork(len >> 4, true);
        _w.Byte(StructuredFormat.ArrayBuffer);
        _w.Varint((ulong)len);
        _w.Varint((ulong)(b.MaxByteLength + 1));
        _w.Bytes(b.Data.AsSpan(0, len));
    }

    private void TypedArrayView(JsTypedArray ta)
    {
        if (ta.IsOutOfBounds)
        {
            throw ta.Buffer.Detached
                ? FailText("An ArrayBuffer is detached and could not be cloned.", "the view's buffer was transferred or detached")
                : Fail(ta, "the view lies outside its resizable buffer");
        }

        Register(ta);
        _w.Byte(StructuredFormat.TypedArray);
        _w.Byte(StructuredFormat.KindCode(ta.Kind));
        Value(JsValue.FromObject(ta.Buffer));
        _w.Varint((ulong)ta.ByteOffset);
        _w.Varint((ulong)(ta.FixedLength + 1));
    }

    private void DataViewObject(JsDataView dv)
    {
        if (dv.IsOutOfBounds)
        {
            throw dv.Buffer.Detached
                ? FailText("An ArrayBuffer is detached and could not be cloned.", "the view's buffer was transferred or detached")
                : Fail(dv, "the view lies outside its resizable buffer");
        }

        Register(dv);
        _w.Byte(StructuredFormat.DataView);
        Value(JsValue.FromObject(dv.Buffer));
        _w.Varint((ulong)dv.ByteOffset);
        _w.Varint((ulong)(dv.FixedLength + 1));
    }

    private void HostObject(JsHostObject h)
    {
        HostObjectState? state;
        try
        {
            state = _opt.Host?.Serialize(h);
        }
        catch (Exception e) when (Faults.NoteHost(e, "structured clone host"))
        {
            throw; // the filter declines: never reached
        }

        if (state is null)
        {
            throw Fail(h, _opt.Host is null ? "this is a host object and no StructuredCloneOptions.Host was given to clone it" : "the host cannot serialize this object");
        }

        Register(h);
        _w.Byte(StructuredFormat.HostObject);
        _w.String(state.Tag);
        _w.Varint((ulong)state.Payload.Length);
        _w.Bytes(state.Payload.Span);
        if (state.Native is null)
        {
            _w.Varint(0);
        }
        else
        {
            _natives.Add(state);
            _w.Varint((ulong)_natives.Count);
        }
    }

    // ---- errors -------------------------------------------------------------------------------------------------------

    private JsException FailValue(JsValue v) => Fail(v.Ref as JsObject, "symbols cannot be cloned: use a string", Ops.DisplayValue(v));

    private JsException Fail(JsObject? o, string help, string? display = null) =>
        FailText((display ?? (o is null ? "value" : Ops.DisplayValue(JsValue.FromObject(o)))) + " could not be cloned.", help);

    private JsException FailText(string message, string help) => MakeError(message, "while cloning `" + PathText() + "`", help);

    /// <summary>A DataCloneError (HTML): an Error named <c>DataCloneError</c> with code 25 and V8's message; the note and help reach the report.</summary>
    internal static JsException MakeError(string message, string note, string help)
    {
        JsError err = Agent.Current.Realm.NewError("Error", message);
        err.DefineDirect("name", JsValue.FromString("DataCloneError"), PropFlags.Hidden);
        err.DefineDirect("code", JsValue.FromNumber(25), PropFlags.Hidden);

        // The stack header was rendered with the name "Error"; it is formatted again on first read from the new name.
        err.StackPending = true;
        var info = new HostErrorInfo();
        info.Notes.Add(note);
        info.Help.Add(help);
        HostErrors.Attach(err, info);
        return new JsException(JsValue.FromObject(err));
    }

    private string PathText()
    {
        var sb = new System.Text.StringBuilder("value");
        foreach ((byte kind, string? name, int index) in _path)
        {
            switch (kind)
            {
                case SegProp:
                    if (IsIdentifier(name!))
                    {
                        sb.Append('.').Append(name);
                    }
                    else
                    {
                        sb.Append("[\"").Append(name).Append("\"]");
                    }

                    break;
                case SegIndex:
                    sb.Append('[').Append(index.ToString(System.Globalization.NumberFormatInfo.InvariantInfo)).Append(']');
                    break;
                case SegMapKey:
                    sb.Append(".<Map key #").Append(index.ToString(System.Globalization.NumberFormatInfo.InvariantInfo)).Append('>');
                    break;
                case SegMapValue:
                    sb.Append(".<Map value #").Append(index.ToString(System.Globalization.NumberFormatInfo.InvariantInfo)).Append('>');
                    break;
                case SegSetItem:
                    sb.Append(".<Set item #").Append(index.ToString(System.Globalization.NumberFormatInfo.InvariantInfo)).Append('>');
                    break;
                default:
                    sb.Append(".cause");
                    break;
            }
        }

        return sb.ToString();
    }

    private static bool IsIdentifier(string s)
    {
        if (s.Length == 0 || (s[0] is >= '0' and <= '9'))
        {
            return false;
        }

        foreach (char c in s)
        {
            if (!(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '$'))
            {
                return false;
            }
        }

        return true;
    }
}
