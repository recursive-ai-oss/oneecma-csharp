using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;

namespace RecursiveAI.OneEcma;

/// <summary>The byte encoding of a serialized value (format version 1); see docs/structured-clone.md.</summary>
internal static class StructuredFormat
{
    internal const byte Version = 1;
    internal static ReadOnlySpan<byte> Magic => "OESC"u8;

    // Value tags. A tag never changes meaning within a version.
    internal const byte End = 0x00;
    internal const byte Undefined = 0x00;
    internal const byte Null = 0x01;
    internal const byte False = 0x02;
    internal const byte True = 0x03;
    internal const byte Number = 0x04;
    internal const byte String16 = 0x05;
    internal const byte String8 = 0x06;
    internal const byte BigInt = 0x07;
    internal const byte Ref = 0x08;
    internal const byte Object = 0x10;
    internal const byte Array = 0x11;
    internal const byte Date = 0x12;
    internal const byte RegExp = 0x13;
    internal const byte Map = 0x14;
    internal const byte Set = 0x15;
    internal const byte Error = 0x16;
    internal const byte ArrayBuffer = 0x17;
    internal const byte SharedArrayBuffer = 0x18;
    internal const byte TypedArray = 0x19;
    internal const byte DataView = 0x1A;
    internal const byte BooleanObject = 0x1B;
    internal const byte NumberObject = 0x1C;
    internal const byte BigIntObject = 0x1D;
    internal const byte StringObject = 0x1E;
    internal const byte HostObject = 0x1F;
    internal const byte TransferredHostObject = 0x20;

    internal static readonly string[] ErrorNames = ["Error", "EvalError", "RangeError", "ReferenceError", "SyntaxError", "TypeError", "URIError"];

    /// <summary>Stable numbers for the element kinds of typed arrays (not the enum's values, which are an implementation detail).</summary>
    internal static byte KindCode(ElementKind k) => k switch
    {
        ElementKind.Int8 => 0,
        ElementKind.Uint8 => 1,
        ElementKind.Uint8Clamped => 2,
        ElementKind.Int16 => 3,
        ElementKind.Uint16 => 4,
        ElementKind.Int32 => 5,
        ElementKind.Uint32 => 6,
        ElementKind.Float16 => 7,
        ElementKind.Float32 => 8,
        ElementKind.Float64 => 9,
        ElementKind.BigInt64 => 10,
        _ => 11,
    };

    internal static bool TryKind(byte code, out ElementKind kind)
    {
        ElementKind[] map = [ElementKind.Int8, ElementKind.Uint8, ElementKind.Uint8Clamped, ElementKind.Int16, ElementKind.Uint16, ElementKind.Int32, ElementKind.Uint32, ElementKind.Float16, ElementKind.Float32, ElementKind.Float64, ElementKind.BigInt64, ElementKind.BigUint64];
        kind = code < map.Length ? map[code] : default;
        return code < map.Length;
    }

    internal const int HeaderLength = 6;

    internal static void CheckHeader(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < HeaderLength || !bytes[..4].SequenceEqual(Magic))
        {
            throw new FormatException("These bytes are not a serialized value (the magic 'OESC' is missing).");
        }

        if (bytes[4] != Version)
        {
            throw bytes[4] > Version
                ? new NotSupportedException("This serialized value is in format version " + bytes[4].ToString(System.Globalization.NumberFormatInfo.InvariantInfo) + ", newer than version " + Version.ToString(System.Globalization.NumberFormatInfo.InvariantInfo) + " that this library reads.")
                : new FormatException("Unknown serialized value format version 0.");
        }
    }
}

/// <summary>Writes the primitives of the encoding.</summary>
internal sealed class StructuredWriter
{
    private readonly ArrayBufferWriter<byte> _w = new(256);

    internal int Length => _w.WrittenCount;

    internal ReadOnlySpan<byte> Written => _w.WrittenSpan;

    internal void Byte(byte b)
    {
        _w.GetSpan(1)[0] = b;
        _w.Advance(1);
    }

    internal void Bytes(ReadOnlySpan<byte> b)
    {
        b.CopyTo(_w.GetSpan(b.Length));
        _w.Advance(b.Length);
    }

    internal void Varint(ulong v)
    {
        while (v >= 0x80)
        {
            Byte((byte)(v | 0x80));
            v >>= 7;
        }

        Byte((byte)v);
    }

    internal void Double(double d)
    {
        // One NaN bit pattern, so equal values give equal bytes.
        long bits = double.IsNaN(d) ? 0x7FF8000000000000L : BitConverter.DoubleToInt64Bits(d);
        Span<byte> s = _w.GetSpan(8);
        BinaryPrimitives.WriteInt64LittleEndian(s, bits);
        _w.Advance(8);
    }

