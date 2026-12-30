using RecursiveAI.OneEcma.Runtime;
using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Syntax;

namespace RecursiveAI.OneEcma;

/// <summary>Settings for <see cref="ScriptEngine.Replay"/>.</summary>
public sealed class ReplayOptions
{
    /// <summary>Resource limits for the replay; default: the engine defaults. Use the limits of the recorded run for an exact reproduction.</summary>
    public EngineLimits? Limits { get; set; }

    /// <summary>The recorded run's setting of <see cref="ScriptEngineOptions.ThrowOnUnhandledRejection"/>. Default true.</summary>
    public bool ThrowOnUnhandledRejection { get; set; } = true;

    /// <summary>The recorded run's setting of <see cref="ScriptEngineOptions.ProperTailCalls"/>.</summary>
    public bool ProperTailCalls { get; set; }

    internal long TraceWorkBudget { get; set; }

    /// <summary>The recorded run's setting of <see cref="ScriptEngineOptions.InstallTest262Host"/>.</summary>
    public bool InstallTest262Host { get; set; }

    /// <summary>The setup the recorded run did in <see cref="ScriptEngineOptions.Configure"/>; global functions made with <see cref="ScriptEngine.DefineGlobalFunction"/> are rebuilt from the log without it.</summary>
    public Action<ScriptEngine>? Configure { get; set; }

    /// <summary>The recorded run's <see cref="ScriptEngineOptions.CreateGlobal"/>.</summary>
    public JsGlobalFactory? CreateGlobal { get; set; }

    /// <summary>The recorded run's <see cref="ScriptEngineOptions.DetailedIllegalInvocation"/>.</summary>
    public bool DetailedIllegalInvocation { get; set; }

    /// <summary>When true (the default) the replay runs with full tracing, so the reports it produces carry provenance, suggestions and locals.</summary>
    public bool Trace { get; set; } = true;

    /// <summary>Stop after this entry call (0 is the first script evaluated); -1 (the default) replays the whole log.</summary>
    public int StopAfterEntry { get; set; } = -1;
}

/// <summary>What a replay produced.</summary>
public sealed class ReplayResult
{
    /// <summary>The completion value of the last entry call that finished without error; undefined if none did.</summary>
    public JsValue Value { get; internal set; }

    /// <summary>The error the last entry call threw, or null.</summary>
    public JsException? Exception { get; internal set; }

    /// <summary>The report of <see cref="Exception"/> (also in <c>Exception.Report</c>), or null.</summary>
    public Diagnostic? Report => Exception?.Report;

    /// <summary>
    /// True when a traced replay stopped because tracing used up its own budget (500,000,000 units of work or 1,000,000 retained
    /// entries), which a long loop does. The log and the code may well agree: replay again with <see cref="ReplayOptions.Trace"/>
    /// off, which has no such budget. <see cref="Divergence"/> is set too, and the rest of the result is not to be used.
    /// </summary>
    public bool TraceBudgetExceeded { get; internal set; }

    /// <summary>The limit the last entry call hit, or null. A host charge that failed between calls, which threw to the host and not out of a call, leaves it null.</summary>
    public JsLimitException? Limit { get; internal set; }

    /// <summary>The number of entry calls replayed.</summary>
    public int Entries { get; internal set; }

    /// <summary>Null when the replay followed the log; otherwise what differed (the code, the host functions or the engine version changed since the recording).</summary>
    public string? Divergence { get; internal set; }

    /// <summary>
    /// The engine the replay ran in, for reading the final state. If its setup wrapped .NET objects that live on, call
    /// <see cref="ScriptEngine.ReleaseWrappers"/> when done with it.
    /// </summary>
    public ScriptEngine Engine { get; internal set; } = null!;
}

