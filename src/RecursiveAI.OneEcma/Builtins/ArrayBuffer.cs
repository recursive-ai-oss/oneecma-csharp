using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma;

/// <summary>
/// An ArrayBuffer or SharedArrayBuffer (ECMA-262 25.1, 25.2): a block of bytes, optionally resizable. The buffer's bytes are
/// the first <see cref="ByteLength"/> of <see cref="Data"/>. The array can be longer (a growable shared buffer, or a buffer
/// the host made over part of its array), so everything bounds itself by the byte length, never by the array. A resize replaces
/// the array, which is unobservable because views refer to the buffer object, never to the array.
/// </summary>
internal sealed class JsArrayBuffer : JsObject
{
    /// <summary>The largest block the host can hold (the .NET array limit).</summary>
    internal const long MaxBlockBytes = 0x7FFFFFC7;

    internal byte[] Data;

    /// <summary>The byte length of a buffer with no <see cref="Block"/>. It changes only together with <see cref="Data"/>.</summary>
    private int _length;

    /// <summary>[[ArrayBufferMaxByteLength]], or -1 for a fixed-length buffer.</summary>
    internal long MaxByteLength = -1;

    internal bool Shared;

    internal bool Detached;

    /// <summary>
    /// For a resizable buffer over a data block of the host's: the function that <c>resize</c> calls with the new length in place of
    /// resizing, or undefined. The host changes the block.
    /// </summary>
    internal JsValue HostResize;

    /// <summary>The engine a <see cref="HostResize"/> buffer was made in, the only one that may change what it shows.</summary>
    internal ScriptEngine? HostOwner;

    /// <summary>[[ArrayBufferDetachKey]] (25.1.3.5): detaching needs the same key; undefined unless the host that made the buffer set one.</summary>
    internal JsValue DetachKey;

    /// <summary>True for a buffer made by host code (<see cref="JsRealm.NewArrayBuffer(int, int?)"/>), which script has not seen until the host hands it over.</summary>
    internal bool HostMade;

    /// <summary>
    /// The bytes of the data blocks of the buffers in <paramref name="buffers"/> that are still alive: the current length of each,
    /// none for a detached one, and a block that several SharedArrayBuffers are over once.
    /// </summary>
    internal static long LiveBytes(ConditionalWeakTable<JsArrayBuffer, object?> buffers)
    {
        long total = 0;
        HashSet<SharedBlock>? counted = null;
        foreach (KeyValuePair<JsArrayBuffer, object?> entry in buffers)
        {
            JsArrayBuffer b = entry.Key;
            if (b.Block is null || (counted ??= []).Add(b.Block))
            {
                total += b.ByteLength;
            }
        }

        return total;
    }

    private JsArrayBuffer(JsObject proto, byte[] data)
        : base(proto)
    {
        Data = data;
        _length = data.Length;

        // Counted for the realm whose code makes the buffer, where its host asked (JsRealm.TrackArrayBuffers).
        Agent.CurrentOrNull?.Realm?.TrackedBuffers?.Add(this, null);
    }

    internal override string ClassName => Shared ? "SharedArrayBuffer" : "ArrayBuffer";

    /// <summary>
    /// The memory a SharedArrayBuffer shares with the buffers other engines made from the same block (structured clone), or null for an
    /// ArrayBuffer. For a growable shared buffer <see cref="Data"/> is allocated at its maximum size and the current length lives here.
    /// </summary>
    internal SharedBlock? Block;

    internal int ByteLength => Block is null ? _length : Block.Length;

    internal bool Resizable => MaxByteLength >= 0;

    /// <summary>CreateByteDataBlock (6.2.9.1) and CreateSharedByteDataBlock: charges the memory limit before allocating.</summary>
    internal static byte[] CreateBlock(long size)
    {
        if (size > MaxBlockBytes)
        {
            throw Errors.Range("Array buffer allocation failed");
        }

        if (size == 0)
        {
            return [];
        }

        Agent.Current.Alloc(size);
        try
        {
            return new byte[size];
        }
        catch (OutOfMemoryException)
        {
            throw Errors.Range("Array buffer allocation failed");
        }
    }

