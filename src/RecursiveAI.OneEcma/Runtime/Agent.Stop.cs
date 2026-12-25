using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Runtime;

namespace RecursiveAI.OneEcma;

// The token a host's own long work watches. It never decides anything about the record log by firing: what the engine does about a
// fired token it does when the host function returns, and that is what is recorded.
internal sealed partial class Agent
{
    private StopSignal? _stop;

    // The innermost open budget (serial 0 for none) as a token read needs it, written under the signal's lock once there is one.
    private long _scope;
    private double _scopeDeadline;
    private double _scopeLimit;
    private bool _scopeOwn;

    private void EnterScope(long serial, bool own)
    {
        if (Stop is { } signal)
        {
            lock (signal.Gate)
            {
                Write();
            }
        }
        else
        {
            Write();
        }

        void Write()
        {
            _scope = serial;
            _scopeDeadline = _deadline;
            _scopeLimit = _wallClockMs ?? Limits.WallClockMs;
            _scopeOwn = own;
        }
    }

    /// <summary>The scope whose token was read last, so a task that read it can be told from one that did not.</summary>
    internal StopScope? TokenRead;

    internal StopSignal? Stop => Volatile.Read(ref _stop);

    /// <summary>The token for the work that is current now. Any thread.</summary>
    internal CancellationToken StopToken()
    {
        StopSignal signal = Stop ?? Interlocked.CompareExchange(ref _stop, new StopSignal(this), null) ?? _stop;
        lock (signal.Gate)
        {
            StopScope? scope = signal.Find(_scope);
            if (scope is null)
            {
                scope = new StopScope(_scope, _scopeDeadline, _scopeLimit, _scopeOwn);
                signal.Add(scope);
            }

            if (scope.Cause == StopCause.None)
            {
                // Whatever already holds fires it at once. A replay has no deadline and no thread that asks it to stop.
                bool replaying = Recorder is { Replaying: true };
                int request = Volatile.Read(ref _stopRequest);
                if (!replaying && request != 0)
                {
                    signal.Fire(scope, request == 2 ? StopCause.Terminate : StopCause.Interrupt);
                }
                else if (_cancel.IsCancellationRequested)
                {
                    signal.Fire(scope, StopCause.Cancel);
                }
                else if (!replaying)
                {
                    signal.WatchDeadlines();
                }
            }

            TokenRead = scope;

            // The read flows with a host task: after an await and on the threads it starts.
            if (AsyncStackContext.Current is { ForTask: true } task && ReferenceEquals(task.Owner, this))
            {
                StopSignal.Note(task, scope);
            }

            return scope.Source.Token;
        }
    }

    /// <summary>The budget that is current now and its deadline, taken before host code runs.</summary>
    internal (long Serial, double Deadline) StopMark => (_scope, _deadline);

    internal (int Cause, double LimitMs)? FiredStop() => FiredStop(StopMark);

    /// <summary>
    /// Why the work marked <paramref name="at"/> has to end because a token fired, or null. It ends before script runs again. The mark
    /// matters in an exception filter, which runs while budgets opened further in are still open.
    /// </summary>
    internal (int Cause, double LimitMs)? FiredStop((long Serial, double Deadline) at)
    {
        if (Stop is not { AnyFired: true } signal)
        {
            return null;
        }

        lock (signal.Gate)
        {
            if (signal.Find(at.Serial) is { } own && own.Cause != StopCause.None)
            {
                return (own.Cause, own.LimitMs);
            }

            // A token read somewhere else (in a budget that has closed, say) whose reason reaches this work too.
            int request = Volatile.Read(ref _stopRequest);
            if (request != 0)
            {
                return (request == 2 ? StopCause.Terminate : StopCause.Interrupt, 0);
            }

            if (_cancel.IsCancellationRequested)
            {
                return (StopCause.Cancel, 0);
            }

            return at.Deadline > 0 && signal.FiredAt(at.Deadline) is { } late ? (StopCause.WallClock, late.LimitMs) : null;
        }
    }

    /// <summary>The limit for a cause of <see cref="FiredStop()"/>; an interrupt is consumed by it.</summary>
    internal JsLimitException Halt(int cause, double limitMs)
    {
        switch (cause)
        {
            case StopCause.WallClock:
                return WallClockLimit(limitMs);
            case StopCause.Cancel:
                return Limit(LimitKind.Cancelled, "Execution was cancelled");
            case StopCause.Interrupt:
                Interlocked.CompareExchange(ref _stopRequest, 0, 1);
                return Stopped(false);
            default:
                return Stopped(true);
        }
    }

    /// <summary>The token of the running evaluation was cancelled. Any thread.</summary>
    internal void TokenCancelled()
    {
        Alarm.Ring();
        FireStop(StopCause.Cancel);
    }

    internal void FireStop(int cause)
    {
        if (Stop is { } signal)
        {
            lock (signal.Gate)
            {
                signal.FireAll(cause);
            }
        }
    }

    /// <summary>An entry call or an event loop is over: an interrupt it consumed and its cancellation do not concern the next one.</summary>
    internal void StopRunEnded()
    {
        if (Stop is { } signal)
        {
            lock (signal.Gate)
            {
                signal.Forget(StopCause.Cancel);
                if (Volatile.Read(ref _stopRequest) != 1)
                {
                    signal.Forget(StopCause.Interrupt);
                }
            }
        }
    }

    // The request and the tokens change together: a run that consumes the request forgets the tokens only afterwards.
    private void RequestStopAndFire(bool terminate)
    {
        if (Stop is { } signal)
        {
            lock (signal.Gate)
            {
                SetStopRequest(terminate);
                signal.FireAll(terminate ? StopCause.Terminate : StopCause.Interrupt);
            }

            return;
        }

        SetStopRequest(terminate);

        // The first token may have been made meanwhile, by a thread that did not see the request yet.
        if (Stop is { } late)
        {
            lock (late.Gate)
            {
                if (Volatile.Read(ref _stopRequest) != 0)
                {
                    late.FireAll(terminate ? StopCause.Terminate : StopCause.Interrupt);
                }
            }
        }
    }

    // Once a token has fired for the interrupt while the engine runs, the host's work may already be returning early because of it.
    private bool ClearInterrupt(bool running, StopSignal signal)
    {
        lock (signal.Gate)
        {
            if ((running && signal.HasFired(StopCause.Interrupt)) || Interlocked.CompareExchange(ref _stopRequest, 0, 1) != 1)
            {
                return false;
            }

            signal.Forget(StopCause.Interrupt);
            return true;
        }
    }
}
