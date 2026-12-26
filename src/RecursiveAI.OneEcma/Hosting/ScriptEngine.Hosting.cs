using RecursiveAI.OneEcma.Runtime;
using System.Collections.Concurrent;

namespace RecursiveAI.OneEcma;

public sealed partial class ScriptEngine
{
    private JsRealm _mainRealm = null!;
    // Other threads post work here; most engines never get any, so the queue is made on first use.
    private ConcurrentQueue<Action>? _inbox;

    private ConcurrentQueue<Action> Inbox => _inbox ?? Interlocked.CompareExchange(ref _inbox, new ConcurrentQueue<Action>(), null) ?? _inbox!;

    /// <summary>True while a host continuation from the inbox runs and no script it called is on the stack.</summary>
    private bool _inHostContinuation;
    private readonly object _gate = new();
    private TaskCompletionSource? _waiter;
    private HostSynchronizationContext? _hostContext;
    private int _pendingHostOps;

    /// <summary>The engine's realm, as the low-level host API sees it: create values, define properties, call functions.</summary>
    public JsRealm MainRealm => _mainRealm;

    /// <summary>The host-side view of an engine realm, created on first use for realms made by script (<c>$262.createRealm</c>, <c>ShadowRealm</c>) or inside a host-defined global factory. It takes the next realm number.</summary>
    internal JsRealm HostRealmFor(Realm r)
    {
        if (r.HostRealm is { } existing)
        {
            return existing;
        }

        var made = new JsRealm(this, r, _realms.Count);
        _realms.Add(made);
        return made;
    }

    /// <summary>Creates another realm in this engine: its own global object and its own copy of every built-in. Values pass between realms freely.</summary>
    /// <returns>The new realm.</returns>
    public JsRealm CreateRealm()
    {
        HostOp(OpKind.CreateRealm, new OpArgs());
        return _realms[^1]!;
    }

    /// <summary>
    /// Creates another realm whose global object the host makes (ECMA-262 9.6 InitializeHostDefinedRealm): a Window, a worker global scope, any platform
    /// object with its own prototype chain. The realm's other built-ins are installed on that object after <paramref name="createGlobal"/> returns.
    /// </summary>
    /// <param name="createGlobal">Makes the global object; see <see cref="JsGlobalFactory"/> for what exists while it runs.</param>
    /// <returns>The new realm.</returns>
    public JsRealm CreateRealm(JsGlobalFactory createGlobal)
    {
        ArgumentNullException.ThrowIfNull(createGlobal);
        HostOp(OpKind.CreateHostRealm, new OpArgs { Factory = createGlobal });
        return _realms[^1]!;
    }

    /// <summary>Installs an exported .NET type in the main realm; shorthand for <c>MainRealm.Install(type)</c>.</summary>
    /// <param name="type">A generated binding's <c>JsType</c>.</param>
    public void Install(JsHostType type) => MainRealm.Install(type);

    internal void ChargeAllocation(long bytes)
    {
        if (_agent.Recorder is { Replaying: false, HostFnNotRerun: true })
        {
            return;
        }

        _agent.Alloc(bytes);
    }

    /// <summary>
    /// The synchronization context installed while a host method that returns a task runs: <c>await</c> continuations inside it come
    /// back to the engine's thread when <see cref="RunUntilIdle"/>, <see cref="Await"/> or their async versions pump the engine.
    /// </summary>
    internal SynchronizationContext HostContext => _hostContext ??= new HostSynchronizationContext(this);

    /// <summary>
    /// The context under which a host settles a promise it made. From script, a job or a continuation of a host method, the current one:
    /// whoever settles sets the work in motion. From a task of the host's own, the one the promise was made under.
    /// </summary>
    internal Agent.JobContextScope SettlementContext(JsPromise promise)
        => promise.MadeUnder is { } made && (_active == 0 || _agent.InHostTask) && !HostFlow.TryFind(_agent, out _)
            ? _agent.EnterJobContext(made.Value)
            : default;

