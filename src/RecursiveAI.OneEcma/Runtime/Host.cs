namespace RecursiveAI.OneEcma;

/// <summary>
/// A module the host resolved: a stable identity (used as the cache key and as the file name in reports) and its source text, or a syntax tree
/// the host built in memory together with the original text its spans point into (see <see cref="HostModule(string, Syntax.Program, Text.SourceText)"/>).
/// </summary>
/// <param name="Id">The resolved identity. Two specifiers resolving to the same Id share one module record.</param>
/// <param name="Source">The module source text. For a built tree, the original text its spans refer to.</param>
public sealed record HostModule(string Id, string Source)
{
    /// <summary>
    /// Creates a module from a syntax tree built with <see cref="Syntax.SyntaxFactory"/>. The engine validates the tree as it would parse text
    /// (scope analysis and every early error), and reports use <paramref name="original"/> for snippets, file names and positions.
    /// </summary>
    /// <param name="id">The resolved identity, as for the text form. Reports name the file by <paramref name="original"/>'s <see cref="Text.SourceText.Name"/>.</param>
    /// <param name="tree">A module tree: <see cref="Syntax.Program.IsModule"/> is true.</param>
    /// <param name="original">The text the tree's spans are offsets into, such as the TypeScript file the tree came from.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public HostModule(string id, Syntax.Program tree, Text.SourceText original)
        : this(id, (original ?? throw new ArgumentNullException(nameof(original))).Text)
    {
        Tree = tree ?? throw new ArgumentNullException(nameof(tree));
        OriginalSource = original;
    }

    /// <summary>
    /// Creates a module from a source prepared with <see cref="PreparedSource.Module(string, string, CancellationToken)"/>, so that engines do not parse it again. Its identity
    /// and text are those it was prepared with; a copy of this record with another <see cref="Id"/> or <see cref="Source"/> is parsed from the text.
    /// </summary>
    /// <param name="module">The prepared module. One with syntax errors fails to load with the report its text would give.</param>
    /// <exception cref="ArgumentNullException"><paramref name="module"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="module"/> is a classic script.</exception>
    public HostModule(PreparedSource module)
        : this((module ?? throw new ArgumentNullException(nameof(module))).Id, module.Source.Text)
    {
        if (!module.IsModule)
        {
            throw new ArgumentException("A classic script was given where a module is needed.", nameof(module));
        }

        Prepared = module;
    }

    /// <summary>The prepared module, or <see langword="null"/>.</summary>
    public PreparedSource? Prepared { get; init; }

    /// <summary>The syntax tree the host built, or <see langword="null"/> for a module given as text.</summary>
    public Syntax.Program? Tree { get; init; }

    /// <summary>For a built tree, the text its spans point into; <see langword="null"/> for a module given as text.</summary>
    public Text.SourceText? OriginalSource { get; init; }
}

/// <summary>
/// The only way the engine reaches the outside world. Everything nondeterministic or environmental crosses this
/// interface, so a recording host can log every value and a replaying host can feed them back.
/// </summary>
public interface IJsHost
{
    /// <summary>Milliseconds since the Unix epoch (Date.now, new Date()).</summary>
    double CurrentTimeMs();

    /// <summary>A monotonic clock in milliseconds, used for the wall-clock limit and performance.now.</summary>
    /// <remarks>
    /// It can be read on a thread other than the engine's: by a timer once <see cref="ScriptEngine.StopToken"/> has been asked for, and,
    /// with a <see cref="ScriptEngine.HostWorkReady"/> handler, while an <c>Atomics.waitAsync</c> with a timeout on shared memory is pending.
    /// </remarks>
    double MonotonicMs();

    /// <summary>A value in [0, 1) for Math.random.</summary>
    double NextRandom();

    /// <summary>
    /// The BCP 47 tag used when a locale is not given. The engine keeps the first answer until the host calls
    /// <see cref="ScriptEngine.ReloadHostDefaults"/>.
    /// </summary>
    string DefaultLocale { get; }

    /// <summary>
    /// The IANA time zone id used for local time. The engine keeps the first answer until the host calls
    /// <see cref="ScriptEngine.ReloadHostDefaults"/>.
    /// </summary>
    string TimeZoneId { get; }

