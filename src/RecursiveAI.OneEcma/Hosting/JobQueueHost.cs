using RecursiveAI.OneEcma.Runtime;
using RecursiveAI.OneEcma.Diagnostics;

namespace RecursiveAI.OneEcma;

/// <summary>What a <see cref="HostJob"/> is for.</summary>
public enum HostJobKind
{
    /// <summary>A promise reaction, a thenable resolution or another job ECMA-262 queues with HostEnqueuePromiseJob (a microtask).</summary>
    Promise,

    /// <summary>The clean-up of a <c>FinalizationRegistry</c> whose targets were collected (HostEnqueueFinalizationRegistryCleanupJob); a host may run it later than microtasks.</summary>
    FinalizationCleanup,

    /// <summary>A module load the host finished (<see cref="ModuleLoadRequest"/>): running it hands the module to the engine, which parses, links and evaluates it. A macrotask in an event loop. Its <see cref="HostJob.Id"/> is the load request's number, not a job number.</summary>
    ModuleLoad,
}

/// <summary>
/// A job the engine handed to a host that owns the job queue (<see cref="IJsJobQueueHost"/>). The host decides when it runs; call
/// <see cref="Run"/> on the engine's thread, outside any script. Running a job is an entry call of the record log, so a replay
/// runs the same jobs in the same order.
/// </summary>
public sealed class HostJob
{
    private readonly ScriptEngine _engine;
    private readonly object _work;

    internal HostJob(ScriptEngine engine, int id, JsRealm? realm, HostJobKind kind, object work)
    {
        _engine = engine;
        Id = id;
        Realm = realm;
        Kind = kind;
        _work = work;
    }

    /// <summary>
    /// True once the realm of <see cref="FunctionRealm"/> has been released (<see cref="ScriptEngine.ReleaseRealm(JsRealm)"/>):
    /// <see cref="Run"/> then does nothing, so the host may drop the job without running it. Stays false for a promise job of a realm
    /// released with <see cref="ReleasedRealmJobs.RunPromiseJobs"/>: the host decides whether to run that one.
    /// </summary>
    public bool IsDiscarded => JobRealm?.DropsJob(Kind == HostJobKind.FinalizationCleanup) == true;

    /// <summary>
    /// The realm of the function the job calls (ECMA-262 GetFunctionRealm, HTML's job realm), which need not be <see cref="Realm"/>:
    /// the job that follows a frame's promise from the page calls the frame's <c>then</c>. Null when the job calls no function (a
    /// reaction without a handler, a revoked proxy) and for a module load. A realm that is <see cref="JsRealm.IsReleased"/> here, on a
    /// job that is not <see cref="IsDiscarded"/>, was released with <see cref="ReleasedRealmJobs.RunPromiseJobs"/>: not calling
    /// <see cref="Run"/> refuses the job, and what waits for it stays pending.
    /// </summary>
    public JsRealm? FunctionRealm => JobRealm is { } realm ? ScriptEngine.JsRealmOf(realm) : null;

    /// <summary>
    /// The function of script the job calls: the <c>then</c> of a job that follows a thenable or another promise (ECMA-262 27.2.2.2
    /// NewPromiseResolveThenableJob), and the handler of a promise reaction for the way the promise settled. It is the function
    /// <see cref="IJsJobQueueHost.MakeJobCallback"/> was given for this job, and may be a built-in such as a resolving function, a bound
    /// function or a proxy, revoked or not. Null for an <c>await</c> resumption, a reaction without a handler, a reaction of the
    /// engine or the host (<see cref="JsPromise.OnSettled"/>), a <c>FinalizationRegistry</c> clean-up, a module load and
    /// <c>Atomics.waitAsync</c>. Reading it runs no script and records nothing.
    /// </summary>
    /// <remarks>
    /// Run the job with <see cref="Run"/> rather than calling this function: that keeps the job's <c>this</c> value and arguments,
    /// <see cref="IJsJobQueueHost.CallJobCallback"/> and the job context. The function alone does not say which kind of job it is: a page
    /// can register any function, a <c>then</c> included, as a handler.
    /// </remarks>
    public JsObject? Callback => _work switch
    {
        ThenableJob thenable => thenable.Then,

        // Only what MakeJobCallback saw: a handler the engine made for itself has nothing captured.
        Reaction reaction => (reaction.Fulfilled ? reaction.Captured?.Fulfilled : reaction.Captured?.Rejected)?.Callback,
        _ => null,
    };

