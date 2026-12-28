using RecursiveAI.OneEcma.Diagnostics;

namespace RecursiveAI.OneEcma;

public sealed partial class ScriptEngine
{
    /// <summary>
    /// Starts loading, linking and evaluating the module the host provides for <paramref name="specifier"/> (through
    /// <see cref="IJsHost.HostLoadImportedModule"/>, with no referrer), and returns a promise for its namespace object. Unlike
    /// <see cref="EvaluateModule"/> it does not need the host to answer at once: the promise stays pending while the host fetches
    /// modules, and settles when the whole graph has loaded and evaluated (top-level <c>await</c> included). Pump the engine
    /// (<see cref="RunUntilIdle"/>, <see cref="Await"/>, <see cref="RunHostCompletions"/>) while the host finishes its requests.
    /// </summary>
    /// <param name="specifier">The module specifier.</param>
    /// <param name="cancellationToken">Cancels the run.</param>
    /// <returns>The promise of the namespace object.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="specifier"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsException">The load failed before the call returned and nothing handled the rejection, with <see cref="ScriptEngineOptions.ThrowOnUnhandledRejection"/> on.</exception>
    /// <exception cref="JsLimitException">A resource limit ended the run.</exception>
    /// <exception cref="JsInternalException">A fault of the engine; see <see cref="HasFaulted"/>.</exception>
    public JsValue ImportModule(string specifier, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(specifier);
        return ImportModuleInto(null, specifier, null, cancellationToken);
    }

    internal JsValue ImportModuleInto(JsRealm? realm, string specifier, Action<Func<JsValue>>? aroundEvaluation, CancellationToken cancellationToken) =>
        Entry(LogTag.Import, specifier, null, () => Guard(() =>
        {
            if (realm is not null)
            {
                NoteNotReplayable("a module was imported into a realm other than the main one");
            }

            PromiseObject p = BeginImport(realm?.Inner ?? _realm, specifier, aroundEvaluation);
            DrainJobs();
            return JsValue.FromObject(p);
        }, cancellationToken, realm?.Inner));

    /// <summary>Like <see cref="EvaluateModule"/>, but for a host that finishes module loads later: waits for the loads and the evaluation without blocking the calling thread.</summary>
    /// <param name="specifier">The module specifier.</param>
    /// <param name="cancellationToken">Cancels the run and the wait.</param>
    /// <returns>The module namespace object.</returns>
    /// <exception cref="JsException">A module is missing, has an error, or its evaluation threw; the report names the importer and the import.</exception>
    /// <exception cref="JsLimitException">A resource limit ended the run.</exception>
    /// <exception cref="JsInternalException">A fault of the engine; see <see cref="HasFaulted"/>.</exception>
    public async Task<JsValue> EvaluateModuleAsync(string specifier, CancellationToken cancellationToken = default)
    {
        JsValue p = ImportModule(specifier, cancellationToken);
        return await AwaitAsync(p, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs what the host has finished since the last pump (module loads, continuations of host tasks) and the promise jobs they queue,
    /// without waiting for anything that has not finished. A host with its own event loop calls this on each turn;
    /// <see cref="HostWorkReady"/> tells an idle one that there is a turn to take.
    /// </summary>
    /// <param name="cancellationToken">Cancels the run.</param>
    /// <returns>True when nothing is outstanding: no host task, no module load and nothing queued.</returns>
    public bool RunHostCompletions(CancellationToken cancellationToken = default) => PumpStep(null, cancellationToken, out _);

    /// <summary>The <see cref="JsRealm"/> wrapper of an inner realm: the main realm's own wrapper, so host objects installed on it are shared.</summary>
    internal JsRealm RealmFor(Realm realm) => JsRealmOf(realm) ?? MainRealm;

    private PromiseObject BeginImport(string specifier) => BeginImport(_realm, specifier, null);

    private static PromiseObject BeginImport(Realm realm, string specifier, Action<Func<JsValue>>? aroundEvaluation)
    {
        PromiseObject p = Promises.NewPromise(realm);
        var info = new ReferrerInfo(ModuleReferrerKind.Script, null, "<host>", null, default);
        ModuleLoader.StartImport(realm, null, info, new ModuleRequest { Specifier = specifier }, p, aroundEvaluation);
        return p;
    }

    /// <summary>Called by a module load request the host finished off the engine's thread, or after <see cref="IJsHost.HostLoadImportedModule"/> returned.</summary>
    internal void PostLoadCompletion(ModuleLoadRequest request, LoadOutcome outcome) => Post(() =>
    {
        // A host that owns the event loop runs the completion as a task of its own: it is handed over here, on the engine's thread, when the
        // host pumps (RunHostCompletions), and delivered when the host runs it (HostJob.Run). Otherwise the pump delivers it at once.
        if (_agent.JobHost is { } jobs && !_recorder.Replaying)
        {
            jobs.EnqueueModuleLoad(request.Realm, request.Id, () => DeliverPostedLoad(request, outcome));
        }
        else
        {
            DeliverPostedLoad(request, outcome);
        }
    });

    /// <summary>
    /// Continues a module load the host finished later. It runs script (parsing, linking and evaluating the module that arrived), so it is
    /// an entry call of its own in the record log, as a callback from a host task is.
    /// </summary>
    private void DeliverPostedLoad(ModuleLoadRequest request, LoadOutcome outcome)
    {
        Recorder rec = _recorder;
        try
        {
            if (rec.Replaying)
            {
                return;
            }

            if (request.Realm.IsReleased)
            {
                // The module's realm is gone: nothing is evaluated (HTML runs no script for a document that is not fully active).
                return;
            }

            rec.EntryCount++;
            outcome.Realize(this, request.Realm);
            InAgent(() =>
            {
                rec.Log.Tag(LogTag.LoadDone);
                rec.Log.Varint((ulong)request.Id);
                outcome.Write(rec.Log);
                return 0;
            });
            bool continuation = _inHostContinuation;
            _inHostContinuation = false;
            try
            {
                request.Deliver(outcome);
                EndEntry(null);
            }
            catch (JsException e)
            {
                EndEntry(e.Report?.Headline ?? e.Message);
                throw;
            }
            catch (JsLimitException e)
            {
                EndEntry(e.Message);
                throw;
            }
            catch (OperationCanceledException)
            {
                EndEntry("cancelled");
                throw;
            }
            finally
            {
                _inHostContinuation = continuation;
            }
        }
        finally
        {
            EndHostOperation();
        }
    }

    /// <summary>Replay of a <see cref="LogTag.LoadDone"/> entry: hands the recorded outcome to the request that was waiting for it.</summary>
    private JsValue ReplayLoadDone(Recorder rec, long id, LoadOutcome outcome, CancellationToken token)
    {
        rec.EntryCount++;
        return Guard(() =>
        {
            if (!rec.PendingLoads.Remove(id, out ModuleLoadRequest? request))
            {
                throw rec.Diverged("a module load the script started", LogTag.LoadDone);
            }

            request.Deliver(outcome);
            return default(JsValue);
        }, token);
    }
}