public sealed partial class ScriptEngine
{
    /// <summary>
    /// Re-runs a recorded run in a fresh engine, answering the clock, random numbers, host calls and modules from the log alone.
    /// The values, the exceptions and the report bytes come out the same as in the recording.
    /// </summary>
    /// <param name="log">A log from <see cref="RecordLog"/>.</param>
    /// <param name="options">Limits and setup; <see langword="null"/> means defaults.</param>
    /// <param name="cancellationToken">Cancels the replay.</param>
    /// <remarks>
    /// A run that nested deeper than the stack of the calling thread allows is replayed again on a thread with a larger stack, so
    /// <see cref="ReplayOptions.Configure"/> and <see cref="ReplayOptions.CreateGlobal"/> can be called twice, and not on the calling thread.
    /// </remarks>
    /// <returns>What the replay produced; <see cref="ReplayResult.Divergence"/> says if it left the log.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="log"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The log is not replayable (<see cref="RecordLog.NotReplayableReason"/>).</exception>
    public static ReplayResult Replay(RecordLog log, ReplayOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(log);
        if (!log.IsReplayable)
        {
            throw new InvalidOperationException("The record log cannot be replayed: " + log.NotReplayableReason + ".");
        }

        options ??= new ReplayOptions();
        ReplayResult first = ReplayOnThisThread(log, options, cancellationToken, out bool needsStack);
        if (!needsStack || !DeepStack.CanSwitch)
        {
            return first;
        }

        first.Engine?.ReleaseWrappers();

        // Room for every script frame the limit allows, several times what one takes; only the pages used are committed.
        int bytes = (int)Math.Clamp((options.Limits?.MaxCallDepth ?? new EngineLimits().MaxCallDepth) * 16384L, 64 << 20, 1 << 30);
        return DeepStack.Run(() => ReplayOnThisThread(log, options, cancellationToken, out _), bytes);
    }

    private static ReplayResult ReplayOnThisThread(RecordLog log, ReplayOptions options, CancellationToken cancellationToken, out bool needsStack)
    {
        var rec = new Recorder(log, new LogReader(log));
        var result = new ReplayResult();
        try
        {
            var engine = new ScriptEngine(new ScriptEngineOptions
            {
                Limits = options.Limits,
                ThrowOnUnhandledRejection = options.ThrowOnUnhandledRejection,
                ProperTailCalls = options.ProperTailCalls,
                InstallTest262Host = options.InstallTest262Host,
                Configure = options.Configure,
                CreateGlobal = options.CreateGlobal,
                DetailedIllegalInvocation = options.DetailedIllegalInvocation,
                ReplayRecorder = rec,
                TraceReplay = options.Trace,
                TraceWorkBudget = options.TraceWorkBudget,
                ExplainErrors = false,
            });
            result.Engine = engine;
            engine.Drive(rec, options, result, cancellationToken);
        }
        catch (ReplayDivergedException e)
        {
            result.Divergence = e.Message;
        }
        catch (FormatException e)
        {
            result.Divergence = "the log is damaged: " + e.Message;
        }
        catch (Exception e) when (rec.NeedsStack && e is not OperationCanceledException)
        {
            result.Divergence = e.Message;
        }
        catch (JsLimitException e) when (TraceState.IsBudget(e))
        {
            // Tracing costs more than running; when it spends its budget the replay stops, and what it learned so far is not used.
            result.TraceBudgetExceeded = true;
            result.Divergence = "the traced replay exceeded its work budget; replay with ReplayOptions.Trace off";
        }

        needsStack = rec.NeedsStack;
        if (needsStack)
        {
            // Even where host code caught the exception that said so.
            result.Divergence ??= "the recorded run nested deeper than the stack of the replaying thread allows";
        }

        result.Divergence ??= rec.Divergence;
        return result;
    }