    /// <summary>The realm of the function the job calls, when it calls one (HTML's job realm).</summary>
    internal Realm? JobRealm { get; init; }

    /// <summary>The job's number: jobs are numbered in the order the engine queues them, from 0.</summary>
    public int Id { get; }

    /// <summary>The realm the job runs in (ECMA-262 HostEnqueuePromiseJob's <i>realm</i>): the realm that was running when the job was queued.</summary>
    public JsRealm? Realm { get; }

    /// <summary>What the job is for.</summary>
    public HostJobKind Kind { get; }

    /// <summary>The allocation count the job's queue slot was charged to.</summary>
    internal int AllocationBudget { get; init; }

    /// <summary>True once the job has run; a job runs once.</summary>
    public bool HasRun { get; internal set; }

    /// <summary>Runs the job, as an entry call of the engine (see <see cref="ScriptEngine.RunJob"/>).</summary>
    /// <param name="cancellationToken">Cancels the run.</param>
    /// <exception cref="JsException">The job threw (a clean-up callback that threw).</exception>
    /// <exception cref="InvalidOperationException">The job already ran, or the engine is running script.</exception>
    public void Run(CancellationToken cancellationToken = default) => _engine.RunJob(this, cancellationToken);

    internal void Execute() => Agent.RunQueued(_work);

    internal bool BelongsTo(ScriptEngine engine) => ReferenceEquals(_engine, engine);
}

/// <summary>
/// A script function a promise reaction will call, with whatever the host stored when the engine made it (ECMA-262 JobCallback Record,
/// HostMakeJobCallback). A host that tracks the incumbent realm keeps it in <see cref="HostDefined"/> and restores it around
/// <see cref="Invoke"/> in <see cref="IJsJobQueueHost.CallJobCallback"/>.
/// </summary>
public sealed class HostJobCallback
{
    internal HostJobCallback(JsObject callback, object? hostDefined)
    {
        Callback = callback;
        HostDefined = hostDefined;
    }

    /// <summary>The function.</summary>
    public JsObject Callback { get; }

    /// <summary>What <see cref="IJsJobQueueHost.MakeJobCallback"/> returned.</summary>
    public object? HostDefined { get; }

    /// <summary>Calls the function (ECMA-262 Call).</summary>
    /// <param name="thisValue">The <c>this</c> value.</param>
    /// <param name="args">The arguments.</param>
    /// <exception cref="JsException">The function threw.</exception>
    public JsValue Invoke(JsValue thisValue, ReadOnlySpan<JsValue> args) => Faults.Call(JsValue.FromObject(Callback), thisValue, args);
}

/// <summary>
/// Implemented by an <see cref="IJsHost"/> that owns the event loop. The engine then hands every promise job to the host instead of
/// draining its own queue, so promise jobs, <c>queueMicrotask</c> callbacks and the host's own microtasks can share one FIFO
/// (HTML "perform a microtask checkpoint"). A host that does not implement this interface keeps the engine's own queue, which runs
/// every job at the end of each entry call.
/// </summary>
/// <remarks>
/// Every method here is called on the engine's thread while script runs; none of them may call back into the engine except
/// <see cref="HostJobCallback.Invoke"/>. Jobs run through <see cref="HostJob.Run"/> and are recorded in the order the host runs them.
/// After a microtask checkpoint the host calls <see cref="ScriptEngine.ClearKeptObjects"/> (ECMA-262 9.10.3).
/// </remarks>
public interface IJsJobQueueHost
{
    /// <summary>HostEnqueuePromiseJob (ECMA-262 9.5): the engine has a job for the host to run later, in FIFO order with its own microtasks.</summary>
    /// <param name="job">The job.</param>
    void EnqueuePromiseJob(HostJob job);

    /// <summary>HostEnqueueFinalizationRegistryCleanupJob (ECMA-262 9.13): a registry has dead targets whose clean-up callbacks are due.</summary>
    /// <param name="job">The job.</param>
    void EnqueueFinalizationRegistryCleanupJob(HostJob job);

