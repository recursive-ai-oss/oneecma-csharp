using RecursiveAI.OneEcma.Runtime;
using RecursiveAI.OneEcma.Diagnostics;

namespace RecursiveAI.OneEcma;

public sealed partial class ScriptEngine
{
    private bool _asyncBudget;

    /// <summary>
    /// Runs <paramref name="body"/> with a budget of its own: whatever script it runs (evaluations, calls into functions, job drains) has
    /// the full <see cref="EngineLimits.Fuel"/> and <see cref="EngineLimits.WallClockMs"/>, both read when the budget opens. When
    /// <paramref name="body"/> returns or throws, the budget that applied before is back exactly as it was, so what the body used is not
    /// taken from it. A long-lived engine wraps each event, request or command in one call.
    /// </summary>
    /// <remarks>
    /// <para>Everything <paramref name="body"/> runs shares the one budget, including all the jobs a drain runs. Work outside any such call uses
    /// the engine's lifetime budget, as if this method did not exist.</para>
    /// <para>Calls nest. A host function that calls back into script normally spends the budget of the work around it; one that calls this
    /// method gets a separate one, and the outer budget resumes when it returns. The inner work still cannot run past the outer
    /// wall-clock deadline, but its steps are not counted against the outer budget: a script that can make such a host function run in a
    /// loop multiplies its step budget by the number of calls, so open inner budgets only where that is intended. Script itself has no
    /// way to open one.</para>
    /// <para>A limit hit inside the budget throws <see cref="JsLimitException"/> as usual, and the engine stays usable for the next budget.
    /// State that the interrupted script had changed stays changed.</para>
    /// <para>With <paramref name="freshAllocation"/>, the allocation count also starts at zero, against
    /// <see cref="EngineLimits.MaxAllocatedBytes"/>, and the earlier count is restored afterwards. The limit then bounds what this piece of
    /// work requests, <b>not what the engine holds in total</b>: a script that keeps data across budgets can grow the engine's memory
    /// past the limit without ever hitting it. Watch the process's memory if the script is not trusted. Without it, allocations keep
    /// adding to the count that applied before.</para>
    /// <para>Budgets are recorded, so a replay opens them at the same points and stops at the same places. A host function that opens one
    /// runs again in a replay, like a host function whose result is not data, so define it in <see cref="ScriptEngineOptions.Configure"/>.</para>
    /// </remarks>
    /// <typeparam name="T">What the body returns; not a task (use <see cref="RunWithBudgetAsync{T}"/>).</typeparam>
    /// <param name="body">Host code that enters script.</param>
    /// <param name="freshAllocation">Also start a new allocation count. Default false.</param>
    /// <returns>What <paramref name="body"/> returned.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="body"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">Another thread is inside the engine, or <paramref name="body"/> returned a task.</exception>
    public T RunWithBudget<T>(Func<T> body, bool freshAllocation = false)
    {
        ArgumentNullException.ThrowIfNull(body);
        T result;
        int depth = OpenBudgetForHost(freshAllocation);
        try
        {
            result = body();
        }
        finally
        {
            CloseBudgetForHost(depth);
        }

        return result is Task
            ? throw Faults.Usage(new InvalidOperationException("The body returned a task, so the budget closed before the work finished; use RunWithBudgetAsync."))
            : result;
    }

    /// <summary>Runs <paramref name="body"/> with a budget of its own; see <see cref="RunWithBudget{T}"/>.</summary>
    /// <param name="body">Host code that enters script.</param>
    /// <param name="freshAllocation">Also start a new allocation count. Default false.</param>
    /// <exception cref="ArgumentNullException"><paramref name="body"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">Another thread is inside the engine.</exception>
    public void RunWithBudget(Action body, bool freshAllocation = false)
    {
        ArgumentNullException.ThrowIfNull(body);
        int depth = OpenBudgetForHost(freshAllocation);
        try
        {
            body();
        }
        finally
        {
            CloseBudgetForHost(depth);
        }
    }