    private void Drive(Recorder rec, ReplayOptions options, ReplayResult result, CancellationToken token)
    {
        LogReader r = rec.Reader!;
        while (r.HasMore)
        {
            switch (r.Peek)
            {
                case LogTag.DefineFn:
                    r.Tag();
                    string fnName = r.Str();
                    int fnLength = (int)r.Varint();
                    DefineReplayStub(fnName, fnLength);
                    break;
                case LogTag.Stop:
                    // The event loop found the request between entry calls, and nothing ran: the run ends, and unless the next event
                    // says that the host kept them, its jobs are dropped.
                    r.Tag();
                    ulong request = r.Varint();
                    _agent.SkipStopChecks((long)(request >> 1));
                    if (r.Peek == LogTag.JobsKept)
                    {
                        r.Tag();
                    }
                    else
                    {
                        _agent.DropJobs();
                    }

                    result.Exception = null;
                    result.Limit = _agent.Limit(LimitKind.Terminated, (request & 1) != 0 ? "Execution was terminated by the host" : "Execution was interrupted by the host");
                    break;
                case LogTag.CutState:
                    _agent.ReplayCutStates(r);
                    break;
                case LogTag.WaitEnded:
                    // The wall clock or a cancellation ended an event loop that was waiting: the run ends here, as it did.
                    r.Tag();
                    var kind = (LimitKind)r.Next();
                    _agent.NoteRunEndedByLimit();
                    result.Exception = null;
                    result.Limit = _agent.Limit(kind, r.Str());
                    break;
                case LogTag.Settle:
                    try
                    {
                        Guard(() =>
                        {
                            rec.SettleReady();
                            return 0;
                        }, token);
                    }
                    catch (JsLimitException e) when (!TraceState.IsBudget(e))
                    {
                        result.Exception = null;
                        result.Limit = e;
                    }
                    catch (OperationCanceledException e) when (RecordedCancellation(e) is { } cancelled)
                    {
                        result.Exception = null;
                        result.Limit = cancelled;
                    }

                    if (r.Peek == LogTag.Settle)
                    {
                        throw rec.Diverged("an entry call", LogTag.Settle);
                    }

                    break;
                case LogTag.Eval:
                    {
                        r.Tag();
                        string source = r.Str();
                        string file = r.Str();
                        Finish(rec, result, () => Evaluate(source, file, token), options);
                        break;
                    }

                case LogTag.AsyncBody:
                    {
                        r.Tag();
                        string source = r.Str();
                        string file = r.Str();
                        Finish(rec, result, () => EvaluateAsyncBody(source, file, token), options);
                        break;
                    }

                case LogTag.TreeEval:
                    {
                        r.Tag();
                        BuiltUnit unit = r.Tree(checked((int)r.Varint()));
                        Finish(rec, result, () => EvaluateTree(unit, token), options);
                        break;
                    }

                case LogTag.TreeAsyncBody:
                    {
                        r.Tag();
                        BuiltUnit unit = r.Tree(checked((int)r.Varint()));
                        Finish(rec, result, () => EvaluateTreeAsyncBody(unit, token), options);
                        break;
                    }

                case LogTag.TreeCell:
                    {
                        r.Tag();
                        BuiltUnit unit = r.Tree(checked((int)r.Varint()));
                        Finish(rec, result, () => EvaluateTreeCell(unit, token), options);
                        break;
                    }

                case LogTag.Cell:
                    {
                        r.Tag();
                        string source = r.Str();
                        string file = r.Str();
                        Finish(rec, result, () => EvaluateCell(source, file, token), options);
                        break;
                    }

                case LogTag.Budget:
                    r.Tag();
                    _agent.OpenNewBudget(rec.ReadBudget(), inScript: false, logged: true);
                    break;
                case LogTag.BudgetEnd:
                    r.Tag();
                    _agent.CloseBudget(_agent.BudgetDepth);
                    break;
                case LogTag.Deadline:
                    // It ran out while the host waited, with no script running: there is nothing to repeat.
                    r.Tag();
                    r.Varint();
                    r.Double();
                    break;
                case LogTag.DeferredMade:
                    // Caused by host code between entry calls, which the replay does not have.
                    Guard(() =>
                    {
                        ReplayDeferredMade(r);
                        return 0;
                    }, token);
                    break;
                case LogTag.HostCharge:
                    // Made by host code between entry calls. A limit it reaches went to that code, not to an entry call.
                    try
                    {
                        ReplayCharge(r);
                    }
                    catch (JsLimitException e) when (!TraceState.IsBudget(e))
                    {
                    }

                    break;
                case LogTag.Config:
                    r.Tag();
                    r.Next();
                    break;
                case LogTag.AsyncTail:
                    rec.PendingTail = rec.ReadAsyncTail(_agent);
                    break;
                case LogTag.Callback:
                    {
                        // An operation .NET code asked of the engine outside any host function (an event handler the host fired): an entry call.
                        r.Tag();
                        AsyncStackContext? tail = rec.PendingTail;
                        rec.PendingTail = null;
                        Finish(rec, result, () =>
                        {
                            using AsyncStackScope scope = AsyncStackContext.Enter(tail);
                            return Guard(() =>
                            {
                                int index = rec.EntryCount++;
                                JsValue value = ReplayEntryOp(token);
                                TrackEntryPromise(index, value);
                                return value;
                            }, token);
                        }, options);
                        break;
                    }

                case LogTag.HostJob:
                    {
                        r.Tag();
                        int jobId = checked((int)r.Varint());
                        if (!rec.PendingJobs.TryGetValue(jobId, out HostJob? job))
                        {
                            throw rec.Diverged("a job the engine queued", LogTag.HostJob);
                        }

                        Finish(rec, result, () =>
                        {
                            RunJob(job, token);
                            return default;
                        }, options);
                        break;
                    }

                case LogTag.ClearKept:
                    r.Tag();
                    Finish(rec, result, () =>
                    {
                        ClearKeptObjects();
                        return default;
                    }, options);
                    break;
                case LogTag.AwaitEnd:
                    {
                        r.Tag();
                        if (r.Next() == 1 && rec.PendingAwait is { State: 1 } fulfilled)
                        {
                            rec.Register(fulfilled.Result);
                        }

                        rec.PendingAwait = null;
                        break;
                    }

                case LogTag.Await:
                    {
                        // The host marked the promise of an earlier entry call as handled before waiting for it (ScriptEngine.Await).
                        r.Tag();
                        int awaited = (int)r.Varint();
                        if (EntryPromise(awaited) is { } awaitedPromise)
                        {
                            awaitedPromise.IsHandled = true;
                            rec.PendingAwait = awaitedPromise;
                        }

                        break;
                    }

                case LogTag.Module:
                    {
                        r.Tag();
                        string spec = r.Str();
                        Finish(rec, result, () => EvaluateModule(spec, token), options);
                        break;
                    }

                case LogTag.Import:
                    {
                        r.Tag();
                        string spec = r.Str();
                        Finish(rec, result, () => ImportModule(spec, token), options);
                        break;
                    }

                case LogTag.LoadDone:
                    {
                        r.Tag();
                        long loadId = (long)r.Varint();
                        LoadOutcome outcome = LoadOutcome.Read(r, _realm);
                        Finish(rec, result, () => ReplayLoadDone(rec, loadId, outcome, token), options);
                        break;
                    }

                case LogTag.Jobs:
                    r.Tag();
                    Finish(rec, result, () =>
                    {
                        RunJobs(token);
                        return default;
                    }, options);
                    break;
                default:
                    throw rec.Diverged("the next entry call", r.Peek);
            }

            if (options.StopAfterEntry >= 0 && rec.EntryCount > options.StopAfterEntry)
            {
                return;
            }
        }
    }

