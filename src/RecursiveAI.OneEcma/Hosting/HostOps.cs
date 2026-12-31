using RecursiveAI.OneEcma.Runtime;
using System.Runtime.ExceptionServices;
using System.Globalization;
using RecursiveAI.OneEcma.Diagnostics;

namespace RecursiveAI.OneEcma;

/// <summary>The operations .NET code performs on script objects and realms. Each one that can run script (a getter, a proxy trap, a function) is an event of the record log.</summary>
internal enum OpKind : byte
{
    Call,
    Construct,
    Get,
    Set,
    Has,
    Delete,
    DefineData,
    DefineAccessor,
    OwnKeys,
    GetPrototypeOf,
    Eval,
    CreateRealm,
    PromiseResolve,
    PromiseReject,
    PromiseResult,
    PromiseOnSettled,
    ToStr,
    ToNum,

    /// <summary>CreateRealm with a host-defined global; the factory is host code, so it is never in the log.</summary>
    CreateHostRealm,

    /// <summary>Copies bytes into a buffer, typed array or DataView the host was given (operands: object, offset and bytes).</summary>
    WriteBytes,

    /// <summary>DetachArrayBuffer (25.1.3.5): the buffer and the detach key.</summary>
    Detach,

    /// <summary><see cref="ScriptEngine.ReleaseRealm(JsRealm)"/>; the event's realm number is the realm released.</summary>
    ReleaseRealm,

    /// <summary><see cref="ScriptEngine.ReloadHostDefaults"/>: no operands.</summary>
    HostDefaultsChanged,

    /// <summary><see cref="JsRealm.GuardObject"/>: the object. The guard itself is host code and is never in the log.</summary>
    GuardObject = 23,

    /// <summary><see cref="JsRealm.ForgetModules"/>: the ids, as strings.</summary>
    ForgetModules = 24,

    /// <summary><see cref="JsRealm.SetImmutablePrototype"/>: the object.</summary>
    SetImmutablePrototype = 25,

    /// <summary>ReleaseRealm with <see cref="ReleasedRealmJobs.RunPromiseJobs"/>.</summary>
    ReleaseRealmRunningJobs = 26,
}

/// <summary>The operands of one <see cref="OpKind"/>; which fields count depends on the kind (see <see cref="OpCodec"/>).</summary>
internal struct OpArgs
{
    internal int Realm;
    internal JsValue A;
    internal JsValue B;
    internal JsValue C;
    internal JsValue[]? List;
    internal string? S1;
    internal string? S2;
    internal int Flag;

    /// <summary>For <see cref="OpKind.WriteBytes"/>: the offset into the object's bytes and the bytes to copy there.</summary>
    internal int Offset;

    internal ReadOnlyMemory<byte> Data;

    /// <summary>For <see cref="OpKind.Eval"/> of a prepared script: saves parsing <see cref="S1"/>. Never written to the log; a replay parses the text.</summary>
    internal PreparedSource? Prepared;

    /// <summary>For <see cref="OpKind.CreateHostRealm"/>: the host's factory. Never written to the log; a replay uses its own.</summary>
    internal JsGlobalFactory? Factory;

    /// <summary>For <see cref="OpKind.PromiseOnSettled"/>: the host's reaction. Never written to the log.</summary>
    internal Action<JsPromiseState, JsValue>? OnSettled;

    /// <summary>For <see cref="OpKind.GuardObject"/>: the host's guard. Never written to the log; a replay asks none.</summary>
    internal JsMutationGuard? Guard;
}

/// <summary>Writes, reads and skips the operation events of the record log: a kind byte, the realm number, then the operands the kind's schema lists.</summary>
internal static class OpCodec
{
    // A, B, C: a callback value (a flag byte: 0 data, 1 object number, 2 not describable). L: a count and callback values.
    // 1, 2: strings. F: one byte.
    private static string Schema(OpKind k) => k switch
    {
        OpKind.Call => "ABL",
        OpKind.Construct => "AL",
        OpKind.ForgetModules => "L",
        OpKind.Get or OpKind.Has or OpKind.Delete => "A1",
        OpKind.Set => "A1B",
        OpKind.DefineData => "A1BF",
        OpKind.DefineAccessor => "A1BCF",
        OpKind.OwnKeys => "AF",
        OpKind.GetPrototypeOf or OpKind.PromiseResult or OpKind.PromiseOnSettled or OpKind.ToStr or OpKind.ToNum or OpKind.GuardObject or OpKind.SetImmutablePrototype => "A",
        OpKind.Eval => "12",
        OpKind.CreateRealm or OpKind.CreateHostRealm or OpKind.ReleaseRealm or OpKind.ReleaseRealmRunningJobs or OpKind.HostDefaultsChanged => string.Empty,
        OpKind.PromiseResolve or OpKind.PromiseReject or OpKind.Detach => "AB",
        OpKind.WriteBytes => "AY",
        _ => throw new FormatException("Unknown operation " + (byte)k + " in the record log."),
    };

