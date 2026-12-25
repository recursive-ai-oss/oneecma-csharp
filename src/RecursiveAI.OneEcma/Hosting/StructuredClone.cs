using RecursiveAI.OneEcma.Runtime;
namespace RecursiveAI.OneEcma;

/// <summary>
/// Memory that a SharedArrayBuffer shares between engines. A <see cref="SerializedValue"/> that contains a SharedArrayBuffer carries one
/// of these; every engine that deserializes it gets a buffer over the same bytes.
/// </summary>
public sealed class SharedMemoryHandle
{
    internal SharedMemoryHandle(SharedBlock block, long maxByteLength)
    {
        Block = block;
        MaxByteLength = maxByteLength;
    }

    internal SharedBlock Block { get; }

    internal long MaxByteLength { get; }

    /// <summary>The current length of the memory in bytes (a growable buffer may be longer later).</summary>
    public int ByteLength => Block.Length;
}

/// <summary>
/// What a host's platform object (a MessagePort, an ImageBitmap, a stream, ...) turns into when it is serialized or transferred: a tag the
/// receiving host recognises, a payload of plain bytes, and optionally a live native object that cannot be written as bytes.
/// </summary>
public sealed class HostObjectState
{
    /// <summary>Creates the state of one platform object.</summary>
    /// <param name="tag">A name that identifies the kind of object to the receiving host; part of the persisted encoding.</param>
    /// <param name="payload">Bytes that describe the object; part of the persisted encoding. May be empty.</param>
    /// <param name="native">A live object that travels with the message but is not written to the bytes (a port's channel end, a GPU handle). A value that has one cannot be persisted.</param>
    /// <exception cref="ArgumentNullException"><paramref name="tag"/> is <see langword="null"/>.</exception>
    public HostObjectState(string tag, ReadOnlyMemory<byte> payload = default, object? native = null)
    {
        ArgumentNullException.ThrowIfNull(tag);
        Tag = tag;
        Payload = payload;
        Native = native;
    }

    /// <summary>The kind of platform object.</summary>
    public string Tag { get; }

    /// <summary>The bytes that describe the object.</summary>
    public ReadOnlyMemory<byte> Payload { get; }

    /// <summary>The live object that travels beside the bytes, or <see langword="null"/>.</summary>
    public object? Native { get; }
}

/// <summary>
/// The host's part of structured cloning (HTML "StructuredSerializeInternal" for platform objects): which host objects can be serialized or
/// transferred, and how they come back in the receiving engine. Only <see cref="JsHostObject"/> values (objects the host made with
/// <see cref="JsRealm.NewHostObject"/>, <see cref="JsRealm.Wrap"/> or an <c>[JsExport]</c> binding) reach it; every other object
/// is handled by the engine. Every method has a default that refuses the object, so a host overrides only what it supports.
/// </summary>
public interface IStructuredCloneHost
{
    /// <summary>The serialization steps of a [Serializable] platform object.</summary>
    /// <param name="platformObject">The object being cloned.</param>
    /// <returns>Its state, or <see langword="null"/> when the object cannot be cloned (the clone then fails with a DataCloneError).</returns>
    HostObjectState? Serialize(JsHostObject platformObject) => null;

    /// <summary>
    /// The transfer steps of a [Transferable] platform object. The object must be left unusable (a port disentangled, a bitmap closed): it
    /// moves to the receiver rather than being copied.
    /// </summary>
    /// <param name="platformObject">The object in the transfer list.</param>
    /// <returns>Its state, or <see langword="null"/> when the object cannot be transferred.</returns>
    HostObjectState? Transfer(JsHostObject platformObject) => null;

    /// <summary>The deserialization steps: recreates a cloned platform object in the receiving realm.</summary>
    /// <param name="state">What <see cref="Serialize"/> returned (or its persisted bytes, with <see cref="HostObjectState.Native"/> null).</param>
    /// <param name="realm">The realm that receives the object.</param>
    /// <returns>The new object, or <see langword="null"/> when the state is not understood (the clone then fails with a DataCloneError).</returns>
    JsObject? Deserialize(HostObjectState state, JsRealm realm) => null;

    /// <summary>The transfer-receiving steps: recreates a transferred platform object in the receiving realm.</summary>
    /// <param name="state">What <see cref="Transfer"/> returned.</param>
    /// <param name="realm">The realm that receives the object.</param>
    /// <returns>The new object, or <see langword="null"/> when the state is not understood.</returns>
    JsObject? ReceiveTransfer(HostObjectState state, JsRealm realm) => null;
}