    private static void Finish(Recorder rec, ReplayResult result, Func<JsValue> run, ReplayOptions options)
    {
        result.Exception = null;
        result.Limit = null;
        try
        {
            result.Value = run();
        }
        catch (JsException e)
        {
            result.Exception = e;
        }
        catch (JsLimitException e) when (!TraceState.IsBudget(e))
        {
            result.Limit = e;
        }
        catch (OperationCanceledException e) when (RecordedCancellation(e) is { } cancelled)
        {
            result.Limit = cancelled;
        }

        result.Entries = rec.EntryCount;
        result.Engine._agent.ReplayCutStates(rec.Reader!);
        LogReader end = rec.Expect(LogTag.EntryEnd);
        bool failed = end.Next() == 1;
        string headline = failed ? end.Str() : string.Empty;
        bool gotFailure = result.Exception is not null || result.Limit is not null;
        string? gotHeadline = result.Exception?.Report?.Headline ?? (result.Limit?.Kind == LimitKind.Cancelled ? "cancelled" : result.Limit?.Message);
        if (failed != gotFailure || (failed && headline != gotHeadline))
        {
            rec.Divergence ??= failed
                ? "the recorded call failed with \"" + headline + "\" but the replay " + (gotFailure ? "failed with \"" + gotHeadline + "\"" : "succeeded")
                : "the recorded call succeeded but the replay failed with \"" + gotHeadline + "\"";
            throw new ReplayDivergedException(rec.Divergence);
        }
    }

