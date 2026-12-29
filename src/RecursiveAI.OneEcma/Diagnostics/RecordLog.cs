using RecursiveAI.OneEcma.Syntax;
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

    // The log grows in chunks (the first small, later ones up to 64 KiB) so that recording never reallocates and copies a large array;
    // the chunks are joined into one array only when the log is read back.
    private const int MaxChunk = 1 << 16;
    // Empty until the first write: the first entry reserves room for its own source, so a short run is one right-sized array.
    private byte[] _buf = [];
    private int _pos;
    private List<(byte[]? Data, string? Text, int Used)>? _done;
    private int _doneLen;
    private int _len => _doneLen + _pos;

    // Set once the log outgrew its limit: nothing more is written, so a long run that can no longer be replayed stops paying for its log.
    private bool _closed;

    /// <summary>Creates an empty log.</summary>
    /// <param name="maxBytes">The most the log may grow to; past it recording stops and <see cref="IsReplayable"/> turns false. Default 8 MiB.</param>
    public RecordLog(int maxBytes = 8 << 20) => MaxBytes = maxBytes;

    /// <summary>The size limit passed to the constructor.</summary>
    public int MaxBytes { get; }

    /// <summary>
    /// The syntax trees a host built in memory that the recorded run evaluated or loaded, in the order the events name them. The bytes of a log
    /// refer to them by number, so a replay in the same process runs the same tree objects; a log read back from bytes has none, and a replay
    /// of it stops at the first event that names one.
    /// </summary>
    internal List<BuiltUnit> Trees { get; } = [];

    private HashSet<object>? _treesSeen;
    private long _treeBytes;

    /// <summary>
    /// Keeps a tree for a replay and returns its number. A log that can no longer be replayed (capped, or marked not replayable) keeps nothing: the number
    /// is -1 and no event will name it, so a long-lived engine running many built trees does not hold them all.
    /// </summary>
    internal int AddTree(BuiltUnit unit)
    {
        if (_closed || NotReplayableReason is not null)
        {
            return -1;
        }

        // A tree costs the log a few bytes but is itself kept, so the source of each one counts against the limit too (once per tree):
        // a host that keeps loading new versions of its code would otherwise hold them all.
        if ((_treesSeen ??= new(ReferenceEqualityComparer.Instance)).Add(unit.Tree) && (_treeBytes += 2L * unit.Source.Text.Length) > MaxBytes)
        {
            MarkNotReplayable("the source of the syntax trees the log holds grew past its limit of " + MaxBytes + " bytes");
            return -1;
        }

        Trees.Add(unit);
        return Trees.Count - 1;
    }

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
        int at = Magic.Length + 1;
        at = CopyDone(result, at);
        Array.Copy(_buf, 0, result, at, _pos);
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
        log._pos = body.Length;
        var r = new LogReader(log);
        while (r.HasMore)
        {
            r.SkipEvent();
            log.EventCount++;
        }

        return log;
    }

    /// <summary>The position after the last event with <paramref name="tag"/>, or -1.</summary>
    internal int LastOf(LogTag tag)
    {
        var r = new LogReader(this);
        int last = -1;
        while (r.HasMore)
        {
            LogTag read = r.Tag();
            r.SkipBody(read);
            if (read == tag)
            {
                last = r.Pos;
            }
        }

        return last;
    }

    /// <summary>Per entry call that holds a <see cref="LogTag.Deadline"/>: where the call starts, and the position after its last one.</summary>
    internal (int[] From, int[] To) DeadlinesByEntry()
    {
        var r = new LogReader(this);
        List<int> from = [], to = [];
        int start = 0, last = -1;
        while (r.HasMore)
        {
            LogTag read = r.Tag();
            r.SkipBody(read);
            if (read == LogTag.Deadline)
            {
                last = r.Pos;
            }

            if (read == LogTag.EntryEnd || !r.HasMore)
            {
                if (last >= 0)
                {
                    from.Add(start);
                    to.Add(last);
                }

                start = r.Pos;
                last = -1;
            }
        }

        return ([.. from], [.. to]);
    }

    internal byte[] Buffer
    {
        get
        {
            if (_done is { Count: > 0 })
            {
                var all = new byte[_len];
                int at = CopyDone(all, 0);
                Array.Copy(_buf, 0, all, at, _pos);
                _done.Clear();
                _doneLen = 0;
                _buf = all;
                _pos = all.Length;
            }

            return _buf;
        }
    }

    private const int KeptStringLength = 4096;

    /// <summary>The room <see cref="Str"/> needs in a chunk for <paramref name="s"/>, about: none for a text kept by reference.</summary>
    internal static int CopiedLength(string? s) => s is null || s.Length >= KeptStringLength ? 0 : s.Length;

    /// <summary>Ends the current chunk; what was written to it stays, and the next write starts another.</summary>
    private void Seal()
    {
        if (_pos > 0)
        {
            (_done ??= []).Add((_buf, null, _pos));
            _doneLen += _pos;
            _buf = [];
            _pos = 0;
        }
    }

    private int CopyDone(byte[] into, int at)
    {
        if (_done is not null)
        {
            foreach ((byte[]? data, string? text, int used) in _done)
            {
                if (data is null)
                {
                    Encoding.UTF8.GetBytes(text, into.AsSpan(at, used));
                }
                else
                {
                    Array.Copy(data, 0, into, at, used);
                }

                at += used;
            }
        }

        return at;
    }

    /// <summary>Makes room for <paramref name="n"/> more bytes in the current chunk, starting a new chunk when it is full.</summary>
    private void Grow(int n)
    {
        int size = Math.Clamp(_buf.Length * 4, 256, MaxChunk);
        Seal();
        _buf = new byte[Math.Max(size, n)];
        _pos = 0;
    }

    /// <summary>Makes room for about <paramref name="n"/> more bytes in the current chunk, so a write whose size is known ahead does not start a second chunk.</summary>
    internal void Reserve(int n)
    {
        if (!_closed && _pos + n > _buf.Length)
        {
            Grow(n);
        }
    }

    // ---- writing ---------------------------------------------------------------------------------------

    internal bool Full => _len > MaxBytes || NotReplayableReason is not null;

    internal void MarkNotReplayable(string reason)
    {
        NotReplayableReason ??= reason;

        // Nothing can replay this log, so the trees it held are not needed any more.
        Trees.Clear();
        Trees.TrimExcess();
        _treesSeen = null;
    }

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

        if (_pos == _buf.Length)
        {
            Grow(1);
        }

        _buf[_pos++] = b;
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

        if (_pos + bytes.Length > _buf.Length)
        {
            Grow(bytes.Length);
        }

        bytes.CopyTo(_buf, _pos);
        _pos += bytes.Length;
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

    private Dictionary<string, int>? _memberIds;
    private int _nextMemberId;

    /// <summary>
    /// Writes the name of a host member. The first use in this log writes <c>0, id, name</c>; every later use writes <c>id + 1</c>, one byte
    /// for the first 127 members. The reader rebuilds the table as it reads, so a definition read twice (a scan that seeks back) is harmless.
    /// </summary>
    internal void Member(string name)
    {
        if (_closed)
        {
            return;
        }

        _memberIds ??= new Dictionary<string, int>(StringComparer.Ordinal);
        if (_memberIds.TryGetValue(name, out int known))
        {
            Varint((ulong)known + 1);
            return;
        }

        int id = _nextMemberId++;
        _memberIds[name] = id;
        Byte(0);
        Varint((ulong)id);
        Str(name);
    }

    /// <summary>The same as <see cref="Member(string)"/> for a wrapped host function, which remembers its id for this log and keeps its name encoded.</summary>
    internal void Member(HostCalls.Site site)
    {
        if (_closed)
        {
            return;
        }

        if (ReferenceEquals(site.LogOwner, this))
        {
            Varint((ulong)site.LogId + 1);
            return;
        }

        _memberIds ??= new Dictionary<string, int>(StringComparer.Ordinal);
        if (!_memberIds.TryGetValue(site.Member, out int id))
        {
            id = _nextMemberId++;
            _memberIds[site.Member] = id;
            Byte(0);
            Varint((ulong)id);
            Raw(site.Encoded);
        }
        else
        {
            Varint((ulong)id + 1);
        }

        site.LogOwner = this;
        site.LogId = id;
    }

    /// <summary>
    /// Writes a whole host-call entry for a scalar answer in one step: the tag, the member's number, outcome 0 and the value (kind byte 0 to 5
    /// as in the value encoding: undefined, null, false, true, number, short plain-ASCII string). Returns false, writing nothing, when the
    /// entry needs the general path: the member has no number in this log yet, or the value is not one of those.
    /// </summary>
    internal bool TryHostScalar(HostCalls.Site site, JsValue v)
    {
        if (_closed)
        {
            return true;
        }

        if (!ReferenceEquals(site.LogOwner, this) || site.LogId >= 127)
        {
            return false;
        }

        object? r = v.Ref;
        int kind;
        string? str = null;
        int whole = 0;
        if (v.IsNumber)
        {
            double d = v.Num;
            whole = (int)d;
            kind = whole == d && (whole != 0 || !double.IsNegative(d)) ? 11 : 4;
        }
        else if (v.IsUndefined)
        {
            kind = 0;
        }
        else if (v.IsNull)
        {
            kind = 1;
        }
        else if (v.IsBoolean && !v.IsTrue)
        {
            kind = 2;
        }
        else if (v.IsTrue)
        {
            kind = 3;
        }
        else if (r is string s && s.Length < 64)
        {
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] >= 0x80)
                {
                    return false;
                }
            }

            kind = 5;
            str = s;
        }
        else
        {
            return false;
        }

        if (_len > MaxBytes)
        {
            MarkNotReplayable("the log grew past its limit of " + MaxBytes + " bytes");
            _closed = true;
            return true;
        }

        int need = 5 + (str is null ? 8 : 1 + str.Length) + 2;
        if (_pos + need > _buf.Length)
        {
            Grow(need);
        }

        EventCount++;
        byte[] b = _buf;
        int p = _pos;
        b[p++] = (byte)LogTag.HostCall;
        b[p++] = (byte)(site.LogId + 1);
        b[p++] = 0;
        b[p++] = (byte)kind;
        if (str is not null)
        {
            b[p++] = (byte)(str.Length << 1);
            for (int i = 0; i < str.Length; i++)
            {
                b[p++] = (byte)str[i];
            }
        }
        else if (kind == 4)
        {
            BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(p), BitConverter.DoubleToInt64Bits(v.Num));
            p += 8;
        }
        else if (kind == 11)
        {
            // Zigzag varint of a 32-bit integer: at most five bytes.
            ulong z = (ulong)(uint)((whole << 1) ^ (whole >> 31));
            while (z >= 0x80)
            {
                b[p++] = (byte)(z | 0x80);
                z >>= 7;
            }

            b[p++] = (byte)z;
        }

        _pos = p;
        return true;
    }

    internal void Zigzag(long v) => Varint((ulong)((v << 1) ^ (v >> 63)));

    internal void Double(double d)
    {
        if (_closed)
        {
            return;
        }

        if (_pos + 8 > _buf.Length)
        {
            Grow(8);
        }

        BinaryPrimitives.WriteInt64LittleEndian(_buf.AsSpan(_pos), BitConverter.DoubleToInt64Bits(d));
        _pos += 8;
    }

    internal void Str(string s)
    {
        if (_closed)
        {
            return;
        }

        if (s.Length <= 64)
        {
            // Short plain-ASCII strings (names, tags, small answers) are copied directly.
            bool ascii = true;
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] >= 0x80)
                {
                    ascii = false;
                    break;
                }
            }

            if (ascii)
            {
                Varint((ulong)s.Length << 1);
                if (_pos + s.Length > _buf.Length)
                {
                    Grow(s.Length);
                }

                for (int i = 0; i < s.Length; i++)
                {
                    _buf[_pos + i] = (byte)s[i];
                }

                _pos += s.Length;
                return;
            }
        }

        // A JavaScript string may hold lone surrogates, which UTF-8 cannot carry: those strings are written as WTF-8
        // (each lone surrogate as its own three bytes) and flagged in the low bit of the length.
        if (!Wtf8.IsWellFormed(s))
        {
            byte[] w = Wtf8.Encode(s);
            Varint(((ulong)w.Length << 1) | 1);
            if (_pos + w.Length > _buf.Length)
            {
                Grow(w.Length);
            }

            w.CopyTo(_buf, _pos);
            _pos += w.Length;
            return;
        }

        int n = Encoding.UTF8.GetByteCount(s);
        Varint((ulong)n << 1);
        if (s.Length >= KeptStringLength)
        {
            // A script's text is held by the engine anyway, so the log encodes it only if it is ever read.
            Seal();
            (_done ??= []).Add((null, s, n));
            _doneLen += n;
            return;
        }

        if (_pos + n > _buf.Length)
        {
            Grow(n);
        }

        Encoding.UTF8.GetBytes(s, 0, s.Length, _buf, _pos);
        _pos += n;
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

    /// <summary>An entry call: <see cref="ScriptEngine.ImportModule(string, System.Threading.CancellationToken)"/>.</summary>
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

    /// <summary>An entry call: a syntax tree the host built was evaluated as a script. Its number in <see cref="RecordLog.Trees"/>.</summary>
    TreeEval = 32,

    /// <summary>An entry call: a syntax tree the host built was evaluated as an async function body. Its number in <see cref="RecordLog.Trees"/>.</summary>
    TreeAsyncBody = 33,

    /// <summary>An entry call: an async script cell given as text. The text and the file name.</summary>
    Cell = 34,

    /// <summary>An entry call: an async script cell given as a syntax tree the host built. Its number in <see cref="RecordLog.Trees"/>.</summary>
    TreeCell = 35,

    /// <summary>The next or previous time zone transition the host reported.</summary>
    ZoneTransition = 40,

    /// <summary>The host opened a budget: flags (1 fresh allocation count), fuel, wall clock and, when flagged, the allocation limit.</summary>
    Budget = 36,

    /// <summary>The innermost open budget closed.</summary>
    BudgetEnd = 37,

    /// <summary>The wall clock ran out inside a budget: the number of the deadline poll and the limit in milliseconds.</summary>
    Deadline = 38,

    /// <summary>A <c>deref()</c> found its target reclaimed: the number of the call and the target's id.</summary>
    WeakDeref = 41,

    /// <summary>An object guard refused a change: the number of the question and what it threw.</summary>
    Refused = 42,

    /// <summary>
    /// A call of a built-in found a reason to stop: the number of the call shifted left by two, the low bits 0 for a budget's
    /// deadline (the limit in milliseconds follows), 1 for an interrupt, 2 for a termination.
    /// </summary>
    NativeStop = 43,

    /// <summary>
    /// The thread had no stack for one more level of calls: the number of the check, then the built-ins called and the depth of calls
    /// there, which a replay compares with its own.
    /// </summary>
    StackOut = 44,

    /// <summary>The host charged or gave back budget: a byte (0 steps, 1 memory, 2 memory given back) and the amount.</summary>
    HostCharge = 45,

    /// <summary>A conversion of a long number began (see <see cref="Agent.LongConversion"/>). No payload.</summary>
    LongConversion = 46,

    /// <summary>A suspended function went on in a way earlier versions did not (see <see cref="Agent.NewResumption"/>). No payload.</summary>
    Resumption = 47,

    /// <summary>A stop token had fired when a host function ended: the cause (<see cref="Runtime.StopCause"/>), then the limit in ms for the wall clock.</summary>
    HostStop = 48,

    /// <summary>A limit or a stop request ended script under a host call where no other event says so; see <c>Agent.Cut</c>.</summary>
    Cut = 49,

    /// <summary>An async <c>yield*</c> returned the value of a completed inner <c>return()</c> without awaiting it. No payload.</summary>
    DelegatedReturn = 50,

    /// <summary>A request to stop that left the engine's queued jobs ended the run (<see cref="ScriptEngine.InterruptKeepingJobs"/>). No payload.</summary>
    JobsKept = 51,

    /// <summary>The wall clock or a cancellation ended an event loop that was waiting, between entry calls: the <see cref="LimitKind"/> (a byte), then the message.</summary>
    WaitEnded = 52,

    /// <summary>A deferred data property's delegate is about to run: the number of its definition.</summary>
    DeferredMade = 54,

    /// <summary>A limit left a host call without an event of the call: what the engine had counted by then (see <c>Agent.WriteCutState</c>).</summary>
    CutState = 55,
}

