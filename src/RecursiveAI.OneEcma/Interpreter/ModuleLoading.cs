using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Syntax;
using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma;

/// <summary>Who asked for a module, for the host and for reports.</summary>
internal readonly record struct ReferrerInfo(ModuleReferrerKind Kind, string? Id, string Name, SourceText? Source, Span CallSpan);

/// <summary>GraphLoadingState (16.2.1.5.1): the progress of loading every module a root needs.</summary>
internal sealed class LoadState
{
    internal bool IsLoading = true;
    internal int Pending = 1;
    internal readonly HashSet<ModuleRecord> Visited = new(ReferenceEqualityComparer.Instance);
    internal readonly Queue<Action> Work = new();
    internal bool Running;
    internal Action OnLoaded = null!;
    internal Action<JsValue> OnFailed = null!;
    internal ModuleRecord Root = null!;

    // The requests of this load that failed, by the module that made them: the error, and whether the host had no module to give, as
    // against one that did not parse.
    internal Dictionary<(ModuleRecord Referrer, string Key), (JsValue Error, bool ByHost)>? Failed;

    internal bool HostFailed;
}

internal sealed partial class Agent
{
    // Set while a request is being finished with a failure of the host's.
    internal bool LoadFailedInHost;
}

/// <summary>Asynchronous module loading: HostLoadImportedModule, FinishLoadingImportedModule and LoadRequestedModules (16.2.1.5.1, 16.2.1.10).</summary>
internal static partial class ModuleLoader
{
    // ---- one request ----------------------------------------------------------------------------------

    /// <summary>
    /// Asks the host for one module and calls <paramref name="done"/> with the module record, or with null and the error value. It
    /// may call back before returning (a host that answers at once) or later, on the engine's thread. Requests a module made earlier
    /// are answered from the module's own table, and two requests for one import share one question to the host.
    /// </summary>
    internal static void RequestModule(Realm realm, ModuleRecord? referrer, ReferrerInfo info, ModuleRequest rq, bool dynamic, Action<ModuleRecord?, JsValue> done)
    {
        string key = RequestKey(rq.Specifier, rq.Attributes);
        // import() of a forgotten module asks the host again; a static import stays bound to the record it was linked with.
        if (referrer is not null && referrer.Requested.TryGetValue(key, out ModuleRecord? known) && !(dynamic && known.Forgotten))
        {
            done(known, default);
            return;
        }

        if (realm.Agent.JobContextHook is not null)
        {
            // The host may answer later: what follows the load runs under the context of this request, also when it shares another's.
            object? context = realm.Agent.CaptureJobContext();
            Action<ModuleRecord?, JsValue> then = done;
            done = (m, err) =>
            {
                using Agent.JobContextScope scope = realm.Agent.EnterJobContext(context);
                then(m, err);
            };
        }

        Action<ModuleRecord?, JsValue> finish = done;
        if (referrer is not null)
        {

            referrer.Inflight ??= new Dictionary<string, List<Action<ModuleRecord?, JsValue>>>(StringComparer.Ordinal);
            if (referrer.Inflight.TryGetValue(key, out List<Action<ModuleRecord?, JsValue>>? waiters))
            {
                waiters.Add(done);
                return;
            }

            var mine = new List<Action<ModuleRecord?, JsValue>> { done };
            referrer.Inflight[key] = mine;
            finish = (m, err) =>
            {
                referrer.Inflight.Remove(key);
                // A static import's entry is what its bindings and namespace resolve through; only import() may see a newer record.
                if (m is not null && !(dynamic && referrer.Requests.ContainsKey(key) && referrer.Requested.ContainsKey(key)))
                {
                    referrer.Requested[key] = m;
                }

                foreach (Action<ModuleRecord?, JsValue> w in mine.ToArray())
                {
                    w(m, err);
                }
            };
        }

        Agent ag = realm.Agent;
        IReadOnlyList<string>? supported = ag.Host.SupportedImportAttributes;
        if (supported is not null)
        {
            foreach (KeyValuePair<string, string> a in rq.Attributes.OrderBy(static a => a.Key, StringComparer.Ordinal))
            {
                if (!supported.Contains(a.Key))
                {
                    // 13.3.10.1 step: import() rejects with a TypeError; 16.2.1.5.1.1 InnerModuleLoading: a static request fails with a SyntaxError.
                    finish(null, FailValue(dynamic ? "TypeError" : "SyntaxError", "Import attribute \"" + a.Key + "\" with value \"" + a.Value + "\" is not supported in '" + rq.Specifier + "'", info, dynamic ? info.CallSpan : rq.Span, "this host supports the import attributes: " + (supported.Count == 0 ? "none" : string.Join(", ", supported))));
                    return;
                }
            }
        }

        var request = new ModuleLoadRequest(realm, rq.Specifier, rq.Attributes, info.Kind, info.Id, info.Name, dynamic ? info.CallSpan : rq.Span, dynamic, ag.Recorder);
        request.OnOutcome = outcome =>
        {
            // A later answer arrives with whatever realm the pump left current: what fails from here, in parsing or linking the module
            // and what waits for it, throws errors of the realm that asked (16.2.1.10 FinishLoadingImportedModule).
            Realm current = realm.Agent.Realm;
            realm.Agent.Realm = realm;
            ModuleRecord? rec = null;
            JsValue err = default;
            try
            {
                rec = Materialize(realm, outcome, info, rq, dynamic);
            }
            catch (JsException e)
            {
                err = e.Value;
            }

            bool outer = ag.LoadFailedInHost;
            ag.LoadFailedInHost = outcome.Kind is LoadKind.NotFound or LoadKind.Fail or LoadKind.FailValue;
            try
            {
                finish(rec, err);
            }
            finally
            {
                ag.LoadFailedInHost = outer;
                realm.Agent.Realm = current;
            }
        };
        ag.Host.HostLoadImportedModule(request);
    }

