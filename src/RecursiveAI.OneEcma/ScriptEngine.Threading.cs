namespace RecursiveAI.OneEcma;

public sealed partial class ScriptEngine
{
    /// <summary>
    /// Binds an idle engine to the calling thread. An engine belongs to the thread that created it; any other thread that
    /// calls it gets an <see cref="InvalidOperationException"/> instead of corrupting its state. A host that moves an engine
    /// between threads (a worker started on the pool, a window whose UI thread changes) calls this on the new thread first.
    /// </summary>
    /// <exception cref="InvalidOperationException">The engine is running a script or a host callback.</exception>
    public void Rebind()
    {
        if (Volatile.Read(ref _active) > 0)
        {
            throw new InvalidOperationException("The engine is running; it can be rebound to another thread only while idle.");
        }

        Volatile.Write(ref _ownerThread, Environment.CurrentManagedThreadId);
    }

    /// <summary>An <c>await</c> in one of the async pumping methods may resume on any thread; the engine follows the awaiting flow while it is idle.</summary>
    private void AdoptThread()
    {
        if (Volatile.Read(ref _active) == 0)
        {
            Volatile.Write(ref _ownerThread, Environment.CurrentManagedThreadId);
        }
    }

    /// <summary>
    /// Ends the engine's run from any thread, for <c>worker.terminate()</c> or closing a window. The running script stops at its next
    /// fuel check (calls, loop back-edges and long built-ins), and a blocked <c>Atomics.wait</c> wakes at once. The entry call then throws a
    /// <see cref="JsLimitException"/> with <see cref="LimitKind.Terminated"/> and a report; script cannot catch it. The engine stays terminated:
    /// every later entry call throws the same limit, and the engine can simply be dropped: its places in shared-memory wait lists are released here, so another engine's <c>Atomics.notify</c> never counts it. Safe to call more than once and while the engine is idle.
    /// </summary>
    public void Terminate()
    {
        _agent.RequestStop(true);

        // A terminated engine must not count in another engine's Atomics.notify, nor keep a waitAsync waiter alive.
        AtomicsBuiltin.Leave(_agent);
    }

    /// <summary>
    /// Stops the script that is running now, from any thread, like <see cref="Terminate"/> but not permanently: the next entry call
    /// that reaches a fuel check after the request throws <see cref="LimitKind.Terminated"/> and the request is consumed, so the engine is usable afterwards.
    /// A request made while the engine is idle ends the next run.
    /// </summary>
    public void Interrupt() => _agent.RequestStop(false);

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
        Post(action);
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
            _engine.Dispatch(_engine.EndHostOperation);
        }
    }
}
