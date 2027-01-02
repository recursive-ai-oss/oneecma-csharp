using System.Globalization;
using System.Runtime.ExceptionServices;
using RecursiveAI.OneEcma.Runtime;
using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Syntax;

namespace RecursiveAI.OneEcma;

/// <summary>A host function callable from script: receives <c>this</c> and the arguments, returns the result.</summary>
/// <param name="thisValue">The <c>this</c> value of the call.</param>
/// <param name="args">The arguments; read-only and valid only during the call.</param>
/// <returns>The call result; <see cref="JsValue.Undefined"/> for none.</returns>
public delegate JsValue HostFunction(JsValue thisValue, ReadOnlySpan<JsValue> args);

/// <summary>How the engine runs script: the same language, limits and reports either way.</summary>
public enum ExecutionMode
{
    /// <summary>
    /// The run keeps no bookkeeping for reports: bindings that nothing can capture live in the frame and the dispatch loop does no tracing.
    /// An uncaught error is explained afterwards by replaying the recorded run in <see cref="Friendly"/> mode, so its report is the one
    /// <see cref="Friendly"/> mode gives. Faster; the default.
    /// </summary>
    Fast,

    /// <summary>
    /// Every binding lives in an environment record and the run is built to be inspected. Slower than <see cref="Fast"/>; the replay that
    /// explains an error always runs this way.
    /// </summary>
    Friendly,
}

/// <summary>Settings for a <see cref="ScriptEngine"/>.</summary>
public sealed class ScriptEngineOptions
{
    /// <summary>
    /// How the engine runs script (see <see cref="ExecutionMode"/>). Values, exceptions, limits, <c>err.message</c>, <c>err.stack</c>, the record
    /// log and the reports are the same in both modes; only speed differs. Default <see cref="ExecutionMode.Fast"/>.
    /// </summary>
    public ExecutionMode Mode { get; set; } = ExecutionMode.Fast;

    /// <summary>
    /// When true (the default), fast mode compiles functions and loops that run often to IL, where the runtime supports dynamic code (not
    /// under NativeAOT). Nothing a script or a report can observe changes; only speed does.
    /// </summary>
    public bool CompileHotCode { get; set; } = true;

    /// <summary>Overrides how often code must run before it is compiled (0 keeps the default); tests compile everything at once.</summary>
    internal int CompileThreshold { get; set; }

    /// <summary>Overrides how often compiled code must go on being called before it gets its further forms (0 keeps the default).</summary>
    internal int HotThreshold { get; set; }

    /// <summary>Tests: about how many instructions of compiled code run between two forced ways out to the interpreter (0 keeps the default).</summary>
    internal int DeoptEvery { get; set; }

    /// <summary>The host the engine reaches the outside world through. Default: <see cref="DefaultHost"/> (system clock, no modules).</summary>
    public IJsHost? Host { get; set; }

    /// <summary>Resource limits. Default: <see cref="EngineLimits"/> defaults.</summary>
    public EngineLimits? Limits { get; set; }

    /// <summary>
    /// When true (the default, as in Node) a promise that is rejected and never handled by the time the job queue is empty ends the
    /// run with a <see cref="JsException"/> carrying the rejection reason; when false such rejections are ignored.
    /// </summary>
    public bool ThrowOnUnhandledRejection { get; set; } = true;

    /// <summary>
    /// When true, a call in tail position of strict code reuses the caller's frame (the proper tail calls ECMA-262 requires), so the
    /// caller no longer appears in <c>err.stack</c> or in reports. Default false, which keeps every frame, as V8 does.
    /// </summary>
    public bool ProperTailCalls { get; set; }

    /// <summary>
    /// Receives the record of the run: every clock reading, random number, host call result, module and entry call, in order
    /// (<see cref="RecordLog"/>). Default null: the engine keeps a log of its own, which <see cref="ScriptEngine.RecordLog"/> returns.
    /// </summary>
    public RecordLog? Log { get; set; }

    /// <summary>
    /// When true (the default), an uncaught script error is explained by replaying the run from its log with full tracing, which adds
    /// where values came from, "did you mean" suggestions and frame locals to <c>JsException.Report</c>. The normal run pays only for the log.
    /// The replay needs the same host functions: define them in <see cref="Configure"/> (or with <see cref="ScriptEngine.DefineGlobalFunction"/>,
    /// which the log remembers); when the replay cannot reproduce the failure the plain report is kept.
    /// </summary>
    public bool ExplainErrors { get; set; } = true;

    /// <summary>
    /// Called with the new engine after its realm exists, and again with the engine of a replay. Put the host setup that script
    /// depends on here (objects, functions, <c>[JsExport]</c> installs) so a replay rebuilds the same world.
    /// </summary>
    public Action<ScriptEngine>? Configure { get; set; }

    /// <summary>
    /// Makes the global object of the engine's main realm (ECMA-262 9.6 InitializeHostDefinedRealm), for a host whose global is a platform object
    /// such as a Window. Default null: an ordinary object. Like <see cref="Configure"/> it runs again for a replay, so it belongs in the world the host rebuilds.
    /// </summary>
    public JsGlobalFactory? CreateGlobal { get; set; }

    /// <summary>
    /// Makes the <c>err.message</c> of a platform object's wrong-receiver error say which member was called on what, as in
    /// <c>Illegal invocation: Node.prototype.appendChild called on an object that is not a Node</c>. Default false: the message is exactly
    /// <c>Illegal invocation</c>, as in Chrome, and only the report names the interface and member. A replay needs the same setting.
    /// </summary>
    public bool DetailedIllegalInvocation { get; set; }

    internal Recorder? ReplayRecorder { get; set; }