    /// <summary>
    /// The offset of a time zone at one instant, for local time in <c>Date</c> and for Intl. The default reads the IANA time zone
    /// database embedded in the engine (tzdata 2025b), so the answer is the same on every machine; a host overrides it to supply its
    /// own rules (the operating system's, a newer release, a recorded table).
    /// </summary>
    /// <param name="zoneId">An IANA zone id such as <c>America/Chicago</c> (normally <see cref="TimeZoneId"/>).</param>
    /// <param name="epochMs">The instant, in milliseconds since the Unix epoch.</param>
    /// <param name="offsetMs">Milliseconds east of UTC at that instant.</param>
    /// <param name="isDaylight">Whether daylight saving time is in effect.</param>
    /// <returns>False when the zone is unknown. Local-time operations of <c>Date</c> then throw a <c>RangeError</c> naming the zone, rather than reading it as UTC.</returns>
    bool TryGetTimeZoneOffset(string zoneId, double epochMs, out int offsetMs, out bool isDaylight)
    {
        bool known = RecursiveAI.OneEcma.Intl.TzdbSource.Shared.TryGetOffset(zoneId, epochMs, out RecursiveAI.OneEcma.Intl.TimeZoneOffset o);
        offsetMs = o.OffsetMs;
        isDaylight = o.IsDaylight;
        return known;
    }

    /// <summary>
    /// The next or previous change of UTC offset of a time zone, for <c>Temporal.ZonedDateTime</c> (<c>getTimeZoneTransition</c>, and the
    /// search for the possible instants of a wall-clock time). The default derives the answer from <see cref="TryGetTimeZoneOffset"/> by
    /// sampling, so a host that supplies offsets already supplies transitions; a host with exact tzdata overrides this to answer directly.
    /// </summary>
    /// <param name="zoneId">An IANA zone id.</param>
    /// <param name="epochMs">The instant to search from, in milliseconds since the Unix epoch.</param>
    /// <param name="forward">True for the first transition strictly after <paramref name="epochMs"/>, false for the last strictly before it.</param>
    /// <param name="transitionMs">The instant the new offset applies from, in whole milliseconds; NaN when the zone has no such transition.</param>
    /// <returns>False when the zone is unknown.</returns>
    bool TryGetTimeZoneTransition(string zoneId, double epochMs, bool forward, out double transitionMs) =>
        RecursiveAI.OneEcma.Intl.TimeZoneTransitions.Find(this, zoneId, epochMs, forward, out transitionMs);

    /// <summary>
    /// Resolves a module specifier synchronously. <paramref name="referrerId"/> is the Id of the importing module, or null for
    /// <c>import()</c> from a script. Returns null when the module does not exist. This is what the default
    /// <see cref="HostLoadImportedModule"/> calls; a host that loads modules asynchronously, or makes JSON, CSS or other synthetic
    /// modules, overrides <see cref="HostLoadImportedModule"/> instead and need not implement this (the default finds no module).
    /// </summary>
    HostModule? ResolveModule(string specifier, string? referrerId, IReadOnlyDictionary<string, string> attributes) => null;

    /// <summary>
    /// HostLoadImportedModule (ECMA-262 16.2.1.10): the engine asks the host for the module a static <c>import</c>, <c>export … from</c> or
    /// <c>import()</c> names. The host finishes <paramref name="request"/> (FinishLoadingImportedModule) with a module, a synthetic module or
    /// an error, before returning or later from any thread, once its own fetch is done. A graph keeps loading, in the order the host
    /// finishes requests, and evaluates (top-level <c>await</c> included) when every module has arrived. The default calls
    /// <see cref="ResolveModule"/> and finishes at once. The host decides what attributes mean: a <c>type</c> of <c>json</c> or <c>css</c> is
    /// answered with <see cref="ModuleLoadRequest.CompleteJson"/> or <see cref="ModuleLoadRequest.CompleteSynthetic(string, JsValue)"/>, and a module of the
    /// wrong type with <see cref="ModuleLoadRequest.Fail(string)"/>. Specifiers and identities are the host's: the engine caches by
    /// <see cref="HostModule.Id"/>, so resolve to the same id every time for the same module.
    /// </summary>
    /// <param name="request">The request to finish.</param>
    void HostLoadImportedModule(ModuleLoadRequest request)
    {
        HostModule? module = ResolveModule(request.Specifier, request.ReferrerId, request.Attributes);
        if (module is null)
        {
            request.NotFound();
        }
        else
        {
            request.Complete(module);
        }
    }

