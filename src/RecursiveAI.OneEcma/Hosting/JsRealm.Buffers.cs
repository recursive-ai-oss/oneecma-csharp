using RecursiveAI.OneEcma.Runtime;
namespace RecursiveAI.OneEcma;

/// <summary>The element type of a typed array (ECMA-262 Table 71, plus <c>Float16Array</c>).</summary>
public enum JsTypedArrayKind
{
    /// <summary><c>Int8Array</c>: signed 8-bit integers.</summary>
    Int8Array,

    /// <summary><c>Uint8Array</c>: unsigned 8-bit integers.</summary>
    Uint8Array,

    /// <summary><c>Uint8ClampedArray</c>: unsigned 8-bit integers, clamped on store.</summary>
    Uint8ClampedArray,

    /// <summary><c>Int16Array</c>.</summary>
    Int16Array,

    /// <summary><c>Uint16Array</c>.</summary>
    Uint16Array,

    /// <summary><c>Int32Array</c>.</summary>
    Int32Array,

    /// <summary><c>Uint32Array</c>.</summary>
    Uint32Array,

    /// <summary><c>Float16Array</c>.</summary>
    Float16Array,

    /// <summary><c>Float32Array</c>.</summary>
    Float32Array,

    /// <summary><c>Float64Array</c>.</summary>
    Float64Array,

    /// <summary><c>BigInt64Array</c>.</summary>
    BigInt64Array,

    /// <summary><c>BigUint64Array</c>.</summary>
    BigUint64Array,
}

/// <summary>
/// What a typed array or DataView looks at, as of now (see <see cref="JsRealm.GetViewInfo"/>). A view over a resizable buffer can
/// change between calls: read it again after anything that may run script.
/// </summary>
public readonly struct JsViewInfo
{
    internal JsViewInfo(JsObject buffer, int byteOffset, int byteLength, int length, int elementSize, JsTypedArrayKind? kind, bool isOutOfBounds, bool isLengthTracking)
    {
        Buffer = buffer;
        ByteOffset = byteOffset;
        ByteLength = byteLength;
        Length = length;
        ElementSize = elementSize;
        Kind = kind;
        IsOutOfBounds = isOutOfBounds;
        IsLengthTracking = isLengthTracking;
    }

    /// <summary>The ArrayBuffer or SharedArrayBuffer the view looks at (the view's <c>buffer</c>), detached or not.</summary>
    public JsObject Buffer { get; }

    /// <summary>The view's byte offset into <see cref="Buffer"/> ([[ByteOffset]]); unchanged when the view is out of bounds.</summary>
    public int ByteOffset { get; }

    /// <summary>The number of bytes the view covers; 0 when <see cref="IsOutOfBounds"/> (see TypedArrayByteLength and GetViewByteLength, 25.3.1.2).</summary>
    public int ByteLength { get; }

    /// <summary>The number of elements of a typed array (TypedArrayLength 10.4.5.13); 0 when out of bounds. For a DataView, the same as <see cref="ByteLength"/>.</summary>
    public int Length { get; }

    /// <summary>The bytes per element; 1 for a DataView.</summary>
    public int ElementSize { get; }

    /// <summary>The element type of a typed array, or <see langword="null"/> for a DataView.</summary>
    public JsTypedArrayKind? Kind { get; }

    /// <summary>Whether the view is a DataView.</summary>
    public bool IsDataView => Kind is null;

    /// <summary>
    /// IsTypedArrayOutOfBounds (10.4.5.14) / IsViewOutOfBounds (25.3.1.3): the buffer is detached, or it is resizable and has shrunk
    /// below what the view needs. Such a view has no bytes.
    /// </summary>
    public bool IsOutOfBounds { get; }

    /// <summary>Whether the view follows the length of a resizable buffer (created without a length).</summary>
    public bool IsLengthTracking { get; }
}

public sealed partial class JsRealm
{
    // ---- kinds of object ------------------------------------------------------------------------

    /// <summary>Whether the object is an ArrayBuffer (not a SharedArrayBuffer), detached or not.</summary>
    /// <param name="value">The object.</param>
    public static bool IsArrayBuffer(JsObject value) => value is JsArrayBuffer { Shared: false };

    /// <summary>Whether the object is a SharedArrayBuffer.</summary>
    /// <param name="value">The object.</param>
    public static bool IsSharedArrayBuffer(JsObject value) => value is JsArrayBuffer { Shared: true };

    /// <summary>Whether the object is a typed array of any element type.</summary>
    /// <param name="value">The object.</param>
    public static bool IsTypedArray(JsObject value) => value is JsTypedArray;