    /// <summary>AllocateArrayBuffer (25.1.3.1) / AllocateSharedArrayBuffer (25.2.2.1) after the prototype is known.</summary>
    internal static JsArrayBuffer Allocate(JsObject proto, long byteLength, long maxByteLength = -1, bool shared = false)
    {
        // Step 3: byteLength > maxByteLength is checked before anything is created.
        if (maxByteLength >= 0 && byteLength > maxByteLength)
        {
            throw Errors.Range("Invalid array buffer max length");
        }

        return AllocateAfterProto(proto, byteLength, maxByteLength, shared);
    }

    private static JsArrayBuffer AllocateAfterProto(JsObject proto, long byteLength, long maxByteLength, bool shared)
    {
        if (maxByteLength > MaxBlockBytes)
        {
            // Reached only after the same checks as CreateBlock for the length itself.
            CreateBlock(byteLength);
            throw Errors.Range("Array buffer allocation failed");
        }

        if (shared)
        {
            // A growable shared buffer never moves, so another engine's view of the same bytes stays valid when it grows (25.2.5.3):
            // it is allocated at its maximum length, and only the length changes.
            byte[] bytes = CreateBlock(Math.Max(byteLength, maxByteLength));
            return new JsArrayBuffer(proto, bytes) { MaxByteLength = maxByteLength, Shared = true, Block = new SharedBlock(bytes, (int)byteLength) };
        }

        byte[] block = CreateBlock(byteLength);
        return new JsArrayBuffer(proto, block) { MaxByteLength = maxByteLength, Shared = false };
    }

    /// <summary>A SharedArrayBuffer of this realm over memory another engine (or an earlier clone) already owns.</summary>
    internal static JsArrayBuffer OverBlock(JsObject proto, SharedBlock block, long maxByteLength) =>
        new(proto, block.Bytes) { MaxByteLength = maxByteLength, Shared = true, Block = block };

    /// <summary>
    /// A fixed-length %ArrayBuffer% over the first <paramref name="length"/> bytes of an array the host already holds. The array is
    /// not copied; all of it is charged, since the buffer keeps all of it alive.
    /// </summary>
    internal static JsArrayBuffer Adopt(JsObject proto, byte[] bytes, int length, bool charge)
    {
        if (bytes.Length > MaxBlockBytes)
        {
            throw Errors.Range("Array buffer allocation failed");
        }

        if (charge)
        {
            Agent.Current.Alloc(bytes.Length);
        }

        return new JsArrayBuffer(proto, bytes) { HostMade = true, _length = length };
    }

    /// <summary>A fresh fixed-length %ArrayBuffer% of the given size (used by typed array allocation and cloning).</summary>
    internal static JsArrayBuffer NewDefault(long byteLength) =>
        AllocateAfterProto(Ops.CurrentRealm.Intrinsics["%ArrayBuffer.prototype%"], byteLength, -1, false);

    /// <summary>DetachArrayBuffer (25.1.3.5) with an undefined detach key.</summary>
    internal void Detach()
    {
        Data = [];
        _length = 0;
        Detached = true;
    }

    /// <summary>Gives a host's resizable buffer the bytes its data block has now.</summary>
    internal void Rebind(byte[] bytes, int length)
    {
        Data = bytes;
        _length = length;
    }

    /// <summary>Resizes in place (ArrayBuffer.prototype.resize, SharedArrayBuffer.prototype.grow); new bytes are zero.</summary>
    internal void ResizeTo(long newLength)
    {
        if (Block is not null)
        {
            Block.Grow((int)newLength);
            return;
        }

        if (newLength == _length)
        {
            return;
        }

        byte[] nb = CreateBlock(newLength);
        Array.Copy(Data, nb, Math.Min(newLength, _length));
        Data = nb;
        _length = nb.Length;
    }
}

internal static class ArrayBuffers
{
    private static JsValue A(ReadOnlySpan<JsValue> a, int i) => i < a.Length ? a[i] : default;

    internal static JsException Incompatible(string method, JsValue t) =>
        Errors.Type("Method " + method + " called on incompatible receiver " + (t.IsString ? t.AsString : Ops.DisplayValue(t)));

