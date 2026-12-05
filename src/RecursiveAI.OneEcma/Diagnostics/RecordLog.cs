using System.Buffers.Binary;
using System.Text;

namespace RecursiveAI.OneEcma;

/// <summary>
/// The record of everything a run took from outside the engine, in order: the clock, random numbers, time-zone answers, modules,
/// host function results, the settling of host tasks, weak-reference collections, and the entry calls (scripts evaluated, modules
/// loaded, job queue drains). Replaying the log in a fresh engine gives the same values, the same exceptions and the same report.
/// The byte format is documented in <c>docs/record-log.md</c> and starts with a version number.
/// </summary>
public sealed class RecordLog
{
    /// <summary>The version of the byte format this build writes and reads.</summary>
    public const int FormatVersion = 2;

    private static readonly byte[] Magic = "OERL"u8.ToArray();

    private byte[] _buf = new byte[64];
    private int _len;

    // Set once the log outgrew its limit: nothing more is written, so a long run that can no longer be replayed stops paying for its log.
    private bool _closed;

    /// <summary>Creates an empty log.</summary>
    /// <param name="maxBytes">The most the log may grow to; past it recording stops and <see cref="IsReplayable"/> turns false. Default 8 MiB.</param>
    public RecordLog(int maxBytes = 8 << 20) => MaxBytes = maxBytes;

    /// <summary>The size limit passed to the constructor.</summary>
    public int MaxBytes { get; }

    /// <summary>Number of bytes of events recorded so far (without the 5-byte header).</summary>
    public int Length => _len;

    /// <summary>Number of events recorded so far.</summary>
    public int EventCount { get; internal set; }

    /// <summary>
    /// False when the run did something the log cannot reproduce (a direct <see cref="ScriptEngine.Call"/>, a host-made promise, a
    /// second realm) or when the log outgrew <see cref="MaxBytes"/>; <see cref="NotReplayableReason"/> says which.
    /// </summary>
    public bool IsReplayable => NotReplayableReason is null;

    /// <summary>Why the log cannot be replayed, or null.</summary>
    public string? NotReplayableReason { get; internal set; }

    /// <summary>Serializes the log: the header (<c>OERL</c>, the version) then the events.</summary>
    /// <returns>A new byte array.</returns>
    public byte[] ToArray()
    {
        var result = new byte[Magic.Length + 1 + _len];
        Magic.CopyTo(result, 0);
        result[Magic.Length] = FormatVersion;
        Array.Copy(_buf, 0, result, Magic.Length + 1, _len);
        return result;
    }

    /// <summary>Reads a log written by <see cref="ToArray"/>.</summary>
    /// <param name="bytes">The serialized log.</param>
    /// <returns>The log, ready to replay.</returns>
    /// <exception cref="FormatException">The header is wrong or the version is not <see cref="FormatVersion"/>.</exception>
    public static RecordLog FromArray(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < Magic.Length + 1 || !bytes[..Magic.Length].SequenceEqual(Magic))
        {
            throw new FormatException("Not a record log: the header 'OERL' is missing.");
        }

        if (bytes[Magic.Length] != FormatVersion)
        {
            throw new FormatException("Unsupported record log version " + bytes[Magic.Length] + "; this build reads version " + FormatVersion + ".");
        }

        var log = new RecordLog(int.MaxValue);
        ReadOnlySpan<byte> body = bytes[(Magic.Length + 1)..];
        log._buf = body.ToArray();
        log._len = body.Length;
        var r = new LogReader(log);
        while (r.HasMore)
        {
            r.SkipEvent();
            log.EventCount++;
        }