    /// <summary>An action posted by the host, wrapped to run under <paramref name="context"/>.</summary>
    private void PostUnder(object? context, Action action) => Post(_agent.UnderJobContext(context, action));

    internal void Post(Action action)
    {
        bool raise;
        lock (_gate)
        {
            // Under the lock, so that two producers cannot each take the other's item for one already announced.
            Inbox.Enqueue(action);
            _waiter?.TrySetResult();
            Monitor.PulseAll(_gate);
            raise = WakeDue();
        }

        if (raise)
        {
            Raise();
        }
    }

    /// <summary>
    /// Tells the engine that <see cref="IJsHost.TimeZoneId"/> or <see cref="IJsHost.DefaultLocale"/> may now answer differently.
    /// The engine reads each when script first needs it and keeps the answer; after this call it asks again at the next use, in every
    /// realm. A host that never calls this keeps the first answers for the life of the engine.
    /// <para>
    /// From then on <c>Date</c> (objects made earlier too, since a date holds only an instant), <c>Temporal.Now</c>, the
    /// <c>toLocale*</c> methods and newly made <c>Intl</c> objects use the new values. What fixed a zone or locale when it was made, such
    /// as an <c>Intl.DateTimeFormat</c> (ECMA-402 11.1.2) or a <c>Temporal.ZonedDateTime</c>, keeps it.
    /// </para>
    /// <para>
    /// Call it between calls into the engine, or from a host function, where the running script sees the new values at its next use.
    /// It runs no script and no jobs. It is an operation of the record log, so a replay changes over at the same point; the replay reads
    /// the values from the log. Called while script runs from code that is not a host function (a job callback, a promise reaction, an
    /// <see cref="IJsHost"/> member), it takes effect but the run can no longer be replayed.
    /// </para>
    /// </summary>
    /// <exception cref="InvalidOperationException">The engine is in use on another thread, or the caller is the job context hook.</exception>
    /// <exception cref="JsLimitException">The engine was interrupted or one of its limits is already spent, as for any call into it.</exception>
    /// <exception cref="JsInternalException">A fault of the engine; see <see cref="HasFaulted"/>.</exception>
    public void ReloadHostDefaults()
    {
        // A refused call must leave no trace in the log.
        CheckThread();
        HostOp(OpKind.HostDefaultsChanged, new OpArgs());
    }

    internal void BeginHostOperation() => _pendingHostOps++;

    internal void EndHostOperation() => _pendingHostOps--;

    /// <summary>Whether host operations (tasks returned to script as promises) are still running.</summary>
    public bool HasPendingHostOperations => _pendingHostOps > 0;

    /// <summary>
    /// Runs promise jobs and the continuations of host tasks until the engine is idle: no job is queued and no host task is
    /// running. Blocks the calling thread while it waits for a host task.
    /// </summary>
    /// <param name="cancellationToken">Cancels the wait and any running script.</param>
    /// <exception cref="JsException">A job threw, or a promise was rejected and never handled.</exception>
    /// <exception cref="JsLimitException">A resource limit ended the run.</exception>
    /// <exception cref="JsInternalException">A fault of the engine; see <see cref="HasFaulted"/>.</exception>
    public void RunUntilIdle(CancellationToken cancellationToken = default) => Pump(null, true, cancellationToken);

    /// <summary>Like <see cref="RunUntilIdle"/>, but waits for host tasks without blocking the calling thread.</summary>
    /// <param name="cancellationToken">Cancels the wait and any running script.</param>
    public Task RunUntilIdleAsync(CancellationToken cancellationToken = default) => PumpAsync(null, cancellationToken);