    /// <summary>Whether every object operand is data or an object the log can name; an operand that is neither (a function the host made) cannot be replayed from the log.</summary>
    internal static bool Describable(Recorder rec, OpKind kind, in OpArgs a)
    {
        foreach (char c in Schema(kind))
        {
            switch (c)
            {
                case 'A' when !rec.Describable(a.A):
                case 'B' when !rec.Describable(a.B):
                case 'C' when !rec.Describable(a.C):
                    return false;
                case 'L':
                    foreach (JsValue v in a.List!)
                    {
                        if (!rec.Describable(v))
                        {
                            return false;
                        }
                    }

                    break;
            }
        }

        return true;
    }

    internal static void Write(Recorder rec, OpKind kind, in OpArgs a)
    {
        RecordLog log = rec.Log;
        log.Tag(LogTag.Callback);
        log.Byte((byte)kind);
        log.Varint((ulong)a.Realm);
        foreach (char c in Schema(kind))
        {
            switch (c)
            {
                case 'A': rec.WriteCv(a.A); break;
                case 'B': rec.WriteCv(a.B); break;
                case 'C': rec.WriteCv(a.C); break;
                case 'L':
                    log.Varint((ulong)a.List!.Length);
                    foreach (JsValue v in a.List)
                    {
                        rec.WriteCv(v);
                    }

                    break;
                case '1': log.Str(a.S1!); break;
                case '2': log.Str(a.S2!); break;
                case 'F': log.Byte((byte)a.Flag); break;
                case 'Y':
                    log.Varint((ulong)a.Offset);
                    log.Blob(a.Data.Span);
                    break;
            }
        }
    }

    /// <summary>Reads an operation (its tag already consumed). Objects come back as the replay's own objects.</summary>
    internal static OpKind Read(Recorder rec, LogReader r, Realm realm, out OpArgs a)
    {
        var kind = (OpKind)r.Next();
        a = default;
        a.Realm = checked((int)r.Varint());
        foreach (char c in Schema(kind))
        {
            switch (c)
            {
                case 'A': a.A = rec.ReadCv(r, realm); break;
                case 'B': a.B = rec.ReadCv(r, realm); break;
                case 'C': a.C = rec.ReadCv(r, realm); break;
                case 'L':
                    int n = checked((int)r.Varint());
                    a.List = new JsValue[n];
                    for (int i = 0; i < n; i++)
                    {
                        a.List[i] = rec.ReadCv(r, realm);
                    }

                    break;
                case '1': a.S1 = r.Str(); break;
                case '2': a.S2 = r.Str(); break;
                case 'F': a.Flag = r.Next(); break;
                case 'Y':
                    a.Offset = checked((int)r.Varint());
                    a.Data = r.Blob();
                    break;
            }
        }

        return kind;
    }

    /// <summary>Skips an operation's payload (the tag already consumed); returns its kind.</summary>
    internal static OpKind SkipPayload(LogReader r)
    {
        var kind = (OpKind)r.Next();
        r.Varint();
        foreach (char c in Schema(kind))
        {
            switch (c)
            {
                case 'A': case 'B': case 'C': r.SkipCallbackValue(); break;
                case 'L':
                    for (ulong n = r.Varint(); n > 0; n--)
                    {
                        r.SkipCallbackValue();
                    }

                    break;
                case '1': case '2': r.Str(); break;
                case 'F': r.Next(); break;
                case 'Y':
                    r.Varint();
                    r.Blob();
                    break;
            }
        }

        return kind;
    }
}

