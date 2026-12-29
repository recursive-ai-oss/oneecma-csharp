using RecursiveAI.OneEcma.Runtime;
using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma;

/// <summary>What asked for a module: a classic script (or async function body) calling <c>import()</c>, or a module.</summary>
public enum ModuleReferrerKind
{
    /// <summary>A classic script, an async function body, or code run by <c>eval</c> or <c>new Function</c>: the request comes from <c>import()</c> there, or from the host itself.</summary>
    Script,

    /// <summary>A module (a static <c>import</c>/<c>export ... from</c> or <c>import()</c> inside it).</summary>
    Module,
}

/// <summary>
/// One request to load a module, handed to <see cref="IJsHost.HostLoadImportedModule"/> (ECMA-262 16.2.1.10 HostLoadImportedModule). The host
/// fetches the module however it likes and finishes the request, now or later, with exactly one of the <c>Complete…</c> or <c>Fail…</c>
/// methods (FinishLoadingImportedModule). Finishing may happen from any thread; the engine continues on its own thread the next time it
/// is pumped (<see cref="ScriptEngine.RunUntilIdle"/>, <see cref="ScriptEngine.Await"/> and their async versions, or
/// <see cref="ScriptEngine.RunHostCompletions"/>), and a request that is finished before <see cref="IJsHost.HostLoadImportedModule"/>
/// returns continues at once.
/// </summary>
/// <remarks>
/// A module that was already loaded under the same <see cref="HostModule.Id"/> (or synthetic id) is reused, so the host may hand the same
/// module back for every request that resolves to it. Loading is recorded: a finished request is a record-log event, and a replay
/// delivers it at the same point without asking the host.
/// </remarks>
public sealed class ModuleLoadRequest
{
    private int _finished;
    private int _delivered;
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;

    internal ModuleLoadRequest(Realm realm, string specifier, IReadOnlyDictionary<string, string> attributes, ModuleReferrerKind kind, string? referrerId, string referrerName, Span referrerSpan, bool isDynamic, Recorder? rec)
    {
        Realm = realm;
        Specifier = specifier;
        Attributes = attributes;
        ReferrerKind = kind;
        ReferrerId = referrerId;
        ReferrerName = referrerName;
        ReferrerSpan = referrerSpan;
        IsDynamic = isDynamic;
        Rec = rec;
    }

    internal Realm Realm { get; }

    /// <summary>The realm the module is loaded into, whose module map takes it. Read it on the engine's thread.</summary>
    public JsRealm TargetRealm => Realm.Agent.Engine.HostRealmFor(Realm);

    internal Recorder? Rec { get; }

    internal long Id { get; set; } = -1;

    /// <summary>Set by the loader: continues loading with the outcome. Runs on the engine's thread.</summary>
    internal Action<LoadOutcome>? OnOutcome { get; set; }

    /// <summary>Set by the recording host: sees an outcome that was delivered before <see cref="IJsHost.HostLoadImportedModule"/> returned.</summary>
    internal Action<LoadOutcome>? Tap { get; set; }

    /// <summary>True while <see cref="IJsHost.HostLoadImportedModule"/> runs on the engine's thread, so a finish inside it delivers at once.</summary>
    internal bool InCall { get; set; }

    /// <summary>True once the outcome has reached the loader.</summary>
    internal bool Delivered => Volatile.Read(ref _delivered) != 0;

    /// <summary>The module specifier exactly as written in the importing code.</summary>
    public string Specifier { get; }

    /// <summary>The import attributes (<c>with { type: "json" }</c>), in no particular order; empty when none were given. Keys are checked against <see cref="IJsHost.SupportedImportAttributes"/> before the host is asked.</summary>
    public IReadOnlyDictionary<string, string> Attributes { get; }

    /// <summary>Whether the request comes from a script or from a module.</summary>
    public ModuleReferrerKind ReferrerKind { get; }

    /// <summary>The <see cref="HostModule.Id"/> of the importing module, or null when the request comes from a script (the argument <c>ResolveModule</c> calls <c>referrerId</c>).</summary>
    public string? ReferrerId { get; }

    /// <summary>The name of the importing code in reports: the module id, or the script's or async body's file name.</summary>
    public string ReferrerName { get; }

    /// <summary>Where in the importing code the request was made: the specifier of a static import, or the <c>import(…)</c> call. Offsets into the referrer's source; empty (0,0) for a request the host made through <see cref="ScriptEngine.ImportModule(string, System.Threading.CancellationToken)"/>.</summary>
    public Span ReferrerSpan { get; }

