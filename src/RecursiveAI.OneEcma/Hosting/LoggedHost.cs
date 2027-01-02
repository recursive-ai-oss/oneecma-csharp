using System.Runtime.CompilerServices;
using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma;

/// <summary>The state of recording or replaying one run: the log, the reader when replaying, and the host calls and tasks in flight.</summary>
internal sealed class Recorder
{
    /// <summary>The promise the latest <c>Await</c> event named, so the event that ends the wait can number its result.</summary>
    internal PromiseObject? PendingAwait;

    internal Recorder(RecordLog log, LogReader? reader)
    {
        Log = log;
        Reader = reader;
        if (reader is not null)
        {
            Prescan();
        }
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
            Log.Str(ag.SourceKey(f.Source));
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
            if (ag.TryFindSource(source, out Text.SourceText? text))
            {
                frames.Add(new StackFrameInfo(function, text, new Text.Span(start, end), (flags & 4) != 0, (flags & 1) != 0) { Pos = pos, IsTopLevel = (flags & 2) != 0, TypeName = type });
            }
        }

        return new AsyncStackContext(ag, frames);
    }

    /// <summary>Module load requests of a replay that the log says finish later, by number.</summary>
    private Dictionary<long, ModuleLoadRequest>? _PendingLoadsTable;
    internal Dictionary<long, ModuleLoadRequest> PendingLoads => _PendingLoadsTable ??= [];

    /// <summary>
    /// Log writes that belong after the entry of the host call being recorded (the settlement of a task that was already complete);
    /// null outside a recorded host call.
    /// </summary>
    internal List<Action>? Deferred;

    /// <summary>True while a recorded host call runs; <see cref="Deferred"/> is made when the first write needs it (most calls have none).</summary>
    internal bool Deferring;

    /// <summary>Set by a replay that met a level of nesting its thread has no stack for.</summary>
    internal bool NeedsStack;

    /// <summary>Runs <paramref name="write"/> now, or after the current host call's entry when one is being recorded.</summary>
    internal void Emit(Action write)
    {
        if (Deferring)
        {
            (Deferred ??= []).Add(write);
        }
        else
        {
            write();
        }
    }

    /// <summary>The latest host call that started one task, one that was done at once; its settlement follows the call in the log.</summary>
    internal long DoneTaskCall = -1;

    /// <summary>Promises of replayed host tasks that have not settled, by call id.</summary>
    internal Dictionary<long, PromiseObject> PendingTasks => _pendingTasks ??= [];

    private Dictionary<long, PromiseObject>? _pendingTasks;

    /// <summary>The host member and the script frames at the call of each pending replayed task, so a failure of the task is reported at the call, as in the recording.</summary>
    internal Dictionary<long, (string Member, List<StackFrameInfo> Frames)> PendingSites => _pendingSites ??= [];

    private Dictionary<long, (string Member, List<StackFrameInfo> Frames)>? _pendingSites;

    internal string? Divergence;

    // ---- numbering of objects that cross the boundary -----------------------------------------------------

    private const int MaxChildren = 64;

    private int _nextId;

    /// <summary>
    /// A replay's objects by number, those a later event of the log still names; null in a recording, which only writes the
    /// number on the object so that numbering never keeps it alive.
    /// </summary>
    private ReplayObjects? _objects;

    /// <summary>
    /// Buffers, typed arrays and DataViews the running host function took writable bytes of (<see cref="JsRealm.GetWritableBytes"/>), in
    /// the order it did. When the function ends, what it may have written is logged as <see cref="OpKind.WriteBytes"/> operations, or, in a
    /// host function that runs again in a replay, matched with them.
    /// </summary>
    internal List<JsObject>? Dirty;

    /// <summary>Host call whose nested operations used an operand the log cannot name: its replay runs the host function again.</summary>
    internal bool ForceOpaque;

    /// <summary>An operation a host function asked for was ended by a limit or a cancellation: the log has its start and no matching end a replay can follow.</summary>
    internal bool CutShort;

    /// <summary>The log holds a <see cref="LogTag.Cut"/> of this run.</summary>
    internal bool CutHere;

    // Where the log's last cut ends, found when first asked: -2 not looked yet, -1 none.
    private int _lastCut = -2;

    // For each entry call in which a budget's deadline ran out: where the call starts in the log, and where its last deadline ends.
    private (int[] From, int[] To)? _deadlines;

    /// <summary>
    /// True in a replay whose log still holds a place where the run is to be ended: a cut or a stop anywhere ahead, or a budget's
    /// deadline in the entry call being replayed. A deadline of a later call says nothing about how far this one got.
    /// </summary>
    internal bool CutAhead()
    {
        if (Reader is not { } reader)
        {
            return false;
        }

        if (_lastCut == -2)
        {
            // A reader of its own: reading times moves state in a reader.
            _lastCut = Math.Max(Log.LastOf(LogTag.Cut), Log.LastOf(LogTag.HostStop));
        }

        if (reader.Pos < _lastCut)
        {
            return true;
        }

        (int[] from, int[] to) = _deadlines ??= Log.DeadlinesByEntry();
        int next = Array.BinarySearch(to, reader.Pos + 1);
        next = next < 0 ? ~next : next;
        return next < to.Length && reader.Pos >= from[next];
    }

    /// <summary>A platform member was ended by its stop token; a replay does not run it, so the host state it rebuilds is behind.</summary>
    internal bool LiveStopped;

    /// <summary>The calls the run ended at because a stop token had fired; what their tasks produce is not logged.</summary>
    internal HashSet<long>? StoppedCalls;

    /// <summary>
    /// The calls a limit or a stop request ended, with no event of the call. Their tasks settle as any other, but nothing of them is
    /// logged or charged: a replay does not run the function, so it has no such task.
    /// </summary>
    internal HashSet<long>? CutCalls;

    /// <summary>
    /// The calls whose task's promise may be known outside the function before the call is over: it passed the engine a value the log
    /// cannot hold, which may be the promise, or the promise was rejected and the host may hear of it.
    /// </summary>
    internal HashSet<long>? ExposedTaskCalls;

    /// <summary>Depth of host functions that run again in a replay; while above zero the host's calls into the engine are matched with the log.</summary>
    internal int LiveDepth;

    /// <summary>Above zero while the engine converts a finished task's result into script values: what the host's converter does to the engine there belongs to the settlement, not to the log's operations.</summary>
    internal int Suspended;

    /// <summary>Above zero inside host code that a replay runs again whatever called it: a global factory or the delegate of a deferred property.</summary>
    internal int Rebuilding;

    /// <summary>True while the continuation of a task that runs again in a replay is being pumped; the engine calls it makes are already log entries.</summary>
    internal bool Detached;

    /// <summary>True while a host function body runs and no callback is running: the only place a nested operation event can be written.</summary>
    internal bool InHostFn;

    /// <summary>
    /// True while a host function body runs that a replay does not run again. What it builds for script is charged once, from the value it
    /// returns (<see cref="ValueCodec.Charge"/>), in the recording and in the replay alike; charging its own allocations too would make the
    /// recording reach a memory limit earlier than the replay, which has only the returned value to charge.
    /// </summary>
    internal bool HostFnNotRerun;

    /// <summary>The error the latest operation of the current host call threw (a recording), so a host call that ends by rethrowing it can say so.</summary>
    internal JsException? LastCallbackError;

    /// <summary>The log started with the marker of a host that owns the job queue (see <see cref="IJsJobQueueHost"/>).</summary>
    internal bool OwnsJobs;

    /// <summary>The host also tracks promise rejections itself.</summary>
    internal bool TracksRejections;

    /// <summary>Jobs the replay's engine handed to its (absent) host, by number, waiting for the log to run them.</summary>
    private Dictionary<int, HostJob>? _PendingJobsTable;
    internal Dictionary<int, HostJob> PendingJobs => _PendingJobsTable ??= [];

    /// <summary>Tasks whose settlement the log records as not data: the host function that started them runs again in a replay.</summary>
    private HashSet<long>? _LiveSettlesTable;
    internal HashSet<long> LiveSettles => _LiveSettlesTable ??= [];

    /// <summary>Tasks of host functions that run again in a replay, by call id: what to do when the log settles them.</summary>
    private Dictionary<long, Action>? _LiveTasksTable;
    internal Dictionary<long, Action> LiveTasks => _LiveTasksTable ??= [];

    /// <summary>Reads the whole log once for what a replay must know before it reaches it.</summary>
    private void Prescan()
    {
        var r = new LogReader(Log) { ObjectNames = [] };
        int lastDeath = 0;
        while (r.HasMore)
        {
            if (r.Peek == LogTag.Settle)
            {
                int save = r.Pos;
                r.Tag();
                long id = (long)r.Varint();
                if (r.Next() == 3)
                {
                    LiveSettles.Add(id);
                }

                r.SeekTo(save);
            }
            else if (r.Peek == LogTag.Config)
            {
                int save = r.Pos;
                r.Tag();
                byte flags = r.Next();
                OwnsJobs = (flags & 1) != 0;
                TracksRejections = (flags & 2) != 0;
                r.SeekTo(save);
            }

            bool death = r.Peek == LogTag.Weak && r.PeekVarintAfterTag() > 0;
            r.SkipEvent();
            if (death)
            {
                lastDeath = r.Pos;
            }
        }

        _objects = new ReplayObjects(r.ObjectNames, lastDeath);
    }

    internal static bool TryGetId(JsObject o, out int id)
    {
        id = o.RecordId - 1;
        return id >= 0;
    }

    internal static bool TryGetKnown(JsValue v, out int id)
    {
        id = -1;
        return v.IsObject && TryGetId((JsObject)v.Ref!, out id);
    }

    /// <summary>
    /// Gives the object its number if it has none yet. A recording and its replay cross between script and .NET at the same
    /// points, so both number the same objects the same way, and an event of the log names an object by this number.
    /// </summary>
    internal int Number(JsObject o)
    {
        if (TryGetId(o, out int id))
        {
            return id;
        }

        id = _nextId++;
        o.RecordId = id + 1;
        _objects?.Add(id, o, Reader!.Pos);

        return id;
    }

    /// <summary>The object a replay reads the number of, just now, from the log.</summary>
    internal JsObject ById(int id) => _objects?.Take(id, Reader!.Pos) ?? throw Diverged("an object the script or the host passed across", LogTag.Callback);

    /// <summary>Numbers what crosses to .NET with one value: the object itself and, one level down, the members of plain objects and arrays.</summary>
    internal void Register(JsValue v) => Register(v, 0);

    /// <summary>Numbers the objects a host function receives: its arguments and receiver.</summary>
    internal void RegisterKnown(JsValue thisValue, ReadOnlySpan<JsValue> args)
    {
        Register(thisValue, 0);
        foreach (JsValue a in args)
        {
            Register(a, 0);
        }
    }

    /// <summary>
    /// <see cref="RegisterKnown"/> for the common case: when no object among the receiver and arguments still needs a number, nothing is
    /// done and no further call is made.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal void RegisterKnownQuick(JsValue thisValue, ReadOnlySpan<JsValue> args)
    {
        // Scalars are screened out with checks against sealed types first: the test for "is an object" is a call, and most receivers repeat.
        bool needed = false;
        object? receiver = thisValue.Ref;
        if (!ReferenceEquals(receiver, _numberedReceiver) && receiver is not (null or string) && receiver is JsObject ro)
        {
            if (ro.RecordId == 0)
            {
                needed = true;
            }
            else
            {
                _numberedReceiver = receiver;
            }
        }

        for (int i = 0; i < args.Length && !needed; i++)
        {
            object? r = args[i].Ref;
            needed = r is not (null or string) && r is JsObject { RecordId: 0 };
        }

        if (needed)
        {
            RegisterKnown(thisValue, args);
        }
    }

    internal void ForgetNumberedReceiver() => _numberedReceiver = null;

    // The last receiver found to have a number already; objects keep their number, so it is not looked at again.
    private object? _numberedReceiver;

    private void Register(JsValue v, int depth)
    {
        if (!v.IsObject)
        {
            return;
        }

        var o = (JsObject)v.Ref!;
        if (TryGetId(o, out _))
        {
            return;
        }

        Number(o);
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
            if (!k.IsSymbol && !o.IsDeferred(k) && o.PeekOwnProperty(k, out PropertyDescriptor d) && !d.IsAccessor && d.Enumerable)
            {
                Register(d.Value, 1);
            }
        }
    }

    // ---- callback values ------------------------------------------------------------------------------

    /// <summary>Whether a value can be written as a callback value: data, or an object that has a number.</summary>
    internal bool Describable(JsValue v) => TryGetKnown(v, out _) || (v.Ref is JsObject o && _messageTable is not null && _messageTable.TryGetValue(o, out _)) || ValueCodec.CanEncode(v, this);

    // Values built by structured deserialization (a message delivered to this engine), with the bytes they came from. A callback that
    // receives one logs those bytes (kind 3), so a replay rebuilds the same value without the engine that sent it.
    private System.Runtime.CompilerServices.ConditionalWeakTable<JsObject, SerializedValue>? _messageTable;

    private System.Runtime.CompilerServices.ConditionalWeakTable<JsObject, SerializedValue> _messages => _messageTable ??= new();

    internal void NoteMessage(JsValue value, SerializedValue data)
    {
        if (value.Ref is JsObject o && data.IsPersistable && !Replaying)
        {
            _messages.AddOrUpdate(o, data);
        }
    }

    /// <summary>Writes a value as a flag byte then data (0), an object number (1), or nothing for a value the log cannot carry (2), which makes the host call run again in a replay.</summary>
    internal void WriteCv(JsValue v)
    {
        if (v.Ref is JsObject mo && _messageTable is not null && _messageTable.TryGetValue(mo, out SerializedValue? message))
        {
            Log.Byte(3);
            Log.Blob(message.Bytes.Span);
        }
        else if (TryGetKnown(v, out int id))
        {
            Log.Byte(1);
            Log.Varint((ulong)id);
        }
        else if (ValueCodec.CanEncode(v, this))
        {
            Log.Byte(0);
            ValueCodec.Encode(Log, v, this);
        }
        else
        {
            Log.Byte(2);
            ForceOpaque = true;
            if (TaskStarted)
            {
                (ExposedTaskCalls ??= []).Add(CurrentCall);
            }
        }
    }

    internal JsValue ReadCv(LogReader r, Realm realm)
    {
        switch (r.Next())
        {
            case 0:
                return ValueCodec.Decode(r, realm, this);
            case 1:
                return JsValue.FromObject(ById(checked((int)r.Varint())));
            case 3:
                return StructuredDeserializer.Run(realm.Agent, realm, SerializedValue.FromBytes(r.Blob()), new StructuredCloneOptions(), false, null, out _);
            default:
                // The recorded run held a value the log cannot carry; only the host function that made it can, and it runs again.
                return default;
        }
    }

    /// <summary>
    /// Ends the host function's writes through spans: each object it took writable bytes of is logged as a nested <see cref="OpKind.WriteBytes"/>
    /// operation holding the bytes now (before the function's own entry, where a replay performs them). A host function that runs
    /// again in a replay has written for real; its events are consumed instead. A buffer the host made and script never saw has no
    /// number and is left out: a replay rebuilds it.
    /// </summary>
    internal void FlushDirty()
    {
        List<JsObject>? list = Dirty;
        Dirty = null;
        if (list is null)
        {
            return;
        }

        foreach (JsObject o in list)
        {
            if ((HostBuffers.IsHostMade(o) && !TryGetId(o, out _))
                || !HostBuffers.TryRange(o, out byte[] data, out int start, out int count, out _))
            {
                continue;
            }

            if (Replaying)
            {
                Expect(LogTag.Callback);
                OpCodec.SkipPayload(Reader!);
                CheckEnd(false);
                continue;
            }

            if (!Log.IsReplayable)
            {
                return;
            }

            OpCodec.Write(this, OpKind.WriteBytes, new OpArgs { Realm = ScriptEngine.IndexOf(Agent.Current.Realm), A = JsValue.FromObject(o), Data = new ReadOnlyMemory<byte>(data, start, count) });
            WriteCallbackEnd(false);
        }
    }

    internal void WriteCallbackEnd(bool threw)
    {
        Log.Tag(LogTag.CallbackEnd);
        Log.Byte((byte)(threw ? 1 : 0));
    }

    /// <summary>
    /// A resource limit left an operation made by a host function, after the host opened a budget. The host function may catch it and go
    /// on, which only running it again repeats.
    /// </summary>
    internal void WriteCallbackLimit()
    {
        Log.Tag(LogTag.CallbackEnd);
        Log.Byte(2);
        ForceOpaque = true;
    }

    internal void WriteBudget(in BudgetSpec spec)
    {
        Log.Tag(LogTag.Budget);
        Log.Byte((byte)(spec.AllocationLimit >= 0 ? 1 : 0));
        Log.Zigzag(spec.Fuel);
        Log.Double(spec.WallClockMs);
        if (spec.AllocationLimit >= 0)
        {
            Log.Zigzag(spec.AllocationLimit);
        }
    }

    /// <summary>Reads the payload of a <see cref="LogTag.Budget"/> event (its tag already read).</summary>
    internal BudgetSpec ReadBudget()
    {
        LogReader r = Reader!;
        byte flags = r.Next();
        long fuel = r.Zigzag();
        double wallClock = r.Double();
        return new BudgetSpec(fuel, wallClock, (flags & 1) != 0 ? r.Zigzag() : -1);
    }

    /// <summary>Reads the end of an operation and checks it ended the way the recorded one did.</summary>
    internal void CheckEnd(bool threw)
    {
        LogReader end = Expect(LogTag.CallbackEnd);
        if (end.Next() != (threw ? 1 : 0))
        {
            Divergence ??= "an operation " + (threw ? "threw where the recorded run returned" : "returned where the recorded run threw");
            throw new ReplayDivergedException(Divergence);
        }
    }

    /// <summary>Runs a nested operation event (its tag already read) in the replay and returns the error it threw, if any.</summary>
    internal JsException? RunNestedOp()
    {
        OpKind kind = OpCodec.Read(this, Reader!, Agent.Current.Realm, out OpArgs a);
        JsException? thrown = null;
        JsValue v = default;
        Agent.Current.StartOperationNumbering();
        try
        {
            v = Engine!.Perform(kind, a, default);
        }
        catch (JsException je)
        {
            thrown = je;
        }

        CheckEnd(thrown is not null);
        if (thrown is null && kind != OpKind.OwnKeys)
        {
            Register(v);
        }

        return thrown;
    }

    /// <summary>
    /// Looks ahead from the first event of a host function's call for the host call event that ends it (events between belong to
    /// operations it made) and says whether the function runs again in the replay: its result was not data, or it started a task
    /// that settles with something that is not data.
    /// </summary>
    internal bool HostCallRunsAgain(bool live)
    {
        LogReader r = Reader!;
        int save = r.Pos;
        try
        {
            int depth = 0;
            while (r.HasMore)
            {
                LogTag t = r.Tag();
                switch (t)
                {
                    case LogTag.Callback:
                        OpCodec.SkipPayload(r);
                        depth++;
                        break;
                    case LogTag.CallbackEnd:
                        r.Next();
                        depth--;
                        break;
                    case LogTag.EntryEnd when depth == 0:
                        return false; // a limit ended the run inside the function: it has no host call event
                    case LogTag.HostStop when depth == 0:
                        return false; // the run ends here: what the function did is in the log, and it is not run
                    case LogTag.HostCall when depth == 0:
                        r.Member();
                        byte outcome = r.Next();
                        return outcome == 3 || outcome == 6 || (outcome == 4 && LiveSettles.Contains((long)r.Varint())) || (live && outcome is 0 or 1 or 2 or 5 or 7 or 8 or ThrownErrorOutcome);
                    default:
                        r.SkipBody(t);
                        break;
                }
            }

            return false;
        }
        finally
        {
            r.SeekTo(save);
        }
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

    internal void WriteHostCallValue(HostCalls.Site site, JsValue result)
    {
        if (!TaskStarted && !ForceOpaque && result.Ref is null or string && !result.IsHole && Log.TryHostScalar(site, result))
        {
            return;
        }

        Log.Tag(LogTag.HostCall);
        Log.Member(site);
        if (result.IsHole)
        {
            // A platform object's property handler found nothing (the value, not an error); outcome 7 carries no data.
            Log.Byte(7);
        }
        else if (TaskStarted)
        {
            Log.Byte((byte)(ForceOpaque ? 6 : 4));
            Log.Varint((ulong)CurrentCall);
        }
        else if (!ForceOpaque && result.Ref is JsObject buffer && HostBuffers.IsBufferSource(buffer) && TryGetId(buffer, out int bufferId))
        {
            // The host returned a buffer script already owns (the one it filled in place): the result is that object, by number. Its bytes are
            // what the nested WriteBytes events made them, so the function need not run again.
            Log.Byte(8);
            Log.Varint((ulong)bufferId);
        }
        else if (!ForceOpaque && ValueCodec.CanEncode(result))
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

    /// <summary>
    /// Logs that the object guard answered question <paramref name="question"/> by throwing a script value. A replay has no guard, so the
    /// entry holds what it needs to throw the same: an object by its number, data, or the recipe of an error the guard created (which the
    /// replay creates again at the same point, so it gets the same stack).
    /// </summary>
    internal void WriteRefusal(long question, JsException thrown)
    {
        JsValue value = thrown.Value;
        bool known = TryGetKnown(value, out int id);
        ErrorRecipe? error = !known && value.Ref is JsError made && ReferenceEquals(made, Agent.Current.GuardError)
            ? ErrorRecipe.Of(made, Engine!)
            : null;
        if (!known && error is null && (value.Ref is JsError || !ValueCodec.CanEncode(value)))
        {
            Log.MarkNotReplayable("an object guard threw a value a replay cannot make again (throw an error the guard creates, or data)");
            return;
        }

        Log.Tag(LogTag.Refused);
        Log.Varint((ulong)question);
        if (known)
        {
            Log.Byte(8);
            Log.Varint((ulong)id);
        }
        else if (error is not null)
        {
            Log.Byte(ErrorRecipe.Outcome);
            error.Write(Log);
        }
        else
        {
            Log.Byte(2);
            ValueCodec.Encode(Log, value);
        }
    }

    /// <summary>The same for a .NET exception, in the layout of a host function's.</summary>
    internal void WriteRefusal(long question, string member, Exception e)
    {
        Log.Tag(LogTag.Refused);
        Log.Varint((ulong)question);
        WriteDotNetOutcome(e);
    }

    /// <summary>Reads the refusal the log has next and returns what to throw.</summary>
    internal Exception ReadRefusal(Realm realm, string member)
    {
        LogReader r = Expect(LogTag.Refused);
        r.Varint();
        if (r.Next() == ErrorRecipe.Outcome)
        {
            return new JsException(JsValue.FromObject(ErrorRecipe.Read(r, this)));
        }

        r.SeekTo(r.Pos - 1);
        try
        {
            // An object by number comes back as a value; everything else is thrown.
            return new JsException(ReadOutcome(r, member, realm, out _, out _, rec: this));
        }
        catch (JsException e)
        {
            return e;
        }
    }

    internal void WriteHostThrow(string member, JsException thrown, long errorsBefore)
    {
        Log.Tag(LogTag.HostCall);
        Log.Member(member);
        if (ForceOpaque)
        {
            Log.Byte(3);
        }
        else if (ReferenceEquals(thrown, LastCallbackError))
        {
            // The host let the error of one of its callbacks escape: replay throws the error the callback threw, not a copy of it.
            Log.Byte(5);
        }
        else if (thrown.Value.Ref is JsError error && IsOwnError(error) && TryWriteError(error, errorsBefore))
        {
            // Written: the replay throws the same error without running the function.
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

    /// <summary>
    /// The outcome of a host function that threw an error object of this engine: 1 then the object's number when it has one, or 0, a
    /// byte that says whether <c>stack</c> is still to be formatted at its first read, and the error's recipe.
    /// </summary>
    internal const byte ThrownErrorOutcome = 11;

    // Another engine's objects may carry numbers of that engine's log, so an error is only taken for one of this engine by what it
    // inherits from.
    private bool IsOwnError(JsError error)
    {
        int links = 0;
        for (JsObject? p = error.Shape.Proto; p is not null && links++ < 100; p = p.Shape.Proto)
        {
            if (Engine!.ErrorTypeOf(p).Name is not null)
            {
                return true;
            }
        }

        return false;
    }

    // Writes an error that has a number, or one that the function made during this call, which script cannot have seen. Any other may
    // be one that script holds, and a copy of it would not be equal to it. The recording must not change the error: in particular a
    // stack that is still to be formatted stays so.
    private bool TryWriteError(JsError error, long errorsBefore)
    {
        // Making an error is charged, and a replay that does not run the function makes only the one it reads here: with any other
        // made during the call, dropped ones too, a memory limit would be reached later.
        // After a limit ended a call of this run, only the function running again meets the cut where the recording made it.
        if (CutHere)
        {
            return false;
        }

        bool known = TryGetId(error, out int id);
        long made = Agent.Current.HostErrorsMade - errorsBefore;
        if (made != (known ? 0 : 1))
        {
            return false;
        }

        if (known)
        {
            Log.Byte(ThrownErrorOutcome);
            Log.Byte(1);
            Log.Varint((ulong)id);
            return true;
        }

        // The replay makes it again as `NewError` does for a built-in prototype and as `NewErrorObject` does for another, which give
        // different stacks; what the boundary attaches to an error for reports is not in the recipe.
        if (error.HostStamp <= errorsBefore || !error.Extensible || error.HostInfo is not null || error.Shape.Proto is not { } prototype
            || (Engine!.ErrorTypeOf(prototype).Name is null) != error.HostMadeWithPrototype
            || (!error.HostMadeWithPrototype && error.KindName is not null)
            // The replay captures its frames here. A nested host function, say, has more of them than are left by now.
            || !ErrorRecipe.HasFramesOfThisPoint(error))
        {
            return false;
        }

        bool pending = error.StackPending;
        JsValue? stack = null;
        if (pending && error.Shape.Lookup("stack", out PropFlags flags) is var slot and >= 0 && (flags & PropFlags.Accessor) == 0)
        {
            stack = error.Slots[slot];
        }

        if (ErrorRecipe.Of(error, Engine!, stack) is not { } recipe)
        {
            return false;
        }

        Log.Byte(ThrownErrorOutcome);
        Log.Byte(0);
        Log.Byte(pending ? (byte)1 : (byte)0);
        recipe.Write(Log);

        // Numbered as the replay numbers the one it makes: thrown again, it is the same object there too.
        Number(error);
        return true;
    }

    /// <summary>Reads what <see cref="ThrownErrorOutcome"/> holds (the outcome byte already read) and returns the error.</summary>
    internal JsObject ReadThrownError(LogReader r)
    {
        if (r.Next() == 1)
        {
            return ById(checked((int)r.Varint()));
        }

        bool pending = r.Next() == 1;
        var error = (JsError)ErrorRecipe.Read(r, this, exact: true);
        error.StackPending = pending;
        Number(error);
        return error;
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
            Log.Member(member);
        }

        WriteDotNetOutcome(e);
    }

    private const byte DotNetOutcome = 1;

    private void WriteDotNetOutcome(Exception e)
    {
        Log.Byte(DotNetOutcome);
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
        if (state != JsPromiseState.Pending && ValueCodec.CanEncode(promise.ResultRaw))
        {
            Log.Byte((byte)(state == JsPromiseState.Fulfilled ? 0 : 2));
            ValueCodec.Encode(Log, promise.ResultRaw);
        }
        else
        {
            // A function, a host object, a promise or an error object the host made: the host function that started the task runs
            // again in the replay, and the log only says when its task settles.
            Log.Byte(3);
        }

        if (state == JsPromiseState.Fulfilled)
        {
            Register(promise.ResultRaw);
        }
    }

    /// <summary>The outcome of a task settlement that a resource limit ended: the kind (a byte) and the message.</summary>
    internal const byte LimitOutcome = 10;

    internal void LogLimitSettlement(long callId, JsLimitException limit)
    {
        if (Replaying || callId < 0)
        {
            return;
        }

        Log.Tag(LogTag.Settle);
        Log.Varint((ulong)callId);
        Log.Byte(LimitOutcome);
        Log.Byte((byte)limit.Kind);
        Log.Str(limit.Message);
    }

    /// <summary>Writes a host call whose nested operations used something the log cannot name: the replay runs the host function again.</summary>
    internal void WriteOpaqueCall(string member)
    {
        Log.Tag(LogTag.HostCall);
        Log.Member(member);
        Log.Byte(3);
    }

    // ---- reading ---------------------------------------------------------------------------------------

    /// <summary>Settles the replayed host tasks whose settlement is next in the log, in recorded order.</summary>
    internal void SettleReady()
    {
        LogReader r = Reader!;
        while (r.Peek == LogTag.Settle && (PendingTasks.ContainsKey(r.PeekVarintAfterTag()) || LiveTasks.ContainsKey(r.PeekVarintAfterTag())))
        {
            r.Tag();
            long id = (long)r.Varint();
            int outcome = r.Pos;
            if (r.Next() == LimitOutcome)
            {
                // The recorded run ended here. A task that runs again is left alone: the charges that ended it are events of the log.
                var kind = (LimitKind)r.Next();
                string message = r.Str();
                LiveTasks.Remove(id);
                PendingTasks.Remove(id);
                PendingSites.Remove(id);
                throw Agent.Current.Limit(kind, message);
            }

            r.SeekTo(outcome);
            if (LiveTasks.Remove(id, out Action? settleLive))
            {
                // The host function that started this task ran again: wait for its task and settle as the recording did.
                r.SkipOutcomeBytes();
                settleLive();
                continue;
            }

            PromiseObject p = PendingTasks[id];
            PendingTasks.Remove(id);
            PendingSites.Remove(id, out (string Member, List<StackFrameInfo> Frames) site);
            try
            {
                // The script is charged once, from the value, below.
                JsValue v = ReadAnswer(r, site.Member ?? "task", out bool opaque, out _, site.Frames, null);
                if (opaque)
                {
                    throw Diverged("a settled task value", LogTag.Settle);
                }

                ValueCodec.Charge(Agent.Current, v);
                Register(v);
                Promises.ResolveWith(p, v);
            }
            catch (JsException je)
            {
                Promises.Reject(p, je.Value, je.Site);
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

    /// <summary>
    /// <see cref="ReadOutcome"/> for the answer of a host call or a settled task. Building the recorded value is the replay's own work and
    /// is charged nothing. The error made for a .NET exception is the exception: the recording charged it as it charges any error, and the
    /// bill decides where a memory limit ends the run and where script looks for a stop request.
    /// </summary>
    internal JsValue ReadAnswer(LogReader r, string member, out bool opaque, out long taskId, IReadOnlyList<StackFrameInfo>? scriptFrames, JsException? callbackError)
    {
        byte first = r.Next();
        r.SeekTo(r.Pos - 1);
        if (first == DotNetOutcome)
        {
            return ReadOutcome(r, member, Agent.Current.Realm, out opaque, out taskId, scriptFrames, callbackError, this);
        }

        bool carried = false;
        long id = -1;
        JsValue v = Agent.Current.Diagnose(() => ReadOutcome(r, member, Agent.Current.Realm, out carried, out id, scriptFrames, callbackError, this));
        opaque = carried;
        taskId = id;
        return v;
    }

    /// <summary>Reads the outcome of a host call or task settlement and applies it: returns the value, throws the recorded error, or reports an opaque result.</summary>
    internal static JsValue ReadOutcome(LogReader r, string member, Realm realm, out bool opaque, out long taskId, IReadOnlyList<StackFrameInfo>? scriptFrames = null, JsException? callbackError = null, Recorder? rec = null)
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
            case 6:
                taskId = (long)r.Varint();
                return default;
            case 7:
                return JsValue.Hole;
            case 8:
                {
                    int id = checked((int)r.Varint());
                    return rec is null ? throw new FormatException("The record log has a buffer result where none can be.") : JsValue.FromObject(rec.ById(id));
                }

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

    /// <summary>
    /// Drops the kept locale and zone, so the next read of each asks the host (and is logged) again. These two are all the engine keeps:
    /// offsets are asked for every time, and formatters kept for the toLocale methods are looked up under the defaults they were built for.
    /// </summary>
    internal void ForgetDefaults()
    {
        _locale = null;
        _zone = null;
    }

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

    public bool TryGetTimeZoneTransition(string zoneId, double epochMs, bool forward, out double transitionMs)
    {
        if (rec.Replaying)
        {
            LogReader r = rec.Expect(LogTag.ZoneTransition);
            byte flags = r.Next();
            transitionMs = (flags & 2) != 0 ? r.Double() : double.NaN;
            return (flags & 1) != 0;
        }

        bool known = inner.TryGetTimeZoneTransition(zoneId, epochMs, forward, out transitionMs);
        bool has = !double.IsNaN(transitionMs);
        rec.Log.Tag(LogTag.ZoneTransition);
        rec.Log.Byte((byte)((known ? 1 : 0) | (has ? 2 : 0)));
        if (has)
        {
            rec.Log.Double(transitionMs);
        }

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
        catch (Exception e) when (e is not (JsLimitException or JsInternalException or OperationCanceledException or JsException) && !request.IsFinished)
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

    // A code-like object is the host's own: a log cannot hold it, and what it says cannot be asked again.
    public string? GetCodeForEval(JsValue argument)
    {
        if (rec.Replaying)
        {
            return null;
        }

        string? code = inner.GetCodeForEval(argument);
        if (code is not null)
        {
            rec.Log.MarkNotReplayable("eval or a function constructor was given a code-like object of the host");
        }

        return code;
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

    // How many calls of the host's tracker are on the stack.
    private int _inTracker;

    public void PromiseRejectionTracker(JsObject promise, bool handled)
    {
        // The promise reaches the host here (it may fire unhandledrejection with it later), so it is numbered, with or without a host.
        rec.Register(JsValue.FromObject(promise));
        if (!rec.Replaying)
        {
            // A tracker that follows the reason and rejects a promise for what it finds is here again, as deep as script linked its values,
            // so a call from inside one asks for room. The first call does not: it often comes right after a RangeError for the stack,
            // where refusing it would keep the host from hearing of a rejection that it always heard of.
            if (_inTracker > 0 && Agent.Current is { } agent && !agent.HasHostRoom())
            {
                throw agent.StackRanOutBeforeHostCode();
            }

            _inTracker++;
            try
            {
                inner.PromiseRejectionTracker(promise, handled);
            }
            finally
            {
                _inTracker--;
            }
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

    public void CollectForWeakReferences() => inner.CollectForWeakReferences();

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

    public void WeakTargetDerefCollected(long deref, long id)
    {
        if (rec.Replaying)
        {
            return;
        }

        rec.Log.Tag(LogTag.WeakDeref);
        rec.Log.Varint((ulong)deref);
        rec.Log.Varint((ulong)id);
        inner.WeakTargetDerefCollected(deref, id);
    }

    public bool ReplayWeakDeref(long deref, long id)
    {
        if (!rec.Replaying)
        {
            return inner.ReplayWeakDeref(deref, id);
        }

        if (rec.Reader!.Peek != LogTag.WeakDeref || rec.Reader.PeekVarintAfterTag() != deref)
        {
            return false;
        }

        LogReader r = rec.Expect(LogTag.WeakDeref);
        r.Varint();
        r.Varint();
        return true;
    }

    public bool CanBlock => inner.CanBlock;
}