/// <summary>The inputs of a host operation's guarded body. A type of its own, not a tuple: generic code over a tuple holding
/// framework structs is not compiled ahead of time, so every process would compile it again.</summary>
internal readonly struct OpState(ScriptEngine engine, Recorder? recorder, OpKind kind, in OpArgs args, CancellationToken token)
{
    internal readonly ScriptEngine Engine = engine;
    internal readonly Recorder? Recorder = recorder;
    internal readonly OpKind Kind = kind;
    internal readonly OpArgs Args = args;
    internal readonly CancellationToken Token = token;
}

public sealed partial class ScriptEngine
{
    // By realm number. A released realm leaves an empty slot: its number is never used again.
    private readonly List<JsRealm?> _realms = [];

    /// <summary>True while <see cref="ScriptEngineOptions.Configure"/> runs: the same code runs again in a replay, so nothing it does is logged.</summary>
    private bool _configuring;

    internal JsRealm RealmAt(int index)
        => (index >= 0 && index < _realms.Count ? _realms[index] ?? ReleasedRealm(index) : null) ?? throw _recorder.Diverged("a realm that exists", LogTag.Callback);

    internal static int IndexOf(Realm? realm) => realm?.HostRealm?.Index ?? 0;

    private static PropFlags OpFlags(int attributes) => JsRealm.ToFlags((JsAttributes)attributes);

    /// <summary>Does the operation. Runs inside a guarded call.</summary>
    internal JsValue Perform(OpKind kind, in OpArgs a, CancellationToken token)
    {
        switch (kind)
        {
            case OpKind.Call:
                return Ops.Call(a.A, a.B, a.List!);
            case OpKind.Construct:
                return a.A.Ref is JsObject c && c.IsConstructor
                    ? JsValue.FromObject(Ops.Construct(c, a.List!))
                    : throw Errors.Type(Ops.DisplayValue(a.A) + " is not a constructor");
            case OpKind.Get:
                return Target(a).Get(a.S1!);
            case OpKind.GuardObject:
                _agent.Guard(Target(a), a.Guard, RealmAt(a.Realm).Inner);
                return default;
            case OpKind.SetImmutablePrototype:
                Target(a).FixPrototype();
                return default;
            case OpKind.Set:
                {
                    using Agent.HostChangeScope change = _agent.EnterHostChange();
                    JsObject t = Target(a);
                    return JsValue.FromBoolean(t.Set(a.S1!, a.B, JsValue.FromObject(t)));
                }

            case OpKind.Has:
                return JsValue.FromBoolean(Target(a).HasProperty(a.S1!));
            case OpKind.Delete:
                {
                    using Agent.HostChangeScope change = _agent.EnterHostChange();
                    return JsValue.FromBoolean(Target(a).Delete(a.S1!));
                }

            case OpKind.DefineData:
                {
                    using Agent.HostChangeScope change = _agent.EnterHostChange();
                    Target(a).DefinePropertyOrThrow(Ops.ToPropertyKey(JsValue.FromString(a.S1!)), PropertyDescriptor.Data(a.B, OpFlags(a.Flag)));
                    return default;
                }

            case OpKind.DefineAccessor:
                {
                    using Agent.HostChangeScope change = _agent.EnterHostChange();
                    Target(a).DefinePropertyOrThrow(Ops.ToPropertyKey(JsValue.FromString(a.S1!)), PropertyDescriptor.Accessor(a.B, a.C, OpFlags(a.Flag) & ~PropFlags.Writable));
                    return default;
                }

            case OpKind.OwnKeys:
                {
                    JsObject t = Target(a);
                    var keys = new List<PropertyKey>();
                    if ((a.Flag & 1) != 0)
                    {
                        GlobalContents.CollectEnumerationKeys(t, keys);
                    }
                    else
                    {
                        t.OwnKeys(keys);
                    }

                    var result = new List<JsValue>(keys.Count);
                    foreach (PropertyKey k in keys)
                    {
                        bool onlyEnumerable = (a.Flag & 1) != 0;
                        bool includeSymbols = (a.Flag & 2) != 0;
                        if (k.IsSymbol && !includeSymbols)
                        {
                            continue;
                        }

                        if (onlyEnumerable && (!t.PeekOwnProperty(k, out PropertyDescriptor d) || !d.Enumerable))
                        {
                            continue;
                        }

                        result.Add(k.ToValue());
                    }

                    return JsValue.FromObject(JsArray.FromList(RealmAt(a.Realm).Inner.ArrayPrototype, result));
                }

            case OpKind.GetPrototypeOf:
                return Target(a).GetPrototypeOf() is { } proto ? JsValue.FromObject(proto) : JsValue.Null;
            case OpKind.Eval:
                return EvaluateIn(RealmAt(a.Realm).Inner, a.S1!, a.S2!, token, a.Prepared);
            case OpKind.CreateRealm:
                {
                    Realm r = Realm.Create(_agent);
                    _realms.Add(new JsRealm(this, r, _realms.Count));
                    _recorder.Number(r.Global);
                    return JsValue.FromObject(r.Global);
                }

            case OpKind.CreateHostRealm:
                return CreateHostRealm(a);

            case OpKind.ReleaseRealm:
            case OpKind.ReleaseRealmRunningJobs:
                Release(RealmAt(a.Realm), kind == OpKind.ReleaseRealmRunningJobs);
                return default;
            case OpKind.ForgetModules:
                Forget(RealmAt(a.Realm).Inner, a.List!);
                return default;
            case OpKind.HostDefaultsChanged:
                ((LoggedHost)_agent.Host).ForgetDefaults();
                return default;
            case OpKind.WriteBytes:
                HostBuffers.Write(Target(a), a.Offset, a.Data.Span);
                return default;
            case OpKind.Detach:
                HostBuffers.Detach(Target(a), a.B);
                return default;
            case OpKind.PromiseResolve:
                Promises.ResolveWith((PromiseObject)a.A.Ref!, a.B);
                return default;
            case OpKind.PromiseReject:
                Promises.Reject((PromiseObject)a.A.Ref!, a.B);
                return default;
            case OpKind.PromiseResult:
                return ((PromiseObject)a.A.Ref!).Result;
            case OpKind.PromiseOnSettled:
                return ObservePromise(a);

            case OpKind.ToStr:
                return JsValue.FromString(a.A.IsSymbol ? ((JsSymbol)a.A.Ref!).ToString() : Ops.ToStr(a.A));
            case OpKind.ToNum:
                return JsValue.FromNumber(Ops.ToNumber(a.A));
            default:
                throw new FormatException("Unknown operation in the record log.");
        }
    }