    /// <summary>True for <c>import()</c> and <see cref="ScriptEngine.ImportModule(string, System.Threading.CancellationToken)"/>, false for static <c>import</c> and <c>export … from</c>.</summary>
    public bool IsDynamic { get; }

    /// <summary>True once one of the <c>Complete…</c> or <c>Fail…</c> methods has been called.</summary>
    public bool IsFinished => Volatile.Read(ref _finished) != 0;

    /// <summary>Finishes the request with a source text module, or with a module tree the host built (see <see cref="HostModule.Tree"/>). The engine parses the text, or validates the tree as it would parse text; a syntax error fails the request with a <c>SyntaxError</c> report over the module's own source.</summary>
    /// <param name="module">The module: its identity and its source text.</param>
    /// <exception cref="InvalidOperationException">The request was already finished.</exception>
    public void Complete(HostModule module)
    {
        ArgumentNullException.ThrowIfNull(module);
        if (module.Tree is { } tree)
        {
            Finish(new LoadOutcome { Kind = LoadKind.Tree, Id = module.Id, Unit = new Syntax.BuiltUnit(tree, module.OriginalSource ?? new Text.SourceText(module.Source, module.Id)) });
            return;
        }

        Finish(new LoadOutcome { Kind = LoadKind.Source, Id = module.Id, Text = module.Source, Prepared = module.Prepared });
    }