    private static JsValue FailValue(string kind, string message, ReferrerInfo info, Span span, string? note = null)
    {
        JsException e = Errors.Make(kind, message);
        if (info.Source is { } src)
        {
            var d = new Diagnostic(kind, "link", message, src, span);
            if (note is not null)
            {
                d.Notes.Add(note);
            }

            ((JsError)e.Value.Ref!).Preset = d;
        }

        return e.Value;
    }

    // The error of a JSON module that does not parse is placed in that module's text, so a host reports the file and line that are wrong.
    private static JsValue JsonModuleError(string message, LoadOutcome o, int position, ReferrerInfo info)
    {
        JsException e = Errors.Make("SyntaxError", message);
        int at = Math.Clamp(position, 0, o.Text.Length);
        var d = new Diagnostic("SyntaxError", "link", message, new SourceText(o.Text, o.Id), new Span(at, at));
        d.Notes.Add((info.Kind == ModuleReferrerKind.Module ? "imported by module " : "requested by script ") + info.Name);
        ((JsError)e.Value.Ref!).Preset = d;
        return e.Value;
    }

    // ---- turning an outcome into a module record ---------------------------------------------------------

    private static ModuleRecord Materialize(Realm realm, LoadOutcome o, ReferrerInfo info, ModuleRequest rq, bool dynamic)
    {
        Span at = dynamic ? info.CallSpan : rq.Span;
        switch (o.Kind)
        {
            case LoadKind.NotFound:
                throw NotFound(realm, info, rq, at);
            case LoadKind.Fail:
                if (o.Cause is JsInternalException)
                {
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(o.Cause);
                }

                if (o.Cause is not null)
                {
                    throw HostErrors.FromException(o.Cause, "HostLoadImportedModule");
                }

                throw Errors.Make(o.ErrorKind, o.Text);
            case LoadKind.FailValue:
                throw new JsException(o.Values[0]);
            case LoadKind.Source:
                if (realm.Modules.TryGetValue(o.Id, out ModuleRecord? existing))
                {
                    return existing;
                }

                if (realm.BrokenModules is { } broken && broken.TryGetValue(o.Id, out (string Text, JsValue Error) failed) && failed.Text == o.Text)
                {
                    throw new JsException(failed.Error);
                }

                return ParseSource(realm, o.Id, o.Text, info, !dynamic, o.Prepared, o.Placed);
            case LoadKind.Tree:
                if (realm.Modules.TryGetValue(o.Id, out ModuleRecord? built))
                {
                    return built;
                }

                return ParseTree(realm, o.Id, o.Unit!, info, !dynamic);
            case LoadKind.Json:
                if (realm.Modules.TryGetValue(o.Id, out ModuleRecord? known))
                {
                    return known;
                }

                realm.Agent.Alloc((4L * o.Text.Length) + 64);
                JsValue json;
                var parser = new JsonParser(o.Text, false);
                try
                {
                    json = parser.Parse(out _);
                }
                catch (JsException je)
                {
                    // ParseJSONModule (16.2.1.7): a parse failure is a link-time error of the import, not a runtime one.
                    string text = je.Report?.Headline ?? je.Message;
                    throw new JsException(JsonModuleError(text.StartsWith("SyntaxError: ", StringComparison.Ordinal) ? text[13..] : text, o, parser.Position, info));
                }

                return MakeSynthetic(realm, o.Id, ["default"], [json]);
            case LoadKind.Exports:
                if (realm.Modules.TryGetValue(o.Id, out ModuleRecord? made))
                {
                    return made;
                }

                realm.Agent.Alloc(64L + (32L * o.Names.Length));
                return MakeSynthetic(realm, o.Id, o.Names, o.Values);
            default:
                throw Errors.Make("Error", "The recorded module load cannot be replayed");
        }
    }