    // Kept out of Perform: a lambda in a method makes the compiler allocate its closure when the method is entered, which every operation would pay for.
    private JsValue CreateHostRealm(in OpArgs a)
    {
        // A recording and a host function that runs again pass the factory the host gave; a replay of an entry call has only the
        // factory it was given for the main realm.
        JsGlobalFactory factory = a.Factory ?? _options?.CreateGlobal
            ?? throw _recorder.Diverged("a global factory for the realm (ReplayOptions.CreateGlobal)", LogTag.Callback);
        JsRealm? host = null;
        _recorder.Suspended++;
        _recorder.Rebuilding++;
        try
        {
            Realm r = Realm.Create(_agent, rr =>
            {
                host = HostRealmFor(rr);
                host.BeginHostDefined();
                try
                {
                    return factory(host);
                }
                catch (Exception e) when (Faults.NoteHost(e, "global factory"))
                {
                    throw; // the filter declines: never reached
                }
            });
            host!.MarkReady();
            _recorder.Number(r.Global);
            return JsValue.FromObject(r.Global);
        }
        finally
        {
            _recorder.Rebuilding--;
            _recorder.Suspended--;
        }
    }

    private JsValue ObservePromise(in OpArgs a)
    {
        Action<JsPromiseState, JsValue>? react = a.OnSettled;
        Recorder rec = _recorder;
        Promises.ThenNative(
            null,
            (PromiseObject)a.A.Ref!,
            v =>
            {
                // The value reaches .NET here: it gets its number whether or not the host is running (a replay has no host reaction).
                rec.Register(v);
                try
                {
                    react?.Invoke(JsPromiseState.Fulfilled, v);
                }
                catch (Exception e) when (Faults.NoteHost(e, nameof(JsPromise.OnSettled)))
                {
                    throw; // the filter declines: never reached
                }
            },
            v =>
            {
                rec.Register(v);
                try
                {
                    react?.Invoke(JsPromiseState.Rejected, v);
                }
                catch (Exception e) when (Faults.NoteHost(e, nameof(JsPromise.OnSettled)))
                {
                    throw; // the filter declines: never reached
                }
            });
        return default;
    }

