using RecursiveAI.OneEcma.Runtime;
namespace RecursiveAI.OneEcma;

/// <summary>What <see cref="ScriptEngine.ReleaseRealm(JsRealm, ReleasedRealmJobs)"/> does with the promise jobs that call functions of the realm.</summary>
public enum ReleasedRealmJobs
{
    /// <summary>None runs: queued ones are dropped, and so is every one that becomes due later. The default.</summary>
    Drop,

    /// <summary>They run as before the release, or, for a host that owns the job queue, are handed to it to run or not.</summary>
    RunPromiseJobs,
}

public sealed partial class ScriptEngine
{
    // Released realms the running call still names; their slot in the list of realms is empty.
    private List<JsRealm>? _keptReleased;
    private bool _forgetCachedReferences;

    // Host operations now running: each may look up the realm it named more than once.
    private int _hostOps;

    /// <summary>
    /// Releases a realm made by <see cref="CreateRealm()"/> (or one script made): the engine drops every reference it holds to the
    /// realm, so its global object, built-ins, modules and compiled code can be collected once the host and other realms let go of
    /// them. Releasing a removed or navigated frame's realm is what it is for.
    /// <para>
    /// Objects of the released realm that are still referenced keep working: properties can be read and written, its functions can be
    /// called (also from <see cref="JsRealm.Call"/>, and its own <c>eval</c> and <c>Function</c> work), and what they throw is reported as
    /// before. As HTML says of a document that is not fully active, no job of the realm runs any more (HTML runs no script for a document that is not fully
    /// active): queued jobs are dropped; a promise reaction, <c>await</c> continuation, <c>FinalizationRegistry</c> callback or module
    /// load of that realm that becomes due later is dropped too, so a promise waiting on it stays pending. A <see cref="HostJob"/> the
    /// host already holds for it reports <see cref="HostJob.IsDiscarded"/> and does nothing when run. A host that wants the promise jobs
    /// to go on calls <see cref="ReleaseRealm(JsRealm, ReleasedRealmJobs)"/>.
    /// </para>
    /// <para>
    /// The <see cref="JsRealm"/> keeps working for what platform objects of the realm need (creating values and errors, calls); its
    /// <c>Evaluate</c> methods, which take new source from the host, throw. A script of the realm that is on the stack, including one
    /// whose host function made this call, runs to its end. The realm's number is not used again. Nothing is given back to the
    /// allocation limit, which counts what was requested. Releasing a released realm does nothing.
    /// </para>
    /// <para>
    /// Code that survives may still use the released realm's objects. What it caches about them from then on can keep the realm in
    /// memory until the engine next releases a realm.
    /// </para>
    /// <para>
    /// The realm forgets which wrappers stand for which .NET objects, so that an object that lives on does not keep the realm with it.
    /// Wrappers that script or the host holds stay as they are, members and added properties included, but
    /// <see cref="JsRealm.Wrap"/> through the released realm returns a new object on every call, also for a target wrapped before, and
    /// no new wrapper is remembered: <see cref="JsRealm.GetWrapper"/> runs its factory on every call and <see cref="JsRealm.TryGetWrapper"/>
    /// returns false. A host that needs one object for a target keeps it itself.
    /// </para>
    /// <para>
    /// A key that lives on does not keep the realm through a <c>WeakMap</c> the realm made: such a map holds its entries itself from now on. It answers as before. If something else still holds it, the value of a key
    /// that dies stays in memory until the map dies, and a value that refers to its key keeps that key alive. A <c>WeakMap</c> of a
    /// live realm is not changed, nor one that the released realm's
    /// constructor makes after the release; neither are private fields that the released realm's classes added to other realms' objects.
    /// </para>
    /// </summary>
    /// <param name="realm">The realm; not the main realm.</param>
    /// <exception cref="ArgumentNullException"><paramref name="realm"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="realm"/> is the main realm or belongs to another engine.</exception>
    /// <exception cref="InvalidOperationException">The realm's global factory is still running, or the engine is in use on another thread.</exception>
    public void ReleaseRealm(JsRealm realm) => ReleaseRealm(realm, ReleasedRealmJobs.Drop);

    /// <summary>
    /// <see cref="ReleaseRealm(JsRealm)"/>, with the host's choice of what becomes of the realm's promise jobs. With
    /// <see cref="ReleasedRealmJobs.RunPromiseJobs"/> the realm is released in every other respect, but promise reactions, <c>await</c>
    /// continuations and thenable jobs that call its functions are still queued and run, so that a page's <c>await</c> of a removed
    /// frame's promise continues, as browsers do. That runs script of the released realm, which may go on queuing jobs: limits and
    /// <see cref="Interrupt"/> apply as to any job. A host that owns the job queue receives these jobs and may refuse each one by
    /// not running it (<see cref="HostJob.FunctionRealm"/>). <c>FinalizationRegistry</c> callbacks, module loads and
    /// <c>Atomics.waitAsync</c> waiters of the realm are dropped either way. The choice is made once: releasing a released realm
    /// does nothing.
    /// </summary>
    /// <param name="realm">The realm; not the main realm.</param>
    /// <param name="jobs">What becomes of the realm's promise jobs.</param>
    /// <exception cref="ArgumentNullException"><paramref name="realm"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="realm"/> is the main realm or belongs to another engine.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="jobs"/> is not a defined value.</exception>
    /// <exception cref="InvalidOperationException">The realm's global factory is still running, or the engine is in use on another thread.</exception>
    public void ReleaseRealm(JsRealm realm, ReleasedRealmJobs jobs)
    {
        ArgumentNullException.ThrowIfNull(realm);
        if (!ReferenceEquals(realm.Engine, this))
        {
            throw Faults.Usage(new ArgumentException("The realm belongs to another engine.", nameof(realm)));
        }

        if (ReferenceEquals(realm, _mainRealm))
        {
            throw Faults.Usage(new ArgumentException("The main realm lives as long as its engine and cannot be released.", nameof(realm)));
        }

        if (jobs is not (ReleasedRealmJobs.Drop or ReleasedRealmJobs.RunPromiseJobs))
        {
            throw Faults.Usage(new ArgumentOutOfRangeException(nameof(jobs), jobs, "Not a value of ReleasedRealmJobs."));
        }

        CheckThread();
        if (realm.IsReleased)
        {
            return;
        }

        realm.RequireReady("ReleaseRealm");
        HostOp(jobs == ReleasedRealmJobs.Drop ? OpKind.ReleaseRealm : OpKind.ReleaseRealmRunningJobs, new OpArgs { Realm = realm.Index });
    }

