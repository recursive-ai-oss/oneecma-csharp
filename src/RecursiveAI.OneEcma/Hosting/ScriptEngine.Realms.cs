namespace RecursiveAI.OneEcma;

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
    /// before. As in a browser's detached frame, no job of the realm runs any more (HTML runs no script for a document that is not fully
    /// active): queued jobs are dropped; a promise reaction, <c>await</c> continuation, <c>FinalizationRegistry</c> callback or module
    /// load of that realm that becomes due later is dropped too, so a promise waiting on it stays pending. A <see cref="HostJob"/> the
    /// host already holds for it reports <see cref="HostJob.IsDiscarded"/> and does nothing when run.
    /// </para>
    /// <para>
    /// The <see cref="JsRealm"/> keeps working for what platform objects of the realm need (creating values and errors, calls); its
    /// <c>Evaluate</c> methods, which take new source from the host, throw. A script of the realm that is on the stack, including one
    /// whose host function made this call, runs to its end. The realm's number is not used again. Nothing is given back to the
    /// allocation limit, which counts what was requested. Releasing a released realm does nothing.
    /// </para>
    /// </summary>
    /// <param name="realm">The realm; not the main realm.</param>
    /// <exception cref="ArgumentNullException"><paramref name="realm"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="realm"/> is the main realm or belongs to another engine.</exception>
    /// <exception cref="InvalidOperationException">The realm's global factory is still running, or the engine is in use on another thread.</exception>
    public void ReleaseRealm(JsRealm realm)
    {
        ArgumentNullException.ThrowIfNull(realm);
        if (!ReferenceEquals(realm.Engine, this))
        {
            throw new ArgumentException("The realm belongs to another engine.", nameof(realm));
        }

        if (ReferenceEquals(realm, _mainRealm))
        {
            throw new ArgumentException("The main realm lives as long as its engine and cannot be released.", nameof(realm));
        }

        CheckThread();
        if (realm.IsReleased)
        {
            return;
        }

        realm.RequireReady("ReleaseRealm");
        HostOp(OpKind.ReleaseRealm, new OpArgs { Realm = realm.Index });
    }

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

    private void Release(JsRealm realm)
    {
        realm.Inner.IsReleased = true;

        // A replay keeps every realm: the engine lasts only as long as the replay, and the log may name the realm again.
        if (!_recorder.Replaying)
        {
            KeepReleased(realm);
            _realms[realm.Number] = null;
            ForgetEntryPromises();
        }

        _agent.Discard(realm.Inner);
        _recorder.ForgetNumberedReceiver();
        _forgetCachedReferences = true;
    }

    /// <summary>GetFunctionRealm (7.3.24), or null for no function and for a revoked proxy.</summary>
    internal static Realm? RealmOfCallee(JsValue callee)
    {
        object? f = callee.Ref;
        while (true)
        {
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
        if (_hostOps == 0)
        {
            _keptReleased?.Clear();
        }

        // Only now: until here a running script could fill a cache with an object of a realm it was in the middle of releasing.
        if (_forgetCachedReferences)
        {
            _forgetCachedReferences = false;
            _agent.ForgetCachedReferences();
        }
    }
}