    /// <summary>
    /// A module load the host finished is ready to be delivered to the engine (the host answered <see cref="IJsHost.HostLoadImportedModule"/> later, or from another
    /// thread). The engine hands it over when the host pumps (<see cref="ScriptEngine.RunHostCompletions"/>); the host runs it as a task of its own with
    /// <see cref="HostJob.Run"/>. The default queues it with the promise jobs.
    /// </summary>
    /// <param name="job">The job, of kind <see cref="HostJobKind.ModuleLoad"/>.</param>
    void EnqueueModuleLoadJob(HostJob job) => EnqueuePromiseJob(job);

    /// <summary>HostMakeJobCallback (ECMA-262 9.5): called when a promise reaction (or a thenable resolution) captures a function. Returns what to keep with it, such as the incumbent realm. The default keeps nothing.</summary>
    /// <param name="callback">The function.</param>
    /// <param name="realm">The realm the engine was running in.</param>
    object? MakeJobCallback(JsObject callback, JsRealm realm) => null;

    /// <summary>HostCallJobCallback (ECMA-262 9.5): runs a captured function inside a job. The default calls it. An override calls <see cref="HostJobCallback.Invoke"/> exactly once.</summary>
    /// <param name="callback">What <see cref="MakeJobCallback"/> was made for.</param>
    /// <param name="thisValue">The <c>this</c> value.</param>
    /// <param name="args">The arguments.</param>
    JsValue CallJobCallback(HostJobCallback callback, JsValue thisValue, ReadOnlySpan<JsValue> args) => callback.Invoke(thisValue, args);

    /// <summary>
    /// True when the host decides what an unhandled rejection means (HostPromiseRejectionTracker through
    /// <see cref="IJsHost.PromiseRejectionTracker"/>, for <c>unhandledrejection</c> and <c>rejectionhandled</c>): the engine then never
    /// throws one at the end of an entry call, as <see cref="ScriptEngineOptions.ThrowOnUnhandledRejection"/> would. The default is false.
    /// </summary>
    bool TracksRejections => false;
}

/// <summary>Stands between the engine and the job-queue host: numbers jobs, and in a replay (which has no host) keeps them for the log to run.</summary>
internal sealed class LoggedJobs(ScriptEngine engine, Recorder rec, IJsJobQueueHost? inner)
{
    private int _nextId;

    internal bool Tracks => rec.Replaying ? rec.TracksRejections : inner!.TracksRejections;

    internal void Enqueue(Realm realm, HostJobKind kind, object work, Realm? jobRealm)
    {
        var job = new HostJob(engine, _nextId++, ScriptEngine.JsRealmOf(realm), kind, work) { AllocationBudget = engine.AgentInternal.AllocationBudget, JobRealm = jobRealm };
        if (rec.Replaying)
        {
            rec.PendingJobs[job.Id] = job;
        }
        else
        {
            try
            {
                if (kind == HostJobKind.Promise)
                {
                    inner!.EnqueuePromiseJob(job);
                }
                else
                {
                    inner!.EnqueueFinalizationRegistryCleanupJob(job);
                }
            }
            catch (Exception e) when (Faults.NoteHost(e, nameof(IJsJobQueueHost)))
            {
                throw; // the filter declines: never reached
            }
        }
    }

    internal void EnqueueModuleLoad(Realm realm, long requestId, Action action)
    {
        // Loads are numbered by their request, which a replay's log carries as LoadDone; they take no number from the promise jobs.
        var job = new HostJob(engine, checked((int)requestId), ScriptEngine.JsRealmOf(realm), HostJobKind.ModuleLoad, action);
        if (!rec.Replaying)
        {
            try
            {
                inner!.EnqueueModuleLoadJob(job);
            }
            catch (Exception e) when (Faults.NoteHost(e, "IJsJobQueueHost"))
            {
                throw; // the filter declines: never reached
            }
        }
    }

    internal HostJobCallback Make(JsObject callback, Realm realm)
    {
        // The function reaches the host here, so it is numbered whether or not a host is present.
        rec.Register(JsValue.FromObject(callback));
        object? data;
        try
        {
            data = rec.Replaying ? null : inner!.MakeJobCallback(callback, ScriptEngine.JsRealmOf(realm)!);
        }
        catch (Exception e) when (Faults.NoteHost(e, nameof(IJsJobQueueHost.MakeJobCallback)))
        {
            throw; // the filter declines: never reached
        }

        return new HostJobCallback(callback, data);
    }

