using System.Runtime.CompilerServices;
using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma;

/// <summary>The state of recording or replaying one run: the log, the reader when replaying, and the host calls and tasks in flight.</summary>
internal sealed class Recorder
{
    internal Recorder(RecordLog log, LogReader? reader)
    {
        Log = log;
        Reader = reader;
    }

    internal RecordLog Log { get; }

    internal LogReader? Reader { get; }

    internal bool Replaying => Reader is not null;

    /// <summary>Number of entry calls (scripts evaluated, modules loaded, job drains) started so far; the first is 0.</summary>
    internal int EntryCount;

    internal long NextCallId;

    /// <summary>The id of the host call being made, so a task bridge started inside it can name itself in the log.</summary>
    internal long CurrentCall = -1;

    internal bool TaskStarted;

    /// <summary>The engine this recorder belongs to, so a module load the host finishes later can be posted back to it.</summary>
    internal ScriptEngine? Engine { get; set; }

    internal long NextLoadId;

    /// <summary>The async context a replayed callback runs in, read from the log just before it.</summary>
    internal AsyncStackContext? PendingTail;

    /// <summary>Writes the frames of the current async context, if script runs on behalf of host work that was started earlier.</summary>
    internal void WriteAsyncTail(Agent ag)
    {
        if (AsyncStackContext.TailFor(ag) is not { Count: > 0 } tail)
        {
            return;
        }

        Log.Tag(LogTag.AsyncTail);
        Log.Varint((ulong)tail.Count);
        foreach (StackFrameInfo f in tail)
        {
            Log.Str(f.Function);
            Log.Str(f.Source.Name);
            Log.Varint((ulong)f.Span.Start);
            Log.Varint((ulong)f.Span.End);
            Log.Zigzag(f.Pos);
            Log.Byte((byte)((f.IsConstruct ? 1 : 0) | (f.IsTopLevel ? 2 : 0) | (f.IsAsync ? 4 : 0) | (f.TypeName is not null ? 8 : 0)));
            if (f.TypeName is not null)
            {
                Log.Str(f.TypeName);
            }
        }
    }

    /// <summary>Reads what <see cref="WriteAsyncTail"/> wrote and rebuilds the frames from the sources the replay has run; a frame of code the replay cannot find is dropped.</summary>
    internal AsyncStackContext ReadAsyncTail(Agent ag)
    {
        LogReader r = Reader!;
        r.Tag();
        var frames = new List<StackFrameInfo>();
        for (ulong n = r.Varint(); n > 0; n--)
        {
            string function = r.Str();
            string source = r.Str();
            int start = (int)r.Varint();
            int end = (int)r.Varint();
            int pos = (int)r.Zigzag();
            byte flags = r.Next();
            string? type = (flags & 8) != 0 ? r.Str() : null;
            if (ag.Sources.TryGetValue(source, out Text.SourceText? text))
            {
                frames.Add(new StackFrameInfo(function, text, new Text.Span(start, end), (flags & 4) != 0, (flags & 1) != 0) { Pos = pos, IsTopLevel = (flags & 2) != 0, TypeName = type });
            }
        }

        return new AsyncStackContext(ag, frames);
    }

    /// <summary>Module load requests of a replay that the log says finish later, by number.</summary>
    internal readonly Dictionary<long, ModuleLoadRequest> PendingLoads = [];

    /// <summary>
    /// Log writes that belong after the entry of the host call being recorded (the settlement of a task that was already complete);
    /// null outside a recorded host call.
    /// </summary>
    internal List<Action>? Deferred;

    /// <summary>Runs <paramref name="write"/> now, or after the current host call's entry when one is being recorded.</summary>
    internal void Emit(Action write)
    {
        if (Deferred is not null)
        {
            Deferred.Add(write);
        }
        else
        {
            write();
        }
    }

    /// <summary>Promises of replayed host tasks that have not settled, by call id.</summary>
    internal readonly Dictionary<long, PromiseObject> PendingTasks = [];

    /// <summary>The host member and the script frames at the call of each pending replayed task, so a failure of the task is reported at the call, as in the recording.</summary>
    internal readonly Dictionary<long, (string Member, List<StackFrameInfo> Frames)> PendingSites = [];

    internal string? Divergence;

    // ---- callbacks into script -------------------------------------------------------------------------

    private const int MaxKnown = 1024;
    private const int MaxChildren = 64;

