using RecursiveAI.OneEcma.Runtime;
namespace RecursiveAI.OneEcma;

/// <summary>
/// What host code may do with ArrayBuffer, SharedArrayBuffer, typed array and DataView objects: find the bytes a buffer source
/// stands for (Web IDL 3.2.25), write into them, detach them. The rules are the spec's: a detached buffer and an out-of-bounds view
/// (IsTypedArrayOutOfBounds 10.4.5.14, IsViewOutOfBounds 25.3.1.3) have no bytes to give.
/// </summary>
internal static class HostBuffers
{
    internal static bool IsBufferSource(JsObject o) => o is JsArrayBuffer or JsTypedArray or JsDataView;

    internal static JsArrayBuffer? BufferOf(JsObject o) => o switch
    {
        JsArrayBuffer b => b,
        JsTypedArray t => t.Buffer,
        JsDataView d => d.Buffer,
        _ => null,
    };

    internal static bool IsHostMade(JsObject o) => o switch
    {
        JsArrayBuffer b => b.HostMade,
        JsTypedArray t => t.HostMade,
        JsDataView d => d.HostMade,
        _ => false,
    };

    /// <summary>
    /// The block, start and length of the bytes the object stands for. False, with the reason as a TypeError message, for a detached
    /// buffer or an out-of-bounds view. Everything else about the object is the caller's to check.
    /// </summary>
    internal static bool TryRange(JsObject o, out byte[] data, out int start, out int count, out string problem)
    {
        problem = string.Empty;
        switch (o)
        {
            case JsArrayBuffer b:
                data = b.Data;
                start = 0;
                count = b.ByteLength;
                if (b.Detached)
                {
                    problem = "Cannot access the bytes of a detached " + b.ClassName;
                    return false;
                }

                return true;
            case JsTypedArray t:
                data = t.Buffer.Data;
                start = t.ByteOffset;
                count = t.ByteLength;
                if (t.IsOutOfBounds)
                {
                    problem = OutOfBounds(t.ClassName, t.Buffer);
                    return false;
                }

                return true;
            case JsDataView d:
                data = d.Buffer.Data;
                start = d.ByteOffset;
                count = d.IsOutOfBounds ? 0 : d.ViewByteLength;
                if (d.IsOutOfBounds)
                {
                    problem = OutOfBounds("DataView", d.Buffer);
                    return false;
                }

                return true;
            default:
                throw Faults.Usage(new ArgumentException("The object is not an ArrayBuffer, SharedArrayBuffer, typed array or DataView.", nameof(o)));
        }
    }

    private static string OutOfBounds(string view, JsArrayBuffer buffer) => buffer.Detached
        ? "Cannot access the bytes of a " + view + " whose ArrayBuffer is detached"
        : "Cannot access the bytes of a " + view + " that is out of bounds of its resizable buffer";

    /// <summary>The bytes of the object, or a TypeError for a detached buffer or an out-of-bounds view.</summary>
    internal static Memory<byte> Memory(JsObject o)
    {
        if (!TryRange(o, out byte[] data, out int start, out int count, out string problem))
        {
            throw Errors.Type(problem);
        }

        return new Memory<byte>(data, start, count);
    }

    /// <summary>The effect of <see cref="OpKind.WriteBytes"/>: copies into the object's bytes at an offset.</summary>
    internal static void Write(JsObject o, int offset, ReadOnlySpan<byte> source)
    {
        Span<byte> bytes = Memory(o).Span;
        if (offset < 0 || offset > bytes.Length || source.Length > bytes.Length - offset)
        {
            throw Errors.Range("Cannot write " + source.Length.ToString(System.Globalization.NumberFormatInfo.InvariantInfo)
                + " bytes at offset " + offset.ToString(System.Globalization.NumberFormatInfo.InvariantInfo)
                + " into " + bytes.Length.ToString(System.Globalization.NumberFormatInfo.InvariantInfo) + " bytes");
        }

        source.CopyTo(bytes[offset..]);
    }

    /// <summary>DetachArrayBuffer (25.1.3.5). Detaching a detached buffer does nothing, as in the spec.</summary>
    internal static void Detach(JsObject o, JsValue key)
    {
        // Step 1: IsSharedArrayBuffer(arrayBuffer) is false.
        if (o is not JsArrayBuffer { Shared: false } b)
        {
            throw Errors.Type("Cannot detach an object that is not an ArrayBuffer");
        }

        // Step 3: SameValue(arrayBuffer.[[ArrayBufferDetachKey]], key) must hold.
        if (!Ops.SameValue(b.DetachKey, key))
        {
            throw Errors.Type("Cannot detach the ArrayBuffer: the detach key does not match");
        }

        b.Detach();
    }
}