    private static JsException NotFound(Realm realm, ReferrerInfo info, ModuleRequest rq, Span at)
    {
        string message = "Cannot find module '" + rq.Specifier + "'" + (info.Kind == ModuleReferrerKind.Module ? " imported from " + info.Name : string.Empty);
        JsException e = Errors.Make("Error", message);
        if (info.Source is { } src)
        {
            var d = new Diagnostic("Error", "link", message, src, at) { PrimaryLabel = "the host found no module `" + rq.Specifier + "`" };
            d.Notes.Add((info.Kind == ModuleReferrerKind.Module ? "imported by module " : "requested by script ") + info.Name);
            string last = LastSegment(rq.Specifier);
            var ids = new List<string>();
            foreach (string id in realm.Modules.Keys)
            {
                if (LastSegment(id) is { Length: > 0 } seg && !ids.Contains(seg))
                {
                    ids.Add(seg);
                }
            }

            if (JsMarshal.Nearest(last, ids) is { } near)
            {
                foreach (string id in realm.Modules.Keys)
                {
                    if (LastSegment(id) == near)
                    {
                        d.Help.Add("did you mean `" + id + "`? (a module with a similar name is loaded)");
                        break;
                    }
                }
            }

            ((JsError)e.Value.Ref!).Preset = d;
        }

        return e;
    }

    private static string LastSegment(string path)
    {
        int slash = path.LastIndexOf('/');
        return slash >= 0 ? path[(slash + 1)..] : path;
    }

    private static ModuleRecord ParseSource(Realm realm, string id, string source, ReferrerInfo info, bool dependency, PreparedSource? prepared = null, Text.SourceText? placed = null)
    {
        // The prepared source is used only for the very id and text it was made from.
        if (prepared is not null && prepared.Id == id && ReferenceEquals(prepared.Source.Text, source))
        {
            placed = prepared.Source;
        }
        else
        {
            prepared = null;
        }

        ParseResult? pr = prepared?.Parsed;
        if (pr is null)
        {
            var options = new ParseOptions { Goal = ParseGoal.Module, FileName = id, LazyBodies = true, NoteKeptBodies = true, LazySourceMinLength = realm.Agent.TreeThreshold(source.Length) };
            pr = placed is null ? JsParser.Parse(source, options) : JsParser.Parse(placed, options);
        }

        return Link(realm, id, pr, info, dependency);
    }

    private static ModuleRecord ParseTree(Realm realm, string id, Syntax.BuiltUnit unit, ReferrerInfo info, bool dependency)
        => Link(realm, id, Syntax.TreeBinder.Bind(unit.Tree, unit.Source, ParseGoal.Module, default), info, dependency);