    /// <summary>Whether the object is a DataView.</summary>
    /// <param name="value">The object.</param>
    public static bool IsDataView(JsObject value) => value is JsDataView;

    /// <summary>
    /// Whether the object is a buffer source (Web IDL 3.2.25): an ArrayBuffer, SharedArrayBuffer, typed array or DataView. The other
    /// buffer methods accept exactly these.
    /// </summary>
    /// <param name="value">The object.</param>
    public static bool IsBufferSource(JsObject value) => HostBuffers.IsBufferSource(value);

    // ---- creating -------------------------------------------------------------------------------

    /// <summary>
    /// Starts counting the ArrayBuffers and SharedArrayBuffers made in this realm, for <see cref="LiveArrayBufferBytes"/>. Buffers
    /// made before the call are not counted, so call it right after creating the realm. Without it a realm counts nothing and pays
    /// nothing; with it each buffer costs one weak table entry. Calling it again does nothing.
    /// </summary>
    /// <exception cref="InvalidOperationException">The engine is in use on another thread.</exception>
    public void TrackArrayBuffers()
    {
        Engine.CheckThread();
        _realm.TrackedBuffers ??= new();
    }

    /// <summary>
    /// The bytes of the data blocks of this realm's buffers that the .NET garbage collector has not yet taken, among those made since
    /// <see cref="TrackArrayBuffers"/>. A buffer belongs to the realm of the constructor, method or host call that made it; buffers of
    /// other realms are not counted. Each counts its current byte length (0 once detached), and memory shared by several
    /// SharedArrayBuffers of this realm counts once. A buffer nothing refers to any more counts until it is collected, so a host that
    /// wants the reachable bytes collects first (<c>GC.Collect()</c>). The cost grows with the number of live buffers.
    /// <para>The figure depends on the garbage collector: give it to script only through a host function, whose result a recording holds.</para>
    /// </summary>
    /// <returns>The number of bytes.</returns>
    /// <exception cref="InvalidOperationException"><see cref="TrackArrayBuffers"/> was not called, or the engine is in use on another thread.</exception>
    public long LiveArrayBufferBytes()
    {
        Engine.CheckThread();
        return _realm.TrackedBuffers is { } buffers
            ? JsArrayBuffer.LiveBytes(buffers)
            : throw Faults.Usage(new InvalidOperationException("Call TrackArrayBuffers on this realm before asking for its buffer bytes."));
    }

    private JsObject ArrayBufferPrototype(bool shared) => _realm.Intrinsics[shared ? "%SharedArrayBuffer.prototype%" : "%ArrayBuffer.prototype%"];

    private static JsArrayBuffer Made(JsArrayBuffer b)
    {
        b.HostMade = true;
        return b;
    }

    /// <summary>
    /// Creates an ArrayBuffer of zeroed bytes (AllocateArrayBuffer 25.1.3.1). The bytes are charged to the engine's memory limit before
    /// they are allocated, as a script's <c>new ArrayBuffer(n)</c> is.
    /// </summary>
    /// <param name="byteLength">The length in bytes.</param>
    /// <param name="maxByteLength">When given, the buffer is resizable (25.1) and can grow to this many bytes; the maximum is reserved up front only in a SharedArrayBuffer.</param>
    /// <returns>The buffer; hand it to script as <see cref="JsValue.FromObject"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A length is negative.</exception>
    /// <exception cref="JsException">A <c>RangeError</c> when the maximum is below the length or a length is more than the engine can hold; <see cref="JsLimitException"/> when the memory limit is reached.</exception>
    public JsObject NewArrayBuffer(int byteLength, int? maxByteLength = null)
    {
        RequireReady("NewArrayBuffer");
        CheckLengths(byteLength, maxByteLength);
        return Run(() => Made(JsArrayBuffer.Allocate(ArrayBufferPrototype(false), byteLength, maxByteLength ?? -1)));
    }

    /// <summary>
    /// Creates a fixed-length ArrayBuffer over a .NET array without copying it: the buffer and the host see the same bytes. The array is
    /// charged to the memory limit. A script cannot resize the buffer, but <see cref="Detach"/> drops the engine's reference to the array.
    /// </summary>
    /// <param name="bytes">The bytes; the host must not replace the array's contents in ways script cannot expect once script has the buffer.</param>
    /// <returns>The buffer.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="bytes"/> is null.</exception>
    /// <exception cref="JsException">A <c>RangeError</c> when the array is longer than the engine can hold.</exception>
    public JsObject NewArrayBuffer(byte[] bytes)
    {
        RequireReady("NewArrayBuffer");
        ArgumentNullException.ThrowIfNull(bytes);
        return Run(() => JsArrayBuffer.Adopt(ArrayBufferPrototype(false), bytes, bytes.Length, charge: true));
    }