    // A cancellation the recorded run met, as opposed to the host cancelling the replay.
    private static JsLimitException? RecordedCancellation(OperationCanceledException e)
        => !e.CancellationToken.IsCancellationRequested && e.InnerException is JsLimitException { Kind: LimitKind.Cancelled } limit ? limit : null;

    private void DefineReplayStub(string name, int length)
    {
        var f = _realm.Fn(name, length, HostCalls.Wrap((_, _) => throw new InvalidOperationException("The replay needs the host function '" + name + "' (its result was not recorded as data); define it in ScriptEngineOptions.Configure."), name));
        _realm.Global.DefineDirect(name, JsValue.FromObject(f), PropFlags.Hidden);
    }

    // ---- recording the entry calls -------------------------------------------------------------------

    /// <summary>Runs an entry call: logs it when it is the outermost call of a recording engine, and explains an uncaught error by replay.</summary>
    private T Entry<T>(LogTag tag, string? a, string? b, Func<T> body, long number = -1) => Entry(tag, a, b, body, static f => f(), number);

    /// <summary>The same with the body's inputs passed in <paramref name="state"/>, so a call needs no closure.</summary>
    private T Entry<T, TState>(LogTag tag, string? a, string? b, TState state, Func<TState, T> body, long number = -1)
    {
        // Around the recording: a host called at the end of this finds the call's events complete.
        bool counted = _hostWorkReady is not null && BeginCall();
        try
        {
            CheckThread();
            _agent.ThrowIfAsking();
            if (_active > 0)
            {
                if (!_recorder.Replaying && !_configuring)
                {
                    NoteNotReplayable("a host function ran an entry call (a module, an async body, a job drain or a wait) inside script, where a replay cannot repeat it");
                }

                return Reenter(state, body);
            }

            int index = _recorder.EntryCount++;
            if (_recorder.Replaying)
            {
                T replayed = body(state);
                CrossResult(replayed);
                TrackEntryPromise(index, replayed);
                return replayed;
            }

            _recorder.Log.Reserve(RecordLog.CopiedLength(a) + RecordLog.CopiedLength(b) + 64);
            _agent.SyncCounts(_recorder.Log);
            _recorder.Log.Tag(tag);
            if (a is not null)
            {
                _recorder.Log.Str(a);
            }

            if (b is not null)
            {
                _recorder.Log.Str(b);
            }

            if (number >= 0)
            {
                _recorder.Log.Varint((ulong)number);
            }

            try
            {
                T value = body(state);
                EndEntry(null);
                CrossResult(value);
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
        }
        finally
        {
            if (counted || _hostWorkReady is not null)
            {
                EndCall(counted);
            }
        }
    }

    /// <summary>A value an entry call hands to .NET: an object in it is numbered, in the recording and the replay alike.</summary>
    private void CrossResult<T>(T value)
    {
        if (value is JsValue v)
        {
            _recorder.Register(v);
        }
    }

    /// <summary>Runs <paramref name="body"/> with the engine's agent current: as is inside a running call, in a guarded call otherwise.</summary>
    private T InAgent<T>(Func<T> body) => _active > 0 ? Reenter(body, static f => f()) : Guard(body, default);

    /// <summary>The same with the body's inputs in <paramref name="state"/>, so the call needs no closure.</summary>
    private T InAgent<T, TState>(TState state, Func<TState, T> body) => _active > 0 ? Reenter(state, body) : Guard(state, body, default);

    private void EndEntry(string? failure)
    {
        _agent.NoteLoggedCounts();
        _recorder.Log.Tag(LogTag.EntryEnd);
        _recorder.Log.Byte((byte)(failure is null ? 0 : 1));
        if (failure is not null)
        {
            _recorder.Log.Str(failure);
        }
    }

    private const int MaxTrackedPromises = 64;

    // Each holds a PromiseObject, or, once a realm has been released, a weak reference to one (see ForgetEntryPromises).
    private readonly List<(int Index, object Promise)> _entryPromises = [];

    private static PromiseObject? Tracked(object entry)
        => entry as PromiseObject ?? (((WeakReference<PromiseObject>)entry).TryGetTarget(out PromiseObject? p) ? p : null);

    /// <summary>
    /// A promise is tracked so a host that waits on it can be matched to its entry, and a host can only wait on one it still holds: holding
    /// them weakly answers the same while keeping no released realm alive. (A replay, which looks promises up by number, releases nothing.)
    /// </summary>
    private void ForgetEntryPromises()
    {
        for (int i = 0; i < _entryPromises.Count; i++)
        {
            if (_entryPromises[i].Promise is PromiseObject p)
            {
                _entryPromises[i] = (_entryPromises[i].Index, new WeakReference<PromiseObject>(p));
            }
        }
    }

    /// <summary>Remembers the promise an entry call returned, so a later wait on it can be logged by entry number and explained.</summary>
    private void TrackEntryPromise<T>(int index, T value)
    {
        if (value is JsValue { Ref: PromiseObject p })
        {
            if (_entryPromises.Count >= MaxTrackedPromises)
            {
                _entryPromises.RemoveAt(0);
            }

            _entryPromises.Add((index, p));
        }
    }

    internal PromiseObject? EntryPromise(int index)
    {
        foreach ((int i, object p) in _entryPromises)
        {
            if (i == index)
            {
                return Tracked(p);
            }
        }

        return null;
    }

    /// <summary>
    /// Called when the host starts waiting for a promise (<see cref="Await"/>): the wait marks the promise as handled, which changes
    /// what the job queue reports, so a recording notes it for the replay.
    /// </summary>
    private bool NoteAwaited(PromiseObject promise)
    {
        if (_recorder.Replaying)
        {
            return false;
        }

        foreach ((int i, object p) in _entryPromises)
        {
            if (ReferenceEquals(Tracked(p), promise))
            {
                _recorder.Log.Tag(LogTag.Await);
                _recorder.Log.Varint((ulong)i);
                return true;
            }
        }

        return false;
    }

    /// <summary>The wait for a promise ended with this value: it reaches .NET, so an object in it is numbered (and the replay does the same at the same point of the log).</summary>
    private void EndAwait(bool logged, JsValue value)
    {
        if (_recorder.Replaying)
        {
            return;
        }

        if (logged)
        {
            _recorder.Log.Tag(LogTag.AwaitEnd);
            _recorder.Log.Byte((byte)(value.IsObject ? 1 : 0));
            _recorder.Register(value);
        }
        else if (value.IsObject)
        {
            NoteNotReplayable("the host waited for a promise that no entry call returned and got an object, which the log cannot number");
        }
    }

    /// <summary>
    /// A rejection the host observed through <see cref="Await"/>: replays the whole log with tracing and swaps the traced report of the
    /// same rejection into <paramref name="e"/>, or notes why that was not possible.
    /// </summary>
    private void ExplainRejection(JsException e, PromiseObject promise)
    {
        if (!(_options?.ExplainErrors ?? true) || e.Report is not { Code: "runtime" } plain)
        {
            return;
        }

        int entry = -1;
        foreach ((int i, object p) in _entryPromises)
        {
            if (ReferenceEquals(Tracked(p), promise))
            {
                entry = i;
            }
        }

        if (entry < 0)
        {
            plain.Notes.Add("explanation unavailable: the rejected promise was not the result of an entry call, so the replay cannot find it");
            return;
        }

        ExplainBy(e, plain, -1, r =>
        {
            if (r.Engine.EntryPromise(entry) is not { State: 2 } rejected)
            {
                return null;
            }

            JsValue reason = rejected.Result;
            try
            {
                r.Engine.Guard<JsValue>(() => throw new JsException(reason) { Site = rejected.RejectedAt }, default);
            }
            catch (JsException replayed)
            {
                return replayed;
            }

            return null;
        });
    }

    /// <summary>Replays the run up to the failed entry with full tracing and, when it fails the same way, swaps in its richer report.</summary>
    private void Explain(JsException e, int index)
    {
        if (!(_options?.ExplainErrors ?? true) || e.Report is not { Code: "runtime" } plain)
        {
            return;
        }

        ExplainBy(e, plain, index, static r => r.Exception);
    }

    /// <summary>
    /// Replays the log (up to entry <paramref name="stopAfter"/>, -1 for all) and takes the exception <paramref name="pick"/> finds in the result.
    /// When it is the same failure its report replaces the plain one. When the explanation is lost for any reason, the plain report stays
    /// and gains a <c>note:</c> line naming the reason.
    /// </summary>
    private void ExplainBy(JsException e, Diagnostic plain, int stopAfter, Func<ReplayResult, JsException?> pick)
    {
        string lost;
        try
        {
            if (!_recorder.Log.IsReplayable)
            {
                lost = "the run cannot be replayed: " + _recorder.Log.NotReplayableReason;
            }
            else
            {
                ReplayResult r = Replay(_recorder.Log, new ReplayOptions
                {
                    Limits = _agent.Limits,
                    ThrowOnUnhandledRejection = _throwOnUnhandled,
                    ProperTailCalls = _agent.ProperTailCalls,
                    InstallTest262Host = _agent.InstallTest262Host,
                    Configure = _options?.Configure,
                    CreateGlobal = _options?.CreateGlobal,
                    DetailedIllegalInvocation = DetailedIllegalInvocation,
                    StopAfterEntry = stopAfter,
                    TraceWorkBudget = _options?.TraceWorkBudget ?? 0,
                }, _entryToken);
                // A rejection's report is built from the replay's engine only now, and reads what script would: the wrappers go after it.
                JsException? replayed;
                try
                {
                    replayed = r.TraceBudgetExceeded || r.Divergence is not null ? null : pick(r);
                }
                finally
                {
                    // Nothing keeps the replay's engine, but what Configure wrapped in it would.
                    r.Engine?.ReleaseWrappers();
                }

                if (r.TraceBudgetExceeded)
                {
                    lost = TraceState.BudgetMessage;
                }
                else if (r.Divergence is not null)
                {
                    lost = "the replay diverged from the recorded run: " + r.Divergence;
                }
                else if (replayed?.Report is not { } rich)
                {
                    lost = "the replay did not fail again";
                }
                else if (rich.Headline != plain.Headline || rich.Kind != plain.Kind)
                {
                    lost = "the replay failed differently (" + rich.Kind + ": " + rich.Headline + ")";
                }
                else
                {
                    e.Report = rich;
                    return;
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The plain report stands: an explanation is a bonus and must never replace the error.
            lost = "the replay failed with " + ex.GetType().Name + ": " + ex.Message;
        }

        plain.Notes.Add("explanation unavailable: " + lost);
    }

    internal JsValue EvaluateFrom(JsRealm realm, string source, string fileName, CancellationToken token)
        => realm.Index == 0
            ? Evaluate(source, fileName, token)
            : HostOp(OpKind.Eval, new OpArgs { Realm = realm.Index, S1 = source, S2 = fileName }, token);

    internal JsValue EvaluateFrom(JsRealm realm, PreparedSource script, CancellationToken token)
    {
        ThrowIfNotScript(script);
        return realm.Index == 0
            ? Evaluate(script, token)
            : HostOp(OpKind.Eval, new OpArgs { Realm = realm.Index, S1 = script.Source.Text, S2 = script.Source.Name, Prepared = script }, token);
    }

    internal void NoteNotReplayable(string reason)
    {
        if (!_recorder.Replaying)
        {
            _recorder.Log.MarkNotReplayable(reason);
        }
    }
}