        return log;
    }

    internal byte[] Buffer => _buf;

    // ---- writing ---------------------------------------------------------------------------------------

    internal bool Full => _len > MaxBytes || NotReplayableReason is not null;

    internal void MarkNotReplayable(string reason) => NotReplayableReason ??= reason;

    internal void Tag(LogTag tag)
    {
        if (_closed)
        {
            return;
        }

        if (_len > MaxBytes)
        {
            MarkNotReplayable("the log grew past its limit of " + MaxBytes + " bytes");
            _closed = true;
            return;
        }

        EventCount++;
        Byte((byte)tag);
    }

    internal void Byte(byte b)
    {
        if (_closed)
        {
            return;
        }

        if (_len == _buf.Length)
        {
            Array.Resize(ref _buf, _buf.Length * 2);
        }

        _buf[_len++] = b;
    }

    /// <summary>A length-prefixed run of bytes (a structured-clone message delivered to script).</summary>
    internal void Blob(ReadOnlySpan<byte> bytes)
    {
        if (_closed)
        {
            return;
        }

        Varint((ulong)bytes.Length);
        foreach (byte b in bytes)
        {
            Byte(b);
        }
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

    /// <summary>Writes bytes that were encoded ahead of time (the member name of a host call is encoded once, not per call).</summary>
    internal void Raw(byte[] bytes)
    {
        if (_closed)
        {
            return;
        }

        while (_len + bytes.Length > _buf.Length)
        {
            Array.Resize(ref _buf, _buf.Length * 2);
        }

        bytes.CopyTo(_buf, _len);
        _len += bytes.Length;
    }

    /// <summary>The encoding <see cref="Str"/> writes for a string, for <see cref="Raw"/>.</summary>
    internal static byte[] EncodeStr(string s)
    {
        byte[] body = Wtf8.IsWellFormed(s) ? Encoding.UTF8.GetBytes(s) : Wtf8.Encode(s);
        ulong prefix = ((ulong)body.Length << 1) | (Wtf8.IsWellFormed(s) ? 0UL : 1UL);
        var head = new List<byte>(10);
        while (prefix >= 0x80)
        {
            head.Add((byte)(prefix | 0x80));
            prefix >>= 7;
        }

        head.Add((byte)prefix);
        var all = new byte[head.Count + body.Length];
        head.CopyTo(all);
        body.CopyTo(all, head.Count);
        return all;
    }

    internal void Zigzag(long v) => Varint((ulong)((v << 1) ^ (v >> 63)));

    internal void Double(double d)
    {
        if (_closed)
        {
            return;
        }

        while (_len + 8 > _buf.Length)
        {
            Array.Resize(ref _buf, _buf.Length * 2);
        }

        BinaryPrimitives.WriteInt64LittleEndian(_buf.AsSpan(_len), BitConverter.DoubleToInt64Bits(d));
        _len += 8;
    }

    internal void Str(string s)
    {
        if (_closed)
        {
            return;
        }

        // A JavaScript string may hold lone surrogates, which UTF-8 cannot carry: those strings are written as WTF-8
        // (each lone surrogate as its own three bytes) and flagged in the low bit of the length.
        if (!Wtf8.IsWellFormed(s))
        {
            byte[] w = Wtf8.Encode(s);
            Varint(((ulong)w.Length << 1) | 1);
            while (_len + w.Length > _buf.Length)
            {
                Array.Resize(ref _buf, _buf.Length * 2);
            }

            w.CopyTo(_buf, _len);
            _len += w.Length;
            return;
        }

        int n = Encoding.UTF8.GetByteCount(s);
        Varint((ulong)n << 1);
        while (_len + n > _buf.Length)
        {
            Array.Resize(ref _buf, _buf.Length * 2);
        }

        Encoding.UTF8.GetBytes(s, 0, s.Length, _buf, _len);
        _len += n;
    }
}

/// <summary>The kinds of event in a <see cref="RecordLog"/>.</summary>
internal enum LogTag : byte
{
    Eval = 1,
    Module = 2,
    Jobs = 3,
    Clock = 4,
    Mono = 5,
    Random = 6,
    ZoneId = 7,
    Locale = 8,
    ZoneOffset = 9,
    Resolve = 10,
    HostCall = 11,
    Settle = 12,
    Weak = 13,
    EntryEnd = 14,
    DefineFn = 15,
    AsyncBody = 16,
    Await = 17,
    Callback = 18,
    CallbackEnd = 19,
    /// <summary>A module load request the host did not finish before returning: its number.</summary>
    LoadPending = 20,

    /// <summary>The host finished a pending module load request (an entry call): its number and the outcome.</summary>
    LoadDone = 21,

    /// <summary>The properties the host gave <c>import.meta</c>.</summary>
    MetaProps = 22,

    /// <summary>The host refused to compile a string (HostEnsureCanCompileStrings).</summary>
    Csp = 23,

    /// <summary>An entry call: <see cref="ScriptEngine.ImportModule"/>.</summary>
    Import = 24,

    /// <summary>The import attributes the host supports.</summary>
    ImportAttrs = 25,

    /// <summary>The frames of the host work a callback entry call continues (an async context), written just before that callback.</summary>
    AsyncTail = 26,

    /// <summary>The host that owns the job queue ran a job: its number.</summary>
    HostJob = 27,

    /// <summary>The host ended a microtask checkpoint (<see cref="ScriptEngine.ClearKeptObjects"/>).</summary>
    ClearKept = 28,

    /// <summary>First event of an engine whose host owns the job queue: flags.</summary>
    Config = 29,