    /// <summary>
    /// HostGetSupportedImportAttributes (ECMA-262 16.2.1.10): the attribute keys the host understands, normally <c>["type"]</c>. A request that uses another key
    /// is not given to the host: the import fails with a <c>TypeError</c> naming the attribute. Null (the default) accepts every key and passes it
    /// through, as the engine did before the hook existed.
    /// </summary>
    IReadOnlyList<string>? SupportedImportAttributes => null;

    /// <summary>
    /// HostGetImportMetaProperties (ECMA-262 13.3.12.1): the properties <c>import.meta</c> of the module with this id starts with, such as <c>url</c>
    /// and, for hosts that have one, a <c>resolve</c> function (make it with <see cref="JsRealm.NewFunction(string, int, HostFunction)"/> in <see cref="InitializeImportMeta"/>).
    /// They are created as ordinary data properties in this order, before <see cref="InitializeImportMeta"/> (HostFinalizeImportMeta) runs.
    /// Values that are data are recorded, so a replay sees the same <c>url</c>.
    /// </summary>
    /// <param name="moduleId">The <see cref="HostModule.Id"/> of the module.</param>
    /// <returns>Property names and values; empty by default.</returns>
    IReadOnlyList<KeyValuePair<string, JsValue>> GetImportMetaProperties(string moduleId) => [];

    /// <summary>
    /// HostEnsureCanCompileStrings (ECMA-262 19.2.1.2, 20.2.1.1.1): asked before <c>eval</c>, <c>new Function</c> and the other dynamic function
    /// constructors compile a string, so a host can enforce a content security policy. Return null to allow. Return a text to refuse: the
    /// call throws <c>EvalError</c> "Code generation from strings disallowed for this context", and the report names the text as the policy
    /// that refused it. Throw <see cref="JsException"/> to refuse with a different error (a <c>TypeError</c> from a trusted-types check, say).
    /// A refusal is recorded; an allowance costs the log nothing.
    /// </summary>
    /// <param name="request">What is about to be compiled.</param>
    /// <returns>Null to allow, or the policy text that refuses.</returns>
    string? EnsureCanCompileStrings(CompileStringsRequest request) => null;

    /// <summary>
    /// HostGetCodeForEval (ECMA-262 19.2.1.3): asked when <c>eval</c> is given an object, and for each object among the arguments of
    /// <c>Function</c>, <c>GeneratorFunction</c>, <c>AsyncFunction</c> and <c>AsyncGeneratorFunction</c>, left to right. A host with
    /// code-like objects (a web page's <c>TrustedScript</c>) returns the code; the engine then does not call the object's
    /// <c>toString</c>, and <see cref="EnsureCanCompileStrings"/> is asked with the object itself among the arguments. Null leaves
    /// <c>eval</c> to return the object, as for any value that is not a string, and a function constructor to convert it with ToString.
    /// </summary>
    /// <param name="argument">The object given to <c>eval</c> or to a function constructor.</param>
    /// <returns>The code, or null.</returns>
    string? GetCodeForEval(JsValue argument) => null;

    /// <summary>Receives text printed by the host-provided <c>print</c> function.</summary>
    void Print(string text);

    /// <summary>
    /// Called whenever a promise job is queued, in order; recording hosts log it. It may evaluate, call and run jobs. While the job
    /// is the resumption of an <c>await</c>, the function is still running, so nothing drains the queue: such a call returns with
    /// its jobs still queued, and they run at the next drain. (Loading a module runs the jobs it needs.)
    /// </summary>
    void JobEnqueued();

    /// <summary>Called when a promise is rejected with no handler (<paramref name="handled"/> false) and when a handler is added later (true).</summary>
    void PromiseRejectionTracker(JsObject promise, bool handled);

    /// <summary>Adds host properties to <c>import.meta</c> of the module with the given Id.</summary>
    void InitializeImportMeta(string moduleId, JsObject meta);