    internal bool TraceReplay { get; set; }

    /// <summary>Overrides the work budget of the explanation replay (0 keeps the default); tests use a small one.</summary>
    internal long TraceWorkBudget { get; set; }

    /// <summary>
    /// Lets a host follow who set asynchronous work in motion. The engine calls this whenever it sets up something that will run later, and
    /// makes the value it returns current (<see cref="ScriptEngine.JobContext"/>) while that runs: when a promise reaction is registered
    /// (<c>then</c>, <c>await</c>, and the engine's own reactions), when a promise is resolved with a thenable, when an async generator is
    /// asked for its next step, when an <c>import()</c> or module request is made, when a target is registered with a
    /// <c>FinalizationRegistry</c>, when a host function returns a task and when the host makes a promise. Default null: nothing is tracked.
    /// </summary>
    /// <remarks>
    /// The hook gets the realm that is running and is called on the engine's thread, with the script stack readable through
    /// <see cref="ScriptEngine.CaptureStack"/>. The stack is often empty (a continuation inside the engine), and
    /// <see cref="ScriptEngine.JobContext"/> then holds where the work came from, so a hook normally combines the two and never returns less
    /// than the current value. It must not run script or call into the engine otherwise: such a call throws <see cref="InvalidOperationException"/>.
    /// If the hook throws, the run ends with a <see cref="JsLimitException"/> of kind <see cref="LimitKind.JobContext"/>, which script cannot
    /// catch, and the work is discarded. A replay has no host and never calls the hook. This follows who scheduled work, not where the data
    /// it handles came from.
    /// </remarks>
    public Func<JsRealm, object?>? CaptureJobContext { get; set; }

    /// <summary>When true the global object gets the test-harness additions <c>print</c> and <c>$262</c>. Default false.</summary>
    public bool InstallTest262Host { get; set; }
}

/// <summary>
/// An ECMAScript engine instance: one agent with one realm, a job queue and resource limits. Instances are not thread-safe;
/// use one per thread. Errors leave as <see cref="JsException"/> or <see cref="JsLimitException"/>, each carrying a
/// <see cref="Diagnostic"/> in <c>Report</c>.
/// </summary>
public sealed partial class ScriptEngine
{
    /// <summary>The library version, as a constant so reading it needs no reflection.</summary>
    public const string Version = "1.8.0";

    /// <summary>The compile threshold of engines that do not set one; the test tools lower it to run everything compiled.</summary>
    /// <remarks>
    /// 3,000 was measured in a browser host against 10,000: an interactive benchmark whose pages each make their functions anew scored
    /// about 3% higher, for about 10% more .NET JIT time and 4% more peak memory. Many of its functions ran several thousand times in
    /// a page and never reached the higher count.
    /// </remarks>
    internal static int DefaultCompileThreshold = 3_000;

    /// <summary>
    /// The <see cref="AppContext"/> value with which an application replaces <see cref="DefaultCompileThreshold"/>, for measuring the trade
    /// on its own pages: a whole number from <see cref="MinCompileThresholdSetting"/> to <see cref="MaxCompileThresholdSetting"/>, set in
    /// the runtime configuration or by <see cref="AppContext.SetData"/>. Read when an engine is made.
    /// </summary>
    internal const string CompileThresholdSetting = "RecursiveAI.OneEcma.CompileThreshold";

    internal const int MinCompileThresholdSetting = 100;

    internal const int MaxCompileThresholdSetting = 1_000_000;

    /// <summary>The threshold a value of <see cref="CompileThresholdSetting"/> asks for; <see cref="DefaultCompileThreshold"/> when absent or not valid.</summary>
    internal static int CompileThresholdFrom(object? setting) =>
        WholeNumber(setting, MinCompileThresholdSetting, MaxCompileThresholdSetting) ?? DefaultCompileThreshold;

    /// <summary>The number an <see cref="AppContext"/> value holds, if it is a whole number in the range.</summary>
    private static int? WholeNumber(object? setting, int min, int max)
    {
        // The runtime configuration hands values over as strings, SetData as whatever it was given.
        int? number = setting switch
        {
            int value => value,
            string text when int.TryParse(text, NumberStyles.None, NumberFormatInfo.InvariantInfo, out int parsed) => parsed,
            _ => null,
        };
        return number >= min && number <= max ? number : null;
    }

    /// <summary>The count after which compiled code gets its further forms, for engines that do not set one; 0: <see cref="HotFactor"/>, or what <see cref="HotFactorSetting"/> says, times their compile threshold.</summary>
    internal static int DefaultHotThreshold;

    /// <summary>
    /// How many times the compile threshold compiled code must go on being called to get its further forms. Chosen on page scripts: with
    /// 1 and 2 a page's busiest functions get there while it loads, and the runtime compiles their further forms in its first run; from
    /// 3 on a first run compiles about what it did with the plain forms alone, and with 5 a warm page waits noticeably longer for them.
    /// </summary>
    internal const int HotFactor = 3;

    /// <summary>
    /// The <see cref="AppContext"/> value with which an application replaces <see cref="HotFactor"/>, for measuring the trade on its own
    /// pages: a whole number from 1 to <see cref="MaxHotFactor"/>, set in the runtime configuration or by <see cref="AppContext.SetData"/>.
    /// Read when an engine is made.
    /// </summary>
    internal const string HotFactorSetting = "RecursiveAI.OneEcma.FurtherFormsFactor";

    internal const int MaxHotFactor = 100;

    /// <summary>The factor a value of <see cref="HotFactorSetting"/> asks for; <see cref="HotFactor"/> when absent or not valid.</summary>
    internal static int HotFactorFrom(object? setting) => WholeNumber(setting, 1, MaxHotFactor) ?? HotFactor;