    /// <summary>The wait named by the last <see cref="Await"/> event ended with a value.</summary>
    AwaitEnd = 30,

    /// <summary>A stop request ended the run: the stop check's number shifted left by one, low bit set for a termination.</summary>
    Stop = 31,

    /// <summary>The next or previous time zone transition the host reported.</summary>
    ZoneTransition = 40,
}

/// <summary>Reads events back from a log.</summary>
internal sealed class LogReader
{
    private readonly byte[] _buf;
    private readonly int _end;
    private double _lastClock;

    internal LogReader(RecordLog log)
    {
        _buf = log.Buffer;
        _end = log.Length;
    }

    internal int Pos { get; private set; }

    internal void SeekTo(int pos) => Pos = pos;

    internal bool HasMore => Pos < _end;

    internal string PeekStringAfterTag()
    {
        int save = Pos;
        Pos++;
        string v = Str();
        Pos = save;
        return v;
    }

    internal long PeekVarintAfterTag()
    {
        int save = Pos;
        Pos++;
        long v = (long)Varint();
        Pos = save;
        return v;
    }

    internal LogTag Peek => Pos < _end ? (LogTag)_buf[Pos] : 0;

    internal LogTag Tag() => (LogTag)Next();

    internal byte Next() => Pos < _end ? _buf[Pos++] : throw new FormatException("The record log ends in the middle of an event.");

    internal ulong Varint()
    {
        ulong v = 0;
        int shift = 0;
        while (true)
        {
            byte b = Next();
            v |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
            {
                return v;
            }

            shift += 7;
            if (shift > 63)
            {
                throw new FormatException("Bad varint in the record log.");
            }
        }
    }

    internal byte[] Blob()
    {
        int n = checked((int)Varint());
        if (n < 0 || Pos + n > _end)
        {
            throw new FormatException("The record log ends in the middle of an event.");
        }

        byte[] bytes = _buf.AsSpan(Pos, n).ToArray();
        Pos += n;
        return bytes;
    }

    internal long Zigzag()
    {
        ulong u = Varint();
        return (long)(u >> 1) ^ -(long)(u & 1);
    }

    internal double Double()
    {
        if (Pos + 8 > _end)
        {
            throw new FormatException("The record log ends in the middle of an event.");
        }

        double d = BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(_buf.AsSpan(Pos, 8)));
        Pos += 8;
        return d;
    }

    internal string Str()
    {
        ulong head = Varint();
        int n = checked((int)(head >> 1));
        if (Pos + n > _end)
        {
            throw new FormatException("The record log ends in the middle of an event.");
        }

        string s = (head & 1) == 0 ? Encoding.UTF8.GetString(_buf, Pos, n) : Wtf8.Decode(_buf.AsSpan(Pos, n));
        Pos += n;
        return s;
    }

    /// <summary>Clock values are stored as the difference from the previous reading, which is small for a loop that reads the time.</summary>
    internal double Clock()
    {
        _lastClock += Zigzag();
        return _lastClock;
    }

    internal void SkipEvent() => SkipBody(Tag());

    /// <summary>Skips the payload of an event whose tag has been read.</summary>
    internal void SkipBody(LogTag t)
    {
        switch (t)
        {
            case LogTag.Eval: case LogTag.AsyncBody: Str(); Str(); break;
            case LogTag.Module: Str(); break;
            case LogTag.Jobs: break;
            case LogTag.Await: Varint(); break;
            case LogTag.AwaitEnd: Next(); break;
            case LogTag.HostJob: Varint(); break;
            case LogTag.ClearKept: break;
            case LogTag.Stop: Varint(); break;
            case LogTag.Config: Next(); break;
            case LogTag.Callback: OpCodec.SkipPayload(this); break;
            case LogTag.CallbackEnd: Next(); break;
            case LogTag.Clock: if (Next() == 0) { Clock(); } else { Double(); } break;
            case LogTag.Mono: Double(); break;
            case LogTag.Random: Double(); break;
            case LogTag.ZoneId: case LogTag.Locale: Str(); break;
            case LogTag.ZoneOffset: Zigzag(); Next(); break;
            case LogTag.ZoneTransition: if ((Next() & 2) != 0) { Double(); } break;
            case LogTag.Resolve: LoadOutcome.Skip(this); break;
            case LogTag.LoadPending: Varint(); break;
            case LogTag.LoadDone: Varint(); LoadOutcome.Skip(this); break;
            case LogTag.MetaProps:
                for (ulong n = Varint(); n > 0; n--)
                {
                    Str();
                    ValueCodec.Skip(this);
                }

                break;
            case LogTag.Csp:
                if (Next() == 0)
                {
                    Str();
                }
                else
                {
                    ValueCodec.Skip(this);
                }

                break;
            case LogTag.Import: Str(); break;
            case LogTag.AsyncTail:
                for (ulong n = Varint(); n > 0; n--)
                {
                    Str(); Str(); Varint(); Varint(); Zigzag(); if ((Next() & 8) != 0) { Str(); }
                }

                break;
            case LogTag.ImportAttrs:
                if (Next() == 1)
                {
                    for (ulong n = Varint(); n > 0; n--)
                    {
                        Str();
                    }
                }

                break;
            case LogTag.HostCall: Str(); SkipOutcome(); break;
            case LogTag.Settle: Varint(); SkipOutcome(); break;
            case LogTag.Weak:
                for (ulong n = Varint(); n > 0; n--)
                {
                    Varint();
                }

                break;
            case LogTag.EntryEnd: if (Next() == 1) { Str(); } break;
            case LogTag.DefineFn: Str(); Varint(); break;
            default: throw new FormatException("Unknown event tag " + (byte)t + " in the record log.");
        }
    }

    /// <summary>Skips one callback value: a flag byte, then data, an object number or nothing.</summary>
    internal void SkipCallbackValue()
    {
        switch (Next())
        {
            case 0: ValueCodec.Skip(this); break;
            case 1: Varint(); break;
            case 2: break;
            case 3: Blob(); break;
            default: throw new FormatException("Bad callback value in the record log.");
        }
    }

    internal void SkipOutcomeBytes() => SkipOutcome();

    private void SkipOutcome()
    {
        switch (Next())
        {
            case 0: ValueCodec.Skip(this); break;
            case 1:
                Str(); Str(); Str();
                for (ulong n = Varint(); n > 0; n--)
                {
                    Str(); Str(); Varint();
                }

                break;
            case 2: ValueCodec.Skip(this); break;
            case 3: break;
            case 4: Varint(); break;
            case 5: break;
            case 6: Varint(); break;
            case 7: break;
            case 8: Varint(); break;
            default: throw new FormatException("Bad host call outcome in the record log.");
        }
    }
}