    internal static JsException Detached(string op) => Errors.Type("Cannot perform " + op + " on a detached ArrayBuffer");

    /// <summary>A buffer with a detach key, at a detach that passes none (DetachArrayBuffer 25.1.3.5). The message is V8's.</summary>
    internal static JsException NotDetachable()
    {
        JsException error = Errors.Type("ArrayBuffer is not detachable and could not be cloned.");
        var info = new HostErrorInfo();
        info.Help.Add("the host set a detach key on this buffer, so script cannot detach it; copy its bytes with `slice()` instead");
        HostErrors.Attach((JsObject)error.Value.Ref!, info);
        return error;
    }

    private static JsArrayBuffer This(JsValue t, bool shared, string method) =>
        t.Ref is JsArrayBuffer b && b.Shared == shared ? b : throw Incompatible(method, t);

    /// <summary>ToIndex with the message V8 uses for buffer sizes.</summary>
    private static long Index(JsValue v, string message)
    {
        if (v.IsUndefined)
        {
            return 0;
        }

        double n = Ops.ToIntegerOrInfinity(v);
        if (n < 0 || n > 9007199254740991d)
        {
            throw Errors.Range(message);
        }

        return (long)n;
    }

    /// <summary>GetArrayBufferMaxByteLengthOption (25.1.3.7); -1 stands for "empty".</summary>
    private static long MaxOption(JsValue options)
    {
        if (options.Ref is not JsObject o)
        {
            return -1;
        }

        JsValue m = o.Get("maxByteLength");
        return m.IsUndefined ? -1 : Index(m, "Invalid array buffer max length");
    }

    /// <summary>Relative index clamp used by slice (steps 6-13).</summary>
    internal static long Clamp(JsValue v, long len, long dflt)
    {
        if (v.IsUndefined)
        {
            return dflt;
        }

        double rel = Ops.ToIntegerOrInfinity(v);
        if (rel < 0)
        {
            return rel == double.NegativeInfinity ? 0 : (long)Math.Max(len + rel, 0);
        }

        return (long)Math.Min(rel, len);
    }

    internal static void Setup(Realm r)
    {
        SetupArrayBuffer(r);
        SetupShared(r);
    }

    private static JsArrayBuffer Create(JsObject? nt, string protoName, long byteLength, long max, bool shared)
    {
        // AllocateArrayBuffer step 3 precedes step 4's prototype lookup.
        if (max >= 0 && byteLength > max)
        {
            throw Errors.Range("Invalid array buffer max length");
        }

        JsObject proto = nt is null
            ? Ops.CurrentRealm.Intrinsics[protoName]
            : Ops.GetPrototypeFromConstructor(nt, rr => rr.Intrinsics[protoName]);
        return JsArrayBuffer.Allocate(proto, byteLength, max, shared);
    }