    /// <summary>
    /// Called at a weak-reference collection point (<c>$262.gc()</c> in the conformance host) with the ids of the
    /// WeakRef and FinalizationRegistry targets that were found unreachable and are now dead, ascending. Recording hosts
    /// log it. The default does nothing.
    /// </summary>
    /// <param name="ids">Creation-order ids of the dead weak targets.</param>
    void WeakTargetsCollected(IReadOnlyList<long> ids)
    {
    }

    /// <summary>
    /// Asked once the job queue has drained (the end of a macrotask) and the script has created a <c>WeakRef</c> or a
    /// <c>FinalizationRegistry</c> target at some point: whether to run a weak-reference collection point now. Until a collection point,
    /// every weak target is held strongly, so a long run that never reaches one keeps all of them alive; the host decides how often one
    /// is worth it, for example once enough has been allocated. A point never blocks on the whole heap
    /// and forces no collection of the young generations: targets are reclaimed by the runtime's own collections, or by a background collection
    /// the engine asks for once enough has been allocated, and are declared dead at a later point or by the <c>deref()</c> that finds them gone. The answer is recorded, so a replay reaches the same points
    /// whatever the live host would say. The default is false (collection points only where a script asks, as <c>$262.gc()</c> does).
    /// </summary>
    /// <returns>True to run a collection point; the engine then calls <see cref="WeakTargetsCollected"/> with the dead targets.</returns>
    bool WantsWeakCollection() => false;

    /// <summary>
    /// Called at a collection point that leaves weak targets alive once enough has been allocated since the last full collection
    /// (256 MiB, or twice what the heap then held, if that is more): old targets are only reclaimed by a full collection. The default
    /// asks the runtime for a background one. A host that manages collections itself, or that cannot afford the pause, overrides this,
    /// to do nothing or to collect when it is idle; targets then die when the runtime next collects the whole heap. Not recorded, since
    /// script sees only what a collection point declares dead. Not called in a process without concurrent collection.
    /// An implementation must not throw and must not call back into the engine.
    /// </summary>
    void CollectForWeakReferences() => GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false);

    /// <summary>
    /// Replay hook for <see cref="WeakTargetsCollected"/>: when a replaying host returns a list, the engine does not run
    /// the garbage collector at a collection point and treats exactly those ids as dead, so a recorded run reproduces.
    /// Returns null (the default) to let the collector decide.
    /// </summary>
    /// <returns>The recorded ids, or null.</returns>
    IReadOnlyList<long>? ReplayWeakCollection() => null;

    /// <summary>
    /// Called when a <c>deref()</c> between collection points finds that the runtime has reclaimed its target, which is dead from then on.
    /// Only a host that runs collection points (<see cref="WantsWeakCollection"/> or <c>$262.gc()</c>) sees it. Recording hosts log both
    /// numbers. The default does nothing.
    /// </summary>
    /// <param name="deref">Which <c>WeakRef.prototype.deref</c> call of the engine found it, counting from 1.</param>
    /// <param name="id">The creation-order id of the dead weak target.</param>
    void WeakTargetDerefCollected(long deref, long id)
    {
    }

    /// <summary>
    /// Replay hook for <see cref="WeakTargetDerefCollected"/>, asked at every <c>deref()</c> of a live target: true when the recorded
    /// run found this target dead at this call. The default is false.
    /// </summary>
    /// <param name="deref">The number of this <c>deref()</c> call.</param>
    /// <param name="id">The creation-order id of the target.</param>
    /// <returns>Whether the target is to be dead from this call on.</returns>
    bool ReplayWeakDeref(long deref, long id) => false;

    /// <summary>
    /// Whether <c>Atomics.wait</c> may suspend the running agent ([[CanBlock]], ECMA-262 9.7). Each engine is one agent, so each host answers
    /// for its own: a window's host returns false (<c>Atomics.wait</c> then throws a <c>TypeError</c>, as in a browser), a worker's returns true.
    /// On memory that never left the engine a permitted wait can only time out, at once and without sleeping; on a SharedArrayBuffer shared with
    /// another engine it blocks the thread until a notify, the timeout (on <see cref="MonotonicMs"/>), <see cref="ScriptEngine.Terminate"/> or a limit.
    /// <c>Atomics.waitAsync</c> never blocks and does not consult this. The default is true.
    /// </summary>
    bool CanBlock => true;
}