    /// <summary>
    /// Objects (functions included) that script handed to a host function, numbered in the order they were first seen. A callback
    /// event names its function and any object argument by this number; a recording and its replay number them identically because
    /// both register at the entry of every host function.
    /// </summary>
    internal readonly List<JsObject> Known = [];

    private readonly Dictionary<JsObject, int> _knownIds = new(ReferenceEqualityComparer.Instance);

    /// <summary>True while a host function body runs and no callback is running: the only place a nested callback event can be written.</summary>
    internal bool InHostFn;

    /// <summary>The error the latest callback of the current host call threw (a recording), so a host call that ends by rethrowing it can say so.</summary>
    internal JsException? LastCallbackError;

    /// <summary>Results of the callbacks a replayed host call already ran, handed to the live host function when its result had to be recomputed.</summary>
    internal Queue<(JsValue Value, JsException? Thrown)>? Queued;

    internal bool TryGetKnown(JsValue v, out int id)
    {
        id = -1;
        return v.IsObject && _knownIds.TryGetValue((JsObject)v.Ref!, out id);
    }

    /// <summary>Numbers the objects a host function receives: its arguments and, one level down, the members of plain objects and arrays.</summary>
    internal void RegisterKnown(JsValue thisValue, ReadOnlySpan<JsValue> args)
    {
        Register(thisValue, 0);
        foreach (JsValue a in args)
        {
            Register(a, 0);
        }
    }

    private void Register(JsValue v, int depth)
    {
        if (!v.IsObject || Known.Count >= MaxKnown)
        {
            return;
        }

        var o = (JsObject)v.Ref!;
        if (!_knownIds.TryAdd(o, Known.Count))
        {
            return;
        }

        Known.Add(o);
        if (depth > 0 || !(o.GetType() == typeof(JsObject) || o.GetType() == typeof(JsArray)))
        {
            return;
        }

        var keys = new List<PropertyKey>();
        o.OwnKeys(keys);
        if (keys.Count > MaxChildren)
        {
            return;
        }

        foreach (PropertyKey k in keys)
        {
            if (!k.IsSymbol && o.GetOwnProperty(k, out PropertyDescriptor d) && !d.IsAccessor)
            {
                Register(d.Value, 1);
            }
        }
    }

    /// <summary>Whether a callback with this function, receiver and arguments can be written to the log; says why not otherwise.</summary>
    internal bool CanDescribeCallback(JsValue function, JsValue thisValue, ReadOnlySpan<JsValue> args, out string reason)
    {
        reason = string.Empty;
        if (!TryGetKnown(function, out _))
        {
            reason = "a function was called from .NET that script never passed to a host function, so the log cannot name it";
            return false;
        }

        if (!Describable(thisValue))
        {
            reason = "a callback was called with a receiver that is not data";
            return false;
        }

        foreach (JsValue a in args)
        {
            if (!Describable(a))
            {
                reason = "a callback was called with an argument that is neither data nor an object script passed to a host function";
                return false;
            }
        }

        return true;
    }

    // Values built by structured deserialization (a message delivered to this engine), with the bytes they came from. A callback that
    // receives one logs those bytes, so a replay rebuilds the same value without the engine that sent it.
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<JsObject, SerializedValue> _messages = new();

    internal void NoteMessage(JsValue value, SerializedValue data)
    {
        if (value.Ref is JsObject o && data.IsPersistable && !Replaying)
        {
            _messages.AddOrUpdate(o, data);
        }
    }

    private bool Describable(JsValue v) => TryGetKnown(v, out _) || (v.Ref is JsObject o && _messages.TryGetValue(o, out _)) || ValueCodec.CanEncode(v);

    internal void WriteCallback(JsValue function, JsValue thisValue, ReadOnlySpan<JsValue> args)
    {
        TryGetKnown(function, out int id);
        Log.Tag(LogTag.Callback);
        Log.Varint((ulong)id);
        WriteCallbackValue(thisValue);
        Log.Varint((ulong)args.Length);
        foreach (JsValue a in args)
        {
            WriteCallbackValue(a);
        }
    }

    private void WriteCallbackValue(JsValue v)
    {
        if (v.Ref is JsObject mo && _messages.TryGetValue(mo, out SerializedValue? message))
        {
            Log.Byte(2);
            Log.Blob(message.Bytes.Span);
        }
        else if (TryGetKnown(v, out int id))
        {
            Log.Byte(1);
            Log.Varint((ulong)id);
        }
        else
        {
            Log.Byte(0);
            ValueCodec.Encode(Log, v);
        }
    }