    /// <summary>
    /// Waits for a promise to settle by running jobs and host-task continuations, and returns its value. A value that is not a promise
    /// is returned as is. Blocks the calling thread while a host task runs.
    /// </summary>
    /// <param name="value">The promise, or any value.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>The fulfilment value.</returns>
    /// <exception cref="JsException">The promise was rejected (the reason is in <see cref="JsException.Value"/>), or it can never settle.</exception>
    public JsValue Await(JsValue value, CancellationToken cancellationToken = default)
    {
        if (value.Ref is not PromiseObject p)
        {
            return value;
        }

        bool logged = NoteAwaited(p);
        p.IsHandled = true;
        Pump(() => p.State != 0, true, cancellationToken);
        JsValue v = Settled(p);
        EndAwait(logged, v);
        return v;
    }

    /// <summary>Like <see cref="Await"/>, but does not block the calling thread while a host task runs.</summary>
    /// <param name="value">The promise, or any value.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>The fulfilment value.</returns>
    public async Task<JsValue> AwaitAsync(JsValue value, CancellationToken cancellationToken = default)
    {
        if (value.Ref is not PromiseObject p)
        {
            return value;
        }

        bool logged = NoteAwaited(p);
        p.IsHandled = true;
        await PumpAsync(() => p.State != 0, cancellationToken).ConfigureAwait(false);
        JsValue v = Settled(p);
        EndAwait(logged, v);
        return v;
    }

    /// <summary>Runs a script, then waits for what it started without blocking the thread. If the completion value is a promise (an async function was called) the wait ends when that promise settles and its result is returned; otherwise it ends when the engine is idle (no job queued, no host task running).</summary>
    /// <param name="source">The script text.</param>
    /// <param name="fileName">The name reports use.</param>
    /// <param name="cancellationToken">Cancels the run and the wait.</param>
    /// <returns>The completion value, or the promise's fulfilment value.</returns>
    public async Task<JsValue> EvaluateAsync(string source, string fileName = "<anonymous>", CancellationToken cancellationToken = default)
    {
        JsValue v = Evaluate(source, fileName, cancellationToken);
        if (v.Ref is PromiseObject)
        {
            return await AwaitAsync(v, cancellationToken).ConfigureAwait(false);
        }

        await RunUntilIdleAsync(cancellationToken).ConfigureAwait(false);
        return v;
    }

    private JsValue Settled(PromiseObject p)
    {
        if (p.State == 1)
        {
            return p.Result;
        }

        if (p.State == 2)
        {
            JsValue reason = p.Result;
            try
            {
                return Guard<JsValue>(() => throw new JsException(reason) { Site = p.RejectedAt }, default);
            }
            catch (JsException e)
            {
                ExplainRejection(e, p);
                throw;
            }
        }

        // The exception is built, not thrown, inside the guard, so the guard's own handler never sees it: give it its report here.
        throw Guard<JsException>(() =>
        {
            JsException e = Errors.Make("Error", "The promise never settles: no job is queued and no host operation is running");
            e.Report ??= Diagnostics.ErrorReport.ForException(e);
            return e;
        }, default);
    }