    /// <summary><see cref="ScriptEngineOptions.DeoptEvery"/> for engines that do not set it; 0: no way out is forced. Set by test tools.</summary>
    internal static int DefaultDeoptEvery;

    /// <summary>Off in the test tools: compiled code then runs from the moment the threshold is reached.</summary>
    internal static bool DefaultCompileInBackground = true;

    private readonly Agent _agent;
    private readonly bool _throwOnUnhandled;
    private readonly Realm _realm;
    private readonly ScriptEngineOptions? _options;

    internal bool DetailedIllegalInvocation => _options?.DetailedIllegalInvocation ?? false;
    private readonly Recorder _recorder;

    /// <summary>The record of this engine's run so far (see <see cref="ScriptEngineOptions.Log"/>).</summary>
    public RecordLog RecordLog => _recorder.Log;

    /// <summary>
    /// The host's context of the work that is running, one value for the engine and all its realms: what
    /// <see cref="ScriptEngineOptions.CaptureJobContext"/> returned when the running job was set up. Script cannot see it.
    /// </summary>
    /// <remarks>
    /// The host may set it, for example around an entry call; work set up during that call is captured while it is current. The previous
    /// value comes back when a job or an outermost entry call ends, however it ends, so a value a host function sets does not outlive it.
    /// Continuations of an asynchronous host method, and work run inside <see cref="AsyncStackContext.Enter"/>, read the context of the
    /// script call that started them; that takes precedence over a value set before an entry call, not over one set here afterwards.
    /// Without a hook it is null. A replay has no context: it reads null and setting it does nothing.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Set without a hook, from inside the hook, or while another thread is in the engine.</exception>
    public object? JobContext
    {
        get => _agent.JobContextHook is not null && HostFlow.TryFind(_agent, out object? flowed) ? flowed : _agent.JobContext;
        set
        {
            CheckThread();
            if (_recorder.Replaying)
            {
                // A replay has no host to track: set-up code that sets a context (Configure) has nothing to set.
                return;
            }

            _agent.ThrowIfAsking();
            if (_agent.JobContextHook is null || _agent.CapturingJobContext)
            {
                throw Faults.Usage(new InvalidOperationException(_agent.CapturingJobContext
                    ? "The job context hook returns the context; it must not set it."
                    : "Set ScriptEngineOptions.CaptureJobContext to track a job context."));
            }

            HostFlow.Forget(_agent);
            _agent.JobContext = value;
        }
    }

    /// <summary>Creates an engine with the default host and limits.</summary>
    public ScriptEngine()
        : this(null)
    {
    }

    /// <summary>Creates an engine.</summary>
    /// <param name="options">Host, limits and switches; <see langword="null"/> means all defaults.</param>
    public ScriptEngine(ScriptEngineOptions? options)
    {
        _options = options;
        _recorder = options?.ReplayRecorder ?? new Recorder(options?.Log ?? new RecordLog(), null);
        _recorder.Engine = this;
        _agent = new Agent(new LoggedHost(new MarkingHost(options?.Host ?? new DefaultHost()), _recorder), options?.Limits ?? new EngineLimits()) { InstallTest262Host = options?.InstallTest262Host ?? false, ProperTailCalls = options?.ProperTailCalls ?? false, Recorder = _recorder };
        if (_agent.Limits.BoundWrapperChains)
        {
            _agent.Retention = new WrapperRetention(this);
        }

        if (_recorder.Replaying)
        {
            _agent.Alarm.Ring();
        }

        if (options?.TraceReplay == true)
        {
            _agent.Trace = new TraceState(options.TraceWorkBudget);
        }
        else
        {
            _agent.FastMode = (options?.Mode ?? ExecutionMode.Fast) == ExecutionMode.Fast;
            if (_agent.FastMode && (options?.CompileHotCode ?? true) && System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported)
            {
                _agent.CompileThreshold = options?.CompileThreshold is > 0 and int threshold ? threshold
                    : CompileThresholdFrom(AppContext.GetData(CompileThresholdSetting));
                _agent.CompileInBackground = DefaultCompileInBackground && options?.CompileThreshold is not > 0;
                _agent.Opt = RecursiveAI.OneEcma.Jit.Opt.OptSettings.ForNewEngine();
                _agent.HotThreshold = options?.HotThreshold is > 0 and int hot ? hot
                    : DefaultHotThreshold > 0 ? DefaultHotThreshold
                    : (int)Math.Min(int.MaxValue, (long)HotFactorFrom(AppContext.GetData(HotFactorSetting)) * _agent.CompileThreshold);
                _agent.DeoptEvery = options?.DeoptEvery is > 0 and int every ? every : DefaultDeoptEvery;
            }
        }

        _agent.Engine = this;
        _throwOnUnhandled = options?.ThrowOnUnhandledRejection ?? true;
        var jobHost = options?.Host as IJsJobQueueHost;
        if (_recorder.Replaying ? _recorder.OwnsJobs : jobHost is not null)
        {
            // The host owns the event loop: it is told through the log, so a replay has no host and still holds jobs for the log to run.
            var jobs = new LoggedJobs(this, _recorder, jobHost);
            _agent.JobHost = jobs;
            _tracksRejections = jobs.Tracks;
            if (_recorder.Replaying)
            {
                // The log's first event, read here so that what Configure does meets the events it wrote.
                if (_recorder.Reader!.Peek == LogTag.Config)
                {
                    _recorder.Reader.Tag();
                    _recorder.Reader.Next();
                }
            }
            else
            {
                _recorder.Log.Tag(LogTag.Config);
                _recorder.Log.Byte((byte)(1 | (_tracksRejections ? 2 : 0)));
            }
        }

        Agent? old = Agent.Enter(_agent);
        try
        {
            JsGlobalFactory? createGlobal = options?.CreateGlobal;
            _realm = Realm.Create(_agent, createGlobal is null ? null : rr =>
            {
                JsRealm host = HostRealmFor(rr);
                host.BeginHostDefined();
                return createGlobal(host);
            });
            _agent.Realm = _realm;
            _realm.HostRealm?.MarkReady();
        }
        finally
        {
            Agent.Leave(old);
        }

        _mainRealm = HostRealmFor(_realm);
        if (options?.CaptureJobContext is { } capture && !_recorder.Replaying)
        {
            _agent.JobContextHook = () => capture(JsRealmOf(_agent.Realm) ?? _mainRealm);
        }

        // The global object is reachable from .NET without any call, so it has the first number.
        _recorder.Number(_realm.Global);
        _configuring = true;
        try
        {
            options?.Configure?.Invoke(this);
        }
        finally
        {
            _configuring = false;
        }

        // A replay sets its engine up in the same way, so what setting up counted is the same there.
        if (_recorder.EntryCount == 0)
        {
            _agent.NoteLoggedCounts();
        }
    }