    private static JsObject Target(in OpArgs a) => a.A.Ref as JsObject ?? throw Errors.Type("The operation needs an object");

    /// <summary>
    /// Runs an operation .NET code asks of the engine and logs it, so a replay performs it again at the same point. Made inside a host
    /// function it is written as a nested event before that function's result; made by itself (an event handler fired by the host) it
    /// is an entry call of its own. An operand that is not data and not an object the log can name makes a nested operation force its
    /// host function to run again in a replay, and an entry operation not replayable.
    /// </summary>
    internal JsValue HostOp(OpKind kind, in OpArgs a, CancellationToken token = default)
    {
        // Before anything is logged: a refused call must leave no trace.
        ThrowIfCapturing();
        _agent.ThrowIfAsking();
        // These run script: a host function that makes them in a loop meets a limit here.
        // Not in a hook the engine calls (a rejection tracker, a job callback): the call marks the log there, and must reach that.
        // Once the log cannot replay there is nothing to protect, and host functions are no longer told apart, so always look.
        if (_active > 0 && (_recorder.Replaying || !_recorder.Log.IsReplayable || _recorder.InHostFn || _inHostContinuation) && kind is OpKind.Call or OpKind.Construct or OpKind.Eval or OpKind.Get or OpKind.Set)
        {
            _agent.LookForHost();
        }

        bool counted = _hostWorkReady is not null && BeginCall();
        _hostOps++;
        ExceptionDispatchInfo held;
        try
        {
            return HostOpCore(kind, a, token);
        }
        catch (Exception e)
        {
            held = Unwind.Hold(e);
        }
        finally
        {
            if (--_hostOps == 0 && _active == 0)
            {
                _keptReleased?.Clear();
            }

            if (counted || _hostWorkReady is not null)
            {
                EndCall(counted);
            }
        }

        held.Throw();
        return default;
    }

    private JsValue HostOpCore(OpKind kind, in OpArgs a, CancellationToken token)
    {
        if (kind is OpKind.Call or OpKind.Construct or OpKind.Eval or OpKind.Get)
        {
            // The message is built only on the error path: concatenating with the enum here would box it on every call.
            JsRealm ready = RealmAt(a.Realm);
            if (ready.IsBuilding)
            {
                ready.RequireReady("Operation " + kind.ToString());
            }
        }

        Recorder rec = _recorder;
        if (_configuring || rec.Suspended > 0 || (!rec.Replaying && !rec.Log.IsReplayable))
        {
            // Nothing is recorded and nothing is replayed: perform it. No closure, no delegate.
            return Raw(kind, a, token);
        }

        if (IsHostPrivate(kind, a, rec))
        {
            return Raw(kind, a, token);
        }

        if (kind is OpKind.GuardObject or OpKind.SetImmutablePrototype && !rec.Replaying && a.A.Ref is JsObject unnumbered && !Recorder.TryGetId(unnumbered, out _))
        {
            // A replay could not tell which of its objects this is, and would not ask where the recorded run did.
            NoteNotReplayable("the host guarded an object it made itself that script never received, so the log cannot name it");
            return Raw(kind, a, token);
        }

        return HostOpLogged(kind, a, token);
    }

    /// <summary>Performs an operation inside a guarded call, with its inputs passed as state so the call allocates nothing.</summary>
    private JsValue Raw(OpKind kind, in OpArgs a, CancellationToken token)
        => Guard(new OpState(this, null, kind, a, token), static s => s.Engine.Perform(s.Kind, s.Args, s.Token), token, RealmAt(a.Realm).Inner);

