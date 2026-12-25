namespace RecursiveAI.OneEcma.Runtime;

/// <summary>Why a stop token fired. The values are written to record logs (<c>HostStop</c>).</summary>
internal static class StopCause
{
    internal const int None = -1;
    internal const int WallClock = 0;
    internal const int Interrupt = 1;
    internal const int Terminate = 2;
    internal const int Cancel = 3;
}

/// <summary>The token of one budget (or of the engine's own limits, serial 0) and why it fired.</summary>
internal sealed class StopScope(long serial, double deadline, double limitMs, bool own)
{
    private int _cause = StopCause.None;

    internal long Serial { get; } = serial;

    /// <summary>On the host clock; 0 for none.</summary>
    internal double Deadline { get; } = deadline;

    internal double LimitMs { get; } = limitMs;

    /// <summary>A budget opened while script waited for the host: what runs out in it is the business of who opened it.</summary>
    internal bool Own { get; } = own;

    internal CancellationTokenSource Source { get; } = new();

    /// <summary>Host tasks that read this token and have not settled; they keep the scope after its budget closed.</summary>
    internal int Tasks;

    internal bool Closed;

    internal int Cause => Volatile.Read(ref _cause);

    // The cause is set first, so whoever sees the token cancelled finds it. CancelAsync marks the token at once and runs the
    // host's callbacks elsewhere: they cannot run inside the engine's lock, nor throw into the thread that asked for the stop.
    internal void Fire(int cause)
    {
        Volatile.Write(ref _cause, cause);
        _ = Source.CancelAsync();
    }
}

/// <summary>
/// The stop tokens of one engine, made when a host first asks for one. Every member that reads or changes the list is called under
/// <see cref="Gate"/>, except <see cref="AnyFired"/>.
/// </summary>
internal sealed class StopSignal(Agent agent)
{
    // The least time between two looks when the host clock has not reached a deadline that the timer was set for.
    private const double MinRearmMs = 10;

    internal readonly Lock Gate = new();

    private readonly List<StopScope> _scopes = [];

    // The timer's Change method, which keeps the timer alive; as for the engine's other timer, nothing needs to dispose it.
    private Func<long, long, bool>? _setTimer;
    private int _fired;

    /// <summary>False while no token of this engine has ever fired.</summary>
    internal bool AnyFired => Volatile.Read(ref _fired) != 0;

    internal StopScope? Find(long serial)
    {
        foreach (StopScope s in _scopes)
        {
            if (s.Serial == serial)
            {
                return s;
            }
        }

        return null;
    }

    internal void Add(StopScope scope) => _scopes.Add(scope);

    internal void Fire(StopScope scope, int cause)
    {
        if (scope.Cause == StopCause.None)
        {
            Volatile.Write(ref _fired, 1);
            scope.Fire(cause);
        }
    }

    internal void FireAll(int cause)
    {
        foreach (StopScope s in _scopes)
        {
            Fire(s, cause);
        }
    }

    /// <summary>Whether a deadline token fired for this very deadline: a budget inside a run shares the deadline of the run.</summary>
    internal StopScope? FiredAt(double deadline)
        => _scopes.Find(s => s.Cause == StopCause.WallClock && s.Deadline == deadline);

    internal bool HasFired(int cause) => _scopes.Exists(s => s.Cause == cause);

    /// <summary>Forgets the tokens that fired for a reason that is over, so the next read makes a new one.</summary>
    internal void Forget(int cause) => _scopes.RemoveAll(s => s.Cause == cause);

    internal void Close(long serial)
    {
        if (Find(serial) is { } s)
        {
            s.Closed = true;
            if (s.Tasks == 0)
            {
                _scopes.Remove(s);
            }
        }
    }

    /// <summary>A task, or work it started, read the token of <paramref name="scope"/>.</summary>
    internal static void Note(AsyncStackContext task, StopScope scope)
    {
        if (!task.StopDone && !(task.StopReads ??= []).Contains(scope))
        {
            task.StopReads.Add(scope);
            scope.Tasks++;
        }
    }

    /// <summary>The task has settled, or nothing of it will be delivered.</summary>
    internal void TaskDone(AsyncStackContext task)
    {
        task.StopDone = true;
        foreach (StopScope scope in task.StopReads ?? [])
        {
            if (--scope.Tasks == 0 && scope.Closed)
            {
                _scopes.Remove(scope);
            }
        }
    }

    /// <summary>Fires the tokens whose deadline has passed on the host clock and sets the timer for the next one.</summary>
    internal void WatchDeadlines()
    {
        double next = double.PositiveInfinity;
        double? now = null;
        foreach (StopScope s in _scopes)
        {
            if (s.Deadline <= 0 || s.Cause != StopCause.None)
            {
                continue;
            }

            try
            {
                now ??= agent.PollClock();
            }
            catch (Exception)
            {
                // A host clock that throws on the timer's thread would end the process. The engine's own next look at the clock
                // reports the fault; here there is only another try later.
                next = MinRearmMs;
                break;
            }

            double left = s.Deadline - now.Value;
            if (left < 0)
            {
                Fire(s, StopCause.WallClock);
            }
            else
            {
                next = Math.Min(next, Math.Max(left, MinRearmMs));
            }
        }

        if (double.IsPositiveInfinity(next))
        {
            return;
        }

        if (_setTimer is null)
        {
            // The queue of timers holds the state: a weak one, so a dropped engine can be collected. No async locals are captured.
            using AsyncFlowControl? flow = ExecutionContext.IsFlowSuppressed() ? null : ExecutionContext.SuppressFlow();
            _setTimer = new Timer(static state => Elapsed(state), new WeakReference<StopSignal>(this), Timeout.Infinite, Timeout.Infinite).Change;
        }

        _setTimer((long)Math.Clamp(next + 1, 1, int.MaxValue), Timeout.Infinite);
    }

    private static void Elapsed(object? state)
    {
        if (((WeakReference<StopSignal>)state!).TryGetTarget(out StopSignal? signal))
        {
            lock (signal.Gate)
            {
                signal.WatchDeadlines();
            }
        }
    }
}