    /// <summary>The engine's realm, for the tests that look at which built-ins exist.</summary>
    internal Realm RealmForTests => _realm;

    private readonly bool _tracksRejections;

    /// <summary>The global object of the engine's realm.</summary>
    public JsObject Global => _realm.Global;

    /// <summary>Runs a classic script, then drains the job queue (promise reactions, async continuations).</summary>
    /// <param name="source">The script text.</param>
    /// <param name="fileName">The name reports and <c>err.stack</c> use for the script.</param>
    /// <param name="cancellationToken">Cancels the run; the call then throws <see cref="OperationCanceledException"/>.</param>
    /// <returns>The completion value of the script.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsException">The script has a syntax error or threw; <see cref="JsException.Report"/> explains it.</exception>
    /// <exception cref="JsLimitException">A resource limit ended the run.</exception>
    /// <exception cref="JsInternalException">A fault of the engine; see <see cref="HasFaulted"/>.</exception>
    public JsValue Evaluate(string source, string fileName = "<anonymous>", CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (_active > 0 && !_configuring)
        {
            // Called from a host function, or from host code the engine resumed: an operation of the log, not an entry of its own.
            return HostOp(OpKind.Eval, new OpArgs { S1 = source, S2 = fileName }, cancellationToken);
        }

        return Entry(LogTag.Eval, source, fileName, () => EvaluateIn(_realm, source, fileName, cancellationToken));
    }

    /// <summary>
    /// Runs a prepared classic script, then drains the job queue. It is <see cref="Evaluate(string, string, CancellationToken)"/> for the
    /// script's text and name, without the parse; the record log holds the text, so a replay needs no prepared source.
    /// </summary>
    /// <param name="script">The script, from <see cref="PreparedSource.Script(string, string, CancellationToken)"/>. Other engines may be running it at the same time.</param>
    /// <param name="cancellationToken">Cancels the run; the call then throws <see cref="OperationCanceledException"/>.</param>
    /// <returns>The completion value of the script.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="script"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="script"/> is a module.</exception>
    /// <exception cref="JsException">The script has a syntax error or threw; <see cref="JsException.Report"/> explains it.</exception>
    /// <exception cref="JsLimitException">A resource limit ended the run.</exception>
    /// <exception cref="JsInternalException">A fault of the engine; see <see cref="HasFaulted"/>.</exception>
    public JsValue Evaluate(PreparedSource script, CancellationToken cancellationToken = default)
    {
        ThrowIfNotScript(script);
        if (_active > 0 && !_configuring)
        {
            return HostOp(OpKind.Eval, new OpArgs { S1 = script.Source.Text, S2 = script.Source.Key, Prepared = script }, cancellationToken);
        }

        return Entry(LogTag.Eval, script.Source.Text, script.Source.Key, () => EvaluateIn(_realm, script.Source.Text, script.Source.Name, cancellationToken, script));
    }

    private static void ThrowIfNotScript(PreparedSource script)
    {
        ArgumentNullException.ThrowIfNull(script);
        if (script.IsModule)
        {
            throw Faults.Usage(new ArgumentException("A module is run by importing it: the host returns it as a HostModule.", nameof(script)));
        }
    }

    internal JsValue EvaluateIn(Realm realm, string source, string fileName, CancellationToken cancellationToken, PreparedSource? prepared = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        // Closures here and in Evaluate, not a tuple of state: a generic method over a tuple holding framework structs is not
        // compiled ahead of time, so every process would compile it again.
        return Guard(() =>
        {
            ParseResult? pr = prepared?.Parsed;
            if (pr is null)
            {
                var options = new ParseOptions { FileName = fileName, LazyBodies = true, NoteKeptBodies = true, LazySourceMinLength = _agent.TreeThreshold(source.Length) };
                // A replay has no prepared source: the name in the log says where the text stood.
                Text.SourceText? placed = prepared?.Source ?? (_recorder.Replaying ? Text.SourceText.FromKey(source, fileName) : null);
                pr = placed is null ? JsParser.Parse(source, options) : JsParser.Parse(placed, options);
            }

            if (pr.HasErrors)
            {
                throw SyntaxFailure(pr.Diagnostics[0]);
            }

            _agent.Sources[pr.Source.Key] = pr.Source;
            FunctionCode code = Compiler.CompileScript(pr);
            var frame = new Frame(code, realm) { Env = null, This = JsValue.FromObject(realm.GlobalThis) };
            JsValue v = Vm.RunEntry(_agent, frame);
            DrainJobs();
            return v;
        }, cancellationToken, realm);
    }