    private static void SetupArrayBuffer(Realm r)
    {
        var proto = r.NewObject();
        r.Intrinsics["%ArrayBuffer.prototype%"] = proto;
        NativeFunction ctor = r.Ctor("ArrayBuffer", 1, (t, a, nt) =>
        {
            if (nt is null)
            {
                throw Errors.Type("Constructor ArrayBuffer requires 'new'");
            }

            long len = Index(A(a, 0), "Invalid array buffer length");
            long max = MaxOption(A(a, 1));
            return JsValue.FromObject(Create(nt, "%ArrayBuffer.prototype%", len, max, false));
        }, proto);
        r.Getter(ctor, new PropertyKey(WellKnown.Species), "[Symbol.species]", (t, a, nt) => t);

        r.Method(ctor, "isView", 1, (t, a, nt) => Ops.Bool(A(a, 0).Ref is JsTypedArray or JsDataView));

        r.Getter(proto, "byteLength", "byteLength", (t, a, nt) =>
            Ops.Num(This(t, false, "get ArrayBuffer.prototype.byteLength").ByteLength));
        r.Getter(proto, "maxByteLength", "maxByteLength", (t, a, nt) =>
        {
            JsArrayBuffer b = This(t, false, "get ArrayBuffer.prototype.maxByteLength");
            return Ops.Num(b.Detached ? 0 : b.Resizable ? b.MaxByteLength : b.ByteLength);
        });
        r.Getter(proto, "resizable", "resizable", (t, a, nt) =>
            Ops.Bool(This(t, false, "get ArrayBuffer.prototype.resizable").Resizable));
        r.Getter(proto, "detached", "detached", (t, a, nt) =>
            Ops.Bool(This(t, false, "get ArrayBuffer.prototype.detached").Detached));

        // 25.1.6.6 ArrayBuffer.prototype.resize ( newLength )
        r.Method(proto, "resize", 1, (t, a, nt) =>
        {
            JsArrayBuffer b = t.Ref is JsArrayBuffer { Shared: false, Resizable: true } x ? x : throw Incompatible("ArrayBuffer.prototype.resize", t);
            long n = Index(A(a, 0), "ArrayBuffer.prototype.resize: Invalid length parameter");
            if (b.Detached)
            {
                throw Detached("ArrayBuffer.prototype.resize");
            }

            if (n > b.MaxByteLength)
            {
                throw Errors.Range("ArrayBuffer.prototype.resize: Invalid length parameter");
            }

            if (!b.HostResize.IsUndefined)
            {
                Ops.Call(b.HostResize, default, [Ops.Num(n)]);
                // A host that did not do it must not pass for one that did (25.1.6.6: the buffer has the new length afterwards).
                return b.ByteLength == n && !b.Detached ? default : throw Errors.Type("ArrayBuffer.prototype.resize: the buffer could not be resized");
            }

            b.ResizeTo(n);
            return default;
        });

        // 25.1.6.7 ArrayBuffer.prototype.slice ( start, end )
        r.Method(proto, "slice", 2, (t, a, nt) =>
        {
            JsArrayBuffer o = This(t, false, "ArrayBuffer.prototype.slice");
            if (o.Detached)
            {
                throw Detached("ArrayBuffer.prototype.slice");
            }

            long len = o.ByteLength;
            long first = Clamp(A(a, 0), len, 0);
            long fin = Clamp(A(a, 1), len, len);
            long newLen = Math.Max(fin - first, 0);
            JsObject c = Ops.SpeciesConstructor(o, r.Intrinsics["%ArrayBuffer%"]);
            JsValue nv = Ops.Construct(c, [Ops.Num(newLen)]) is { } no ? JsValue.FromObject(no) : default;
            if (nv.Ref is not JsArrayBuffer nb || nb.Shared)
            {
                throw Incompatible("ArrayBuffer.prototype.slice", nv);
            }

            if (nb.Detached)
            {
                throw Detached("ArrayBuffer.prototype.slice");
            }

            if (ReferenceEquals(nb, o))
            {
                throw Errors.Type("ArrayBuffer subclass returned this from species constructor");
            }

            if (nb.ByteLength < newLen)
            {
                throw Errors.Type("Species constructor returned a too small ArrayBuffer");
            }

            if (o.Detached)
            {
                throw Detached("ArrayBuffer.prototype.slice");
            }

            long cur = o.ByteLength;
            if (first < cur)
            {
                long count = Math.Min(newLen, cur - first);
                Agent.Current.Charge(count >> 4);
                Array.Copy(o.Data, first, nb.Data, 0, count);
            }

            return nv;
        });

        r.Method(proto, "transfer", 0, (t, a, nt) => CopyAndDetach(r, t, A(a, 0), true, "ArrayBuffer.prototype.transfer"));
        r.Method(proto, "transferToFixedLength", 0, (t, a, nt) => CopyAndDetach(r, t, A(a, 0), false, "ArrayBuffer.prototype.transferToFixedLength"));
        proto.DefineDirect(new PropertyKey(WellKnown.ToStringTag), Ops.Str("ArrayBuffer"), PropFlags.Configurable);
    }

