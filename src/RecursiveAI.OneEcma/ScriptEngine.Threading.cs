using RecursiveAI.OneEcma.Runtime;
namespace RecursiveAI.OneEcma;

public sealed partial class ScriptEngine
{
    /// <summary>
    /// Kept for compatibility; it does nothing useful now. An idle engine may be entered from any thread, so a host that moves an engine
    /// between threads, or whose <c>await</c> resumes on another pool thread, needs no call. Only concurrent use is refused.
    /// </summary>
    /// <exception cref="InvalidOperationException">Another thread is inside the engine now.</exception>
    public void Rebind() => CheckThread();

    /// <summary>
    /// Ends the engine's run from any thread, for <c>worker.terminate()</c> or closing a window. The running script stops at its next
    /// fuel check (calls, loop back-edges and long built-ins), and a blocked <c>Atomics.wait</c> wakes at once. The entry call then throws a
    /// <see cref="JsLimitException"/> with <see cref="LimitKind.Terminated"/> and a report; script cannot catch it. The engine stays terminated:
    /// every later entry call throws the same limit, and the engine can simply be dropped: its places in shared-memory wait lists are released here, so another engine's <c>Atomics.notify</c> never counts it. Safe to call more than once and while the engine is idle.
    /// </summary>
    public void Terminate()
    {
        _agent.RequestStop(Agent.TerminateStop);

        // A terminated engine must not count in another engine's Atomics.notify, nor keep a waitAsync waiter alive.
        AtomicsBuiltin.Leave(_agent);
    }

    /// <summary>
    /// Stops the script that is running now, from any thread, like <see cref="Terminate"/> but not permanently: the next entry call
    /// that reaches a fuel check after the request throws <see cref="LimitKind.Terminated"/> and the request is consumed, so the engine is usable afterwards.
    /// A request made while the engine is idle ends the next run, and one that arrives after the last stop check of a run stays pending for the next, so a host that
    /// may race calls <see cref="ClearInterrupt"/> before it starts an unrelated task. A run ended this way drops the jobs the engine's own queue still holds
    /// (a host that owns the queue drops its own); <see cref="InterruptKeepingJobs"/> leaves them. Each job boundary of the engine's queue is a stop check, and so is the start of every entry call, such as
    /// <see cref="RunJob"/> in a host's microtask checkpoint.
    /// </summary>
    public void Interrupt() => _agent.RequestStop(Agent.InterruptStop);

    /// <summary>
    /// <see cref="Interrupt"/> for a host that wants to end only what is running now: the jobs in the engine's own queue stay, and so
    /// do the rejections noted so far, as after a limit other than <see cref="LimitKind.Terminated"/>. The next
    /// <see cref="RunJobs"/> or event loop runs them. The exception, its <see cref="LimitKind"/> and its message are those of
    /// <see cref="Interrupt"/>, and the request is consumed, pending and withdrawn (<see cref="ClearInterrupt"/>) in the same way.
    /// Any thread.
    /// </summary>
    /// <remarks>
    /// <para>What is ended is the job that is running, or the script of the entry call when no job is; its promise, or the async
    /// function it was running, stays unsettled. A request noticed between two jobs ends the entry call without starting or losing
    /// the second one, and a request made while the engine is idle ends the next entry call before it runs anything.</para>
    /// <para>It does not reliably stop jobs that queue each other without end: a job that had queued the next one before it was ended, or a request noticed between jobs, leaves the chain to go on at the next drain. A watchdog uses
    /// <see cref="Interrupt"/> for that, and when both are pending at once the jobs are dropped.</para>
    /// </remarks>
    public void InterruptKeepingJobs() => _agent.RequestStop(Agent.InterruptKeepingJobsStop);

    /// <summary>
    /// Withdraws an interrupt that has not fired yet, from any thread. A termination (<see cref="Terminate"/>) cannot be withdrawn.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when a request was pending and is withdrawn. <see langword="false"/> also when the engine is running and a
    /// <see cref="StopToken"/> has already fired for the interrupt: it can no longer be withdrawn.
    /// </returns>
    public bool ClearInterrupt() => _agent.ClearInterrupt(Volatile.Read(ref _active) > 0);