    /// <summary>
    /// Runs <paramref name="source"/> as the body of an anonymous async function (ECMA-262 <c>AsyncFunctionBody</c>, as <c>new AsyncFunction(body)</c> parses it)
    /// and returns the promise it completes, after draining the job queue. <c>await</c> and <c>return</c> work at the top level, the value
    /// of <c>return</c> fulfils the promise, and a thrown error rejects it. Line and column numbers in reports and in <c>err.stack</c> are those of
    /// <paramref name="source"/> itself, with no wrapper and no source map.
    /// </summary>
    /// <remarks>
    /// Every declaration (<c>let</c>, <c>const</c>, <c>var</c>, <c>function</c>, <c>class</c>) is local to the call, so two calls never collide and nothing is added
    /// to the global object. Free names resolve against the global object, <c>this</c> is the global object, and the body is sloppy unless it begins with
    /// <c>"use strict"</c>. The call is recorded and replayed like <see cref="Evaluate(string, string, CancellationToken)"/>, so an uncaught rejection is explained the same way.
    /// With <see cref="ScriptEngineOptions.ThrowOnUnhandledRejection"/> (the default), a rejection nobody handled by the time the queue is empty is
    /// thrown as a <see cref="JsException"/> instead of being returned. The returned promise is still pending when the body waits on a host task that has
    /// not finished; the host settles it by calling <see cref="RunJobs"/> as host work completes. Use <see cref="CheckAsyncBody"/> to find every syntax error without running.
    /// </remarks>
    /// <param name="source">The body text.</param>
    /// <param name="fileName">The name reports and <c>err.stack</c> use for the code.</param>
    /// <param name="cancellationToken">Cancels the run; the call then throws <see cref="OperationCanceledException"/>.</param>
    /// <returns>The promise for the body's completion (fulfilled with the <c>return</c> value, or undefined).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> or <paramref name="fileName"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsException">The body has a syntax error, or threw or rejected without being handled; <see cref="JsException.Report"/> explains it.</exception>
    /// <exception cref="JsLimitException">A resource limit ended the run.</exception>
    /// <exception cref="JsInternalException">A fault of the engine; see <see cref="HasFaulted"/>.</exception>
    public JsValue EvaluateAsyncBody(string source, string fileName = "<anonymous>", CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(fileName);
        return Entry(LogTag.AsyncBody, source, fileName, () => Guard(() =>
        {
            ParseResult pr = JsParser.Parse(source, new ParseOptions { Goal = ParseGoal.AsyncFunctionBody, FileName = fileName, LazyBodies = true, NoteKeptBodies = true, LazySourceMinLength = _agent.TreeThreshold(source.Length) });
            if (pr.HasErrors)
            {
                throw SyntaxFailure(pr.Diagnostics[0]);
            }

            _agent.Sources[fileName] = pr.Source;
            FunctionCode code = Compiler.CompileAsyncBody(pr);
            var frame = new Frame(code, _realm) { Env = null, This = JsValue.FromObject(_realm.GlobalThis) };
            JsValue fn = Vm.RunEntry(_agent, frame);
            if (fn.Ref is ScriptFunction sf)
            {
                sf.Code.IsBody = true;
            }

            JsValue promise = Ops.Call(fn, JsValue.FromObject(_realm.GlobalThis), []);
            DrainJobs();
            return promise;
        }, cancellationToken));
    }

    /// <summary>Loads, links and evaluates the module the host resolves for <paramref name="specifier"/>, then drains the job queue.</summary>
    /// <param name="specifier">The module specifier, loaded through <see cref="IJsHost.HostLoadImportedModule"/> (by default <see cref="IJsHost.ResolveModule"/>) with no referrer.</param>
    /// <param name="cancellationToken">Cancels the run.</param>
    /// <returns>The module namespace object.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="specifier"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsException">The module is missing, has an error, or its evaluation threw.</exception>
    /// <exception cref="JsLimitException">A resource limit ended the run.</exception>
    /// <exception cref="JsInternalException">A fault of the engine; see <see cref="HasFaulted"/>.</exception>
    public JsValue EvaluateModule(string specifier, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(specifier);
        return Entry(LogTag.Module, specifier, null, () => Guard(() =>
        {
            PromiseObject p = BeginImport(specifier);
            _agent.RunJobs();
            if (p.State == 2)
            {
                p.IsHandled = true;
                throw new JsException(p.Result) { Site = p.RejectedAt };
            }

            if (p.State == 0)
            {
                throw Errors.Make("Error", _pendingHostOps > 0
                    ? "Module loading did not finish: the host has not finished loading every module, so use ImportModule or EvaluateModuleAsync"
                    : "Module evaluation did not finish: it is waiting on a promise that never settles");
            }

            return p.Result;
        }, cancellationToken));
    }

    /// <summary>Runs queued promise jobs until the queue is empty.</summary>
    /// <param name="cancellationToken">Cancels the run.</param>
    /// <exception cref="JsException">A job threw outside any promise.</exception>
    /// <exception cref="JsLimitException">A resource limit ended the run.</exception>
    /// <exception cref="JsInternalException">A fault of the engine; see <see cref="HasFaulted"/>.</exception>
    public void RunJobs(CancellationToken cancellationToken = default)
        // No closures: a host's event loop comes through here on every turn.
        => Entry(LogTag.Jobs, null, null, (Engine: this, Token: cancellationToken), static run => run.Engine.Guard(run.Engine, static engine =>
        {
            engine.DrainJobs();
            return default(JsValue);
        }, run.Token));