    /// <summary>
    /// Whether the operation needs no event: an object the host made and script never saw is private to the host until it crosses, and
    /// crosses as a snapshot of its data, so what the host does to it first needs no event and a replay has no such object to do it to.
    /// A buffer the host made is private in the same way (a replay rebuilds it by running the host code that made it). Converting an object
    /// that script never handed over and the log cannot name is not worth making the run unreplayable.
    /// </summary>
    private bool IsHostPrivate(OpKind kind, in OpArgs a, Recorder rec)
    {
        switch (kind)
        {
            case OpKind.Get or OpKind.Set or OpKind.Has or OpKind.Delete or OpKind.DefineData or OpKind.DefineAccessor or OpKind.OwnKeys or OpKind.GetPrototypeOf:
                return a.A.Ref is JsObject t && !Recorder.TryGetId(t, out _) && InAgent(t, static o => o.MayDefer || ValueCodec.IsPlain(o));
            case OpKind.WriteBytes or OpKind.Detach:
                return a.A.Ref is JsObject b && !Recorder.TryGetId(b, out _) && InAgent(b, static o => HostBuffers.IsHostMade(o));
            case OpKind.ToStr or OpKind.ToNum:
                return !InAgent(new OpState(this, rec, kind, a, default), static s => s.Recorder!.Describable(s.Args.A));
            default:
                return false;
        }
    }

    /// <summary>
    /// A replay reads an operation's string from the log as one plain string. So that the recording hands script the same, a string
    /// still in parts is copied here, and the copy charged as a charge of the host's own, which the log holds.
    /// </summary>
    private OpArgs WithPlainStrings(OpArgs a)
    {
        long bytes = Parts(a.A) + Parts(a.B) + Parts(a.C);
        foreach (JsValue v in a.List ?? [])
        {
            bytes += Parts(v);
        }

        if (bytes == 0)
        {
            return a;
        }

        // Charged before the copies are made.
        ChargeFromHost(HostChargeKind.Memory, bytes);
        a.A = Plain(a.A);
        a.B = Plain(a.B);
        a.C = Plain(a.C);
        if (a.List is { } list)
        {
            // The array is the caller's.
            a.List = Array.ConvertAll(list, Plain);
        }

        return a;

        static long Parts(JsValue v) => v.Ref is Rope rope ? 2L * rope.Length : 0;

        static JsValue Plain(JsValue v) => v.Ref is Rope rope ? JsValue.FromString(rope.Peek()) : v;
    }

    private JsValue HostOpLogged(OpKind kind, in OpArgs a, CancellationToken token)
    {
        Recorder rec = _recorder;
        if (rec.Replaying)
        {
            if (rec.LiveDepth > 0)
            {
                return LiveOp(kind, a, token);
            }

            // Host code of a task that runs again in a replay, resumed outside any host function: the log's own entries make its calls.
            return rec.Detached ? default : Raw(kind, a, token);
        }

        bool alone = _active == 0 || (_inHostContinuation && !rec.InHostFn);
        if (!alone && !rec.InHostFn)
        {
            NoteNotReplayable("the host called into the engine from code the engine ran outside a host function (a job callback or a promise reaction), where a replay cannot repeat the call");
            return Raw(kind, a, token);
        }

        bool describable = InAgent(new OpState(this, rec, kind, a, default), static s => OpCodec.Describable(s.Recorder!, s.Kind, s.Args));
        if (alone && !describable)
        {
            NoteNotReplayable("the host called into the engine with an object it made itself that script never received, so the log cannot name it");
            return Raw(kind, a, token);
        }

        if (!alone)
        {
            if (kind == OpKind.CreateHostRealm)
            {
                // The factory is host code the log cannot hold: the host function that asked for the realm runs again in a replay.
                rec.ForceOpaque = true;
            }

            OpArgs plain = _recorder.Log.IsReplayable ? WithPlainStrings(a) : a;
            OpCodec.Write(rec, kind, plain);
            rec.InHostFn = false;
            _agent.StartOperationNumbering();
            JsException? failed = null;
            JsLimitException? limited = null;
            bool ended = false;
            try
            {
                JsValue v = Raw(kind, plain, token);
                ended = true;
                rec.WriteCallbackEnd(false);
                Cross(kind, v);
                return v;
            }
            // Noted and written in the finally block, not caught and thrown again: a callback can nest (see Unwind).
            catch (Exception e) when (Unwind.Note(e, ref failed))
            {
                throw; // the filter declines: never reached
            }
            catch (Exception e) when (_agent.BudgetsUsed && Unwind.Note(e, ref limited))
            {
                throw; // the filter declines: never reached
            }
            finally
            {
                if (failed is not null)
                {
                    rec.WriteCallbackEnd(true);
                    rec.LastCallbackError = failed;
                }

                if (limited is not null)
                {
                    rec.WriteCallbackLimit();
                }

                rec.CutShort |= !ended && failed is null;

                rec.InHostFn = true;
            }
        }

        OpArgs args = _recorder.Log.IsReplayable ? WithPlainStrings(a) : a;
        int index = rec.EntryCount++;
        _agent.SyncCounts(rec.Log);
        _agent.StartEntryNumbering();
        InAgent(new OpState(this, rec, kind, args, default), static s =>
        {
            s.Recorder!.WriteAsyncTail(s.Engine._agent);
            OpCodec.Write(s.Recorder, s.Kind, s.Args);
            return 0;
        });
        bool continuation = _inHostContinuation;
        _inHostContinuation = false;
        JsException? thrown = null;
        JsLimitException? limit = null;
        OperationCanceledException? cancelled = null;
        try
        {
            JsValue value = Raw(kind, args, token);
            EndEntry(null);
            Cross(kind, value);
            TrackEntryPromise(index, value);
            return value;
        }
        catch (Exception e) when (Unwind.Note(e, ref thrown))
        {
            throw; // the filter declines: never reached
        }
        catch (Exception e) when (Unwind.Note(e, ref limit))
        {
            throw; // the filter declines: never reached
        }
        catch (Exception e) when (Unwind.Note(e, ref cancelled))
        {
            throw; // the filter declines: never reached
        }
        finally
        {
            if (thrown is not null)
            {
                EndEntry(thrown.Report?.Headline ?? thrown.Message);
                Explain(thrown, index);
            }
            else if (limit is not null)
            {
                EndEntry(limit.Message);
            }
            else if (cancelled is not null)
            {
                EndEntry("cancelled");
            }

            _inHostContinuation = continuation;
        }
    }