    private bool PumpStep(Func<bool>? done, CancellationToken token, out bool finished)
    {
        bool counted = _hostWorkReady is not null && BeginCall();
        try
        {
            if (_agent.AtomicsState is not null)
            {
                // Atomics.waitAsync waiters on memory shared with other engines time out on the host clock, here, on the engine's thread.
                Guard(() =>
                {
                    AtomicsBuiltin.ExpireDue(_agent);
                    return 0;
                }, token);
            }

            // Taken off the queue inside the entry call: a stop request found on the way in leaves it for the next pump. Losing the
            // continuation of an async host method there would leave its task unfinished and the loop waiting for it for ever.
            // Nor is anything taken once the token is cancelled: a task's result taken then would be lost.
            while (_inbox is { IsEmpty: false } && !token.IsCancellationRequested)
            {
                // Host code resumed on the engine's thread (a continuation of an async host method): no script is running, so a
                // callback it makes is an entry call of its own in the record log.
                Guard(() =>
                {
                    if (!_inbox.TryDequeue(out Action? a))
                    {
                        return 0;
                    }

                    using Agent.JobContextScope task = _agent.EnterHostTask();
                    bool before = _inHostContinuation;
                    _inHostContinuation = true;
                    try
                    {
                        a();
                    }
                    finally
                    {
                        _inHostContinuation = before;
                    }

                    return 0;
                }, token);
            }

            RunJobs(token);
            if (token.IsCancellationRequested && _inbox is { IsEmpty: false })
            {
                LeaveForCancellation(token);
            }

            finished = done is not null && done();
            return finished || (_pendingHostOps == 0 && (_inbox is null || _inbox.IsEmpty));
        }
        finally
        {
            // The drain may have taken what the deadline timer queued after the waits were looked at, so it is set again.
            if (_agent.AtomicsState is not null)
            {
                WatchWaitDeadline();
            }

            if (counted || _hostWorkReady is not null)
            {
                EndCall(counted);
            }
        }
    }

    // The pump leaves queued work behind because of its token. The log is told, as when a wait is cancelled, so that a replay ends here.
    private void LeaveForCancellation(CancellationToken token)
    {
        var cancelled = new OperationCanceledException("Execution was cancelled", token);
        NoteWaitEnded(cancelled, token);
        throw cancelled;
    }

    private void Pump(Func<bool>? done, bool block, CancellationToken token)
    {
        using CancellationTokenRegistration watch = WatchLoopToken(token);
        try
        {
            while (!PumpStep(done, token, out _))
            {
                if (block)
                {
                    Exception? ended = null;
                    try
                    {
                        WaitForPost(token);
                    }
                    catch (Exception e) when (Unwind.Note(e, ref ended))
                    {
                        throw; // the filter declines: never reached
                    }
                    finally
                    {
                        if (ended is not null)
                        {
                            NoteWaitEnded(ended, token);
                        }
                    }
                }
            }
        }
        finally
        {
            EndStopScopes(token);
        }
    }

    // How long either event loop waits before it looks for a reason to stop.
    private const int WaitPollMs = 50;

    private void WaitForPost(CancellationToken token)
    {
        int ms = WaitPollMs;
        if (_agent.AtomicsState is not null)
        {
            double next = AtomicsBuiltin.NextDeadline(_agent);
            if (next < ms)
            {
                ms = Math.Max(1, (int)Math.Ceiling(next));
            }
        }

        lock (_gate)
        {
            if (_inbox is null || _inbox.IsEmpty)
            {
                Monitor.Wait(_gate, ms);
            }
        }

        token.ThrowIfCancellationRequested();
        CheckWhileWaiting(token);
    }

    // A host that waits for host work still honours termination, interrupts, the wall clock and cancellation.
    private void CheckWhileWaiting(CancellationToken token)
        => Guard(() =>
        {
            _agent.CheckInterrupts(waiting: true);
            return 0;
        }, token);