    /// <summary>
    /// <see cref="NewArrayBuffer(byte[])"/>, saying whether the array is charged to the memory limit. A host that has already charged
    /// the array, with <see cref="ScriptEngine.ChargeMemory"/>, passes <see langword="false"/>.
    /// </summary>
    /// <param name="bytes">The bytes, shared with the buffer and not copied.</param>
    /// <param name="charge">Whether to charge the array's length.</param>
    /// <returns>A fixed-length buffer.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="bytes"/> is null.</exception>
    /// <exception cref="JsException">A <c>RangeError</c> when the array is longer than the engine can hold.</exception>
    public JsObject NewArrayBuffer(byte[] bytes, bool charge)
    {
        RequireReady("NewArrayBuffer");
        ArgumentNullException.ThrowIfNull(bytes);
        return Run(() => JsArrayBuffer.Adopt(ArrayBufferPrototype(false), bytes, bytes.Length, charge));
    }

    /// <summary>
    /// Creates a fixed-length ArrayBuffer over the first <paramref name="length"/> bytes of a .NET array without copying them: the
    /// buffer and the host see the same bytes. Script cannot read or write the rest of the array through this buffer, and copies
    /// (<c>slice</c>, <c>transfer</c>, structured clone) hold only the first <paramref name="length"/> bytes. This lets a host keep
    /// spare room at the end of an array: to grow, <see cref="Detach"/> the buffer and make another over the same array with a larger
    /// length. <see cref="Detach"/> drops the engine's reference to the array; spans and memory the host took earlier stay as they were.
    /// The bytes past the old length are not cleared: once the buffer grows, script reads whatever the array holds there, so the
    /// host has to clear them first unless they are meant to be seen.
    /// </summary>
    /// <remarks>
    /// A replay does not run a host function again merely because it detached or made a buffer. A function that changes which
    /// buffer or length the host hands out and returns only data (a <c>grow</c> that returns a page count) must be made with
    /// <see cref="NewFunction(string, int, HostFunction, bool)"/> and <c>runAgainInReplay: true</c>, or the replay diverges.
    /// A function that runs again must make its buffer with the same bytes and length.
    /// </remarks>
    /// <param name="bytes">The array, shared with the buffer and not copied.</param>
    /// <param name="length">The buffer's length: from 0 to the length of <paramref name="bytes"/>.</param>
    /// <param name="charge">Whether to charge the whole array, not just <paramref name="length"/>, to the memory limit. A host that
    /// has already charged it, with <see cref="ScriptEngine.ChargeMemory"/>, passes <see langword="false"/>.</param>
    /// <returns>A fixed-length buffer.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="bytes"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="length"/> is negative or larger than the array.</exception>
    /// <exception cref="JsException">A <c>RangeError</c> when the array is longer than the engine can hold.</exception>
    public JsObject NewArrayBuffer(byte[] bytes, int length, bool charge)
    {
        RequireReady("NewArrayBuffer");
        ArgumentNullException.ThrowIfNull(bytes);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, bytes.Length);
        return Run(() => JsArrayBuffer.Adopt(ArrayBufferPrototype(false), bytes, length, charge));
    }

    /// <summary>
    /// Creates a resizable ArrayBuffer over the first <paramref name="length"/> bytes of a .NET array, without copying them, whose size
    /// is the host's to change: <c>resize</c> makes its own checks (detached, more than <paramref name="maxByteLength"/>) and then calls
    /// <paramref name="resize"/> with the new byte length instead of resizing. The function changes what the host holds and calls
    /// <see cref="SetArrayBufferData"/>, or throws. This is what a <c>WebAssembly.Memory</c>'s resizable buffer is.
    /// </summary>
    /// <remarks>
    /// As for <see cref="NewArrayBuffer(byte[], int, bool)"/>, a replay does not record these changes: <paramref name="resize"/>, and any
    /// host function that creates or rebinds such a buffer, must be made with <c>runAgainInReplay: true</c>.
    /// </remarks>
    /// <param name="bytes">The array, shared with the buffer.</param>
    /// <param name="length">The buffer's length: from 0 to the array's length.</param>
    /// <param name="maxByteLength">What <c>maxByteLength</c> reads; no memory is reserved for it.</param>
    /// <param name="resize">A function of the new byte length.</param>
    /// <param name="charge">Whether to charge the array to the memory limit.</param>
    /// <returns>A resizable buffer.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="bytes"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A length is negative, or <paramref name="length"/> is above the array or the maximum.</exception>
    /// <exception cref="ArgumentException"><paramref name="resize"/> is not a function.</exception>
    public JsObject NewResizableArrayBuffer(byte[] bytes, int length, long maxByteLength, JsValue resize, bool charge)
    {
        RequireReady("NewResizableArrayBuffer");
        ArgumentNullException.ThrowIfNull(bytes);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, bytes.Length);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxByteLength, length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxByteLength, MaxSafeByteLength);
        RequireResize(resize);
        return Run(() =>
        {
            JsArrayBuffer b = JsArrayBuffer.Adopt(ArrayBufferPrototype(false), bytes, length, charge);
            b.MaxByteLength = maxByteLength;
            b.HostResize = resize;
            b.HostOwner = Engine;
            return b;
        });
    }

    /// <summary>
    /// Sets the bytes and length of a buffer made by <see cref="NewResizableArrayBuffer"/>, in place: the object and every view of it
    /// stay, and views that follow the length follow the new one. The new array is not charged. A detached buffer stays detached.
    /// Like any change of what script sees, it is for the thread the engine runs on, or any thread while the engine is idle.
    /// </summary>
    /// <param name="buffer">The buffer.</param>
    /// <param name="bytes">The array, shared with the buffer.</param>
    /// <param name="length">The new length: from 0 to the array's length and the buffer's maximum.</param>
    /// <returns>False when the buffer is detached, and so was not changed.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException">The buffer is not one of <see cref="NewResizableArrayBuffer"/> of this engine.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="length"/> is negative or too large, or so is the array.</exception>
    /// <exception cref="InvalidOperationException">Another thread is inside the engine.</exception>
    public bool SetArrayBufferData(JsObject buffer, byte[] bytes, int length)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentNullException.ThrowIfNull(bytes);
        if (buffer is not JsArrayBuffer { Shared: false, HostResize.IsUndefined: false } b || b.HostOwner != Engine)
        {
            throw Faults.Usage(new ArgumentException("The object is not a resizable ArrayBuffer of this engine's host.", nameof(buffer)));
        }

        Engine.CheckThread();
        ArgumentOutOfRangeException.ThrowIfGreaterThan(bytes.Length, JsArrayBuffer.MaxBlockBytes, nameof(bytes));
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, bytes.Length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, b.MaxByteLength);
        if (b.Detached)
        {
            return false;
        }

        b.Rebind(bytes, length);
        return true;
    }

    /// <summary>
    /// Creates a fixed-length SharedArrayBuffer over the first <paramref name="byteLength"/> bytes of another's data block: the two share
    /// those bytes and the agents waiting on them. With <see cref="TryGrowSharedArrayBuffer"/> on a growable buffer the host keeps to itself,
    /// this makes the longer buffers of a shared <c>WebAssembly.Memory</c> that grew.
    /// </summary>
    /// <param name="source">A SharedArrayBuffer.</param>
    /// <param name="byteLength">The length: from 0 to the source's current length.</param>
    /// <returns>The buffer.</returns>
    /// <exception cref="ArgumentException">The source is not a SharedArrayBuffer.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The length is negative or above the source's.</exception>
    public JsObject NewSharedArrayBuffer(JsObject source, int byteLength)
    {
        RequireReady("NewSharedArrayBuffer");
        JsArrayBuffer whole = SharedSource(source);
        ArgumentOutOfRangeException.ThrowIfNegative(byteLength);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(byteLength, whole.ByteLength);
        return Run(() => Made(JsArrayBuffer.OverBlock(ArrayBufferPrototype(true), new SharedBlock(whole.Block!, byteLength), -1)));
    }

    /// <summary>
    /// Creates a growable SharedArrayBuffer over another's data block whose length is the block's at every moment. Its <c>grow</c>, here
    /// and in every engine a structured clone takes it to, lengthens the block: never past <paramref name="maxByteLength"/>, and only
    /// to a multiple of <paramref name="growthStep"/>. No host code runs, so a host reads the length back with
    /// <see cref="GetBufferByteLength"/> and keeps no copy of it.
    /// </summary>
    /// <param name="source">A SharedArrayBuffer.</param>
    /// <param name="maxByteLength">From the source's length to what its block holds: the maximum the source was created with.</param>
    /// <param name="growthStep">What a new length has to be a multiple of; it becomes the block's.</param>
    /// <returns>The buffer.</returns>
    /// <exception cref="ArgumentException">The source is not a SharedArrayBuffer.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The maximum is out of that range, or the step is not positive.</exception>
    public JsObject NewSharedArrayBuffer(JsObject source, int maxByteLength, int growthStep)
    {
        RequireReady("NewSharedArrayBuffer");
        JsArrayBuffer whole = SharedSource(source);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxByteLength, whole.ByteLength);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxByteLength, whole.Block!.Bytes.Length);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(growthStep);
        return Run(() =>
        {
            whole.Block.GrowthStep = growthStep;
            return Made(JsArrayBuffer.OverBlock(ArrayBufferPrototype(true), whole.Block, maxByteLength));
        });
    }

    /// <summary>
    /// Lengthens a SharedArrayBuffer's block by <paramref name="delta"/> bytes as one step, without script being able to intervene. The
    /// new bytes are zero. Safe against other engines growing the same block. A replay does not record it: the host function that calls
    /// it must be made with <c>runAgainInReplay: true</c>.
    /// </summary>
    /// <param name="buffer">A SharedArrayBuffer.</param>
    /// <param name="delta">How many bytes to add.</param>
    /// <param name="previousByteLength">The length before.</param>
    /// <returns>False, with nothing changed, when the buffer's maximum (its length, when it is not growable) does not allow it.</returns>
    /// <exception cref="ArgumentException">The object is not a SharedArrayBuffer.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="delta"/> is negative.</exception>
    public static bool TryGrowSharedArrayBuffer(JsObject buffer, int delta, out int previousByteLength)
    {
        JsArrayBuffer b = SharedSource(buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(delta);
        return b.Block!.TryAdd(delta, b.Resizable ? b.MaxByteLength : b.ByteLength, out previousByteLength);
    }

    // 2^53 - 1: the largest length a Number holds exactly, and so the largest maxByteLength.
    internal const long MaxSafeByteLength = (1L << 53) - 1;

    private static JsArrayBuffer SharedSource(JsObject source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source as JsArrayBuffer is { Shared: true } b
            ? b
            : throw Faults.Usage(new ArgumentException("The object is not a SharedArrayBuffer.", nameof(source)));
    }

    private static void RequireResize(JsValue resize)
    {
        if (!Ops.IsCallable(resize))
        {
            throw Faults.Usage(new ArgumentException("The resize argument is not a function.", nameof(resize)));
        }
    }

    /// <summary>Creates an ArrayBuffer holding a copy of <paramref name="bytes"/>, optionally resizable.</summary>
    /// <param name="bytes">The initial contents; the buffer's length is their length.</param>
    /// <param name="maxByteLength">When given, the buffer is resizable up to this length.</param>
    /// <returns>The buffer.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxByteLength"/> is negative.</exception>
    /// <exception cref="JsException">As for <see cref="NewArrayBuffer(int, int?)"/>.</exception>
    public JsObject NewArrayBuffer(ReadOnlySpan<byte> bytes, int? maxByteLength = null)
    {
        CheckLengths(bytes.Length, maxByteLength);
        var buffer = (JsArrayBuffer)NewArrayBuffer(bytes.Length, maxByteLength);
        bytes.CopyTo(buffer.Data);
        return buffer;
    }

    /// <summary>
    /// Creates a SharedArrayBuffer of zeroed bytes (AllocateSharedArrayBuffer 25.2.2.1), growable when <paramref name="maxByteLength"/> is given.
    /// Memory that another agent can write has no ordering a host can rely on: see <see cref="GetBytes"/>.
    /// </summary>
    /// <param name="byteLength">The length in bytes.</param>
    /// <param name="maxByteLength">The length it may grow to; the whole maximum is allocated and charged now.</param>
    /// <returns>The buffer.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A length is negative.</exception>
    /// <exception cref="JsException">As for <see cref="NewArrayBuffer(int, int?)"/>.</exception>
    public JsObject NewSharedArrayBuffer(int byteLength, int? maxByteLength = null)
    {
        RequireReady("NewSharedArrayBuffer");
        CheckLengths(byteLength, maxByteLength);
        return Run(() => Made(JsArrayBuffer.Allocate(ArrayBufferPrototype(true), byteLength, maxByteLength ?? -1, shared: true)));
    }

    private static void CheckLengths(int byteLength, int? maxByteLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(byteLength);
        if (maxByteLength is { } m)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(m);
        }
    }

    /// <summary>
    /// Creates a typed array over a buffer, as <c>new Uint8Array(buffer, byteOffset, length)</c> does (InitializeTypedArrayFromArrayBuffer
    /// 23.2.5.1.3): the offset must be a multiple of the element size; without a length the view runs to the end of the buffer, and over a
    /// resizable buffer it tracks the buffer's length.
    /// </summary>
    /// <param name="kind">The element type.</param>
    /// <param name="buffer">An ArrayBuffer or SharedArrayBuffer.</param>
    /// <param name="byteOffset">The offset of the first element in the buffer.</param>
    /// <param name="length">The number of elements, or <see langword="null"/> for the rest of the buffer.</param>
    /// <returns>The view; its <c>buffer</c> is <paramref name="buffer"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="buffer"/> is not an ArrayBuffer or SharedArrayBuffer, or <paramref name="kind"/> is not a defined kind.</exception>
    /// <exception cref="JsException">A <c>RangeError</c> or <c>TypeError</c> with the message the script constructor gives (misaligned offset, out of range, detached buffer).</exception>
    public JsObject NewTypedArray(JsTypedArrayKind kind, JsObject buffer, int byteOffset = 0, int? length = null)
    {
        RequireReady("NewTypedArray");
        ArgumentNullException.ThrowIfNull(buffer);
        if (buffer is not JsArrayBuffer)
        {
            throw Faults.Usage(new ArgumentException("The object is not an ArrayBuffer or SharedArrayBuffer.", nameof(buffer)));
        }

        ArgumentOutOfRangeException.ThrowIfNegative(byteOffset);
        return Run(() =>
        {
            JsObject view = Ops.Construct(TypedArrayConstructor(kind), ViewArguments(buffer, byteOffset, length));
            ((JsTypedArray)view).HostMade = true;
            return view;
        });
    }

    /// <summary>Creates a typed array with a new zeroed buffer of its own, as <c>new Uint8Array(length)</c> does.</summary>
    /// <param name="kind">The element type.</param>
    /// <param name="length">The number of elements.</param>
    /// <returns>The view.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="length"/> is negative.</exception>
    /// <exception cref="JsException">A <c>RangeError</c> when the length is more than the engine can hold; <see cref="JsLimitException"/> at the memory limit.</exception>
    public JsObject NewTypedArray(JsTypedArrayKind kind, int length)
    {
        RequireReady("NewTypedArray");
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        return Run(() =>
        {
            JsObject view = Ops.Construct(TypedArrayConstructor(kind), [JsValue.FromNumber(length)]);
            var typed = (JsTypedArray)view;
            typed.HostMade = true;
            typed.Buffer.HostMade = true;
            return view;
        });
    }

    private static JsValue[] ViewArguments(JsObject buffer, int byteOffset, int? length) => length is { } n
        ? [JsValue.FromObject(buffer), JsValue.FromNumber(byteOffset), JsValue.FromNumber(n)]
        : [JsValue.FromObject(buffer), JsValue.FromNumber(byteOffset)];

    private JsObject TypedArrayConstructor(JsTypedArrayKind kind)
    {
        if (!Enum.IsDefined(kind))
        {
            throw Faults.Usage(new ArgumentException("Not a typed array kind.", nameof(kind)));
        }

        return (JsObject)_realm.Intrinsics["%" + ElementIo.Names[(int)kind] + "%"];
    }

    /// <summary>
    /// Creates a DataView over a buffer, as <c>new DataView(buffer, byteOffset, byteLength)</c> does (25.3.2.1). Without a length the view
    /// runs to the end of the buffer, and over a resizable buffer it tracks the buffer's length.
    /// </summary>
    /// <param name="buffer">An ArrayBuffer or SharedArrayBuffer.</param>
    /// <param name="byteOffset">The offset of the view in the buffer.</param>
    /// <param name="byteLength">The length of the view in bytes, or <see langword="null"/> for the rest of the buffer.</param>
    /// <returns>The view.</returns>
    /// <exception cref="ArgumentException"><paramref name="buffer"/> is not an ArrayBuffer or SharedArrayBuffer.</exception>
    /// <exception cref="JsException">A <c>RangeError</c> or <c>TypeError</c> with the script constructor's message.</exception>
    public JsObject NewDataView(JsObject buffer, int byteOffset = 0, int? byteLength = null)
    {
        RequireReady("NewDataView");
        ArgumentNullException.ThrowIfNull(buffer);
        if (buffer is not JsArrayBuffer)
        {
            throw Faults.Usage(new ArgumentException("The object is not an ArrayBuffer or SharedArrayBuffer.", nameof(buffer)));
        }

        ArgumentOutOfRangeException.ThrowIfNegative(byteOffset);
        return Run(() =>
        {
            JsObject view = Ops.Construct((JsObject)_realm.Intrinsics["%DataView%"], ViewArguments(buffer, byteOffset, byteLength));
            ((JsDataView)view).HostMade = true;
            return view;
        });
    }

    // ---- inspecting -----------------------------------------------------------------------------

    private static JsArrayBuffer BufferOfSource(JsObject value, string parameter)
    {
        ArgumentNullException.ThrowIfNull(value);
        return HostBuffers.BufferOf(value) ?? throw Faults.Usage(new ArgumentException("The object is not an ArrayBuffer, SharedArrayBuffer, typed array or DataView.", parameter));
    }

    /// <summary>Whether the buffer (or the buffer a view looks at) is detached (DetachArrayBuffer 25.1.3.5). A SharedArrayBuffer never is.</summary>
    /// <param name="value">A buffer source.</param>
    /// <exception cref="ArgumentException">The object is not a buffer source.</exception>
    public static bool IsDetached(JsObject value) => BufferOfSource(value, nameof(value)).Detached;

    /// <summary>Whether the buffer (or the buffer a view looks at) is a SharedArrayBuffer: Web IDL's <c>[AllowShared]</c> asks this.</summary>
    /// <param name="value">A buffer source.</param>
    /// <exception cref="ArgumentException">The object is not a buffer source.</exception>
    public static bool IsShared(JsObject value) => BufferOfSource(value, nameof(value)).Shared;

    /// <summary>Whether the buffer (or the buffer a view looks at) is resizable (ArrayBuffer) or growable (SharedArrayBuffer).</summary>
    /// <param name="value">A buffer source.</param>
    /// <exception cref="ArgumentException">The object is not a buffer source.</exception>
    public static bool IsResizable(JsObject value) => BufferOfSource(value, nameof(value)).Resizable;

    /// <summary>The current length in bytes of a buffer (0 once detached), or of the buffer a view looks at; for the bytes a view covers see <see cref="GetViewInfo"/>.</summary>
    /// <param name="value">A buffer source.</param>
    /// <exception cref="ArgumentException">The object is not a buffer source.</exception>
    public static int GetBufferByteLength(JsObject value) => BufferOfSource(value, nameof(value)).ByteLength;

    /// <summary>The largest length a resizable buffer can be resized to, or its length when it is fixed (0 once detached).</summary>
    /// <param name="value">A buffer source.</param>
    /// <exception cref="ArgumentException">The object is not a buffer source.</exception>
    public static int GetMaxByteLength(JsObject value)
    {
        JsArrayBuffer b = BufferOfSource(value, nameof(value));
        return b.Detached ? 0 : b.Resizable ? (int)Math.Min(b.MaxByteLength, int.MaxValue) : b.ByteLength;
    }

    /// <summary>
    /// Describes a typed array or DataView: its buffer, offset, byte length, element type and length, with out-of-bounds and
    /// length-tracking views handled as ECMA-262 says (an out-of-bounds view reports length 0 and <see cref="JsViewInfo.IsOutOfBounds"/>).
    /// </summary>
    /// <param name="view">A typed array or DataView.</param>
    /// <returns>The state of the view now.</returns>
    /// <exception cref="ArgumentException">The object is not a typed array or DataView.</exception>
    public static JsViewInfo GetViewInfo(JsObject view)
    {
        ArgumentNullException.ThrowIfNull(view);
        switch (view)
        {
            case JsTypedArray t:
                return new JsViewInfo(t.Buffer, t.ByteOffset, t.ByteLength, t.Length, t.ElementSize, (JsTypedArrayKind)t.Kind, t.IsOutOfBounds, t.LengthTracking);
            case JsDataView d:
                int bytes = d.IsOutOfBounds ? 0 : d.ViewByteLength;
                return new JsViewInfo(d.Buffer, d.ByteOffset, bytes, bytes, 1, null, d.IsOutOfBounds, d.FixedLength < 0);
            default:
                throw Faults.Usage(new ArgumentException("The object is not a typed array or DataView.", nameof(view)));
        }
    }

    // ---- bytes ----------------------------------------------------------------------------------

    /// <summary>
    /// The bytes of a buffer, or exactly the bytes a typed array or DataView covers (its [[ByteOffset]] through its byte length), without
    /// copying. The span is the engine's own memory: it is valid until script or the host can run (resize, transfer, detach and a
    /// <c>grow</c> replace or drop the block), so read it and let it go. For a SharedArrayBuffer another agent may write the bytes
    /// while they are read; the host reads them as it would any shared memory and no ordering is promised.
    /// </summary>
    /// <param name="value">A buffer source.</param>
    /// <returns>The bytes.</returns>
    /// <exception cref="ArgumentException">The object is not a buffer source.</exception>
    /// <exception cref="JsException">A <c>TypeError</c> when the buffer is detached or the view is out of bounds, naming which.</exception>
    public ReadOnlySpan<byte> GetBytes(JsObject value)
    {
        _ = BufferOfSource(value, nameof(value));
        return Run(() => HostBuffers.Memory(value)).Span;
    }

    /// <summary>
    /// As <see cref="GetBytes"/> but writable, for a host function that fills a buffer script passed it (<c>crypto.getRandomValues</c>) and
    /// returns it. Take the span of the object script gave you, not of its <c>buffer</c>. The engine logs the bytes when the host function
    /// ends, so a replay of the run (which does not run the function) reproduces the write. Outside a host function the engine cannot
    /// see the write and the run stops being replayable: use <see cref="WriteBytes"/> there.
    /// </summary>
    /// <param name="value">A buffer source.</param>
    /// <returns>The bytes.</returns>
    /// <exception cref="ArgumentException">The object is not a buffer source.</exception>
    /// <exception cref="JsException">A <c>TypeError</c> when the buffer is detached or the view is out of bounds.</exception>
    public Span<byte> GetWritableBytes(JsObject value) => GetWritableMemory(value).Span;

    /// <summary>
    /// As <see cref="GetWritableBytes"/> but as <see cref="Memory{T}"/>, for code that cannot hold a span. The same lifetime rule holds:
    /// the memory is the block the buffer has now, and what is written after the host function returns is not logged.
    /// </summary>
    /// <param name="value">A buffer source.</param>
    /// <returns>The bytes.</returns>
    /// <exception cref="ArgumentException">The object is not a buffer source.</exception>
    /// <exception cref="JsException">A <c>TypeError</c> when the buffer is detached or the view is out of bounds.</exception>
    public Memory<byte> GetWritableMemory(JsObject value)
    {
        _ = BufferOfSource(value, nameof(value));
        Memory<byte> memory = Run(() => HostBuffers.Memory(value));
        Engine.NoteWritable(value);
        return memory;
    }

    /// <summary>
    /// Copies bytes into a buffer or the bytes a view covers, starting at <paramref name="offset"/>. Unlike a writable span it is an
    /// operation of the record log, so it is replayed wherever the host makes it (also from a task's continuation or between entry calls).
    /// </summary>
    /// <param name="target">A buffer source.</param>
    /// <param name="source">The bytes to copy.</param>
    /// <param name="offset">Where in the target's bytes the first byte goes.</param>
    /// <exception cref="ArgumentException">The object is not a buffer source.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="offset"/> is negative.</exception>
    /// <exception cref="JsException">A <c>TypeError</c> when the buffer is detached or the view is out of bounds; a <c>RangeError</c> when the bytes do not fit.</exception>
    public void WriteBytes(JsObject target, ReadOnlySpan<byte> source, int offset = 0)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        _ = BufferOfSource(target, nameof(target));
        Engine.HostOp(OpKind.WriteBytes, new OpArgs { Realm = Index, A = JsValue.FromObject(target), Offset = offset, Data = source.ToArray() });
    }

    // ---- detaching ------------------------------------------------------------------------------

    /// <summary>
    /// Sets the detach key of a buffer the host made (ECMA-262 25.1.3.5 [[ArrayBufferDetachKey]]): from then on only a call that passes the same
    /// value to <see cref="Detach"/> can detach it; script's <c>transfer</c>, <c>transferToFixedLength</c> and a structured clone that lists the buffer
    /// for transfer throw a <c>TypeError</c>.
    /// </summary>
    /// <param name="buffer">An ArrayBuffer.</param>
    /// <param name="key">The key; compared with SameValue.</param>
    /// <exception cref="ArgumentException">The object is not an ArrayBuffer.</exception>
    public static void SetDetachKey(JsObject buffer, JsValue key)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (buffer is not JsArrayBuffer { Shared: false } b)
        {
            throw Faults.Usage(new ArgumentException("The object is not an ArrayBuffer.", nameof(buffer)));
        }

        b.DetachKey = key;
    }

    /// <summary>
    /// DetachArrayBuffer (25.1.3.5), as HTML's structured clone transfer does it: the buffer's block is dropped, <c>byteLength</c> reads 0, and
    /// every view over it is out of bounds (a typed array's <c>length</c> is 0, a method that needs its bytes throws a <c>TypeError</c>). Detaching a
    /// detached buffer does nothing. The detach is an operation of the record log.
    /// </summary>
    /// <param name="buffer">An ArrayBuffer (not a SharedArrayBuffer).</param>
    /// <param name="detachKey">The key set with <see cref="SetDetachKey"/>; undefined when none was.</param>
    /// <exception cref="ArgumentException">The object is not an ArrayBuffer.</exception>
    /// <exception cref="JsException">A <c>TypeError</c> when the key does not match.</exception>
    public void Detach(JsObject buffer, JsValue detachKey = default)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (buffer is not JsArrayBuffer { Shared: false })
        {
            throw Faults.Usage(new ArgumentException("The object is not an ArrayBuffer.", nameof(buffer)));
        }

        Engine.HostOp(OpKind.Detach, new OpArgs { Realm = Index, A = JsValue.FromObject(buffer), B = detachKey });
    }
}