/// <summary>UTF-8 that also carries lone surrogates (WTF-8), so any JavaScript string survives the record log.</summary>
internal static class Wtf8
{
    /// <summary>True when every surrogate in the string is half of a pair.</summary>
    internal static bool IsWellFormed(string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(s[i]))
            {
                return false;
            }
        }

        return true;
    }

    internal static byte[] Encode(string s)
    {
        var o = new List<byte>(s.Length + 8);
        for (int i = 0; i < s.Length; i++)
        {
            int c = s[i];
            if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                int cp = char.ConvertToUtf32(s[i], s[i + 1]);
                i++;
                o.Add((byte)(0xF0 | (cp >> 18)));
                o.Add((byte)(0x80 | ((cp >> 12) & 0x3F)));
                o.Add((byte)(0x80 | ((cp >> 6) & 0x3F)));
                o.Add((byte)(0x80 | (cp & 0x3F)));
            }
            else if (c < 0x80)
            {
                o.Add((byte)c);
            }
            else if (c < 0x800)
            {
                o.Add((byte)(0xC0 | (c >> 6)));
                o.Add((byte)(0x80 | (c & 0x3F)));
            }
            else
            {
                o.Add((byte)(0xE0 | (c >> 12)));
                o.Add((byte)(0x80 | ((c >> 6) & 0x3F)));
                o.Add((byte)(0x80 | (c & 0x3F)));
            }
        }

        return [.. o];
    }

    internal static string Decode(ReadOnlySpan<byte> b)
    {
        var sb = new StringBuilder(b.Length);
        int i = 0;
        while (i < b.Length)
        {
            int x = b[i];
            int len = x < 0x80 ? 1 : (x >> 5) == 6 ? 2 : (x >> 4) == 14 ? 3 : (x >> 3) == 30 ? 4 : 0;
            if (len == 0 || i + len > b.Length)
            {
                throw new FormatException("The record log holds a damaged string.");
            }

            int cp = len == 1 ? x : x & (0xFF >> (len + 1));
            for (int k = 1; k < len; k++)
            {
                cp = (cp << 6) | (b[i + k] & 0x3F);
            }

            if (len == 4 && (cp < 0x10000 || cp > 0x10FFFF))
            {
                throw new FormatException("The record log holds a damaged string.");
            }

            if (len == 4)
            {
                sb.Append(char.ConvertFromUtf32(cp));
            }
            else
            {
                sb.Append((char)cp);
            }

            i += len;
        }

        return sb.ToString();
    }
}