    /// <summary>A string record: String8 (one byte per code unit) when every unit is below 256, else String16 (little-endian units, lone surrogates kept).</summary>
    internal void String(string s)
    {
        bool narrow = true;
        foreach (char c in s)
        {
            if (c > 0xFF)
            {
                narrow = false;
                break;
            }
        }

        Byte(narrow ? StructuredFormat.String8 : StructuredFormat.String16);
        Varint((ulong)s.Length);
        Span<byte> dst = _w.GetSpan(narrow ? s.Length : s.Length * 2);
        for (int i = 0; i < s.Length; i++)
        {
            if (narrow)
            {
                dst[i] = (byte)s[i];
            }
            else
            {
                BinaryPrimitives.WriteUInt16LittleEndian(dst[(i * 2)..], s[i]);
            }
        }

        _w.Advance(narrow ? s.Length : s.Length * 2);
    }

    internal void BigInt(BigInteger b)
    {
        byte[] mag = BigInteger.Abs(b).ToByteArray(isUnsigned: true, isBigEndian: false);
        Byte(b.Sign < 0 ? (byte)1 : (byte)0);
        Varint((ulong)mag.Length);
        Bytes(mag);
    }
}

/// <summary>Reads the encoding with bounds checks; any damage is a <see cref="FormatException"/> carrying the byte offset.</summary>
internal ref struct StructuredReader
{
    private readonly ReadOnlySpan<byte> _b;
    private int _pos;

    internal StructuredReader(ReadOnlySpan<byte> bytes, int pos)
    {
        _b = bytes;
        _pos = pos;
    }

    internal readonly int Position => _pos;

    internal readonly bool AtEnd => _pos >= _b.Length;

    internal readonly FormatException Damaged(string what) => new(what + " at byte " + _pos.ToString(System.Globalization.NumberFormatInfo.InvariantInfo));

    internal byte Byte()
    {
        if (_pos >= _b.Length)
        {
            throw Damaged("the data ends early");
        }

        return _b[_pos++];
    }

    internal readonly byte Peek()
    {
        if (_pos >= _b.Length)
        {
            throw Damaged("the data ends early");
        }

        return _b[_pos];
    }

    internal ulong Varint()
    {
        ulong v = 0;
        for (int shift = 0; shift < 64; shift += 7)
        {
            byte x = Byte();
            v |= (ulong)(x & 0x7F) << shift;
            if ((x & 0x80) == 0)
            {
                return v;
            }
        }

        throw Damaged("a number is too long");
    }

    /// <summary>A varint that must fit a non-negative int no larger than <paramref name="max"/>.</summary>
    internal int Count(int max = int.MaxValue)
    {
        ulong v = Varint();
        if (v > (ulong)max)
        {
            throw Damaged("a size is out of range");
        }

        return (int)v;
    }

    internal ReadOnlySpan<byte> Take(int n)
    {
        if (n < 0 || n > _b.Length - _pos)
        {
            throw Damaged("the data ends early");
        }

        ReadOnlySpan<byte> s = _b.Slice(_pos, n);
        _pos += n;
        return s;
    }

    internal double Double() => BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(Take(8)));

    /// <summary>A string record after its tag byte was read.</summary>
    internal string StringBody(byte tag)
    {
        int n = Count(1 << 29);
        if (tag == StructuredFormat.String8)
        {
            ReadOnlySpan<byte> s = Take(n);
            return string.Create(n, s.ToArray(), static (dst, src) =>
            {
                for (int i = 0; i < dst.Length; i++)
                {
                    dst[i] = (char)src[i];
                }
            });
        }

        if (n > (_b.Length - _pos) / 2)
        {
            throw Damaged("the data ends early");
        }

        ReadOnlySpan<byte> w = Take(n * 2);
        return string.Create(n, w.ToArray(), static (dst, src) =>
        {
            for (int i = 0; i < dst.Length; i++)
            {
                dst[i] = (char)BinaryPrimitives.ReadUInt16LittleEndian(src.AsSpan(i * 2));
            }
        });
    }

    internal string String()
    {
        byte tag = Byte();
        if (tag is not (StructuredFormat.String8 or StructuredFormat.String16))
        {
            throw Damaged("a string was expected");
        }

        return StringBody(tag);
    }

    internal BigInteger BigInt()
    {
        byte sign = Byte();
        if (sign > 1)
        {
            throw Damaged("a BigInt sign is invalid");
        }

        int n = Count(1 << 24);
        var mag = new BigInteger(Take(n), isUnsigned: true, isBigEndian: false);
        return sign == 1 ? BigInteger.Negate(mag) : mag;
    }
}
