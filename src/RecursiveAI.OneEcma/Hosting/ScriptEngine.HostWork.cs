using RecursiveAI.OneEcma.Runtime;

namespace RecursiveAI.OneEcma;

// Telling a host with its own event loop that there is something to pump: when work goes into an empty queue from outside a call, and
// when the outermost call into the engine ends with work left. A call too many costs the host an empty pump; one too few hangs it.
public sealed partial class ScriptEngine
{
    private Action? _hostWorkReady;

    // Calls into the engine under way, on any thread (a refused one counts until it is gone), counted while there is a handler.
    private int _calls;

    // 0 when the handler is neither running nor due. Otherwise the number of raises since it last was: whoever took it from 0
    // calls the handler, and nobody else does until it is back at 0.
    private int _raises;

    // How long until the handler is called again: for what was raised while it ran, and after it threw, where the pause doubles
    // from the first to the second for as long as it goes on throwing.
    private const int RaiseAgainMs = 1;
    private const int FirstRetryMs = 10;
    private const int LongestRetryMs = 1000;

    // The pause after the last call if it threw, else 0. Only whoever delivers touches it.
    private int _retryMs;

    // Wakes the host when an Atomics.waitAsync timeout runs out: no thread completes that one.
    private Timer? _dueTimer;

    /// <summary>
    /// Raised when work from outside script is ready for <see cref="RunHostCompletions"/>, for a host that runs its own event loop:
    /// the task of an async host method or a step of an async iterator completed, a continuation of a host method or an action given
    /// to <see cref="Dispatch"/> is queued, a <see cref="HostOperation"/> completed, a module load finished, another engine notified an
    /// <c>Atomics.waitAsync</c>, or such a wait timed out. A handler should only wake the loop, which then calls
    /// <see cref="RunHostCompletions"/> on a later turn.
    /// <para>
    /// <b>When it is raised.</b> When work from outside is queued into an empty queue while no call runs on that thread; on
    /// subscribing while work is left; and when an outermost call into the engine ends, in whatever way, with queued host work or
    /// jobs of the engine's own left. A call can come when a pump has nothing to do, so a loop must not lose a wake-up that arrives
    /// while it pumps. An engine whose limit is spent for good throws from every pump and raises the event after each: stop pumping
    /// it.
    /// </para>
    /// <para>
    /// <b>One at a time.</b> The handlers of an engine are never entered while they are running. What is raised meanwhile is
    /// delivered by one more call a moment after they return, on a pool thread; so a handler that itself enters the engine neither
    /// recurses nor spins, and it should return promptly. Engines do not affect each other.
    /// </para>
    /// <para>
    /// <b>Threads.</b> A handler runs on whichever thread completed the work or made the call, or on a pool thread: never in the
    /// middle of a call on that thread, and after the events of a call that ended are recorded. It may run at the same time as the
    /// engine, and can still arrive just after <see cref="Terminate"/> or after it unsubscribed. A wait with a timeout on shared
    /// memory is announced by a timer, which reads <see cref="IJsHost.MonotonicMs"/> on its own thread. A handler should only wake
    /// the loop: a call into the engine from it is an ordinary one, refused while another thread is inside.
    /// </para>
    /// <para>
    /// <b>Keeping the engine.</b> Hold a reference to an engine for as long as you want its work run: subscribing does not keep it
    /// alive, and neither does the pause after a handler that threw, so work queued in an engine nothing refers to can be lost with
    /// it. A call due after a handler that returned does hold the engine; unsubscribe or call <see cref="Terminate"/> to end the
    /// calls of an engine whose handler pumps and whose pumps go on failing.
    /// </para>
    /// <para>
    /// <b>Errors.</b> An exception from a handler is caught and dropped, because there is no caller it belongs to, and the handlers
    /// after it are not called. While work is left the event is raised again after a
    /// pause, a hundredth of a second at first and doubling up to a second, until a call returns.
    /// </para>
    /// <para>
    /// A terminated engine raises it no more. <see cref="ReleaseRealm(JsRealm)"/> changes nothing: work for a released realm is still
    /// announced and the pump disposes of it. The event
    /// is not part of the record log, and it is not raised while a log is replayed.
    /// </para>
    /// </summary>
    public event Action? HostWorkReady
    {
        add
        {
            if (value is null)
            {
                return;
            }

            bool ready;
            lock (_gate)
            {
                _hostWorkReady += value;
            }

            // A call ending on another thread lets go of the engine and then looks for a handler, without a barrier between the two.
            // This one orders both sides: either that call sees the handler or the look below sees what it left.
            Interlocked.MemoryBarrierProcessWide();

            // Not from inside a call on this thread: its end looks.
            ready = MayWake && Volatile.Read(ref _ownerThread) != Environment.CurrentManagedThreadId && WorkLeft;
            if (ready)
            {
                Raise();
            }

            WatchWaitDeadline();
        }

        remove
        {
            lock (_gate)
            {
                _hostWorkReady -= value;
            }
        }
    }

    private bool MayWake => !_recorder.Replaying && !_agent.IsTerminated;