    internal JsValue Call(HostJobCallback callback, JsValue thisValue, ReadOnlySpan<JsValue> args)
    {
        try
        {
            return rec.Replaying ? callback.Invoke(thisValue, args) : inner!.CallJobCallback(callback, thisValue, args);
        }
        catch (Exception e) when (!rec.Replaying && Faults.NoteHost(e, nameof(IJsJobQueueHost.CallJobCallback)))
        {
            throw; // the filter declines: never reached
        }
    }
}

public sealed partial class ScriptEngine
{
    internal static JsRealm? JsRealmOf(Realm realm) => realm.HostRealm;

    /// <summary>
    /// Runs a job a host that owns the job queue (<see cref="IJsJobQueueHost"/>) was handed. It is an entry call like
    /// <see cref="Evaluate(string, string, CancellationToken)"/>: logged, run with limits, and explained when it throws.
    /// </summary>
    /// <param name="job">A job this engine queued, not yet run.</param>
    /// <param name="cancellationToken">Cancels the run.</param>
    /// <exception cref="ArgumentNullException"><paramref name="job"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The job belongs to another engine, already ran, or script is running.</exception>
    /// <exception cref="JsException">The job threw.</exception>
    /// <exception cref="JsLimitException">A resource limit ended the run.</exception>
    public void RunJob(HostJob job, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (!job.BelongsTo(this))
        {
            throw Faults.Usage(new InvalidOperationException("The job was queued by another engine."));
        }

        if (job.HasRun)
        {
            throw Faults.Usage(new InvalidOperationException("The job already ran."));
        }

        if (_active > 0)
        {
            throw Faults.Usage(new InvalidOperationException("A job can only run from the host's event loop, not while script is running."));
        }

        job.HasRun = true;
        if (job.IsDiscarded)
        {
            // Nothing runs and nothing is logged, so a replay, which never asks for the job, stays in step.
            _recorder.PendingJobs.Remove(job.Id);
            return;
        }

        if (job.Kind == HostJobKind.ModuleLoad)
        {
            DeliverModuleLoad(job, cancellationToken);
            return;
        }

        _recorder.PendingJobs.Remove(job.Id);
        // No closures: a host's microtask checkpoint comes through here once for every promise job.
        Entry(LogTag.HostJob, null, null, (Engine: this, Job: job, Token: cancellationToken), static run => run.Engine.Guard(run, static r =>
        {
            r.Engine._agent.Release(Agent.JobBytes, r.Job.AllocationBudget);
            r.Engine._agent.Tick();
            r.Job.Execute();
            r.Engine.DrainJobs();
            return default(JsValue);
        }, run.Token), job.Id);
    }

    // A method of its own, so that running any other job allocates no closure.
    private void DeliverModuleLoad(HostJob job, CancellationToken cancellationToken)
    {
        // The delivery writes its own LoadDone entry, as when the engine's own pump delivers it.
        Guard(() =>
        {
            bool before = _inHostContinuation;
            _inHostContinuation = true;
            try
            {
                job.Execute();
            }
            finally
            {
                _inHostContinuation = before;
            }

            return 0;
        }, cancellationToken);
    }

    /// <summary>
    /// ClearKeptObjects (ECMA-262 9.10.3): the host calls this when a microtask checkpoint ends, so objects a <c>WeakRef</c> was
    /// created for or dereferenced during it can be collected. An engine that owns its job queue calls it by itself after every job.
    /// </summary>
    /// <exception cref="InvalidOperationException">Script is running.</exception>
    public void ClearKeptObjects()
    {
        if (_active > 0)
        {
            throw Faults.Usage(new InvalidOperationException("ClearKeptObjects can only be called from the host's event loop, not while script is running."));
        }

        Entry(LogTag.ClearKept, null, null, () =>
        {
            _agent.Weak.ClearKept();
            return default(JsValue);
        });
    }

    /// <summary>Waits for the task of a host function that runs again in a replay, running its continuations on the engine's thread.</summary>
    internal void AwaitLiveTask(Task task)
    {
        _recorder.Detached = true;
        try
        {
            while (!task.IsCompleted)
            {
                while (_inbox is not null && _inbox.TryDequeue(out Action? a))
                {
                    a();
                }

                if (!task.IsCompleted)
                {
                    task.Wait(5);
                }
            }

            while (_inbox is not null && _inbox.TryDequeue(out Action? a))
            {
                a();
            }
        }
        catch (AggregateException)
        {
            // The task failed; the settlement reads its exception.
        }
        finally
        {
            _recorder.Detached = false;
        }
    }
}