    internal void WriteCallbackEnd(bool threw)
    {
        Log.Tag(LogTag.CallbackEnd);
        Log.Byte((byte)(threw ? 1 : 0));
    }

    /// <summary>Reads a Callback event (the tag already consumed) and runs it in the replay; returns its result or the error it threw.</summary>
    internal (JsValue Value, JsException? Thrown) RunRecordedCallback(Realm realm, bool nested = true)
    {
        LogReader r = Reader!;
        int id = checked((int)r.Varint());
        if (id >= Known.Count)
        {
            throw Diverged("a function the script passed to a host function", LogTag.Callback);
        }

        JsValue thisValue = ReadCallbackValue(r, realm);
        int n = checked((int)r.Varint());
        var args = new JsValue[n];
        for (int i = 0; i < n; i++)
        {
            args[i] = ReadCallbackValue(r, realm);
        }

        JsValue value = default;
        JsException? thrown = null;
        try
        {
            value = Ops.Call(JsValue.FromObject(Known[id]), thisValue, args);
        }
        catch (JsException je)
        {
            thrown = je;
        }

        if (!nested)
        {
            // An entry call of its own: its outcome is the EntryEnd event, which the caller checks.
            return (value, thrown);
        }

        LogReader end = Expect(LogTag.CallbackEnd);
        if ((end.Next() == 1) != (thrown is not null))
        {
            Divergence ??= "a callback " + (thrown is null ? "returned where the recorded run threw" : "threw where the recorded run returned");
            throw new ReplayDivergedException(Divergence);
        }

        return (value, thrown);
    }

    private JsValue ReadCallbackValue(LogReader r, Realm realm)
    {
        byte kind = r.Next();
        if (kind == 0)
        {
            return ValueCodec.Decode(r, realm);
        }

        if (kind == 2)
        {
            return StructuredDeserializer.Run(realm.Agent, realm, SerializedValue.FromBytes(r.Blob()), new StructuredCloneOptions(), false, null, out _);
        }

        int id = checked((int)r.Varint());
        return id < Known.Count ? JsValue.FromObject(Known[id]) : throw Diverged("an object the script passed to a host function", LogTag.Callback);
    }

    internal Exception Diverged(string expected, LogTag actual)
    {
        Divergence ??= "the replay asked for " + expected + " but the log has " + actual;
        return new ReplayDivergedException(Divergence);
    }

    // ---- writing ---------------------------------------------------------------------------------------

    private double _lastClock;

    internal void WriteClock(double v)
    {
        Log.Tag(LogTag.Clock);
        if (v == Math.Floor(v) && Math.Abs(v) < 9e15)
        {
            Log.Byte(0);
            Log.Zigzag((long)(v - _lastClock));
            _lastClock = v;
        }
        else
        {
            Log.Byte(1);
            Log.Double(v);
        }
    }

    internal void WriteHostCallValue(string member, JsValue result)
    {
        Log.Tag(LogTag.HostCall);
        Log.Str(member);
        if (TaskStarted)
        {
            Log.Byte(4);
            Log.Varint((ulong)CurrentCall);
        }
        else if (ValueCodec.CanEncode(result))
        {
            Log.Byte(0);
            ValueCodec.Encode(Log, result);
        }
        else
        {
            // A function, a host object or another value that is not data: replay calls the host function again.
            Log.Byte(3);
        }
    }

    internal void WriteHostThrow(string member, JsException thrown)
    {
        Log.Tag(LogTag.HostCall);
        Log.Str(member);
        if (ReferenceEquals(thrown, LastCallbackError))
        {
            // The host let the error of one of its callbacks escape: replay throws the error the callback threw, not a copy of it.
            Log.Byte(5);
        }
        else if (ValueCodec.CanEncode(thrown.Value))
        {
            Log.Byte(2);
            ValueCodec.Encode(Log, thrown.Value);
        }
        else
        {
            Log.Byte(3);
        }
    }

    internal void WriteDotNet(string tag, string member, Exception e, long settleId = -1)
    {
        Log.Tag(settleId >= 0 ? LogTag.Settle : LogTag.HostCall);
        if (settleId >= 0)
        {
            Log.Varint((ulong)settleId);
        }
        else
        {
            Log.Str(member);
        }

        Log.Byte(1);
        Log.Str(e.GetType().Name);
        Log.Str(e.GetType().FullName ?? e.GetType().Name);
        Log.Str(e.Message);
        List<StackFrameInfo> frames = HostErrors.ParseFrames(e);
        Log.Varint((ulong)frames.Count);
        foreach (StackFrameInfo f in frames)
        {
            Log.Str(f.Function);
            Log.Str(f.Source.Name);
            Log.Varint((ulong)f.HostLine);
        }
    }

