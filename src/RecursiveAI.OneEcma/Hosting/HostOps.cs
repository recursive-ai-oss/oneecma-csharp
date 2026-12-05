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

    /// <summary>For <see cref="OpKind.CreateHostRealm"/>: the host's factory. Never written to the log; a replay uses its own.</summary>
    internal JsGlobalFactory? Factory;

    /// <summary>For <see cref="OpKind.PromiseOnSettled"/>: the host's reaction. Never written to the log.</summary>
    internal Action<JsPromiseState, JsValue>? OnSettled;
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
        OpKind.Get or OpKind.Has or OpKind.Delete => "A1",
        OpKind.Set => "A1B",
        OpKind.DefineData => "A1BF",
        OpKind.DefineAccessor => "A1BCF",
        OpKind.OwnKeys => "AF",
        OpKind.GetPrototypeOf or OpKind.PromiseResult or OpKind.PromiseOnSettled or OpKind.ToStr or OpKind.ToNum => "A",
        OpKind.Eval => "12",
        OpKind.CreateRealm or OpKind.CreateHostRealm => string.Empty,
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

public sealed partial class ScriptEngine
{
    private readonly List<JsRealm> _realms = [];

    /// <summary>True while <see cref="ScriptEngineOptions.Configure"/> runs: the same code runs again in a replay, so nothing it does is logged.</summary>
    private bool _configuring;

    internal JsRealm RealmAt(int index) => index >= 0 && index < _realms.Count ? _realms[index] : throw _recorder.Diverged("a realm that exists", LogTag.Callback);

    internal int IndexOf(Realm? realm)
    {
        if (realm is null)
        {
            return 0;
        }

        for (int i = 0; i < _realms.Count; i++)
        {
            if (ReferenceEquals(_realms[i].Inner, realm))
            {
                return i;
            }
        }

        return 0;
    }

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
            case OpKind.Set:
                {
                    JsObject t = Target(a);
                    return JsValue.FromBoolean(t.Set(a.S1!, a.B, JsValue.FromObject(t)));
                }