    private void ThrowIfCapturing()
    {
        if (_agent.CapturingJobContext)
        {
            throw Faults.Usage(new InvalidOperationException("The job context hook must not run script or call into the engine."));
        }
    }

    private void DrainJobs()
    {
        // Left for the next drain, rejections included: a queued job may still handle them.
        if (_agent.QueuingAwait)
        {
            return;
        }

        _agent.RunJobs();
        List<PromiseObject> pending = _agent.UnhandledRejections;
        PromiseObject? first = pending.Find(static p => !p.IsHandled);
        pending.Clear();
        if (first is not null && _throwOnUnhandled && !_tracksRejections)
        {
            first.IsHandled = true;
            throw new JsException(first.Result) { Site = first.RejectedAt };
        }
    }

    /// <summary>Calls a function value.</summary>
    /// <param name="function">The function; anything else throws a TypeError.</param>
    /// <param name="thisValue">The <c>this</c> value.</param>
    /// <param name="args">The arguments.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The function result.</returns>
    /// <exception cref="JsException">The function threw.</exception>
    /// <exception cref="JsLimitException">A resource limit ended the run.</exception>
    /// <exception cref="JsInternalException">A fault of the engine; see <see cref="HasFaulted"/>.</exception>
    public JsValue Call(JsValue function, JsValue thisValue, ReadOnlySpan<JsValue> args = default, CancellationToken cancellationToken = default)
    {
        JsValue[] copy = RentArgs(args);
        try
        {
            return CallFromHost(null, function, thisValue, copy, cancellationToken);
        }
        finally
        {
            ReturnArgs(copy);
        }
    }