    /// <summary>
    /// The same as <see cref="RunWithBudget{T}"/> for work that awaits, such as <see cref="EvaluateAsync"/> or
    /// <see cref="RunUntilIdleAsync"/>: the budget stays open until the task ends, the time spent waiting counts against its wall clock,
    /// and anything else run on the engine meanwhile is charged to it.
    /// </summary>
    /// <typeparam name="T">The task's result.</typeparam>
    /// <param name="body">Host code that enters script.</param>
    /// <param name="freshAllocation">Also start a new allocation count. Default false.</param>
    /// <returns>The task's result.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="body"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">Script is running, or another async budget of this engine is still open.</exception>
    public async Task<T> RunWithBudgetAsync<T>(Func<Task<T>> body, bool freshAllocation = false)
    {
        ArgumentNullException.ThrowIfNull(body);
        CheckThread();

        // One at a time and outermost, so that budgets always close in the reverse of the order they opened.
        if (_active > 0 || _asyncBudget)
        {
            throw Faults.Usage(new InvalidOperationException("An async budget cannot be opened while script is running or while another async budget of this engine is open."));
        }

        _asyncBudget = true;
        int depth = 0;
        try
        {
            depth = OpenBudgetForHost(freshAllocation);
            return await body().ConfigureAwait(false);
        }
        finally
        {
            CloseBudgetForHost(depth);
            _asyncBudget = false;
        }
    }

    /// <summary>The same for a task without a result; see <see cref="RunWithBudgetAsync{T}"/>.</summary>
    /// <param name="body">Host code that enters script.</param>
    /// <param name="freshAllocation">Also start a new allocation count. Default false.</param>
    /// <returns>A task that ends when the work and its budget have ended.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="body"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">Script is running, or another async budget of this engine is still open.</exception>
    public Task RunWithBudgetAsync(Func<Task> body, bool freshAllocation = false)
    {
        ArgumentNullException.ThrowIfNull(body);
        return RunWithBudgetAsync(
            async () =>
            {
                await body().ConfigureAwait(false);
                return true;
            },
            freshAllocation);
    }

    // Returns the depth of the budget, or 0 when this is not host code entering script (a replay tracer, a task conversion).
    private int OpenBudgetForHost(bool freshAllocation)
    {
        CheckThread();
        Recorder rec = _recorder;
        if (rec.Suspended > 0 || _agent.Diagnosing || _agent.Observing > 0 || (rec.Replaying && rec.Detached))
        {
            return 0;
        }

        // Script waits for this work when the host is called from it.
        bool inScript = _active > 0 && _agent.InScript;
        BudgetSpec spec;
        bool logged = false;
        if (rec.Replaying && rec.LiveDepth > 0 && !_configuring)
        {
            // A host function running again: the log says what the budget was.
            rec.Expect(LogTag.Budget);
            spec = rec.ReadBudget();
            rec.HostFnNotRerun = false;
            logged = true;
        }
        else
        {
            EngineLimits limits = _agent.Limits;
            spec = new BudgetSpec(limits.Fuel, limits.WallClockMs, freshAllocation ? Math.Max(0, limits.MaxAllocatedBytes) : -1);

            // Configure runs again in a replay, and a reaction or hook the engine runs cannot be repeated anyway: neither is logged.
            if (!rec.Replaying && !_configuring && rec.Log.IsReplayable && (_active == 0 || rec.InHostFn || _inHostContinuation))
            {
                rec.WriteBudget(spec);
                logged = true;
                if (rec.InHostFn)
                {
                    // Only running the host function again opens the budget again.
                    rec.ForceOpaque = true;
                    rec.HostFnNotRerun = false;
                }
            }
        }

        // After an await a host task opens a budget with no script waiting for it, and it is the task's own all the same.
        bool ofTask = AsyncStackContext.Current is { ForTask: true } task && ReferenceEquals(task.Owner, _agent);
        return _agent.OpenNewBudget(spec, inScript, logged, ofTask);
    }

    private void CloseBudgetForHost(int depth)
    {
        if (depth == 0 || !_agent.CloseBudget(depth))
        {
            return;
        }

        Recorder rec = _recorder;
        if (!rec.Replaying)
        {
            rec.Log.Tag(LogTag.BudgetEnd);
        }
        else if (rec.Reader!.Peek == LogTag.BudgetEnd)
        {
            // Anything else here is a divergence that the next event read reports; an exception may be passing through.
            rec.Reader.Tag();
        }
    }
}