    internal void LogSettlement(long callId, JsPromise promise)
    {
        if (Replaying || callId < 0)
        {
            return;
        }

        Log.Tag(LogTag.Settle);
        Log.Varint((ulong)callId);
        JsPromiseState state = promise.State;
        if (state != JsPromiseState.Pending && ValueCodec.CanEncode(promise.Result))
        {
            Log.Byte((byte)(state == JsPromiseState.Fulfilled ? 0 : 2));
            ValueCodec.Encode(Log, promise.Result);
        }
        else
        {
            Log.MarkNotReplayable("a host task settled with a value that is not data, or with another promise");
            Log.Byte(3);
        }
    }

    // ---- reading ---------------------------------------------------------------------------------------

    /// <summary>Settles the replayed host tasks whose settlement is next in the log, in recorded order.</summary>
    internal void SettleReady()
    {
        LogReader r = Reader!;
        while (r.Peek == LogTag.Settle && PendingTasks.TryGetValue(r.PeekVarintAfterTag(), out PromiseObject? p))
        {
            r.Tag();
            long id = (long)r.Varint();
            PendingTasks.Remove(id);
            PendingSites.Remove(id, out (string Member, List<StackFrameInfo> Frames) site);
            try
            {
                JsValue v = ReadOutcome(r, site.Member ?? "task", Agent.Current.Realm, out bool opaque, out _, site.Frames);
                if (opaque)
                {
                    throw Diverged("a settled task value", LogTag.Settle);
                }

                ValueCodec.Charge(Agent.Current, v);
                Promises.ResolveWith(p, v);
            }
            catch (JsException je)
            {
                Promises.Reject(p, je.Value);
            }
        }
    }

    internal LogReader Expect(LogTag tag)
    {
        LogReader r = Reader!;
        if (r.Peek != tag)
        {
            throw Diverged(tag.ToString(), r.Peek);
        }

        r.Tag();
        return r;
    }

    /// <summary>Reads the outcome of a host call or task settlement and applies it: returns the value, throws the recorded error, or reports an opaque result.</summary>
    internal static JsValue ReadOutcome(LogReader r, string member, Realm realm, out bool opaque, out long taskId, IReadOnlyList<StackFrameInfo>? scriptFrames = null, JsException? callbackError = null)
    {
        opaque = false;
        taskId = -1;
        switch (r.Next())
        {
            case 0:
                return ValueCodec.Decode(r, realm);
            case 1:
                {
                    string typeName = r.Str();
                    string fullName = r.Str();
                    string message = r.Str();
                    var frames = new List<StackFrameInfo>();
                    for (ulong n = r.Varint(); n > 0; n--)
                    {
                        string fn = r.Str();
                        string file = r.Str();
                        int line = (int)r.Varint();
                        frames.Add(new StackFrameInfo(fn, new SourceText(string.Empty, file), new Span(0, 0)) { IsHost = true, HostLine = line });
                    }

                    throw HostErrors.FromParts(typeName, fullName, message, frames, null, member, scriptFrames);
                }

            case 2:
                throw new JsException(ValueCodec.Decode(r, realm));
            case 3:
                opaque = true;
                return default;
            case 4:
                taskId = (long)r.Varint();
                return default;
            case 5:
                throw callbackError is not null ? callbackError : new FormatException("The record log says a callback error escaped, but the replay ran no callback that threw.");
            default:
                throw new FormatException("Bad host call outcome in the record log.");
        }
    }
}

/// <summary>Raised when a replay asks for something the log does not have next: the code or the host differs from the recorded run.</summary>
internal sealed class ReplayDivergedException(string message) : Exception(message);

/// <summary>
/// Sits between the engine and the real host. When recording it forwards every call and logs the answer; when replaying it
/// answers from the log and never touches the real host.
/// </summary>
internal sealed class LoggedHost(IJsHost inner, Recorder rec) : IJsHost
{
    private string? _locale;
    private string? _zone;

    internal IJsHost Inner => inner;