/// <summary>Options for <see cref="ScriptEngine.Serialize"/>, <see cref="ScriptEngine.Deserialize(SerializedValue, StructuredCloneOptions?)"/> and <see cref="ScriptEngine.Clone"/>.</summary>
public sealed class StructuredCloneOptions
{
    /// <summary>
    /// Objects that move instead of being copied (the <c>transfer</c> list of <c>postMessage</c>). An ArrayBuffer is detached in the sending engine
    /// once the value is serialized; a platform object goes through <see cref="IStructuredCloneHost.Transfer"/>. Default: none.
    /// </summary>
    public IReadOnlyList<JsObject>? Transfer { get; set; }

    /// <summary>The host's handling of platform objects. Default: none, so a platform object fails to clone.</summary>
    public IStructuredCloneHost? Host { get; set; }

    /// <summary>
    /// Whether a SharedArrayBuffer may be part of the value (<c>postMessage</c> within an agent cluster). Set it to false for values that are persisted
    /// (IndexedDB), as the HTML standard does: a SharedArrayBuffer then fails to clone. Default: true.
    /// </summary>
    public bool AllowSharedMemory { get; set; } = true;

    /// <summary>The deepest nesting of objects the serializer and the deserializer follow. Default 1000; deeper data fails with a DataCloneError rather than overflowing the stack.</summary>
    public int MaxDepth { get; set; } = 1000;
}

/// <summary>
/// A value in the engine-independent form of structured serialization (HTML "StructuredSerializeInternal"): plain bytes in the versioned
/// encoding described in <c>docs/structured-clone.md</c>, plus the things that cannot be bytes: shared memory and the live native objects of
/// platform objects. It belongs to no engine and any engine can deserialize it, on any thread, any number of times.
/// </summary>
public sealed class SerializedValue
{
    /// <summary>The newest encoding version this library writes and reads.</summary>
    public const int CurrentFormatVersion = 1;

    private readonly byte[] _bytes;

    internal SerializedValue(byte[] bytes, IReadOnlyList<SharedMemoryHandle> shared, IReadOnlyList<HostObjectState> natives)
    {
        _bytes = bytes;
        SharedMemory = shared;
        HostNatives = natives;
    }

    /// <summary>The encoding. Everything but <see cref="SharedMemory"/> and the natives of platform objects is in these bytes, and a value without those can be stored and read back later.</summary>
    public ReadOnlyMemory<byte> Bytes => _bytes;

    /// <summary>The format version of <see cref="Bytes"/>.</summary>
    public int FormatVersion => _bytes[4];

    /// <summary>The shared memory the value refers to, in the order the encoding numbers it.</summary>
    public IReadOnlyList<SharedMemoryHandle> SharedMemory { get; }

    /// <summary>Platform objects whose state carries a live native object, in the order the encoding numbers them.</summary>
    internal IReadOnlyList<HostObjectState> HostNatives { get; }

    /// <summary>True when <see cref="Bytes"/> alone is enough to rebuild the value: no shared memory and no live native objects.</summary>
    public bool IsPersistable => SharedMemory.Count == 0 && HostNatives.Count == 0;

    /// <summary>Copies the encoding, for storage.</summary>
    /// <returns>The bytes.</returns>
    /// <exception cref="InvalidOperationException">The value refers to shared memory or to live native objects (<see cref="IsPersistable"/> is false).</exception>
    public byte[] ToArray()
    {
        if (!IsPersistable)
        {
            throw Faults.Usage(new InvalidOperationException("This value refers to shared memory or to live host objects, so it cannot be written as bytes. Serialize with StructuredCloneOptions.AllowSharedMemory = false to refuse shared memory."));
        }

        return (byte[])_bytes.Clone();
    }

    /// <summary>Reads a value back from its stored bytes.</summary>
    /// <param name="bytes">What <see cref="ToArray"/> returned.</param>
    /// <returns>The value, ready for <see cref="ScriptEngine.Deserialize(SerializedValue, StructuredCloneOptions?)"/>.</returns>
    /// <exception cref="FormatException">The bytes are not a serialized value, or are damaged.</exception>
    /// <exception cref="NotSupportedException">The bytes are in a newer format version than <see cref="CurrentFormatVersion"/>.</exception>
    public static SerializedValue FromBytes(ReadOnlySpan<byte> bytes)
    {
        StructuredFormat.CheckHeader(bytes);
        return new SerializedValue(bytes.ToArray(), [], []);
    }
}