    private static ModuleRecord Link(Realm realm, string id, ParseResult pr, ReferrerInfo info, bool dependency)
    {
        if (pr.HasErrors)
        {
            Diagnostic first = pr.Diagnostics[0];
            JsException pe = Errors.Syntax(first.Headline);
            first.Notes.Add((info.Kind == ModuleReferrerKind.Module ? "imported by module " : "requested by script ") + info.Name);
            if (dependency)
            {
                // A broken dependency surfaces while the importing module's imports are resolved, not while the importer parses (16.2.1.5.1).
                var link = new Diagnostic(first.Kind, "link", first.Headline, first.Source, first.PrimarySpan) { PrimaryLabel = first.PrimaryLabel };
                link.SecondaryLabels.AddRange(first.SecondaryLabels);
                link.Notes.AddRange(first.Notes);
                link.Help.AddRange(first.Help);
                first = link;
            }

            ((JsError)pe.Value.Ref!).Preset = first;
            // ECMA-262 HostLoadImportedModule: the same request completes the same way again, a parse error with the same value.
            (realm.BrokenModules ??= new(StringComparer.Ordinal))[id] = (pr.Source.Text, pe.Value);
            throw pe;
        }

        realm.Agent.Alloc(512 + (8L * pr.Source.Text.Length));
        realm.Agent.Sources[pr.Source.Key] = pr.Source;
        var m = new ModuleRecord { Id = id, Realm = realm, Source = pr.Source };
        m.Code = Compiler.CompileModule(pr, id);
        Collect(m, pr.Program);
        realm.Modules[id] = m;
        return m;
    }

    /// <summary>CreateDefaultExportSyntheticModule and its general form (27.2? 16.2.1.8): a module whose exports are fixed values and that needs no evaluation.</summary>
    private static ModuleRecord MakeSynthetic(Realm realm, string id, string[] names, JsValue[] values)
    {
        // A name exported twice keeps its last value.
        var order = new List<string>();
        var latest = new Dictionary<string, JsValue>(StringComparer.Ordinal);
        for (int i = 0; i < names.Length; i++)
        {
            if (!latest.ContainsKey(names[i]))
            {
                order.Add(names[i]);
            }

            latest[names[i]] = values[i];
        }

        string[] slotNames = [.. order];
        var scope = new ScopeInfo { Names = slotNames, Kinds = new byte[slotNames.Length], Template = new JsValue[slotNames.Length] };
        for (int i = 0; i < slotNames.Length; i++)
        {
            scope.Template[i] = latest[slotNames[i]];
        }

        var env = new Env(null, scope, charge: false) { Captured = true };
        var m = new ModuleRecord { Id = id, Realm = realm, IsSynthetic = true, SyntheticNames = slotNames, Env = env, Instantiated = true, Status = ModuleStatus.Evaluated };
        foreach (string n in slotNames)
        {
            m.LocalExports[n] = n;
        }

        realm.Modules[id] = m;
        return m;
    }

    // ---- the graph --------------------------------------------------------------------------------------

    /// <summary>LoadRequestedModules (16.2.1.5.1): loads every module <paramref name="root"/> needs, then calls <paramref name="onLoaded"/>, or, once every request made has its answer, <paramref name="onFailed"/> with the error that comes first in the order of the graph.</summary>
    internal static void LoadGraph(ModuleRecord root, Action onLoaded, Action<JsValue> onFailed)
    {
        var st = new LoadState { OnLoaded = onLoaded, OnFailed = onFailed, Root = root };
        Enqueue(st, () => Inner(st, root));
    }

    // The work runs from a queue so that a graph that is a long chain of modules, each answered at once, does not recurse as deep as the chain.
    private static void Enqueue(LoadState st, Action work)
    {
        st.Work.Enqueue(work);
        if (st.Running)
        {
            return;
        }

        st.Running = true;
        try
        {
            while (st.Work.TryDequeue(out Action? next))
            {
                next();
            }
        }
        finally
        {
            st.Running = false;
        }
    }