    public double CurrentTimeMs()
    {
        if (rec.Replaying)
        {
            LogReader r = rec.Expect(LogTag.Clock);
            return r.Next() == 0 ? r.Clock() : r.Double();
        }

        double v = inner.CurrentTimeMs();
        rec.WriteClock(v);
        return v;
    }

    public double MonotonicMs()
    {
        if (rec.Replaying)
        {
            return rec.Expect(LogTag.Mono).Double();
        }

        double v = inner.MonotonicMs();
        rec.Log.Tag(LogTag.Mono);
        rec.Log.Double(v);
        return v;
    }

    public double NextRandom()
    {
        if (rec.Replaying)
        {
            return rec.Expect(LogTag.Random).Double();
        }

        double v = inner.NextRandom();
        rec.Log.Tag(LogTag.Random);
        rec.Log.Double(v);
        return v;
    }

    public string DefaultLocale => _locale ??= Cached(LogTag.Locale, () => inner.DefaultLocale);

    public string TimeZoneId => _zone ??= Cached(LogTag.ZoneId, () => inner.TimeZoneId);

    private string Cached(LogTag tag, Func<string> read)
    {
        if (rec.Replaying)
        {
            return rec.Expect(tag).Str();
        }

        string s = read();
        rec.Log.Tag(tag);
        rec.Log.Str(s);
        return s;
    }

    public bool TryGetTimeZoneOffset(string zoneId, double epochMs, out int offsetMs, out bool isDaylight)
    {
        if (rec.Replaying)
        {
            LogReader r = rec.Expect(LogTag.ZoneOffset);
            offsetMs = (int)r.Zigzag();
            byte flags = r.Next();
            isDaylight = (flags & 2) != 0;
            return (flags & 1) != 0;
        }

        bool known = inner.TryGetTimeZoneOffset(zoneId, epochMs, out offsetMs, out isDaylight);
        rec.Log.Tag(LogTag.ZoneOffset);
        rec.Log.Zigzag(offsetMs);
        rec.Log.Byte((byte)((known ? 1 : 0) | (isDaylight ? 2 : 0)));
        return known;
    }

    public HostModule? ResolveModule(string specifier, string? referrerId, IReadOnlyDictionary<string, string> attributes) => inner.ResolveModule(specifier, referrerId, attributes);

    public void HostLoadImportedModule(ModuleLoadRequest request)
    {
        if (rec.Replaying)
        {
            // The recording either had the answer before the host call returned (a Resolve event) or said it came later (LoadPending, then a LoadDone entry).
            LogReader r = rec.Reader!;
            request.MarkFinishedForReplay();
            if (r.Peek == LogTag.LoadPending)
            {
                r.Tag();
                long id = (long)r.Varint();
                request.Id = id;
                rec.PendingLoads[id] = request;
                return;
            }

            rec.Expect(LogTag.Resolve);
            request.Deliver(LoadOutcome.Read(r, request.Realm));
            return;
        }

        request.Id = rec.NextLoadId++;
        request.Tap = outcome =>
        {
            rec.Log.Tag(LogTag.Resolve);
            outcome.Write(rec.Log);
        };
        request.InCall = true;
        try
        {
            inner.HostLoadImportedModule(request);
        }
        catch (JsException e) when (!request.IsFinished)
        {
            request.Fail(e.Value);
        }
        catch (Exception e) when (e is not (JsLimitException or OperationCanceledException or JsException) && !request.IsFinished)
        {
            request.Fail(e);
        }
        finally
        {
            request.InCall = false;
        }

        if (!request.Delivered)
        {
            rec.Log.Tag(LogTag.LoadPending);
            rec.Log.Varint((ulong)request.Id);
            rec.Engine?.BeginHostOperation();
        }
    }

    public IReadOnlyList<string>? SupportedImportAttributes => _attrsRead ? _attrs : ReadAttributes();

    private bool _attrsRead;
    private IReadOnlyList<string>? _attrs;

    private IReadOnlyList<string>? ReadAttributes()
    {
        if (rec.Replaying)
        {
            LogReader r = rec.Expect(LogTag.ImportAttrs);
            if (r.Next() == 1)
            {
                var list = new List<string>();
                for (ulong n = r.Varint(); n > 0; n--)
                {
                    list.Add(r.Str());
                }

                _attrs = list;
            }
        }
        else
        {
            _attrs = inner.SupportedImportAttributes;
            rec.Log.Tag(LogTag.ImportAttrs);
            rec.Log.Byte((byte)(_attrs is null ? 0 : 1));
            if (_attrs is not null)
            {
                rec.Log.Varint((ulong)_attrs.Count);
                foreach (string a in _attrs)
                {
                    rec.Log.Str(a);
                }
            }
        }

        _attrsRead = true;
        return _attrs;
    }