    // Under _gate, after the work went into the queue: whether to raise the event, outside the lock.
    private bool WakeDue()
    {
        // Inside a call on this thread, its end looks. Anything older still queued was announced, and whoever takes it takes the
        // newer work after it.
        return _hostWorkReady is not null && MayWake && Volatile.Read(ref _ownerThread) != Environment.CurrentManagedThreadId && _inbox!.Count <= 1;
    }

    // The callers look for a handler first, so that without one a call pays for that look and no more.
    private bool BeginCall()
    {
        Interlocked.Increment(ref _calls);
        return true;
    }

    // The end of anything that runs or records: the last one out looks for work that is left.
    private void EndCall(bool counted)
    {
        if (!counted)
        {
            // Subscribed in the middle of this call: the order of letting go of the engine and looking for other callers, which the
            // count gives the others.
            Interlocked.MemoryBarrier();
        }

        int left = counted ? Interlocked.Decrement(ref _calls) : Volatile.Read(ref _calls);

        // Not while the engine runs, on this thread or another: whoever is inside looks when it leaves.
        if (left == 0 && _hostWorkReady is not null && MayWake && Volatile.Read(ref _ownerThread) == 0 && WorkLeft)
        {
            Raise();
        }
    }

    // Queued work of other threads, and what the engine itself holds that a pump would run or report.
    private bool WorkLeft
    {
        get
        {
            try
            {
                return _inbox is { IsEmpty: false }
                    || _agent.Jobs.Count > 0
                    || (_throwOnUnhandled && !_tracksRejections && _agent.UnhandledRejections.Count > 0)
                    || (_agent.AtomicsState is not null && AtomicsBuiltin.HasTimedWait(_agent));
            }
            catch (Exception)
            {
                // Another thread has entered and changed a list under the look. A call too many is harmless.
                return true;
            }
        }
    }

    private void Raise()
    {
        if (Interlocked.Increment(ref _raises) == 1)
        {
            Deliver();
        }
    }

    // Only one of these is running or due at a time, for whoever took _raises from 0.
    private void Deliver()
    {
        int answered = Volatile.Read(ref _raises);
        bool threw = false;
        if (MayWake)
        {
            try
            {
                _hostWorkReady?.Invoke();
            }
            catch (Exception)
            {
                // The caller is whoever completed the work (a task continuation, another engine's script): the failure is not theirs.
                threw = true;
            }
        }

        _retryMs = threw ? Math.Clamp(_retryMs * 2, FirstRetryMs, LongestRetryMs) : 0;

        // A handler that threw has not been told. One that returned has, unless there was another raise while it ran.
        bool again = (threw && WorkLeft) || Interlocked.CompareExchange(ref _raises, 0, answered) != answered;
        if (again)
        {
            CallAgain(threw);
        }
    }

    // Later and from the pool, not in a loop here: a handler that enters a failing engine raises the event every time.
    private void CallAgain(bool threw)
    {
        if (!threw)
        {
            // The engine is held: a call that is due must come, also when only the handler refers to the engine.
            _ = Task.Delay(RaiseAgainMs).ContinueWith(
                static (_, engine) => ((ScriptEngine)engine!).Deliver(), this, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            return;
        }

        // Held weakly: a handler that goes on throwing must not keep a dropped engine alive.
        _ = Task.Delay(_retryMs).ContinueWith(
            static (_, state) =>
            {
                if (((WeakReference<ScriptEngine>)state!).TryGetTarget(out ScriptEngine? engine))
                {
                    engine.Deliver();
                }
            },
            new WeakReference<ScriptEngine>(this), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    /// <summary>Arms the timer for the next <c>Atomics.waitAsync</c> deadline on shared memory, when a handler is there to be woken by it.</summary>
    internal void WatchWaitDeadline()
    {
        if (_hostWorkReady is null || _agent.AtomicsState is null || !MayWake)
        {
            return;
        }

        double left = AtomicsBuiltin.NextDeadline(_agent);
        if (double.IsPositiveInfinity(left))
        {
            return;
        }

        lock (_gate)
        {
            // Held weakly: a long timeout must not keep a dropped engine alive.
            _dueTimer ??= new Timer(static s =>
            {
                if (((WeakReference<ScriptEngine>)s!).TryGetTarget(out ScriptEngine? engine))
                {
                    engine.WaitDeadlineElapsed();
                }
            }, new WeakReference<ScriptEngine>(this), Timeout.Infinite, Timeout.Infinite);

            // The deadline is on the host's clock, which need not run at the timer's pace, so look again often.
            _dueTimer.Change((int)Math.Clamp(Math.Ceiling(left), 1, WaitPollMs), Timeout.Infinite);
        }
    }

    private void WaitDeadlineElapsed()
    {
        if (_hostWorkReady is null || !MayWake)
        {
            return;
        }

        double left;
        try
        {
            left = AtomicsBuiltin.NextDeadline(_agent);
        }
        catch (Exception)
        {
            // The host's clock threw. On a timer thread that would end the process; the pump reads it again and reports it.
            left = 0;
        }

        if (left > 0)
        {
            WatchWaitDeadline();
        }
        else
        {
            // Nothing to run: the next pump times the waiter out before it takes this off the queue.
            Post(static () => { });
        }
    }
}