    /// <summary>InnerModuleLoading (16.2.1.5.1.1).</summary>
    private static void Inner(LoadState st, ModuleRecord m)
    {
        if (!st.IsLoading)
        {
            return;
        }

        if (!m.IsSynthetic && st.Visited.Add(m))
        {
            // Once the host has failed a request, only what it could fail before that one in the order of the graph is asked for: the rest
            // cannot change the error, and waiting for it would let an answer that never comes keep the load open.
            HashSet<string>? before = st.HostFailed ? BeforeFailure(st.Root, m, st.Failed!) : null;
            foreach (string key in m.RequestOrder.ToArray())
            {
                bool cached = m.Requested.TryGetValue(key, out ModuleRecord? loaded);
                if (!cached && before?.Contains(key) == false)
                {
                    continue;
                }

                st.Pending++;
                if (cached)
                {
                    ModuleRecord dependency = loaded!;
                    Enqueue(st, () => Inner(st, dependency));
                    continue;
                }

                ModuleRequest rq = m.Requests[key];
                string name = m.Id;
                var info = new ReferrerInfo(ModuleReferrerKind.Module, m.Id, name, m.Source, rq.Span);
                string requestKey = key;
                Agent agent = m.Realm.Agent;
                RequestModule(m.Realm, m, info, rq, false, (dep, err) =>
                {
                    bool byHost = agent.LoadFailedInHost;
                    Enqueue(st, () => Continue(st, m, requestKey, dep, err, byHost));
                });
            }
        }

        Finished(st);
    }

    /// <summary>ContinueModuleLoading (16.2.1.5.1.2).</summary>
    private static void Continue(LoadState st, ModuleRecord referrer, string key, ModuleRecord? dep, JsValue err, bool byHost)
    {
        if (dep is null)
        {
            // 16.2.1.5.1.2 rejects with the failure that arrives first, which would make the error a graph reports depend on the
            // host's timing. It is chosen as HTML's users see it: a module that could not be had before one that did not parse, each in
            // the order of the graph, so the rest of the graph is waited for.
            if (st.IsLoading)
            {
                (st.Failed ??= [])[(referrer, key)] = (err, byHost);
                st.HostFailed |= byHost;
                Finished(st);
            }

            return;
        }

        referrer.Requested[key] = dep;
        if (st.IsLoading)
        {
            Inner(st, dep);
        }
    }

    private static void Finished(LoadState st)
    {
        if (--st.Pending == 0 && st.IsLoading)
        {
            st.IsLoading = false;
            if (st.Failed is { } failed)
            {
                st.OnFailed(FirstFailure(st.Root, failed));
            }
            else
            {
                st.OnLoaded();
            }
        }
    }

    // The requests of one module that the walk of FirstFailure passes before it comes to a failed one.
    private static HashSet<string> BeforeFailure(ModuleRecord root, ModuleRecord module, Dictionary<(ModuleRecord Referrer, string Key), (JsValue Error, bool ByHost)> failed)
    {
        var before = new HashSet<string>(StringComparer.Ordinal);
        Walk(root, (referrer, key) =>
        {
            if (failed.TryGetValue((referrer, key), out (JsValue Error, bool ByHost) failure) && failure.ByHost)
            {
                return false;
            }

            if (ReferenceEquals(referrer, module))
            {
                before.Add(key);
            }

            return true;
        });
        return before;
    }

    // Every request of the graph as far as it is loaded, depth first and each module's in source order, until the visitor says to stop. A
    // stack of its own: a graph may be a long chain.
    private static void Walk(ModuleRecord root, Func<ModuleRecord, string, bool> visit)
    {
        var visited = new HashSet<ModuleRecord>(ReferenceEqualityComparer.Instance) { root };
        var path = new Stack<(ModuleRecord Module, int Next)>();
        path.Push((root, 0));
        while (path.TryPop(out (ModuleRecord Module, int Next) at))
        {
            if (at.Next == at.Module.RequestOrder.Count)
            {
                continue;
            }

            path.Push((at.Module, at.Next + 1));
            string key = at.Module.RequestOrder[at.Next];
            if (!visit(at.Module, key))
            {
                return;
            }

            if (at.Module.Requested.TryGetValue(key, out ModuleRecord? next) && !next.IsSynthetic && visited.Add(next))
            {
                path.Push((next, 0));
            }
        }
    }