    /// <summary>
    /// Makes the engine forget which wrappers stand for which .NET objects, in every realm. Call it when you are done with an engine
    /// that wrapped objects which live on (a service shared by many engines, say): until then each such object keeps the whole engine
    /// in memory, even when nothing else refers to the engine.
    /// <para>
    /// Wrappers already made keep working. From now on <see cref="JsRealm.Wrap"/> returns a new object on every call, and a run that
    /// wraps one afterwards can no longer be replayed (<see cref="RecordLog.NotReplayableReason"/>). Calling it again does nothing.
    /// </para>
    /// </summary>
    /// <exception cref="InvalidOperationException">The engine is in use on another thread.</exception>
    public void ReleaseWrappers()
    {
        CheckThread();
        WrappersReleased = true;
        foreach (JsRealm? realm in _realms)
        {
            realm?.ForgetWrappers();
            realm?.ForgetHeld();
        }
    }

    /// <summary>The live realm that gives out this object as the wrapper of its target.</summary>
    internal JsRealm? RealmRemembering(JsHostObject wrapper)
    {
        foreach (JsRealm? realm in _realms)
        {
            if (realm is not null && realm.Remembers(wrapper))
            {
                return realm;
            }
        }

        return null;
    }

    /// <summary>Set by <see cref="ReleaseWrappers"/>: no realm remembers a wrapper any more.</summary>
    internal bool WrappersReleased { get; private set; }

    /// <summary>The realm and name of a built-in error prototype, or no name.</summary>
    internal (int Realm, string? Name) ErrorTypeOf(JsObject prototype)
    {
        foreach (JsRealm? realm in _realms)
        {
            if (realm?.Inner.ErrorPrototypes.NameOf(prototype) is { } name)
            {
                return (realm.Index, name);
            }
        }

        return (0, null);
    }

    private void Release(JsRealm realm, bool keepPromiseJobs)
    {
        realm.Inner.IsReleased = true;
        realm.Inner.KeepsPromiseJobs = keepPromiseJobs;

        // A replay keeps every realm: the engine lasts only as long as the replay, and the log may name the realm again.
        if (!_recorder.Replaying)
        {
            KeepReleased(realm);
            _realms[realm.Number] = null;
            ForgetEntryPromises();
        }

        // In a replay too, which keeps the realm: what Wrap returns afterwards must be the same as in the recording.
        realm.ForgetWrappers();
        realm.ForgetHeld();
        realm.Inner.ReleaseWeakMaps();
        _agent.Discard(realm.Inner);
        _recorder.ForgetNumberedReceiver();
        _forgetCachedReferences = true;
    }

    /// <summary>GetFunctionRealm (7.3.24), or null for no function and for a revoked proxy.</summary>
    internal static Realm? RealmOfCallee(JsValue callee)
    {
        object? f = callee.Ref;
        int links = 0;
        while (true)
        {
            Agent.Link(ref links);
            switch (f)
            {
                case BoundFunction b:
                    f = b.Target;
                    continue;
                case JsFunction function:
                    return function.Realm;
                case JsObject o when o.ProxyTarget(out JsObject? target, out bool revoked) && !revoked:
                    f = target;
                    continue;
                default:
                    return null;
            }
        }
    }

    internal void KeepReleased(JsRealm realm)
    {
        if (!(_keptReleased ??= []).Contains(realm))
        {
            _keptReleased.Add(realm);
        }
    }

    private JsRealm? ReleasedRealm(int index) => _keptReleased?.Find(r => r.Number == index);

    /// <summary>The end of an outermost call: nothing is running, so nothing may stay referenced on its behalf.</summary>
    private void EndRealmUse()
    {
        _agent.Realm = _realm;
        _agent.Frame = null;
        _agent.CurrentNative = null;
        _agent.CurrentNativeThis = default;
        _agent.ForgetActs(0);
        _agent.ForgetThrowSites();
        if (_hostOps == 0)
        {
            _keptReleased?.Clear();
        }

        // Only now: until here a running script could fill a cache with an object of a realm it was in the middle of releasing.
        if (_forgetCachedReferences)
        {
            _forgetCachedReferences = false;
            _agent.ForgetCachedReferences();
            _recorder.ForgetNumberedReceiver();

            // A shape names its prototype, so what an interface of one realm remembers can lead into the released one.
            foreach (JsRealm? realm in _realms)
            {
                realm?.ForgetFoundMembers();
            }
        }
    }
}