    /// <summary>Reads a property of an object (a property get, so getters run).</summary>
    /// <param name="target">The object.</param>
    /// <param name="name">The property name.</param>
    /// <returns>The property value, or undefined.</returns>
    /// <exception cref="JsException">A getter threw.</exception>
    public JsValue GetProperty(JsObject target, string name)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(name);
        return HostOp(OpKind.Get, new OpArgs { A = JsValue.FromObject(target), S1 = name });
    }

    /// <summary>Writes a property of an object (a property set, sloppy semantics: a refused write is ignored).</summary>
    /// <param name="target">The object.</param>
    /// <param name="name">The property name.</param>
    /// <param name="value">The value.</param>
    /// <exception cref="JsException">A setter threw.</exception>
    public void SetProperty(JsObject target, string name, JsValue value)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(name);
        HostOp(OpKind.Set, new OpArgs { A = JsValue.FromObject(target), S1 = name, B = value });
    }

    /// <summary>Defines a global function backed by a host callback. A .NET exception thrown by the callback reaches script as an <c>Error</c> naming the .NET type.</summary>
    /// <param name="name">The global name.</param>
    /// <param name="length">The function's <c>length</c>.</param>
    /// <param name="function">The callback.</param>
    public void DefineGlobalFunction(string name, int length, HostFunction function)
    {
        ThrowIfCapturing();
        _agent.ThrowIfAsking();
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(function);
        if (_recorder.Replaying)
        {
            // The replay rebuilds this function from the log; skip its record, and any call of it is answered from the log.
            if (_recorder.Reader!.Peek == LogTag.DefineFn && _recorder.Reader.PeekStringAfterTag() == name)
            {
                _recorder.Reader.Tag();
                _recorder.Reader.Str();
                _recorder.Reader.Varint();
            }
        }
        else
        {
            _recorder.Log.Tag(LogTag.DefineFn);
            _recorder.Log.Str(name);
            _recorder.Log.Varint((ulong)Math.Max(0, length));
        }

        var f = _realm.Fn(name, length, HostCalls.Wrap(function, name));
        _realm.Global.DefineDirect(name, JsValue.FromObject(f), PropFlags.Hidden);
    }

    /// <summary>Converts a value to its <c>String(value)</c> text (symbols print as <c>Symbol(desc)</c>; conversion errors propagate).</summary>
    /// <param name="value">The value.</param>
    /// <returns>The text.</returns>
    /// <exception cref="JsException">A <c>toString</c> or <c>valueOf</c> threw.</exception>
    public string ToDisplayString(JsValue value)
        => value.Ref is string plain ? plain : ToDisplayStringSlow(value);

    // Apart from the caller so that the closure the guarded path needs is not allocated for a string, the common argument of a host call.
    private string ToDisplayStringSlow(JsValue value)
        => value.IsObject
            ? HostOp(OpKind.ToStr, new OpArgs { A = value }).AsString
            : Guard(value, static v => JsValue.FromString(v.IsSymbol ? ((JsSymbol)v.Ref!).ToString() : Ops.ToStr(v)), default).AsString;

    private JsException SyntaxFailure(Diagnostic d)
    {
        Agent? old = Agent.Enter(_agent);
        try
        {
            var ex = Errors.Syntax(d.Headline);
            ex.Report = d;
            return ex;
        }
        finally
        {
            Agent.Leave(old);
        }
    }

    private int _active;

    /// <summary>True while an entry call is running.</summary>
    internal bool Running => _active > 0;

    // The managed thread that is inside the engine now, or 0 while it is idle. An idle engine may be entered from any thread;
    // entering claims it with one compare-exchange until the outermost call ends, so only true concurrent use is refused.
    private int _ownerThread;

    private InvalidOperationException Concurrent() => new("This ScriptEngine is in use on another thread (managed thread " + Volatile.Read(ref _ownerThread).ToString(System.Globalization.NumberFormatInfo.InvariantInfo) + "). An engine runs one call at a time; wait for that call to finish, or use one engine per thread.");

    /// <summary>Throws when another thread is inside the engine now. An idle engine passes from any thread.</summary>
    internal void CheckThread()
    {
        int owner = Volatile.Read(ref _ownerThread);
        if (owner != 0 && owner != Environment.CurrentManagedThreadId)
        {
            throw Concurrent();
        }
    }

    /// <summary>
    /// True once a fault of the engine (<see cref="JsInternalException"/>) has left a call on this engine, even one a host function caught. The engine
    /// still accepts calls, but what the interrupted run had changed is only partly changed and the engine's internal state cannot be
    /// vouched for: discard it as soon as the host can.
    /// </summary>
    public bool HasFaulted { get; private set; }

    /// <summary>For an exception filter: true for a fault that still has to be typed. Notes every fault that passes.</summary>
    private bool NoteFault(Exception e)
    {
        // A damaged log is the replay's to report.
        bool raw = Faults.IsUnexpected(e) && !(e is FormatException && _recorder.Replaying);
        HasFaulted |= raw || e is JsInternalException;
        return raw;
    }

    /// <summary>For the handler around an outermost call: everything that is not a script error, a limit or a cancellation.</summary>
    private bool LeavesAsAnother(Exception e)
    {
        HasFaulted |= e is JsInternalException;
        return e is not (JsException or JsLimitException or JsInternalException or OperationCanceledException or ReplayDivergedException)
            && !(e is FormatException && _recorder.Replaying);
    }

    // At the end of an entry call or an event loop. A cancellation whose callback has not run yet fires the tokens here, before the
    // registration that would have run it is dropped.
    private void EndStopScopes(CancellationToken token)
    {
        if (_agent.Stop is null)
        {
            return;
        }

        if (token.IsCancellationRequested)
        {
            _agent.FireStop(StopCause.Cancel);
        }

        if (_active == 0)
        {
            _agent.StopRunEnded();
        }
    }

    /// <summary>The token of the latest entry call, so the replay that explains its failure stops when the host cancels.</summary>
    private CancellationToken _entryToken;

    // A call into the engine from code the engine is running: what leaves it is thrown anew here (see Unwind). A fault is typed on
    // the way, so that the host function it passes through does not turn it into an error script can catch.
    private T Reenter<T, TState>(TState state, Func<TState, T> body)
    {
        ExceptionDispatchInfo held;
        try
        {
            return body(state);
        }
        catch (Exception e) when (NoteFault(e))
        {
            held = Unwind.Hold(Faults.Wrap(e));
        }
        catch (Exception e)
        {
            held = Unwind.Hold(e);
        }

        held.Throw();
        return default!;
    }

    internal T Guard<T>(Func<T> body, CancellationToken token, Realm? realm = null) => Guard(body, static f => f(), token, realm);

    /// <summary>The same with the body's inputs passed in <paramref name="state"/>, so a call needs no closure.</summary>
    internal T Guard<T, TState>(TState state, Func<TState, T> body, CancellationToken token, Realm? realm = null)
    {
        ThrowIfCapturing();
        int me = Environment.CurrentManagedThreadId;
        int owner = Interlocked.CompareExchange(ref _ownerThread, me, 0);
        if (owner != 0)
        {
            if (owner != me)
            {
                throw Concurrent();
            }

            // Re-entered from a host callback: the outer call owns the agent state, limits and error reporting.
            if (_agent.JobContextHook is null || !HostFlow.TryFind(_agent, out object? flowed))
            {
                return Reenter(state, body);
            }

            using Agent.JobContextScope flow = _agent.EnterJobContext(flowed);
            return Reenter(state, body);
        }

        _active++;
        bool counted = _hostWorkReady is not null && BeginCall();
        Agent.NoteStackEntry();
        _entryToken = token;
        Agent? old = Agent.Enter(_agent);
        _agent.SetCancellation(token);
        using CancellationTokenRegistration ring = token.CanBeCanceled ? token.UnsafeRegister(static s => ((Agent)s!).TokenCancelled(), _agent) : default;
        _agent.Frame = null;
        _agent.CurrentNative = null;
        _agent.CallDepth = 0;
        _agent.ResetFreeRoom();
        _agent.NativeDepth = 0;
        _agent.Realm = realm ?? _realm;

        // Disposed after the handlers below, so an error is described under the context of the entry call.
        using Agent.JobContextScope context = _agent.EnterEntryContext();
        try
        {
            try
            {
                _agent.CheckStop();

                // Built-in calls and stop checks are numbered within the entry call, so that what the host does between entry calls,
                // which a replay does not do, does not move the numbers.
                _agent.StartEntryNumbering();
                return body(state);
            }
            catch (JsException e)
            {
                e.MapThrowSite(_agent);
                e.Report ??= ErrorReport.ForException(e);
                if (e.InnerException is null && HostErrors.CauseOf(e.Value) is Exception cause)
                {
                    // A .NET exception became this script error at the host boundary; hand it back to C# as the inner exception.
                    var wrapped = new JsException(e.Value, cause) { Report = e.Report, Site = e.Site };
                    wrapped.MapThrowSite(_agent);
                    throw wrapped;
                }

                throw;
            }
            catch (JsLimitException e) when (e.Kind == LimitKind.Cancelled)
            {
                _agent.NoteRunEndedByLimit();
                throw new OperationCanceledException(e.Message, e, token);
            }
            catch (JsLimitException e)
            {
                _agent.NoteRunEndedByLimit();
                if (e.Kind == LimitKind.Terminated)
                {
                    EndStoppedRun(e);
                }

                e.Report ??= ErrorReport.ForLimit(e);
                throw;
            }
            catch (OutOfMemoryException)
            {
                // An allocation no charge covered failed: the run ends as a memory limit, with a report, as any other.
                _agent.NoteRunEndedByLimit();
                JsLimitException limit = _agent.MemoryExhausted();
                limit.JobContext = null; // the work that asked for the memory has been left
                limit.Report ??= ErrorReport.ForLimit(limit);
                throw limit;
            }
        }
        catch (Exception e) when (LeavesAsAnother(e))
        {
            // Around the handlers above, so that a fault met while describing an error comes out typed too.
            InvalidOperationException surfaced = Faults.Surface(e);
            HasFaulted |= surfaced is JsInternalException;
            throw surfaced;
        }
        finally
        {
            _active--;
            if (_active == 0)
            {
                // What was cut short concerns the events of this run only.
                _recorder.CutShort = false;
                _recorder.CutHere = false;

                // What the calls learnt about the stack holds for this thread only; the next entry may be on another.
                _agent.ForgetStackStop();

                // Once per function: the list holds only what was compiled around since the last time.
                if (_agent.UncalledWithBodies is { } uncalled)
                {
                    _agent.UncalledWithBodies = null;
                    Compiler.DropBodies(uncalled);
                }
            }

            EndRealmUse();
            EndStopScopes(token);
            _agent.SetCancellation(default);
            Agent.Leave(old);
            Volatile.Write(ref _ownerThread, 0);
            if (counted || _hostWorkReady is not null)
            {
                EndCall(counted);
            }
        }
    }

    // The killed run's pending jobs must not resume the runaway chain at the next checkpoint, unless the host asked to keep them.
    // Which it asked does not follow from anything else in the log, so a kept queue is marked there.
    private void EndStoppedRun(JsLimitException stop)
    {
        if (_recorder.Reader is { } reader)
        {
            // A host function that the limit ended wrote the engine's counts ahead of the mark.
            _agent.ReplayCutStates(reader);
            if (reader.Peek == LogTag.JobsKept)
            {
                reader.Tag();
                return;
            }
        }
        else if (stop.KeepsJobs && !_agent.IsTerminated)
        {
            if (_recorder.Log.IsReplayable)
            {
                _recorder.Log.Tag(LogTag.JobsKept);
            }

            return;
        }

        _agent.DropJobs();
    }

    /// <summary>Parses a script and reports its syntax and early errors without running it.</summary>
    /// <param name="source">The script text.</param>
    /// <param name="options">Parse options; <see langword="null"/> means a sloppy classic script named <c>&lt;anonymous&gt;</c>.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <returns>Every error found; an empty list when the source is valid.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public static IReadOnlyList<Diagnostic> Check(string source, ParseOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        return JsParser.Parse(source, options, cancellationToken).Diagnostics;
    }

    /// <summary>
    /// Like <see cref="Check(string, ParseOptions?, CancellationToken)"/>, but when the source does not parse it tries the syntax-only repairs of the repair table. Off unless
    /// called; see <see cref="SyntaxRepair.Repair(string, ParseOptions?, RepairOptions?, CancellationToken)"/> for the rules.
    /// </summary>
    /// <param name="source">The script text.</param>
    /// <param name="options">Parse options; <see langword="null"/> means a sloppy classic script named <c>&lt;anonymous&gt;</c>.</param>
    /// <param name="repair">Repair limits; <see langword="null"/> means the defaults.</param>
    /// <param name="cancellationToken">Cancels the repair.</param>
    /// <returns>The repaired source, the repairs applied first-to-last and the diagnostics that remain.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public static RepairResult CheckAndRepair(string source, ParseOptions? options = null, RepairOptions? repair = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        return SyntaxRepair.Repair(source, options, repair, cancellationToken);
    }

    /// <summary>
    /// Parses <paramref name="source"/> as the body of an async function, as <see cref="EvaluateAsyncBody(string, string, CancellationToken)"/> would, without running it, and returns
    /// every syntax and early error (empty when the body is valid). Positions are those of <paramref name="source"/>.
    /// </summary>
    /// <param name="source">The body text.</param>
    /// <param name="fileName">The name reports use.</param>
    /// <param name="cancellationToken">Cancels the parse.</param>
    /// <returns>The diagnostics, in source order of discovery.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public static IReadOnlyList<Diagnostic> CheckAsyncBody(string source, string fileName = "<anonymous>", CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(fileName);
        return JsParser.Parse(source, new ParseOptions { Goal = ParseGoal.AsyncFunctionBody, FileName = fileName }, cancellationToken).Diagnostics;
    }

    /// <summary>
    /// Like <see cref="CheckAsyncBody"/>, but when the body does not parse it tries the syntax-only repairs of the repair table (see
    /// <see cref="CheckAndRepair"/>). The repaired source is the one to pass to <see cref="EvaluateAsyncBody(string, string, CancellationToken)"/>.
    /// </summary>
    /// <param name="source">The body text.</param>
    /// <param name="fileName">The name reports use.</param>
    /// <param name="repair">Repair limits; <see langword="null"/> means the defaults.</param>
    /// <param name="cancellationToken">Cancels the repair.</param>
    /// <returns>The repaired source, the repairs applied and the diagnostics that remain.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public static RepairResult CheckAndRepairAsyncBody(string source, string fileName = "<anonymous>", RepairOptions? repair = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(fileName);
        return SyntaxRepair.Repair(source, new ParseOptions { Goal = ParseGoal.AsyncFunctionBody, FileName = fileName }, repair, cancellationToken);
    }
}