    public IReadOnlyList<KeyValuePair<string, JsValue>> GetImportMetaProperties(string moduleId)
    {
        if (rec.Replaying)
        {
            LogReader r = rec.Expect(LogTag.MetaProps);
            var list = new List<KeyValuePair<string, JsValue>>();
            for (ulong n = r.Varint(); n > 0; n--)
            {
                string key = r.Str();
                list.Add(new KeyValuePair<string, JsValue>(key, ValueCodec.Decode(r, Agent.Current.Realm)));
            }

            return list;
        }

        IReadOnlyList<KeyValuePair<string, JsValue>> props = inner.GetImportMetaProperties(moduleId);
        bool data = true;
        foreach (KeyValuePair<string, JsValue> p in props)
        {
            data &= ValueCodec.CanEncode(p.Value);
        }

        if (!data)
        {
            rec.Log.MarkNotReplayable("import.meta was given a property that is not data (a function or host object)");
        }

        rec.Log.Tag(LogTag.MetaProps);
        rec.Log.Varint(data ? (ulong)props.Count : 0);
        if (data)
        {
            foreach (KeyValuePair<string, JsValue> p in props)
            {
                rec.Log.Str(p.Key);
                ValueCodec.Encode(rec.Log, p.Value);
            }
        }

        return props;
    }

    public string? EnsureCanCompileStrings(CompileStringsRequest request)
    {
        if (rec.Replaying)
        {
            if (rec.Reader!.Peek != LogTag.Csp)
            {
                return null;
            }

            LogReader r = rec.Expect(LogTag.Csp);
            if (r.Next() == 0)
            {
                return r.Str();
            }

            throw new JsException(ValueCodec.Decode(r, Agent.Current.Realm));
        }

        try
        {
            string? policy = inner.EnsureCanCompileStrings(request);
            if (policy is not null)
            {
                rec.Log.Tag(LogTag.Csp);
                rec.Log.Byte(0);
                rec.Log.Str(policy);
            }

            return policy;
        }
        catch (JsException e)
        {
            rec.Log.Tag(LogTag.Csp);
            rec.Log.Byte(1);
            if (ValueCodec.CanEncode(e.Value))
            {
                ValueCodec.Encode(rec.Log, e.Value);
            }
            else
            {
                rec.Log.MarkNotReplayable("a code-generation policy threw a value that is not data");
                ValueCodec.Encode(rec.Log, JsValue.Undefined);
            }

            throw;
        }
    }

    public void Print(string text)
    {
        if (!rec.Replaying)
        {
            inner.Print(text);
        }
    }

    public void JobEnqueued()
    {
        if (!rec.Replaying)
        {
            inner.JobEnqueued();
        }
    }

    public void PromiseRejectionTracker(JsObject promise, bool handled)
    {
        if (!rec.Replaying)
        {
            inner.PromiseRejectionTracker(promise, handled);
        }
    }

    public void InitializeImportMeta(string moduleId, JsObject meta)
    {
        if (!rec.Replaying)
        {
            inner.InitializeImportMeta(moduleId, meta);
        }
    }

    public void WeakTargetsCollected(IReadOnlyList<long> ids)
    {
        if (rec.Replaying)
        {
            return;
        }

        rec.Log.Tag(LogTag.Weak);
        rec.Log.Varint((ulong)ids.Count);
        foreach (long id in ids)
        {
            rec.Log.Varint((ulong)id);
        }

        inner.WeakTargetsCollected(ids);
    }

    public bool WantsWeakCollection()
    {
        // The decision itself is not logged: a policy point that says yes is followed by a Weak event (written by the collection
        // point), and every other event after the end of a job drain is the tag of the next entry call, never a Weak.
        return rec.Replaying ? rec.Reader!.Peek == LogTag.Weak : inner.WantsWeakCollection();
    }

    public IReadOnlyList<long>? ReplayWeakCollection()
    {
        if (!rec.Replaying)
        {
            return inner.ReplayWeakCollection();
        }

        LogReader r = rec.Expect(LogTag.Weak);
        var ids = new List<long>();
        for (ulong n = r.Varint(); n > 0; n--)
        {
            ids.Add((long)r.Varint());
        }

        return ids;
    }

    public bool CanBlock => inner.CanBlock;
}