    /// <summary>
    /// The host took writable bytes of a buffer source through a span. What it writes is not seen as it happens, so the running host
    /// function is remembered to log the bytes when it ends (<see cref="Recorder.FlushDirty"/>). Outside a host function there is no such
    /// end, and the run stops being replayable: the host should use <see cref="JsRealm.WriteBytes"/>, which is an operation of its own.
    /// </summary>
    internal void NoteWritable(JsObject o)
    {
        Recorder rec = _recorder;
        if (_configuring || rec.Suspended > 0 || _agent.Diagnosing || _agent.Observing > 0)
        {
            return;
        }

        if (rec.Replaying)
        {
            if (rec.LiveDepth > 0)
            {
                AddDirty(rec, o);
            }

            return;
        }

        if (!rec.Log.IsReplayable)
        {
            return;
        }

        if (rec.InHostFn)
        {
            AddDirty(rec, o);
        }
        else if (!(HostBuffers.IsHostMade(o) && !Recorder.TryGetId(o, out _)))
        {
            NoteNotReplayable("the host took writable bytes of a script buffer outside a host function, where the engine cannot see what it writes (use JsRealm.WriteBytes)");
        }
    }

    private static void AddDirty(Recorder rec, JsObject o)
    {
        List<JsObject> list = rec.Dirty ??= [];
        if (!list.Contains(o))
        {
            list.Add(o);
        }
    }

    private void Cross(OpKind kind, JsValue v)
    {
        if (kind != OpKind.OwnKeys)
        {
            _recorder.Register(v);
        }
    }

    /// <summary>A host function that runs again in a replay makes its own calls; each one is matched with the next event of the log, done for real, and its end checked.</summary>
    private JsValue LiveOp(OpKind kind, in OpArgs a, CancellationToken token)
    {
        Recorder rec = _recorder;
        OpArgs plain = WithPlainStrings(a);
        rec.Expect(LogTag.Callback);
        OpKind recorded = OpCodec.SkipPayload(rec.Reader!);
        if (recorded != kind)
        {
            rec.Divergence ??= "the host performed " + kind + " where the recorded run performed " + recorded;
            throw new ReplayDivergedException(rec.Divergence);
        }

        JsValue v = default;
        JsException? thrown = null;
        JsLimitException? limited = null;
        _agent.StartOperationNumbering();
        rec.LiveDepth--;
        try
        {
            v = Raw(kind, plain, token);
        }
        catch (JsException e)
        {
            thrown = e;
        }
        catch (JsLimitException e) when (rec.Reader!.Peek == LogTag.CallbackEnd)
        {
            limited = e;
        }
        finally
        {
            rec.LiveDepth++;
        }

        if (limited is not null)
        {
            rec.Reader!.Tag();
            if (rec.Reader.Next() != 2)
            {
                rec.Divergence ??= "an operation hit a limit where the recorded run did not";
                throw new ReplayDivergedException(rec.Divergence);
            }

            // Thrown from here, not from the catch block, so that nested callbacks unwind one at a time (see Unwind).
            ExceptionDispatchInfo.Throw(limited);
        }

        rec.CheckEnd(thrown is not null);
        if (thrown is not null)
        {
            throw thrown;
        }

        Cross(kind, v);
        return v;
    }