/// <summary>Reads events back from a log.</summary>
internal sealed class LogReader
{
    private readonly byte[] _buf;
    private readonly int _end;
    private double _lastClock;

    private readonly RecordLog _log;

    internal LogReader(RecordLog log)
    {
        _log = log;
        _buf = log.Buffer;
        _end = log.Length;
    }

    internal int Pos { get; private set; }

    /// <summary>The built tree an event names.</summary>
    internal BuiltUnit Tree(int index)
        => index >= 0 && index < _log.Trees.Count ? _log.Trees[index] : throw new ReplayDivergedException("the log names a syntax tree the host built in memory, and this log has no trees (a log read back from bytes cannot hold them)");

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

    /// <summary>
    /// When set, skipping an event notes here, for each object number the event names, where the last such name ends: every
    /// place that writes an object's number must be skipped through <see cref="SkipObjectNumber"/>.
    /// </summary>
    internal Dictionary<int, int>? ObjectNames;

    internal void SkipObjectNumber()
    {
        ulong id = Varint();
        if (ObjectNames is not null && id <= int.MaxValue)
        {
            ObjectNames[(int)id] = Pos;
        }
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

    private List<string?>? _members;

    /// <summary>Reads a host member name written by <see cref="RecordLog.Member(string)"/>.</summary>
    internal string Member()
    {
        ulong v = Varint();
        _members ??= [];
        if (v == 0)
        {
            int id = checked((int)Varint());
            string name = Str();
            while (_members.Count <= id)
            {
                _members.Add(null);
            }

            _members[id] = name;
            return name;
        }

        int index = checked((int)(v - 1));
        return index < _members.Count && _members[index] is { } known ? known : throw new FormatException("The record log names a host member it never defined.");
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

    /// <summary>The message of the next event, when that is the end of an entry call that failed; nothing is consumed.</summary>
    internal string? TryPeekEntryFailure()
    {
        if (!HasMore || Peek != LogTag.EntryEnd)
        {
            return null;
        }

        int save = Pos;
        Tag();
        string? failure = Next() == 1 ? Str() : null;
        SeekTo(save);
        return failure;
    }

    /// <summary>Skips the payload of an event whose tag has been read.</summary>
    internal void SkipBody(LogTag t)
    {
        switch (t)
        {
            case LogTag.Eval: case LogTag.AsyncBody: case LogTag.Cell: Str(); Str(); break;
            case LogTag.Module: Str(); break;
            case LogTag.TreeEval: case LogTag.TreeAsyncBody: case LogTag.TreeCell: Varint(); break;
            case LogTag.Jobs: break;
            case LogTag.Budget:
                byte budgetFlags = Next();
                Zigzag();
                Double();
                if ((budgetFlags & 1) != 0)
                {
                    Zigzag();
                }

                break;
            case LogTag.BudgetEnd: break;
            case LogTag.Deadline: Varint(); Double(); break;
            case LogTag.Await: Varint(); break;
            case LogTag.AwaitEnd: Next(); break;
            case LogTag.Refused:
                Varint();
                SkipOutcome();

                break;
            case LogTag.HostJob: Varint(); break;
            case LogTag.ClearKept: break;
            case LogTag.LongConversion: break;
            case LogTag.Resumption: break;
            case LogTag.DelegatedReturn: break;
            case LogTag.JobsKept: break;
            case LogTag.WaitEnded: Next(); Str(); break;
            case LogTag.DeferredMade: Varint(); break;
            case LogTag.CutState: for (int i = 0; i < 5; i++) { Varint(); } break;
            case LogTag.HostStop: if (Varint() == 0) { Double(); } break;
            case LogTag.Cut: Varint(); if (Next() == 0) { Double(); } break;
            case LogTag.Stop: Varint(); break;
            case LogTag.HostCharge: Next(); Varint(); break;
            case LogTag.NativeStop: if ((Varint() & 3) == 0) { Double(); } break;
            case LogTag.WeakDeref: Varint(); Varint(); break;
            case LogTag.StackOut: Varint(); Varint(); Varint(); break;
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
            case LogTag.HostCall: Member(); SkipOutcome(); break;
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
            case 1: SkipObjectNumber(); break;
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
            case ErrorRecipe.Outcome: ErrorRecipe.Skip(this); break;
            case 3: break;
            case 4: Varint(); break;
            case 5: break;
            case 6: Varint(); break;
            case 7: break;
            case 8: SkipObjectNumber(); break;
            case Recorder.LimitOutcome: Next(); Str(); break;
            case Recorder.ThrownErrorOutcome:
                if (Next() == 1)
                {
                    SkipObjectNumber();
                }
                else
                {
                    Next();
                    ErrorRecipe.Skip(this);
                }

                break;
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
        // Nearly all text holds no surrogate at all, which a vectorised search settles; a whole script is checked when it is logged.
        // ASCII is answered without the range search, which allocates until its code is tiered up.
        if (System.Text.Ascii.IsValid(s))
        {
            return true;
        }

        int first = s.AsSpan().IndexOfAnyInRange('\uD800', '\uDFFF');
        if (first < 0)
        {
            return true;
        }

        for (int i = first; i < s.Length; i++)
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