    private Task WaitForPostAsync(CancellationToken token)
    {
        TaskCompletionSource tcs;
        lock (_gate)
        {
            if (_inbox is { IsEmpty: false })
            {
                return Task.CompletedTask;
            }

            tcs = _waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        Task woken = _agent.AtomicsState is not null && AtomicsBuiltin.NextDeadline(_agent) is var next && !double.IsPositiveInfinity(next)
            ? WaitOrTimeout(tcs.Task, Math.Max(1, next), token)
            : tcs.Task;
        return WaitWatchingAsync(woken, token);
    }

    // A request to stop and the wall clock wake nobody, so the wait looks for them as often as the blocking loop does. It enters the
    // engine only when one of them is due: the host may be making calls of its own while it awaits.
    private async Task WaitWatchingAsync(Task woken, CancellationToken token)
    {
        while (!woken.IsCompleted && !token.IsCancellationRequested)
        {
            await Task.WhenAny(woken, Task.Delay(WaitPollMs, token)).ConfigureAwait(false);
            if (!woken.IsCompleted && !token.IsCancellationRequested && Volatile.Read(ref _ownerThread) == 0 && _agent.StopDueWhileWaiting)
            {
                CheckWhileWaiting(token);
            }
        }

        await woken.WaitAsync(token).ConfigureAwait(false);
    }

    private static async Task WaitOrTimeout(Task task, double ms, CancellationToken token)
    {
        try
        {
            await task.WaitAsync(TimeSpan.FromMilliseconds(ms), token).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
        }
    }

    // The wall clock or a cancellation ended a loop: in a wait, or with queued work it would not take. No entry call was running and the work done does not say where this happens, so
    // the log gets an event of its own between entry calls. (A stop request is noted by the check that finds it.) A wait inside a
    // host function or a host task's continuation belongs to that call. Called from a finally block, after what the wait had entered was left.
    private void NoteWaitEnded(Exception e, CancellationToken token)
    {
        (LimitKind Kind, string Message) ended;
        if (e is OperationCanceledException && token.IsCancellationRequested)
        {
            ended = (LimitKind.Cancelled, "Execution was cancelled");
        }
        else if (e is JsLimitException { Kind: LimitKind.WallClock })
        {
            ended = (LimitKind.WallClock, e.Message);
        }
        else
        {
            return;
        }

        int me = Environment.CurrentManagedThreadId;
        int owner = Interlocked.CompareExchange(ref _ownerThread, me, 0);
        if (owner == 0)
        {
            try
            {
                if (_recorder.Log.IsReplayable)
                {
                    _recorder.Log.Tag(LogTag.WaitEnded);
                    _recorder.Log.Byte((byte)ended.Kind);
                    _recorder.Log.Str(ended.Message);
                }
            }
            finally
            {
                Volatile.Write(ref _ownerThread, 0);
                EndCall(false);
            }
        }
        else if (owner != me)
        {
            // The host was making a call of its own on another thread while it awaited: there is no place for the event.
            _recorder.Log.MarkNotReplayable("an event loop ended while the engine was running another call");
        }
    }

    // While the loop waits for host work no entry call is running, and the work may be watching the stop token.
    private CancellationTokenRegistration WatchLoopToken(CancellationToken token)
        => token.CanBeCanceled ? token.UnsafeRegister(static s => ((Agent)s!).FireStop(StopCause.Cancel), _agent) : default;

    private async Task PumpAsync(Func<bool>? done, CancellationToken token)
    {
        using CancellationTokenRegistration watch = WatchLoopToken(token);
        try
        {
            while (!PumpStep(done, token, out _))
            {
                Exception? ended = null;
                try
                {
                    await WaitForPostAsync(token).ConfigureAwait(false);
                }
                catch (Exception e) when (Unwind.Note(e, ref ended))
                {
                    throw; // the filter declines: never reached
                }
                finally
                {
                    if (ended is not null)
                    {
                        NoteWaitEnded(ended, token);
                    }
                }
            }
        }
        finally
        {
            EndStopScopes(token);
            }
    }

    private sealed class HostSynchronizationContext(ScriptEngine engine) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
        {
            // A continuation of an async method brings its own execution context; a plain delegate takes what flows where it is posted.
            if (engine._agent.JobContextHook is not null && HostFlow.TryFind(engine._agent, out object? flowed))
            {
                engine.PostUnder(flowed, () => d(state));
            }
            else
            {
                engine.Post(() =>
                {
                    try
                    {
                        d(state);
                    }
                    catch (Exception e) when (Faults.NoteHost(e, "posted callback"))
                    {
                        throw; // the filter declines: never reached
                    }
                });
            }
        }

        public override void Send(SendOrPostCallback d, object? state) => d(state);

        public override SynchronizationContext CreateCopy() => this;
    }
}