    /// <summary>ArrayBufferCopyAndDetach (25.1.3.3).</summary>
    private static JsValue CopyAndDetach(Realm r, JsValue t, JsValue newLength, bool preserve, string method)
    {
        JsArrayBuffer b = This(t, false, method);
        long n = newLength.IsUndefined ? b.ByteLength : Index(newLength, "Invalid array buffer length");
        if (b.Detached)
        {
            throw Detached(method);
        }

        long max = preserve && b.Resizable ? b.MaxByteLength : -1;
        if (!b.DetachKey.IsUndefined)
        {
            throw NotDetachable();
        }

        JsArrayBuffer nb = Create(null, "%ArrayBuffer.prototype%", n, max, false);
        long copy = Math.Min(n, b.ByteLength);
        Agent.Current.Charge(copy >> 4);
        Array.Copy(b.Data, nb.Data, copy);
        b.Detach();
        return JsValue.FromObject(nb);
    }

    private static void SetupShared(Realm r)
    {
        var proto = r.NewObject();
        r.Intrinsics["%SharedArrayBuffer.prototype%"] = proto;
        NativeFunction ctor = r.Ctor("SharedArrayBuffer", 1, (t, a, nt) =>
        {
            if (nt is null)
            {
                throw Errors.Type("Constructor SharedArrayBuffer requires 'new'");
            }

            long len = Index(A(a, 0), "Invalid array buffer length");
            long max = MaxOption(A(a, 1));
            return JsValue.FromObject(Create(nt, "%SharedArrayBuffer.prototype%", len, max, true));
        }, proto);
        r.Getter(ctor, new PropertyKey(WellKnown.Species), "[Symbol.species]", (t, a, nt) => t);

        r.Getter(proto, "byteLength", "byteLength", (t, a, nt) =>
            Ops.Num(This(t, true, "get SharedArrayBuffer.prototype.byteLength").ByteLength));
        r.Getter(proto, "growable", "growable", (t, a, nt) =>
            Ops.Bool(This(t, true, "get SharedArrayBuffer.prototype.growable").Resizable));
        r.Getter(proto, "maxByteLength", "maxByteLength", (t, a, nt) =>
        {
            JsArrayBuffer b = This(t, true, "get SharedArrayBuffer.prototype.maxByteLength");
            return Ops.Num(b.Resizable ? b.MaxByteLength : b.ByteLength);
        });

        // 25.2.5.3 SharedArrayBuffer.prototype.grow ( newLength )
        r.Method(proto, "grow", 1, (t, a, nt) =>
        {
            JsArrayBuffer b = t.Ref is JsArrayBuffer { Shared: true, Resizable: true } x ? x : throw Incompatible("SharedArrayBuffer.prototype.grow", t);
            long n = Index(A(a, 0), "SharedArrayBuffer.prototype.grow: Invalid length parameter");
            if (n > b.MaxByteLength || n < b.ByteLength || n % b.Block!.GrowthStep != 0)
            {
                throw Errors.Range("SharedArrayBuffer.prototype.grow: Invalid length parameter");
            }

            b.ResizeTo(n);
            return default;
        });

        // 25.2.5.6 SharedArrayBuffer.prototype.slice ( start, end )
        r.Method(proto, "slice", 2, (t, a, nt) =>
        {
            JsArrayBuffer o = This(t, true, "SharedArrayBuffer.prototype.slice");
            long len = o.ByteLength;
            long first = Clamp(A(a, 0), len, 0);
            long fin = Clamp(A(a, 1), len, len);
            long newLen = Math.Max(fin - first, 0);
            JsObject c = Ops.SpeciesConstructor(o, r.Intrinsics["%SharedArrayBuffer%"]);
            JsObject no = Ops.Construct(c, [Ops.Num(newLen)]);
            if (no is not JsArrayBuffer { Shared: true } nb)
            {
                throw Incompatible("SharedArrayBuffer.prototype.slice", JsValue.FromObject(no));
            }

            if (ReferenceEquals(nb, o))
            {
                throw Errors.Type("SharedArrayBuffer subclass returned this from species constructor");
            }

            if (nb.ByteLength < newLen)
            {
                throw Errors.Type("Species constructor returned a too small SharedArrayBuffer");
            }

            Agent.Current.Charge(newLen >> 4);
            Array.Copy(o.Data, first, nb.Data, 0, newLen);
            return JsValue.FromObject(nb);
        });
        proto.DefineDirect(new PropertyKey(WellKnown.ToStringTag), Ops.Str("SharedArrayBuffer"), PropFlags.Configurable);
    }
}