    /// <summary>
    /// Finishes the request with a JSON module (ECMA-262 CreateDefaultExportSyntheticModule over the parsed JSON): its only export is
    /// <c>default</c>, the value <c>JSON.parse(json)</c> gives. Invalid JSON fails the request with the <c>SyntaxError</c> <c>JSON.parse</c> throws.
    /// </summary>
    /// <param name="id">The module's identity; requests with the same id share one module.</param>
    /// <param name="json">The JSON text.</param>
    /// <exception cref="InvalidOperationException">The request was already finished.</exception>
    public void CompleteJson(string id, string json)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(json);
        Finish(new LoadOutcome { Kind = LoadKind.Json, Id = id, Text = json });
    }

    /// <summary>
    /// Finishes the request with a synthetic module whose only export is <c>default</c>, the given value (a CSS module's style sheet object,
    /// a WebAssembly-style host object). Record and replay can reproduce the run only when the value is data (primitives, arrays, plain
    /// objects); another value marks the record log as not replayable.
    /// </summary>
    /// <param name="id">The module's identity; requests with the same id share one module.</param>
    /// <param name="defaultExport">The value of the <c>default</c> export.</param>
    /// <exception cref="InvalidOperationException">The request was already finished.</exception>
    public void CompleteSynthetic(string id, JsValue defaultExport)
    {
        ArgumentNullException.ThrowIfNull(id);
        Finish(new LoadOutcome { Kind = LoadKind.Exports, Id = id, Names = ["default"], Values = [defaultExport] });
    }

    /// <summary>
    /// Finishes the request with a synthetic module whose only export is <c>default</c>, made by <paramref name="create"/> on the engine's thread when the
    /// request is delivered. A host that fetches on another thread uses this to build script objects (a style sheet, a wrapper) safely.
    /// </summary>
    /// <param name="id">The module's identity; requests with the same id share one module.</param>
    /// <param name="create">Makes the value of the <c>default</c> export in the realm that asked. A .NET exception it throws fails the request.</param>
    /// <exception cref="InvalidOperationException">The request was already finished.</exception>
    public void CompleteSynthetic(string id, Func<JsRealm, JsValue> create)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(create);
        Finish(new LoadOutcome { Kind = LoadKind.Exports, Id = id, Factory = r => (["default"], [create(r)]) });
    }

    /// <summary>Like <see cref="CompleteSynthetic(string, Func{JsRealm, JsValue})"/>, with named exports.</summary>
    /// <param name="id">The module's identity; requests with the same id share one module.</param>
    /// <param name="create">Makes the export names and values on the engine's thread.</param>
    /// <exception cref="InvalidOperationException">The request was already finished.</exception>
    public void CompleteSyntheticExports(string id, Func<JsRealm, IReadOnlyList<KeyValuePair<string, JsValue>>> create)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(create);
        Finish(new LoadOutcome
        {
            Kind = LoadKind.Exports,
            Id = id,
            Factory = r =>
            {
                IReadOnlyList<KeyValuePair<string, JsValue>> list = create(r);
                var names = new string[list.Count];
                var values = new JsValue[list.Count];
                for (int i = 0; i < names.Length; i++)
                {
                    names[i] = list[i].Key;
                    values[i] = list[i].Value;
                }

                return (names, values);
            },
        });
    }

    /// <summary>Finishes the request with a synthetic module that has the given named exports (a Synthetic Module Record). The values are fixed; see <see cref="CompleteSynthetic(string, JsValue)"/> for replay.</summary>
    /// <param name="id">The module's identity; requests with the same id share one module.</param>
    /// <param name="exports">Export names and values, in the order the namespace object lists them after sorting.</param>
    /// <exception cref="InvalidOperationException">The request was already finished.</exception>
    public void CompleteSynthetic(string id, IReadOnlyList<KeyValuePair<string, JsValue>> exports)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(exports);
        var names = new string[exports.Count];
        var values = new JsValue[exports.Count];
        for (int i = 0; i < names.Length; i++)
        {
            names[i] = exports[i].Key;
            values[i] = exports[i].Value;
        }

        Finish(new LoadOutcome { Kind = LoadKind.Exports, Id = id, Names = names, Values = values });
    }

    /// <summary>Finishes the request as "no such module": the importer gets an <c>Error</c> "Cannot find module '…' imported from …" with a report that points at the import.</summary>
    /// <exception cref="InvalidOperationException">The request was already finished.</exception>
    public void NotFound() => Finish(new LoadOutcome { Kind = LoadKind.NotFound });

    /// <summary>Fails the request with an error of the given kind (a fetch failure, a refused attribute, a wrong MIME type).</summary>
    /// <param name="errorKind">The constructor name: <c>Error</c>, <c>TypeError</c>, <c>SyntaxError</c>, …</param>
    /// <param name="message">The message.</param>
    /// <exception cref="InvalidOperationException">The request was already finished.</exception>
    public void Fail(string errorKind, string message)
    {
        ArgumentNullException.ThrowIfNull(errorKind);
        ArgumentNullException.ThrowIfNull(message);
        Finish(new LoadOutcome { Kind = LoadKind.Fail, ErrorKind = errorKind, Text = message });
    }

    /// <summary>Fails the request with a <c>TypeError</c> (what a browser throws when a module cannot be fetched).</summary>
    /// <param name="message">The message.</param>
    /// <exception cref="InvalidOperationException">The request was already finished.</exception>
    public void Fail(string message) => Fail("TypeError", message);

    /// <summary>Fails the request with an error the host made (for example a <c>DOMException</c>). Replay needs the value to be data; another value marks the log as not replayable.</summary>
    /// <param name="error">The thrown value.</param>
    /// <exception cref="InvalidOperationException">The request was already finished.</exception>
    public void Fail(JsValue error) => Finish(new LoadOutcome { Kind = LoadKind.FailValue, Values = [error] });

    /// <summary>Fails the request with a .NET exception, as an <c>Error</c> naming the .NET type, as a host function that throws would.</summary>
    /// <param name="exception">The exception, usually from the host's fetch.</param>
    public void Fail(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        Finish(new LoadOutcome { Kind = LoadKind.Fail, ErrorKind = "Error", Text = exception.GetType().Name + ": " + exception.Message, Cause = exception });
    }

    private void Finish(LoadOutcome outcome)
    {
        if (Interlocked.Exchange(ref _finished, 1) != 0)
        {
            throw Faults.Usage(new InvalidOperationException("The load request for '" + Specifier + "' was already finished."));
        }

        if (InCall && Environment.CurrentManagedThreadId == _ownerThread)
        {
            outcome.Realize(Rec?.Engine, Realm);
            Tap?.Invoke(outcome);
            Deliver(outcome);
            return;
        }

        if (Rec?.Engine is { } engine)
        {
            engine.PostLoadCompletion(this, outcome);
        }
        else
        {
            Deliver(outcome);
        }
    }

    internal void Deliver(LoadOutcome outcome)
    {
        Volatile.Write(ref _delivered, 1);
        // The host may be inside one of its own callbacks here, where a fault of the engine would otherwise pass for its exception.
        try
        {
            OnOutcome?.Invoke(outcome);
        }
        catch (Exception e) when (Faults.IsUnexpected(e))
        {
            throw Faults.Wrap(e);
        }
    }

    internal bool MarkFinishedForReplay() => Interlocked.Exchange(ref _finished, 1) == 0;
}