public sealed partial class ScriptEngine
{
    /// <summary>
    /// Serializes a value into the engine-independent form (HTML StructuredSerializeWithTransfer): primitives, plain objects, arrays, Date, RegExp, Map,
    /// Set, Error types, ArrayBuffer (resizable too), typed arrays, DataView, BigInt, wrapper objects and platform objects through the host hook, with cycles
    /// and shared references kept. Getters run, as in the standard.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="options">Transfer list, host hook and limits; <see langword="null"/> means defaults.</param>
    /// <returns>The serialized form.</returns>
    /// <exception cref="JsException">The value cannot be cloned: a function, symbol, Proxy, Promise or other object with internal state, a detached buffer, or a nesting deeper than <see cref="StructuredCloneOptions.MaxDepth"/>. The error is a <c>DataCloneError</c> whose message is V8's (<c>#&lt;Object&gt; could not be cloned.</c>) and whose report names the path of the offending value.</exception>
    /// <exception cref="JsLimitException">A resource limit ended the run.</exception>
    /// <exception cref="InvalidOperationException">Called from a thread the engine does not belong to.</exception>
    /// <remarks>Sharing a SharedArrayBuffer ends the engine's replayability: the other engines' writes are not in its record log.</remarks>
    public SerializedValue Serialize(JsValue value, StructuredCloneOptions? options = null) => SerializeCore(value, options, true);

    internal SerializedValue SerializeCore(JsValue value, StructuredCloneOptions? options, bool leaving) =>
        Guard(() => StructuredSerializer.Run(_agent, _realm, value, options ?? new StructuredCloneOptions(), leaving), default);

    /// <summary>Rebuilds a value in this engine's main realm from its serialized form (HTML StructuredDeserialize).</summary>
    /// <param name="data">A value from <see cref="Serialize"/> of any engine, or read with <see cref="SerializedValue.FromBytes"/>.</param>
    /// <param name="options">The host hook and limits; <see langword="null"/> means defaults.</param>
    /// <returns>The new value.</returns>
    /// <exception cref="JsException">The data is damaged, or a platform object could not be rebuilt (a DataCloneError).</exception>
    /// <exception cref="JsLimitException">A resource limit ended the run.</exception>
    /// <remarks>A value that contains shared memory ends the engine's replayability, like sending it does.</remarks>
    public JsValue Deserialize(SerializedValue data, StructuredCloneOptions? options = null) => MainRealm.Deserialize(data, options);

    /// <summary>Like <see cref="Deserialize(SerializedValue, StructuredCloneOptions?)"/>, and also returns the platform objects that arrived through the transfer list.</summary>
    /// <param name="data">The serialized value.</param>
    /// <param name="transferred">The transferred platform objects, in transfer-list order (the <c>ports</c> of a message event).</param>
    /// <param name="options">The host hook and limits.</param>
    /// <returns>The new value.</returns>
    public JsValue Deserialize(SerializedValue data, out IReadOnlyList<JsObject> transferred, StructuredCloneOptions? options = null) => MainRealm.Deserialize(data, out transferred, options);

    /// <summary>The <c>structuredClone(value, { transfer })</c> of the HTML standard: serializes and deserializes in this engine.</summary>
    /// <param name="value">The value.</param>
    /// <param name="options">Transfer list and host hook.</param>
    /// <returns>An independent copy.</returns>
    /// <exception cref="JsException">The value cannot be cloned (see <see cref="Serialize"/>).</exception>
    public JsValue Clone(JsValue value, StructuredCloneOptions? options = null)
    {
        SerializedValue s = SerializeCore(value, options, false);
        return MainRealm.DeserializeCore(s, out _, options, false);
    }
}

public sealed partial class JsRealm
{
    /// <summary>Rebuilds a value in this realm from its serialized form (HTML StructuredDeserialize); objects get this realm's intrinsics.</summary>
    /// <param name="data">The serialized value.</param>
    /// <param name="options">The host hook and limits; <see langword="null"/> means defaults.</param>
    /// <returns>The new value.</returns>
    /// <exception cref="JsException">The data is damaged, or a platform object could not be rebuilt (a DataCloneError).</exception>
    public JsValue Deserialize(SerializedValue data, StructuredCloneOptions? options = null) => DeserializeCore(data, out _, options, true);

    /// <summary>Like <see cref="Deserialize(SerializedValue, StructuredCloneOptions?)"/>, and also returns the platform objects that arrived through the transfer list.</summary>
    /// <param name="data">The serialized value.</param>
    /// <param name="transferred">The transferred platform objects, in transfer-list order.</param>
    /// <param name="options">The host hook and limits.</param>
    /// <returns>The new value.</returns>
    public JsValue Deserialize(SerializedValue data, out IReadOnlyList<JsObject> transferred, StructuredCloneOptions? options = null) => DeserializeCore(data, out transferred, options, true);

    internal JsValue DeserializeCore(SerializedValue data, out IReadOnlyList<JsObject> transferred, StructuredCloneOptions? options, bool arriving)
    {
        ArgumentNullException.ThrowIfNull(data);
        IReadOnlyList<JsObject> got = [];
        JsValue v = Run(() => StructuredDeserializer.Run(Engine.AgentInternal, _realm, data, options ?? new StructuredCloneOptions(), arriving, this, out got));
        if (arriving)
        {
            Engine.AgentInternal.Recorder?.NoteMessage(v, data);
        }
        transferred = got;
        return v;
    }
}