    /// <summary>
    /// A token for work a host does that may take long: a host function that compiles or computes, also on threads of its own. It is
    /// cancelled by <see cref="Terminate"/>, <see cref="Interrupt"/> and <see cref="InterruptKeepingJobs"/>, when the wall-clock limit of the current run or budget runs
    /// out on the host clock, and when the token of the running evaluation or event loop is cancelled. Read it inside the host
    /// function, on every call, and dispose what you register on it: without a budget one token lives as long as the engine, until it
    /// fires, and a budget has one of its own. Any thread may read it, and reading it is not
    /// recorded.
    /// </summary>
    /// <remarks>
    /// <para>Once it is cancelled the host function may return anything or throw anything (<see cref="OperationCanceledException"/>
    /// is the natural choice): the engine drops that and ends the run with the limit or cancellation that fired the token, before
    /// script runs again. A task-returning method that read the token, also after an <c>await</c> or on a thread it started, is treated the same way: script never
    /// sees what such a task produced after the token was cancelled.</para>
    /// <para>For the wall-clock limit <see cref="IJsHost.MonotonicMs"/> is also read on a timer's thread once a token has been asked
    /// for, so a host of its own must allow that.</para>
    /// </remarks>
    public CancellationToken StopToken => _agent.StopToken();

    /// <summary>Whether an <see cref="Interrupt"/> or <see cref="InterruptKeepingJobs"/> was requested and has neither fired nor been withdrawn.</summary>
    public bool IsInterruptPending => _agent.InterruptPending;


    internal Agent AgentInternal => _agent;

    /// <summary>Whether <see cref="Terminate"/> was called.</summary>
    public bool IsTerminated => _agent.IsTerminated;

    /// <summary>
    /// Queues work for the engine's own thread, from any thread: a timer that fires, a message that arrives, a worker that finishes. The action
    /// runs on the engine's thread inside the event loop (<see cref="RunUntilIdle"/>, <see cref="Await"/> and their async versions), outside any
    /// script, so it can call script functions with <see cref="Call"/>. Actions run in the order they were queued. The loop does not wait for an
    /// action that has not been queued yet; hold a <see cref="HostOperation"/> for as long as one is expected.
    /// </summary>
    /// <param name="action">The work.</param>
    /// <exception cref="ArgumentNullException"><paramref name="action"/> is <see langword="null"/>.</exception>
    public void Dispatch(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        Action hostWork = action;
        action = () =>
        {
            try
            {
                hostWork();
            }
            catch (Exception e) when (Faults.NoteHost(e, nameof(Dispatch)))
            {
                throw; // the filter declines: never reached
            }
        };
        if (_agent.JobContextHook is null)
        {
            Post(action);
        }
        else if (_active > 0 && Volatile.Read(ref _ownerThread) == Environment.CurrentManagedThreadId)
        {
            // Queued from inside the engine: work set up to run later, like any job.
            PostUnder(_agent.CaptureJobContext(), action);
        }
        else if (HostFlow.TryFind(_agent, out object? flowed))
        {
            PostUnder(flowed, action);
        }
        else
        {
            Post(action);
        }
    }

    /// <summary>
    /// Tells the event loop that the host expects to <see cref="Dispatch"/> more work later (a pending timer, a request in flight), so
    /// <see cref="RunUntilIdle"/> keeps waiting instead of returning. Call it on the engine's thread, typically inside a host function, and call
    /// <see cref="HostOperation.Complete"/> from any thread when the work has been dispatched or abandoned.
    /// </summary>
    /// <returns>The token to complete.</returns>
    /// <exception cref="InvalidOperationException">Called from a thread the engine does not belong to.</exception>
    public HostOperation StartHostOperation()
    {
        CheckThread();
        BeginHostOperation();
        return new HostOperation(this);
    }
}

/// <summary>A pending piece of host work the engine's event loop waits for; see <see cref="ScriptEngine.StartHostOperation"/>.</summary>
public sealed class HostOperation
{
    private readonly ScriptEngine _engine;
    private int _done;

    internal HostOperation(ScriptEngine engine) => _engine = engine;

    /// <summary>Ends the wait. Safe from any thread and safe to call twice; the event loop sees it after every action dispatched before it.</summary>
    public void Complete()
    {
        if (Interlocked.Exchange(ref _done, 1) == 0)
        {
            _engine.Post(_engine.EndHostOperation);
        }
    }
}
