namespace RecursiveAI.OneEcma;

public sealed partial class ScriptEngine
{
    /// <summary>
    /// Forgets modules of the main realm by id, so that the next import of each loads it again. It is
    /// <see cref="JsRealm.ForgetModules"/> on <see cref="MainRealm"/>, which says what happens to what was taken from them.
    /// </summary>
    /// <param name="ids">The module ids, as the host named them in <see cref="HostModule.Id"/>. Unknown ids are ignored.</param>
    /// <returns>How many modules were forgotten.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="ids"/> or one of the ids is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The engine is in use on another thread.</exception>
    public int ForgetModules(IEnumerable<string> ids) => MainRealm.ForgetModules(ids);

    internal int ForgetModulesIn(JsRealm realm, IEnumerable<string> ids)
    {
        CheckThread();
        var found = new List<JsValue>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string id in ids)
        {
            ArgumentNullException.ThrowIfNull(id, nameof(ids));
            if (!realm.IsReleased && realm.Inner.HasModule(id) && seen.Add(id))
            {
                found.Add(JsValue.FromString(id));
            }
        }

        // Nothing to do leaves no event: a replay has the same modules at the same points.
        if (found.Count > 0)
        {
            realm.RequireReady("ForgetModules");
            HostOp(OpKind.ForgetModules, new OpArgs { Realm = realm.Index, List = [.. found] });
        }

        return found.Count;
    }

    private void Forget(Realm realm, JsValue[] ids)
    {
        _agent.PruneRetiredSources();
        var forgotten = new List<ModuleRecord>(ids.Length);
        foreach (JsValue id in ids)
        {
            if (realm.Modules.Remove(Ops.ToStr(id), out ModuleRecord? module))
            {
                module.Forgotten = true;
                forgotten.Add(module);
                if (module.Source is { } source)
                {
                    _agent.RetireSource(module.Id, source, _recorder.Replaying);
                }
            }
        }

        // What import() remembered for a module goes, so an importer that only asked at run time does not keep the old one alive.
        foreach (ModuleRecord module in realm.Modules.Values.Concat(forgotten))
        {
            foreach ((string key, ModuleRecord requested) in module.Requested)
            {
                if (requested.Forgotten && !module.Requests.ContainsKey(key))
                {
                    module.Requested.Remove(key);
                }
            }
        }

        foreach (JsRealm? each in _realms)
        {
            each?.Inner.ForgetFunctionShapes();
        }

        if (!_recorder.Replaying)
        {
            ForgetEntryPromises();
        }

        // Code that lives on may have cached the old modules' objects: emptied, as for a released realm, once nothing is running.
        _recorder.ForgetNumberedReceiver();
        _forgetCachedReferences = true;
    }
}

public sealed partial class JsRealm
{
    /// <summary>
    /// Forgets modules of this realm by id, so that the next import of each asks the host again (<see cref="IJsHost.HostLoadImportedModule"/>)
    /// and parses, links and evaluates what it answers. A server that reloads changed modules calls this, and once nothing refers
    /// to an old module it can be collected. It is also how to retry a module whose linking or evaluation failed.
    /// <para>
    /// What was taken from a forgotten module keeps working: its namespace, its functions and classes and their bindings, its
    /// <c>import.meta</c>, and the reports and stack traces of what they throw.
    /// </para>
    /// <para>
    /// A module that statically imports a forgotten one stays bound to the old one, also if it has not been evaluated yet; forget the
    /// importers too (all of them, up to the modules you import from .NET) to rebind them, and for the old module to be collectable.
    /// The same holds for the members of an import cycle. An <c>import()</c> evaluated later asks the host again, in any module.
    /// </para>
    /// <para>
    /// A module that is loading, evaluating or waiting at a top-level <c>await</c> is forgotten like any other: the import already
    /// under way finishes with it and its promise settles as it would have, while a later import loads the id anew. A dependency
    /// that the load under way has yet to ask for is asked for, and loaded, as it is then. A request the host has not answered yet
    /// is not a module so far: its id is unknown here, and what the host answers is loaded.
    /// </para>
    /// <para>
    /// It may be called from a host function while script runs; what is running runs on. Ids that name no module of the realm are
    /// ignored, and in a released realm there are none. The host's own copy of the source is not touched: replace it there. The
    /// record log keeps the text or tree of every module loaded, up to <see cref="RecordLog.MaxBytes"/>, so that
    /// recorded runs still replay.
    /// </para>
    /// </summary>
    /// <param name="ids">The module ids, as the host named them in <see cref="HostModule.Id"/>.</param>
    /// <returns>How many modules were forgotten.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="ids"/> or one of the ids is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The realm's global factory is still running, or the engine is in use on another thread.</exception>
    public int ForgetModules(IEnumerable<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        return Engine.ForgetModulesIn(this, ids);
    }
}
