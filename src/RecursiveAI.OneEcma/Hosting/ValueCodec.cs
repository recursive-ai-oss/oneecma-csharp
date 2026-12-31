using RecursiveAI.OneEcma.Diagnostics;

namespace RecursiveAI.OneEcma;

/// <summary>
/// Copies a script value to and from the record log: undefined, null, booleans, numbers, strings, BigInts, arrays and plain
/// objects (cycles and shared objects included). Anything else — functions, host objects, dates, maps, promises — cannot be
/// recorded as data; the caller marks the result opaque instead.
/// </summary>
internal static class ValueCodec
{
    private const int MaxDepth = 64;
    private const int MaxNodes = 20_000;

    private static int Length(JsValue text) => text.Ref is Rope rope ? rope.Length : text.AsString.Length;

    private enum VT : byte
    {
        Undefined, Null, False, True, Number, String, BigInt, Array, Object, Ref,

        /// <summary>An object a host function or a callback already named by number (see <see cref="Recorder"/>); only written when a recorder is given.</summary>
        Handle,

        /// <summary>A number that is a whole 32-bit integer (and not negative zero), as a zigzag varint: counts, lengths and codes take one or two bytes.</summary>
        Int,
    }

    /// <summary>
    /// Charges the allocation budget for a value that has just crossed from .NET into the engine: the engine's copy and the copy
    /// the record log keeps (4 bytes per string character plus a header), BigInt digits, 16 bytes per array element, 96 per object
    /// property, and a flat 64 for anything that is not data. It looks at the same nodes <see cref="CanEncode"/> does, so a
    /// recorded run and its replay, which reads the same value back from the log, charge the same amount.
    /// </summary>
    internal static void Charge(Agent ag, JsValue v)
    {
        if (!v.IsString && !v.IsObject && !v.IsBigInt)
        {
            return;
        }

        if (v.IsString)
        {
            ag.Alloc((4L * Length(v)) + 32);
            return;
        }

        if (v.Ref is JsObject single && !IsPlain(single))
        {
            // A function or host object is one flat charge; the common DOM-style answer needs no walk.
            ag.Alloc(64);
            return;
        }

        long bytes = 0;
        // Taken while in use, and only put back when the walk ends normally and stayed small.
        ChargeWalk walk = t_chargeWalk ?? new ChargeWalk();
        t_chargeWalk = null;
        HashSet<JsObject> seen = walk.Seen;
        Stack<JsValue> pending = walk.Pending;
        List<PropertyKey> keys = walk.Keys;
        pending.Push(v);
        int nodes = 0;
        int most = 0;
        while (pending.Count > 0 && nodes++ < MaxNodes)
        {
            JsValue cur = pending.Pop();
            if (cur.IsString)
            {
                bytes += (4L * Length(cur)) + 32;
            }
            else if (cur.IsBigInt)
            {
                bytes += (8L * BigMath.Words((System.Numerics.BigInteger)cur.Ref!)) + 32;
            }
            else if (cur.IsObject)
            {
                var o = (JsObject)cur.Ref!;
                if (!seen.Add(o))
                {
                    continue;
                }

                if (!IsPlain(o))
                {
                    bytes += 64;
                    continue;
                }

                bytes += 48;
                keys.Clear();
                o.OwnKeys(keys);
                foreach (PropertyKey k in keys)
                {
                    if (k.IsSymbol || (o is JsArray && k.String == "length") || !o.GetOwnProperty(k, out PropertyDescriptor d) || d.IsAccessor)
                    {
                        continue;
                    }

                    bytes += o is JsArray ? 16 : 96 + (2L * (k.String?.Length ?? 0));
                    pending.Push(d.Value);
                }

                most = Math.Max(most, pending.Count + keys.Count);
            }
        }

        // Cleared, so that nothing here keeps an object alive; a walk of something large is dropped with its large buffers.
        if (most <= ChargeWalk.Keep && seen.Count <= ChargeWalk.Keep)
        {
            seen.Clear();
            pending.Clear();
            keys.Clear();
            t_chargeWalk = walk;
        }

        ag.Alloc(bytes);
    }

    // Nearly every object a host returns is walked here, so the collections are kept from one call to the next.
    private sealed class ChargeWalk
    {
        internal const int Keep = 256;