    // The first request the host failed that the walk comes to, and else the first that failed at all.
    private static JsValue FirstFailure(ModuleRecord root, Dictionary<(ModuleRecord Referrer, string Key), (JsValue Error, bool ByHost)> failed)
    {
        JsValue? first = null;
        JsValue? host = null;
        Walk(root, (referrer, key) =>
        {
            if (failed.TryGetValue((referrer, key), out (JsValue Error, bool ByHost) failure))
            {
                first ??= failure.Error;
                if (failure.ByHost)
                {
                    host = failure.Error;
                }
            }

            return host is null;
        });

        // Every failed request was made by a module the walk reaches.
        return host ?? first ?? failed.Values.First().Error;
    }

    // ---- import() and host imports ------------------------------------------------------------------------

    /// <summary>Loads, links and evaluates the module <paramref name="rq"/> names and settles <paramref name="promise"/> with its namespace (EvaluateImportCall, 13.3.10.1; ContinueDynamicImport, 13.3.10.1.1).</summary>
    internal static void StartImport(Realm realm, ModuleRecord? referrer, ReferrerInfo info, ModuleRequest rq, PromiseObject promise, Action<Func<JsValue>>? aroundEvaluation = null)
    {
        RequestModule(realm, referrer, info, rq, true, (m, err) =>
        {
            if (m is null)
            {
                Promises.Reject(promise, err);
                return;
            }

            // 13.3.10.1.1 ContinueDynamicImport runs from a reaction on the load promise, so it is a job of its own even when the
            // host answered at once: an import() made while a module evaluates cannot preempt that evaluation.
            LoadGraph(m, () => realm.Agent.EnqueueJob(() =>
            {
                if (aroundEvaluation is null)
                {
                    LinkAndEvaluate(realm, m, promise);
                }
                else
                {
                    Surround(realm, m, promise, aroundEvaluation);
                }
            }, realm), e => Promises.Reject(promise, e));
        });
    }

    // Gives the host the step that links and evaluates the graph: it works once, on this thread, while the host's callback runs. What the
    // callback throws rejects the import.
    private static void Surround(Realm realm, ModuleRecord m, PromiseObject promise, Action<Func<JsValue>> aroundEvaluation)
    {
        bool open = true;
        int thread = Environment.CurrentManagedThreadId;
        try
        {
            aroundEvaluation(() =>
            {
                if (Environment.CurrentManagedThreadId != thread || !open)
                {
                    throw new InvalidOperationException("The evaluation can be run once, on the engine's thread, inside the callback that was given it.");
                }

                open = false;
                return JsValue.FromObject(LinkAndEvaluate(realm, m, promise));
            });
        }
        catch (JsException e)
        {
            Promises.Reject(promise, e.Value, e.Site);
        }
        catch (Exception e) when (e is not (JsLimitException or JsInternalException or OperationCanceledException or ReplayDivergedException))
        {
            Promises.Reject(promise, HostErrors.FromException(e, "ImportModule").Value);
        }
        finally
        {
            open = false;
        }
    }

    // Links and evaluates a loaded graph for an import; returns the evaluation's promise, or the import's own, already rejected,
    // when the graph does not link.
    private static PromiseObject LinkAndEvaluate(Realm realm, ModuleRecord m, PromiseObject promise)
    {
        // What linking finds wrong is thrown in the realm that asked, not in whichever the job was run from.
        Realm current = realm.Agent.Realm;
        realm.Agent.Realm = realm;
        try
        {
            Link(m);
            PromiseObject ev = Evaluate(m);
            Promises.ThenNative(ev, _ => Promises.ResolveWith(promise, JsValue.FromObject(GetNamespace(m))), e => Promises.Reject(promise, e, ev.RejectedAt));
            return ev;
        }
        catch (JsException e)
        {
            Promises.Reject(promise, e.Value, e.Site);
            return promise;
        }
        finally
        {
            realm.Agent.Realm = current;
        }
    }
}