            case OpKind.Has:
                return JsValue.FromBoolean(Target(a).HasProperty(a.S1!));
            case OpKind.Delete:
                return JsValue.FromBoolean(Target(a).Delete(a.S1!));
            case OpKind.DefineData:
                Target(a).DefinePropertyOrThrow(Ops.ToPropertyKey(JsValue.FromString(a.S1!)), PropertyDescriptor.Data(a.B, OpFlags(a.Flag)));
                return default;
            case OpKind.DefineAccessor:
                Target(a).DefinePropertyOrThrow(Ops.ToPropertyKey(JsValue.FromString(a.S1!)), PropertyDescriptor.Accessor(a.B, a.C, OpFlags(a.Flag) & ~PropFlags.Writable));
                return default;
            case OpKind.OwnKeys:
                {
                    JsObject t = Target(a);
                    var keys = new List<PropertyKey>();
                    t.OwnKeys(keys);
                    var result = new List<JsValue>(keys.Count);
                    foreach (PropertyKey k in keys)
                    {
                        bool onlyEnumerable = (a.Flag & 1) != 0;
                        bool includeSymbols = (a.Flag & 2) != 0;
                        if (k.IsSymbol && !includeSymbols)
                        {
                            continue;
                        }

                        if (onlyEnumerable && (!t.GetOwnProperty(k, out PropertyDescriptor d) || !d.Enumerable))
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
                return EvaluateIn(RealmAt(a.Realm).Inner, a.S1!, a.S2!, token);
            case OpKind.CreateRealm:
                {
                    Realm r = Realm.Create(_agent);
                    _realms.Add(new JsRealm(this, r, _realms.Count));
                    _recorder.Number(r.Global);
                    return JsValue.FromObject(r.Global);
                }

            case OpKind.CreateHostRealm:
                {
                    // A recording and a host function that runs again pass the factory the host gave; a replay of an entry call has only the
                    // factory it was given for the main realm.
                    JsGlobalFactory factory = a.Factory ?? _options?.CreateGlobal
                        ?? throw _recorder.Diverged("a global factory for the realm (ReplayOptions.CreateGlobal)", LogTag.Callback);
                    JsRealm? host = null;
                    _recorder.Suspended++;
                    try
                    {
                        Realm r = Realm.Create(_agent, rr =>
                        {
                            host = HostRealmFor(rr);
                            host.BeginHostDefined();
                            return factory(host);
                        });
                        host!.MarkReady();
                        _recorder.Number(r.Global);
                        return JsValue.FromObject(r.Global);
                    }
                    finally
                    {
                        _recorder.Suspended--;
                    }
                }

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
                {
                    Action<JsPromiseState, JsValue>? react = a.OnSettled;
                    Recorder rec = _recorder;
                    Promises.ThenNative(
                        (PromiseObject)a.A.Ref!,
                        v =>
                        {
                            // The value reaches .NET here: it gets its number whether or not the host is running (a replay has no host reaction).
                            rec.Register(v);
                            react?.Invoke(JsPromiseState.Fulfilled, v);
                        },
                        v =>
                        {
                            rec.Register(v);
                            react?.Invoke(JsPromiseState.Rejected, v);
                        });
                    return default;
                }

            case OpKind.ToStr:
                return JsValue.FromString(a.A.IsSymbol ? ((JsSymbol)a.A.Ref!).ToString() : Ops.ToStr(a.A));
            case OpKind.ToNum:
                return JsValue.FromNumber(Ops.ToNumber(a.A));
            default:
                throw new FormatException("Unknown operation in the record log.");
        }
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
        Recorder rec = _recorder;
        OpArgs args = a;
        if (kind is OpKind.Call or OpKind.Construct or OpKind.Eval or OpKind.Get)
        {
            RealmAt(args.Realm).RequireReady("Operation " + kind);
        }

        Realm realm = RealmAt(args.Realm).Inner;
        JsValue Raw() => Guard(() => Perform(kind, args, token), token, realm);

        if (_configuring || rec.Suspended > 0)
        {
            return Raw();
        }

        // An object the host made and script never saw is private to the host until it crosses, and crosses as a snapshot of its data:
        // what the host does to it first needs no event, and a replay has no such object to do it to.
        if (kind is OpKind.Get or OpKind.Set or OpKind.Has or OpKind.Delete or OpKind.DefineData or OpKind.DefineAccessor or OpKind.OwnKeys or OpKind.GetPrototypeOf
            && InAgent(() => args.A.Ref is JsObject target && !Recorder.TryGetId(target, out _) && ValueCodec.IsPlain(target)))
        {
            return Raw();
        }

        // A buffer the host made and script never saw is private to the host in the same way. A replay has no such object: it is rebuilt
        // by the host code that made it, and it crosses (as a result that makes its host function run again) with its bytes as they are.
        if (kind is OpKind.WriteBytes or OpKind.Detach
            && InAgent(() => args.A.Ref is JsObject target && HostBuffers.IsHostMade(target) && !Recorder.TryGetId(target, out _)))
        {
            return Raw();
        }

        // Converting an object that script never handed over and the log cannot name is not worth making the run unreplayable.
        if (kind is OpKind.ToStr or OpKind.ToNum && !InAgent(() => rec.Describable(args.A)))
        {
            return Raw();
        }

        if (rec.Replaying)
        {
            if (rec.LiveDepth > 0)
            {
                return LiveOp(kind, Raw);
            }

            // Host code of a task that runs again in a replay, resumed outside any host function: the log's own entries make its calls.
            return rec.Detached ? default : Raw();
        }

        if (!rec.Log.IsReplayable)
        {
            return Raw();
        }

        bool alone = _active == 0 || (_inHostContinuation && !rec.InHostFn);
        if (!alone && !rec.InHostFn)
        {
            NoteNotReplayable("the host called into the engine from code the engine ran outside a host function (a job callback or a promise reaction), where a replay cannot repeat the call");
            return Raw();
        }

        bool describable = InAgent(() => OpCodec.Describable(rec, kind, args));
        if (alone && !describable)
        {
            NoteNotReplayable("the host called into the engine with an object it made itself that script never received, so the log cannot name it");
            return Raw();
        }

        if (!alone)
        {
            if (kind == OpKind.CreateHostRealm)
            {
                // The factory is host code the log cannot hold: the host function that asked for the realm runs again in a replay.
                rec.ForceOpaque = true;
            }

            OpCodec.Write(rec, kind, args);
            rec.InHostFn = false;
            try
            {
                JsValue v = Raw();
                rec.WriteCallbackEnd(false);
                Cross(kind, v);
                return v;
            }
            catch (JsException e)
            {
                rec.WriteCallbackEnd(true);
                rec.LastCallbackError = e;
                throw;
            }
            finally
            {
                rec.InHostFn = true;
            }
        }

        int index = rec.EntryCount++;
        InAgent(() =>
        {
            rec.WriteAsyncTail(_agent);
            OpCodec.Write(rec, kind, args);
            return 0;
        });
        bool continuation = _inHostContinuation;
        _inHostContinuation = false;
        try
        {
            JsValue value = Raw();
            EndEntry(null);
            Cross(kind, value);
            TrackEntryPromise(index, value);
            return value;
        }
        catch (JsException e)
        {
            EndEntry(e.Report?.Headline ?? e.Message);
            Explain(e, index);
            throw;
        }
        catch (JsLimitException e)
        {
            EndEntry(e.Message);
            throw;
        }
        catch (OperationCanceledException)
        {
            EndEntry("cancelled");
            throw;
        }
        finally
        {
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
    private JsValue LiveOp(OpKind kind, Func<JsValue> raw)
    {
        Recorder rec = _recorder;
        rec.Expect(LogTag.Callback);
        OpKind recorded = OpCodec.SkipPayload(rec.Reader!);
        if (recorded != kind)
        {
            rec.Divergence ??= "the host performed " + kind + " where the recorded run performed " + recorded;
            throw new ReplayDivergedException(rec.Divergence);
        }

        JsValue v = default;
        JsException? thrown = null;
        rec.LiveDepth--;
        try
        {
            v = raw();
        }
        catch (JsException e)
        {
            thrown = e;
        }
        finally
        {
            rec.LiveDepth++;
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
}
