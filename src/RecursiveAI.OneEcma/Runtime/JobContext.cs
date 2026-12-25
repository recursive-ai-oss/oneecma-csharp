using RecursiveAI.OneEcma.Runtime;
namespace RecursiveAI.OneEcma;

// The host's context for the running work (ScriptEngineOptions.CaptureJobContext). The engine asks for a value whenever it sets up work
// that runs later and makes it current again while that work runs. With no hook every member here costs one null check.
internal sealed partial class Agent
{
    /// <summary>The host's hook, or null. Never set on a replay engine: a replay has no host.</summary>
    internal Func<object?>? JobContextHook;

    /// <summary>The context of the running work.</summary>
    internal object? JobContext;

    /// <summary>The context the host had set when the outermost entry call began; a continuation the host posted starts from it.</summary>
    internal object? EntryJobContext;

    /// <summary>True while the hook runs; script and engine calls are then refused.</summary>
    internal bool CapturingJobContext;

    // Set while the engine runs a continuation the host posted, with the script frames that were below it: code at that depth belongs to
    // the host, not to any script.
    private bool _inHostTask;
    private Frame? _taskFrame;
    private NativeFunction? _taskNative;

    /// <summary>True when .NET code running now was posted by the host and no script has called it.</summary>
    internal bool InHostTask => _inHostTask && ReferenceEquals(Frame, _taskFrame) && ReferenceEquals(CurrentNative, _taskNative);

    /// <summary>
    /// Asks the host for the context of work being set up now. Callers ask before they record the work anywhere, so when the hook fails the
    /// work does not exist: it can never run with a missing context.
    /// </summary>
    internal object? CaptureJobContext()
    {
        if (JobContextHook is not { } hook)
        {
            return null;
        }

        if (CapturingJobContext)
        {
            throw Faults.Usage(new InvalidOperationException("The job context hook must not run script or call into the engine."));
        }

        Agent? old = Enter(this);
        CapturingJobContext = true;

        // What the hook reads is not the script's work: nothing is charged, so a replay, which has no hook, stops at the same places.
        _describingLimit++;
        try
        {
            return hook();
        }
        catch (Exception e)
        {
            Recorder?.Log.MarkNotReplayable("the host's job context hook failed");
            var failure = new JsLimitException(LimitKind.JobContext, "The host's job context hook threw " + e.GetType().Name + ": " + e.Message, CaptureFrames(20), e);
            failure.JobContext = JobContext;
            failure.Report = Diagnostics.ErrorReport.ForLimit(failure);
            throw failure;
        }
        finally
        {
            _describingLimit--;
            CapturingJobContext = false;
            Leave(old);
        }
    }

    /// <summary>Makes <paramref name="context"/> current until the scope is disposed.</summary>
    internal JobContextScope EnterJobContext(object? context)
        => JobContextHook is null ? default : new JobContextScope(this, context, _inHostTask, _taskFrame, _taskNative, hostTask: false);

    /// <summary>The scope of an outermost entry call: what the host set, or what flowed to the calling .NET code from the script call that started it.</summary>
    internal JobContextScope EnterEntryContext()
    {
        if (JobContextHook is null)
        {
            return default;
        }

        EntryJobContext = JobContext;
        return EnterJobContext(HostFlow.TryFind(this, out object? flowed) ? flowed : JobContext);
    }

    /// <summary>The scope of a continuation the host posted: a task of its own, whatever script happens to be below it.</summary>
    internal JobContextScope EnterHostTask()
    {
        if (JobContextHook is null)
        {
            return default;
        }

        var scope = new JobContextScope(this, EntryJobContext, _inHostTask, _taskFrame, _taskNative, hostTask: true);
        _inHostTask = true;
        _taskFrame = Frame;
        _taskNative = CurrentNative;
        return scope;
    }

    /// <summary>Wraps a job so that it runs under <paramref name="context"/>.</summary>
    internal Action UnderJobContext(object? context, Action job) => () =>
    {
        using JobContextScope scope = EnterJobContext(context);
        job();
    };

    internal readonly struct JobContextScope : IDisposable
    {
        private readonly Agent? _agent;
        private readonly object? _context;
        private readonly HostFlow? _flow;
        private readonly bool _inHostTask;
        private readonly Frame? _taskFrame;
        private readonly NativeFunction? _taskNative;

        internal JobContextScope(Agent agent, object? context, bool inHostTask, Frame? taskFrame, NativeFunction? taskNative, bool hostTask)
        {
            _agent = agent;
            _context = agent.JobContext;
            _flow = HostFlow.Current;
            _inHostTask = inHostTask;
            _taskFrame = taskFrame;
            _taskNative = taskNative;
            agent.JobContext = context;
            if (!hostTask)
            {
                agent._inHostTask = false;
            }

            // What flowed in with the .NET code is now either current or replaced; nested entries must see the current value.
            HostFlow.Forget(agent);
        }

        public void Dispose()
        {
            if (_agent is null)
            {
                return;
            }

            _agent.JobContext = _context;
            _agent._inHostTask = _inHostTask;
            _agent._taskFrame = _taskFrame;
            _agent._taskNative = _taskNative;
            HostFlow.Current = _flow;
        }
    }
}

/// <summary>
/// A job context carried by .NET's own execution context, so that the continuations of an asynchronous host method, and work the host
/// queued with <see cref="ScriptEngine.CaptureAsyncContext"/>, run under the context of the script that started them.
/// </summary>
internal sealed class HostFlow(Agent owner, object? context, HostFlow? outer)
{
    private static readonly AsyncLocal<HostFlow?> s_current = new();

    private readonly Agent _owner = owner;
    private readonly object? _context = context;
    private readonly HostFlow? _outer = outer;

    internal static HostFlow? Current
    {
        get => s_current.Value;
        set
        {
            if (!ReferenceEquals(s_current.Value, value))
            {
                s_current.Value = value;
            }
        }
    }

    internal static bool TryFind(Agent agent, out object? context)
    {
        for (HostFlow? f = s_current.Value; f is not null; f = f._outer)
        {
            if (ReferenceEquals(f._owner, agent))
            {
                context = f._context;
                return true;
            }
        }

        context = null;
        return false;
    }

    /// <summary>Puts this entry in front of what flows now.</summary>
    internal void Push()
    {
        Forget(_owner);
        Current = new HostFlow(_owner, _context, Current);
    }

    /// <summary>Removes the entry of one engine from what flows now; entries of other engines stay.</summary>
    internal static void Forget(Agent agent)
    {
        if (TryFind(agent, out _))
        {
            Current = Without(Current, agent);
        }
    }

    // As deep as the number of engines that call into one another.
    private static HostFlow? Without(HostFlow? f, Agent agent)
        => f is null ? null
            : ReferenceEquals(f._owner, agent) ? Without(f._outer, agent)
            : new HostFlow(f._owner, f._context, Without(f._outer, agent));
}