        internal readonly HashSet<JsObject> Seen = new(ReferenceEqualityComparer.Instance);
        internal readonly Stack<JsValue> Pending = new();
        internal readonly List<PropertyKey> Keys = [];
    }

    [ThreadStatic]
    private static ChargeWalk? t_chargeWalk;

    /// <summary>Whether the value can be written as data; with a recorder, objects it has numbered count too (written as handles).</summary>
    internal static bool CanEncode(JsValue v, Recorder? rec = null)
    {
        if (!v.IsObject)
        {
            return !v.IsSymbol;
        }

        var top = (JsObject)v.Ref!;
        if (rec is not null && Recorder.TryGetId(top, out _))
        {
            return true;
        }

        if (!IsPlain(top))
        {
            return false;
        }

        var seen = new HashSet<JsObject>(ReferenceEqualityComparer.Instance);
        int nodes = 0;
        return Check(v, seen, 0, ref nodes, rec);
    }

    private static bool Check(JsValue v, HashSet<JsObject> seen, int depth, ref int nodes, Recorder? rec)
    {
        if (!v.IsObject)
        {
            return !v.IsSymbol;
        }

        var o = (JsObject)v.Ref!;
        if (seen.Contains(o) || (rec is not null && Recorder.TryGetId(o, out _)))
        {
            return true;
        }

        if (depth > MaxDepth || ++nodes > MaxNodes || !IsPlain(o))
        {
            return false;
        }

        seen.Add(o);
        var keys = new List<PropertyKey>();
        o.OwnKeys(keys);
        foreach (PropertyKey k in keys)
        {
            if (k.IsSymbol)
            {
                continue;
            }

            if (!o.GetOwnProperty(k, out PropertyDescriptor d) || d.IsAccessor)
            {
                return false;
            }

            if (o is JsArray && k.String == "length")
            {
                continue;
            }

            if (!Check(d.Value, seen, depth + 1, ref nodes, rec))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool IsPlain(JsObject o) =>
        !o.MayDefer && ((o.GetType() == typeof(JsObject) && o.Proto is { } p && ReferenceEquals(p, Agent.Current.Realm.ObjectPrototype))
        || (o is JsArray && o.GetType() == typeof(JsArray) && ReferenceEquals(o.Proto, Agent.Current.Realm.ArrayPrototype)));

    internal static void Encode(RecordLog log, JsValue v, Recorder? rec = null)
    {
        if (!v.IsObject)
        {
            WriteScalar(log, v);
            return;
        }

        var ids = new Dictionary<JsObject, int>(ReferenceEqualityComparer.Instance);
        Write(log, v, ids, rec);
    }

    private static void WriteScalar(RecordLog log, JsValue v)
    {
        if (v.IsUndefined)
        {
            log.Byte((byte)VT.Undefined);
        }
        else if (v.IsNull)
        {
            log.Byte((byte)VT.Null);
        }
        else if (v.IsBoolean)
        {
            log.Byte((byte)(Ops.ToBoolean(v) ? VT.True : VT.False));
        }
        else if (v.IsNumber)
        {
            double d = v.AsNumber;
            int whole = (int)d;
            if (whole == d && (whole != 0 || !double.IsNegative(d)))
            {
                log.Byte((byte)VT.Int);
                log.Zigzag(whole);
            }
            else
            {
                log.Byte((byte)VT.Number);
                log.Double(d);
            }
        }
        else if (v.IsString)
        {
            log.Byte((byte)VT.String);
            // A replay reads a plain string, so the value here must be as good as one: nothing left to charge.
            log.Str((v.Ref as Rope)?.Settle() ?? v.AsString);
        }
        else if (v.IsBigInt)
        {
            log.Byte((byte)VT.BigInt);
            log.Str(((System.Numerics.BigInteger)v.Ref!).ToString(System.Globalization.NumberFormatInfo.InvariantInfo));
        }
    }

    private static void Write(RecordLog log, JsValue v, Dictionary<JsObject, int> ids, Recorder? rec)
    {
        if (!v.IsObject)
        {
            WriteScalar(log, v);
        }
        else
        {
            var o = (JsObject)v.Ref!;
            if (ids.TryGetValue(o, out int id))
            {
                log.Byte((byte)VT.Ref);
                log.Varint((ulong)id);
                return;
            }

            if (rec is not null && Recorder.TryGetId(o, out int handle))
            {
                log.Byte((byte)VT.Handle);
                log.Varint((ulong)handle);
                return;
            }

            ids[o] = ids.Count;
            var keys = new List<PropertyKey>();
            o.OwnKeys(keys);
            var entries = new List<(string, JsValue)>();
            foreach (PropertyKey k in keys)
            {
                if (k.IsSymbol || (o is JsArray && k.String == "length") || !o.GetOwnProperty(k, out PropertyDescriptor d) || !d.Enumerable)
                {
                    continue;
                }

                entries.Add((k.String!, d.Value));
            }

            if (o is JsArray)
            {
                // Arrays are written by index; a hole reads back as a hole.
                uint len = (uint)Ops.LengthOfArrayLike(o);
                log.Byte((byte)VT.Array);
                log.Varint(len);
                log.Varint((ulong)entries.Count);
                foreach ((string key, JsValue val) in entries)
                {
                    log.Varint(uint.Parse(key, System.Globalization.NumberFormatInfo.InvariantInfo));
                    Write(log, val, ids, rec);
                }
            }
            else
            {
                log.Byte((byte)VT.Object);
                log.Varint((ulong)entries.Count);
                foreach ((string key, JsValue val) in entries)
                {
                    log.Str(key);
                    Write(log, val, ids, rec);
                }
            }
        }
    }

    internal static JsValue Decode(LogReader r, Realm realm, Recorder? rec = null)
    {
        var made = new List<JsObject>();
        return Read(r, realm, made, rec);
    }

    private static JsValue Read(LogReader r, Realm realm, List<JsObject> made, Recorder? rec)
    {
        switch ((VT)r.Next())
        {
            case VT.Undefined: return default;
            case VT.Null: return JsValue.Null;
            case VT.False: return JsValue.False;
            case VT.True: return JsValue.True;
            case VT.Number: return JsValue.FromNumber(r.Double());
            case VT.Int: return JsValue.FromNumber(r.Zigzag());
            case VT.String: return JsValue.FromString(r.Str());
            case VT.BigInt: return JsValue.FromBigInt(System.Numerics.BigInteger.Parse(r.Str(), System.Globalization.NumberFormatInfo.InvariantInfo));
            case VT.Ref: return JsValue.FromObject(made[checked((int)r.Varint())]);
            case VT.Handle:
                return rec is not null ? JsValue.FromObject(rec.ById(checked((int)r.Varint()))) : throw new FormatException("The record log names an object by number where none is allowed.");
            case VT.Array:
                {
                    uint len = (uint)r.Varint();
                    JsObject arr = Ops.CreateArray([]);
                    made.Add(arr);
                    arr.Set("length", JsValue.FromNumber(len), JsValue.FromObject(arr));
                    for (ulong n = r.Varint(); n > 0; n--)
                    {
                        string key = r.Varint().ToString(System.Globalization.NumberFormatInfo.InvariantInfo);
                        arr.CreateDataPropertyOrThrow(key, Read(r, realm, made, rec));
                    }

                    return JsValue.FromObject(arr);
                }

            case VT.Object:
                {
                    JsObject o = realm.NewObject();
                    made.Add(o);
                    for (ulong n = r.Varint(); n > 0; n--)
                    {
                        string key = r.Str();
                        o.CreateDataPropertyOrThrow(key, Read(r, realm, made, rec));
                    }

                    return JsValue.FromObject(o);
                }

            default:
                throw new FormatException("Bad value in the record log.");
        }
    }

    internal static void Skip(LogReader r, int depth = 0)
    {
        if (depth > MaxDepth)
        {
            throw new FormatException("The record log nests values deeper than " + MaxDepth + " levels.");
        }

        switch ((VT)r.Next())
        {
            case VT.Number: r.Double(); break;
            case VT.Int: r.Zigzag(); break;
            case VT.String: case VT.BigInt: r.Str(); break;
            case VT.Ref: r.Varint(); break;
            case VT.Handle: r.SkipObjectNumber(); break;
            case VT.Array:
                r.Varint();
                for (ulong n = r.Varint(); n > 0; n--)
                {
                    r.Varint();
                    Skip(r, depth + 1);
                }

                break;
            case VT.Object:
                for (ulong n = r.Varint(); n > 0; n--)
                {
                    r.Str();
                    Skip(r, depth + 1);
                }

                break;
        }
    }
}