    /// <summary>Replays an operation the log has as an entry call (its tag already read). Runs inside a guarded call.</summary>
    private JsValue ReplayEntryOp(CancellationToken token)
    {
        OpKind kind = OpCodec.Read(_recorder, _recorder.Reader!, _agent.Realm, out OpArgs a);
        _agent.Realm = RealmAt(a.Realm).Inner;
        JsValue v = Perform(kind, a, token);
        Cross(kind, v);
        return v;
    }

    /// <summary>The engine's call into script on behalf of .NET code (<see cref="Call"/>, <see cref="JsRealm.Call"/>, the callbacks of exported methods).</summary>
    internal JsValue CallFromHost(Realm? realm, JsValue function, JsValue thisValue, JsValue[] args, CancellationToken token)
        => HostOp(OpKind.Call, new OpArgs { Realm = IndexOf(realm), A = function, B = thisValue, List = args }, token);

    // Argument arrays of the public Call and Construct, by length. The array lives only for the call (the log writes it, the callee copies it),
    // so one per length is kept and cleared after use instead of copying the caller's span into a new array each time.
    private const int PooledArgs = 8;
    private JsValue[]?[]? _argPool;

    internal JsValue[] RentArgs(ReadOnlySpan<JsValue> args)
    {
        CheckThread();
        int n = args.Length;
        if (n == 0)
        {
            return [];
        }

        if (n > PooledArgs)
        {
            return args.ToArray();
        }

        JsValue[]? pooled = _argPool?[n];
        JsValue[] array;
        if (pooled is null)
        {
            array = new JsValue[n];
        }
        else
        {
            array = pooled;
            _argPool![n] = null;
        }

        args.CopyTo(array);
        return array;
    }

    internal void ReturnArgs(JsValue[] array)
    {
        int n = array.Length;
        if (n is 0 or > PooledArgs)
        {
            return;
        }

        Array.Clear(array);
        (_argPool ??= new JsValue[]?[PooledArgs + 1])[n] = array;
    }

    /// <summary>See <see cref="JsRealm.TryGetData"/>.</summary>
    internal bool TryReadData(Realm realm, JsObject target, string name, out JsValue value)
    {
        (bool found, JsValue v) = Guard((target, name), static s => ReadOrdinaryData(s.target, s.name), default, realm);
        value = v;
        if (!found)
        {
            return false;
        }

        Recorder rec = _recorder;
        // A value that crosses to .NET gets its number at the event that carried it; with no event, an unnumbered object could not be named later.
        if (v.Ref is JsObject o && o.RecordId == 0 && !_configuring && rec.Suspended == 0 && (rec.Replaying || rec.Log.IsReplayable))
        {
            value = default;
            return false;
        }

        return true;
    }

    private const int MaxUnbilledLinks = 1000;

    private static (bool Found, JsValue Value) ReadOrdinaryData(JsObject target, string name)
    {
        PropertyKey key = name;
        // This read is not billed (a replay need not make it), so it leaves a long chain to Get, which is.
        int links = 0;
        for (JsObject? o = target; o is not null; o = o.Shape.Proto)
        {
            if (++links > MaxUnbilledLinks)
            {
                return (false, default);
            }

            // Only types whose own-property lookup is the ordinary one and runs nothing.
            Type t = o.GetType();
            if (t != typeof(JsObject) && t != typeof(JsHostObject) && t != typeof(JsArray) && t != typeof(ObjectPrototypeObject))
            {
                return (false, default);
            }

            // Making a deferred value runs host code, which this promises not to do.
            if (o.IsDeferred(key))
            {
                return (false, default);
            }

            if (o.PeekOwnProperty(key, out PropertyDescriptor d))
            {
                return d.IsAccessor ? (false, default) : (true, d.Value);
            }
        }

        return (true, default);
    }
}
