using System.Runtime.ExceptionServices;
using RecursiveAI.OneEcma.Runtime;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma;

/// <summary>Attributes of a property defined from C#. Combine with <c>|</c>.</summary>
[Flags]
public enum JsAttributes
{
    /// <summary>Read-only, hidden from enumeration, not configurable.</summary>
    None = 0,

    /// <summary>The value can be changed by assignment.</summary>
    Writable = 1,

    /// <summary>The property shows up in <c>for-in</c>, <c>Object.keys</c> and spread.</summary>
    Enumerable = 2,

    /// <summary>The property can be deleted and redefined.</summary>
    Configurable = 4,

    /// <summary>Writable, enumerable and configurable: what plain assignment creates.</summary>
    All = Writable | Enumerable | Configurable,

    /// <summary>Writable and configurable but not enumerable: what built-in methods use. The default for host members.</summary>
    Method = Writable | Configurable,
}

/// <summary>The state of a <see cref="JsPromise"/>.</summary>
public enum JsPromiseState
{
    /// <summary>Not settled yet.</summary>
    Pending,

    /// <summary>Fulfilled with a value.</summary>
    Fulfilled,

    /// <summary>Rejected with a reason.</summary>
    Rejected,
}

/// <summary>A constructor implemented in C#. It runs for <c>new F(...)</c>, and for <c>super(...)</c> from a script subclass.</summary>
/// <param name="args">The arguments; read-only and valid only during the call.</param>
/// <param name="newTarget">The constructor <c>new</c> was applied to; pass it to <see cref="JsRealm.PrototypeFor"/> so subclasses get their prototype.</param>
/// <returns>The new object.</returns>
public delegate JsValue HostConstructor(ReadOnlySpan<JsValue> args, JsObject newTarget);

/// <summary>A promise created from C#. Resolve or reject it once; script sees an ordinary <c>Promise</c> in <see cref="Value"/>.</summary>
public sealed class JsPromise
{
    private readonly JsRealm _realm;
    private readonly PromiseObject _promise;

    internal JsPromise(JsRealm realm, PromiseObject promise)
    {
        _realm = realm;
        _promise = promise;
    }

    /// <summary>The promise as a script value.</summary>
    public JsValue Value => JsValue.FromObject(_promise);

    /// <summary>Whether the promise is pending, fulfilled or rejected.</summary>
    public JsPromiseState State => _promise.State switch { 1 => JsPromiseState.Fulfilled, 2 => JsPromiseState.Rejected, _ => JsPromiseState.Pending };

    /// <summary>The fulfilment value or rejection reason; undefined while pending.</summary>
    public JsValue Result => _promise.State == 0 ? default : _promise.Result.IsObject ? _realm.Engine.HostOp(OpKind.PromiseResult, new OpArgs { Realm = _realm.Index, A = Value }) : _promise.Result;

    internal JsValue ResultRaw => _promise.State == 0 ? default : _promise.Result;

    /// <summary>
    /// Where the reason of a rejected promise was thrown: the <c>throw</c> or failing operation in an async function or a handler, carried
    /// along by <c>await</c> and promise chains, or else the script's call of <c>reject</c> or <c>Promise.reject</c>. For a reason the host
    /// rejected with while no script ran, the place the error was created. Null when the promise is not rejected or there is no such place.
    /// <see cref="JsRealm.TryGetErrorPosition"/> still answers where an error object was created.
    /// </summary>
    public StackFrameInfo? ThrowSite
    {
        get
        {
            if (_promise.State != 2)
            {
                return null;
            }

            var rejection = new JsException(_promise.Result) { Site = _promise.RejectedAt };
            rejection.MapThrowSite(_realm.Engine.AgentInternal);
            return rejection.ThrowSite;
        }
    }

    internal ThrowPoint RejectedAt => _promise.RejectedAt;

    /// <summary>Resolves the promise; a thenable is followed. Ignored when already settled.</summary>
    /// <param name="value">The value.</param>
    public void Resolve(JsValue value)
    {
        using Agent.JobContextScope context = _realm.Engine.SettlementContext(this);
        _realm.Engine.HostOp(OpKind.PromiseResolve, new OpArgs { Realm = _realm.Index, A = Value, B = value });
    }

    /// <summary>Rejects the promise. Ignored when already settled.</summary>
    /// <param name="reason">The reason, usually an error from <see cref="JsRealm.NewError"/>.</param>
    public void Reject(JsValue reason)
    {
        using Agent.JobContextScope context = _realm.Engine.SettlementContext(this);
        _realm.Engine.HostOp(OpKind.PromiseReject, new OpArgs { Realm = _realm.Index, A = Value, B = reason });
    }

    /// <summary>The job context the host made this promise under, or null when it did not make it or tracks none.</summary>
    internal System.Runtime.CompilerServices.StrongBox<object?>? MadeUnder => (_promise as HostPromiseObject)?.MadeUnder;

    // The engine settles the promises it bridges for host tasks in its own code, which the log records as settlements, not as calls.
    internal void ResolveRaw(JsValue value) => _realm.Run(() =>
    {
        Promises.ResolveWith(_promise, value);
        return default(JsValue);
    });

    internal void RejectRaw(JsValue reason) => _realm.Run(() =>
    {
        Promises.Reject(_promise, reason);
        return default(JsValue);
    });

    /// <summary>Runs <paramref name="onSettled"/> as a promise job once the promise settles (immediately queued if it already has). Counts as handling a rejection.</summary>
    /// <param name="onSettled">Receives the state and the value or reason.</param>
    public void OnSettled(Action<JsPromiseState, JsValue> onSettled)
    {
        ArgumentNullException.ThrowIfNull(onSettled);
        _realm.Engine.HostOp(OpKind.PromiseOnSettled, new OpArgs { Realm = _realm.Index, A = Value, OnSettled = onSettled });
    }
}

/// <summary>
/// A realm: a global object with its own set of built-ins, owned by a <see cref="ScriptEngine"/>. This is the low-level host API:
/// create values, define properties and functions, call into script, make promises. Every operation here may throw
/// <see cref="JsException"/> when script code it triggers (a getter, a proxy trap) throws. Call these on the engine's thread, either
/// inside a host callback or from the code that owns the engine.
/// </summary>
public sealed partial class JsRealm
{
    private readonly Realm _realm;
    private Dictionary<Type, JsHostTypeState>? _hostTypesTable;
    private Dictionary<Type, JsHostTypeState> _hostTypes => _hostTypesTable ??= [];
    // A weak table owns a finalizable object, which makes creating it (and every collection that sees it) slow; most realms never wrap a .NET object.
    // An entry holds its wrapper for as long as the .NET object lives, and the wrapper leads back here through its prototype: a table that
    // is not cleared keeps this realm, and its engine, as long as any object wrapped in it.
    private ConditionalWeakTable<object, JsHostObject>? _wrapperTable;

    // The wrappers of objects that hold their own, which are not in the table. Nothing else refers to this: see RealmHoldings.
    private RealmHoldings? _holdings;

    /// <summary>Drops the table of wrappers. The wrappers themselves stay as they are.</summary>
    internal void ForgetWrappers()
    {
        ForgetResolver();
        _holdings?.DropAll();
        _holdings = null;
        if (_wrapperTable is not null)
        {
            // Removing lets go of an entry at once. Clear alone leaves the entries to the table's finalizer, and until that has run a chain of
            // them stalls the collector as if they were still remembered.
            foreach (KeyValuePair<object, JsHostObject> entry in _wrapperTable)
            {
                _wrapperTable.Remove(entry.Key);
            }

            _wrapperTable.Clear();
            _wrapperTable = null;
        }
    }

    internal JsRealm(ScriptEngine engine, Realm realm, int index)
    {
        Engine = engine;
        _realm = realm;
        realm.HostRealm ??= this;
        _index = index;
    }

    /// <summary>The realm's number: 0 for the engine's main realm, then in creation order. The record log names realms by it.</summary>
    internal int Index
    {
        get
        {
            // A released realm has no slot in the engine's list; the call that is about to name it keeps it findable until it ends.
            if (_realm.IsReleased)
            {
                Engine.KeepReleased(this);
            }

            return _index;
        }
    }

    private readonly int _index;

    /// <summary>The number, for the engine's own look-ups, which must not count as naming the realm.</summary>
    internal int Number => _index;

    /// <summary>True once <see cref="ScriptEngine.ReleaseRealm(JsRealm)"/> has released this realm.</summary>
    public bool IsReleased => _realm.IsReleased;

    private void RequireNotReleased()
    {
        if (_realm.IsReleased)
        {
            throw Faults.Usage(new InvalidOperationException("The realm was released: it takes no new source from the host."));
        }
    }

    internal Realm Inner => _realm;

    /// <summary>The engine this realm belongs to.</summary>
    public ScriptEngine Engine { get; }

    /// <summary>The global object.</summary>
    public JsObject Global => _realm.Global;

    internal T Run<T>(Func<T> body) => Engine.Guard(body, default, _realm);

    /// <summary>
    /// <see cref="ScriptEngine.ImportModule(string, CancellationToken)"/> into this realm, for a host that must do something just before
    /// and just after the graph is evaluated, as a web page does for a module script. When the graph has loaded,
    /// <paramref name="aroundEvaluation"/> is called on the engine's thread in place of the evaluation, with a delegate that links and
    /// evaluates the graph and returns the evaluation's promise: pending only while a top-level <c>await</c> is, and rejected when linking
    /// or evaluation failed. The delegate can be called once, on that thread, before the callback returns; any other call throws
    /// <see cref="InvalidOperationException"/>. If it is not called, the graph is not evaluated and the promise stays pending. An exception
    /// the callback throws rejects the promise. The callback is not called for a graph that fails to load. A recording with such an import
    /// into a realm other than the main one cannot be replayed.
    /// </summary>
    /// <param name="specifier">The module specifier.</param>
    /// <param name="aroundEvaluation">The host's surroundings of the evaluation.</param>
    /// <param name="cancellationToken">Cancels the run.</param>
    /// <returns>The promise of the namespace object.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="JsException">The load failed before the call returned and nothing handled the rejection, with <see cref="ScriptEngineOptions.ThrowOnUnhandledRejection"/> on.</exception>
    /// <exception cref="JsLimitException">A resource limit ended the run.</exception>
    /// <exception cref="JsInternalException">A fault of the engine; see <see cref="ScriptEngine.HasFaulted"/>.</exception>
    public JsValue ImportModule(string specifier, Action<Func<JsValue>> aroundEvaluation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(specifier);
        ArgumentNullException.ThrowIfNull(aroundEvaluation);
        RequireReady("ImportModule");
        RequireNotReleased();
        return Engine.ImportModuleInto(Index == 0 ? null : this, specifier, aroundEvaluation, cancellationToken);
    }

    /// <summary>Runs a classic script in this realm, then drains the job queue (see <see cref="ScriptEngine.Evaluate(string, string, CancellationToken)"/>).</summary>
    /// <param name="source">The script text.</param>
    /// <param name="fileName">The name reports and <c>err.stack</c> use.</param>
    /// <param name="cancellationToken">Cancels the run.</param>
    /// <returns>The completion value.</returns>
    /// <exception cref="JsException">The script has a syntax error or threw.</exception>
    /// <exception cref="JsLimitException">A resource limit ended the run.</exception>
    /// <exception cref="JsInternalException">A fault of the engine; see <see cref="ScriptEngine.HasFaulted"/>.</exception>
    public JsValue Evaluate(string source, string fileName = "<anonymous>", CancellationToken cancellationToken = default)
    {
        RequireReady("Evaluate");
        RequireNotReleased();
        return Engine.EvaluateFrom(this, source, fileName, cancellationToken);
    }

    /// <summary>Runs a prepared classic script in this realm, then drains the job queue (see <see cref="ScriptEngine.Evaluate(PreparedSource, CancellationToken)"/>).</summary>
    /// <param name="script">The script, from <see cref="PreparedSource.Script(string, string, CancellationToken)"/>.</param>
    /// <param name="cancellationToken">Cancels the run.</param>
    /// <returns>The completion value.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="script"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="script"/> is a module.</exception>
    /// <exception cref="JsException">The script has a syntax error or threw.</exception>
    /// <exception cref="JsLimitException">A resource limit ended the run.</exception>
    /// <exception cref="JsInternalException">A fault of the engine; see <see cref="ScriptEngine.HasFaulted"/>.</exception>
    public JsValue Evaluate(PreparedSource script, CancellationToken cancellationToken = default)
    {
        RequireReady("Evaluate");
        RequireNotReleased();
        return Engine.EvaluateFrom(this, script, cancellationToken);
    }

    /// <summary>Runs a classic script the host built as a syntax tree in this realm, then drains the job queue (see <see cref="ScriptEngine.Evaluate(Syntax.Program, Text.SourceText, CancellationToken)"/>).</summary>
    /// <param name="program">A script tree.</param>
    /// <param name="source">The original text the tree's spans are offsets into, and its name.</param>
    /// <param name="cancellationToken">Cancels the run.</param>
    /// <returns>The completion value.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="JsException">The tree is invalid or the script threw.</exception>
    /// <exception cref="JsLimitException">A resource limit ended the run.</exception>
    /// <exception cref="JsInternalException">A fault of the engine; see <see cref="ScriptEngine.HasFaulted"/>.</exception>
    public JsValue Evaluate(Syntax.Program program, Text.SourceText source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(source);
        RequireReady("Evaluate");
        RequireNotReleased();
        if (Index == 0)
        {
            return Engine.Evaluate(program, source, cancellationToken);
        }

        // A second realm's entry calls are not part of the log's script entries, so a log of this run cannot be replayed.
        Engine.NoteNotReplayable("a syntax tree was evaluated in a second realm");
        return Engine.EvaluateTreeIn(_realm, new Syntax.BuiltUnit(program, source), cancellationToken);
    }

    /// <summary>
    /// Reads the host data the host attached (as <c>hostData</c>) to the function node of a function built from a syntax tree: a function, arrow, method, getter or setter
    /// value, or a class constructor, whose data is the class node's.
    /// </summary>
    /// <param name="function">A value.</param>
    /// <param name="hostData">The data, when the function came from a built node that carried some.</param>
    /// <returns>False for anything else: a non-function, a function parsed from text, a built function without data, a native or bound function.</returns>
    public static bool TryGetHostData(JsValue function, out object? hostData)
    {
        if (function.Ref is ScriptFunction { Code.Host.Data: { } data })
        {
            hostData = data;
            return true;
        }

        hostData = null;
        return false;
    }

    /// <summary>
    /// Lists the members of a class built from a syntax tree that carry host data: methods, accessors (private ones included), and fields, each with its key,
    /// static flag and kind. The list follows the class body's order.
    /// </summary>
    /// <param name="constructor">The class constructor value.</param>
    /// <param name="members">The members with host data.</param>
    /// <returns>False when the value is not a built class with at least one such member.</returns>
    public static bool TryGetClassMembers(JsValue constructor, out IReadOnlyList<ClassMemberInfo> members)
    {
        if (constructor.Ref is ScriptFunction { Code.Host.Members: { } list })
        {
            members = list;
            return true;
        }

        members = [];
        return false;
    }

    /// <summary>
    /// Reads where an error was created: the innermost script frame of its stack when it was made, the same frame the first <c>at</c> line of <c>err.stack</c> names.
    /// It works for any error object a script or the engine made (<c>new Error</c>, a <c>TypeError</c> the engine raised), including one a script caught and handed to
    /// the host, not only for an uncaught <see cref="JsException"/>. The frame has the file name (<see cref="StackFrameInfo.Source"/>), the 1-based line and column
    /// (<see cref="StackFrameInfo.Position"/>), the span (<see cref="StackFrameInfo.Span"/>) and the function name; for code built from a syntax tree they are the original text's.
    /// The error of a module that did not parse or link, which no script threw, gives the place in the module's text that is wrong.
    /// </summary>
    /// <param name="error">An error object value.</param>
    /// <param name="frame">The frame, when the value is an error with a script frame.</param>
    /// <returns>False for anything else: a value that is not an error, or an error made by host code with no script running.</returns>
    public static bool TryGetErrorPosition(JsValue error, out StackFrameInfo frame)
    {
        if (error.Ref is JsError e)
        {
            foreach (StackFrameInfo f in e.AllFrames())
            {
                if (!f.IsHost && !f.IsNative)
                {
                    frame = f;
                    return true;
                }
            }

            // The error of a module that did not load has no frames: the engine knows the place in the text that is wrong.
            if (e.Preset is { } placed)
            {
                frame = new StackFrameInfo(string.Empty, placed.Source, placed.PrimarySpan) { IsTopLevel = true };
                return true;
            }
        }

        frame = null!;
        return false;
    }

    // ---- creating values ------------------------------------------------------------------------

    /// <summary>Creates an empty plain object (prototype <c>Object.prototype</c>).</summary>
    public JsObject NewObject() => _realm.NewObject();

    /// <summary>Creates an empty object with the given prototype.</summary>
    /// <param name="prototype">The prototype, or <see langword="null"/> for none.</param>
    public JsObject NewObject(JsObject? prototype)
    {
        Engine.ChargeAllocation(64);
        return new JsObject(prototype);
    }

    /// <summary>Creates an array holding <paramref name="items"/>.</summary>
    /// <param name="items">The elements, in order.</param>
    public JsObject NewArray(IEnumerable<JsValue> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var list = items as IReadOnlyList<JsValue> ?? new List<JsValue>(items);
        Engine.ChargeAllocation(16L * (list.Count + 4));
        return JsArray.FromList(_realm.ArrayPrototype, list);
    }

    /// <summary>Creates a new symbol (not in the global registry).</summary>
    /// <param name="description">The description; may be <see langword="null"/>.</param>
    public static JsValue NewSymbol(string? description) => JsValue.FromSymbol(new JsSymbol(description));

    /// <summary>Returns a well-known symbol such as <c>iterator</c>, <c>asyncIterator</c>, <c>toStringTag</c> or <c>hasInstance</c>.</summary>
    /// <param name="name">The name without the <c>Symbol.</c> prefix.</param>
    /// <exception cref="ArgumentException">There is no such well-known symbol.</exception>
    public JsValue WellKnownSymbol(string name)
    {
        RequireReady("WellKnownSymbol");
        ArgumentNullException.ThrowIfNull(name);
        // The intrinsic %Symbol% and only a property that cannot be changed, as the well-known symbols are: no script runs.
        bool found = _realm.Intrinsics["%Symbol%"].GetOwnProperty(name, out PropertyDescriptor d) && !d.IsAccessor && !d.Configurable && !d.Writable;
        return found && d.Value.IsSymbol ? d.Value : throw Faults.Usage(new ArgumentException("There is no well-known symbol named '" + name + "'.", nameof(name)));
    }

    /// <summary>Creates an error object of the given kind with the V8 <c>stack</c> text. Throw it with <c>throw new JsException(value)</c>.</summary>
    /// <param name="kind">The constructor name: <c>Error</c>, <c>TypeError</c>, <c>RangeError</c>, <c>SyntaxError</c>, <c>ReferenceError</c>, <c>EvalError</c> or <c>URIError</c>.</param>
    /// <param name="message">The message.</param>
    public JsValue NewError(string kind, string message)
    {
        RequireReady("NewError");
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(message);
        return Run(() =>
        {
            JsError e = _realm.NewError(kind, message);
            e.HostStamp = ++_realm.Agent.HostErrorsMade;
            return JsValue.FromObject(e);
        });
    }

    /// <summary>
    /// Makes the exception that throws an error of a built-in type into script. In a host function: <c>throw realm.NewException("RangeError", "index out of range")</c>;
    /// the script catches a <c>RangeError</c> with V8's <c>stack</c>, and the report names the host member and the script call. Shorthand for
    /// <c>new JsException(NewError(kind, message))</c>.
    /// </summary>
    /// <param name="kind">The constructor name, as for <see cref="NewError"/>.</param>
    /// <param name="message">The message.</param>
    /// <returns>The exception to throw.</returns>
    public JsException NewException(string kind, string message) => new(NewError(kind, message));

    /// <summary>
    /// Creates an error object for a platform error type such as <c>DOMException</c>: an object with the given prototype that carries error data, an own
    /// non-enumerable <c>message</c>, and a <c>stack</c> captured now, as a native error's is (the script frames that are running, without the
    /// host function that creates it). The prototype supplies everything else a platform error has: put <c>name</c> and <c>code</c> there as accessors,
    /// or define them on the result with <see cref="DefineData(JsObject, string, JsValue, JsAttributes)"/> and <c>DefineAccessor</c>.
    /// </summary>
    /// <param name="prototype">The prototype, for example <c>DOMException.prototype</c>; it should inherit from <c>Error.prototype</c> so <c>instanceof Error</c> holds.</param>
    /// <param name="name">The name shown in the first line of <c>stack</c> and as the kind of a report (<c>AbortError</c>): the stack then starts <c>AbortError: message</c>. Null uses the <c>name</c> data property found on the prototype chain, as <c>Error</c> does, else <c>Error</c>.</param>
    /// <param name="message">The message, possibly empty.</param>
    /// <returns>The error object; throw it with <c>throw new JsException(JsValue.FromObject(error))</c>.</returns>
    public JsObject NewErrorObject(JsObject prototype, string? name, string message)
    {
        RequireReady("NewErrorObject");
        ArgumentNullException.ThrowIfNull(prototype);
        ArgumentNullException.ThrowIfNull(message);
        return Run(() =>
        {
            var e = new JsError(prototype) { KindName = name, HostStamp = ++_realm.Agent.HostErrorsMade, HostMadeWithPrototype = true };
            if (_realm.Agent.AskingGuard)
            {
                _realm.Agent.GuardError = e;
            }

            if (message.Length > 0)
            {
                e.DefineDirect("message", JsValue.FromString(message), PropFlags.Hidden);
            }

            List<StackFrameInfo> frames = _realm.Agent.CaptureFrames(11);
            if (frames.Count > 0 && frames[0].IsNative)
            {
                frames.RemoveAt(0);
            }

            if (frames.Count > 10)
            {
                frames.RemoveRange(10, frames.Count - 10);
            }

            e.Frames = frames;
            string header = name is null ? Errors.Header(e) : message.Length == 0 ? name : name + ": " + message;
            string text = Errors.FormatStack(header, frames);
            _realm.Agent.Alloc(256 + (96L * frames.Count) + (4L * text.Length));
            e.DefineDirect("stack", JsValue.FromString(text), PropFlags.Hidden);
            return e;
        });
    }

    /// <summary>Captures the running script stack in V8's format; see <see cref="ScriptEngine.CaptureStack"/>.</summary>
    /// <param name="maxFrames">The most frames to keep.</param>
    /// <param name="applySourceMaps">Whether to apply the engine's stack source maps.</param>
    /// <returns>The frames and their text.</returns>
    public CapturedTrace CaptureStack(int maxFrames = 10, bool applySourceMaps = true) => Engine.CaptureStack(maxFrames, applySourceMaps);

    /// <summary>Creates a function backed by a delegate. A .NET exception it throws reaches script as an <c>Error</c> naming the .NET type.</summary>
    /// <param name="name">The function's <c>name</c>.</param>
    /// <param name="length">The function's <c>length</c>.</param>
    /// <param name="function">The implementation.</param>
    public JsObject NewFunction(string name, int length, HostFunction function)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(function);
        return _realm.Fn(name, length, HostCalls.Wrap(function, name));
    }

    /// <summary>
    /// Creates a function backed by a delegate that keeps state in the host, such as a registry the page fills in. With
    /// <paramref name="runAgainInReplay"/> true a replay of the record log runs the delegate again (its calls into the engine are matched with the
    /// log) instead of using the recorded answer, so the state it keeps is rebuilt for the host functions that read it later. The delegate must
    /// depend only on its arguments, the engine and the host interfaces that are recorded (clock, randomness, tasks).
    /// </summary>
    /// <param name="name">The function's <c>name</c>.</param>
    /// <param name="length">The function's <c>length</c>.</param>
    /// <param name="function">The implementation.</param>
    /// <param name="runAgainInReplay">Whether a replay runs the delegate again.</param>
    public JsObject NewFunction(string name, int length, HostFunction function, bool runAgainInReplay)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(function);
        return _realm.Fn(name, length, HostCalls.Wrap(function, name, runAgainInReplay));
    }

    /// <summary>
    /// Creates a constructor function with a fresh prototype object (not installed anywhere; use <see cref="DefineData(JsObject, string, JsValue, JsAttributes)"/>
    /// to publish it). Calling it without <c>new</c> throws a TypeError. A script class can extend it.
    /// </summary>
    /// <param name="name">The constructor's name.</param>
    /// <param name="length">The constructor's <c>length</c>.</param>
    /// <param name="construct">Builds the new object.</param>
    /// <param name="prototype">Receives the prototype object; define the instance members on it.</param>
    /// <param name="basePrototype">The prototype's prototype; <see langword="null"/> means <c>Object.prototype</c>.</param>
    public JsObject NewConstructor(string name, int length, HostConstructor construct, out JsObject prototype, JsObject? basePrototype = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(construct);
        JsObject proto = new(basePrototype ?? _realm.ObjectPrototype);
        var f = new NativeFunction(_realm, name, length, (t, a, nt) =>
        {
            if (nt is null)
            {
                throw Errors.Type("Class constructor " + name + " cannot be invoked without 'new'");
            }

            ExceptionDispatchInfo held;
            try
            {
                try
                {
                    return construct(a, nt);
                }
                catch (Exception e) when (e is not (JsException or JsLimitException or JsInternalException or OperationCanceledException))
                {
                    throw HostErrors.FromException(e, name + " constructor");
                }
            }
            catch (Exception e)
            {
                held = Unwind.Hold(e);
            }

            held.Throw();
            return default;
        }, true);
        f.DefineDirect("prototype", JsValue.FromObject(proto), PropFlags.None);
        proto.DefineDirect("constructor", JsValue.FromObject(f), PropFlags.Hidden);
        prototype = proto;
        return f;
    }

    /// <summary>The prototype a constructor's <paramref name="newTarget"/> asks for (its <c>prototype</c> property), or <paramref name="fallback"/>.</summary>
    /// <param name="newTarget">The <c>newTarget</c> given to a <see cref="HostConstructor"/>.</param>
    /// <param name="fallback">Used when <c>newTarget.prototype</c> is not an object.</param>
    public static JsObject PrototypeFor(JsObject newTarget, JsObject fallback)
    {
        ArgumentNullException.ThrowIfNull(newTarget);
        ArgumentNullException.ThrowIfNull(fallback);
        return Ops.GetPrototypeFromConstructor(newTarget, _ => fallback);
    }

    /// <summary>Creates a script object standing for <paramref name="target"/>, with the given prototype. The object is remembered as the one <see cref="Wrap"/> returns for this target, except after <see cref="ScriptEngine.ReleaseRealm(JsRealm)"/> of this realm or <see cref="ScriptEngine.ReleaseWrappers"/>.</summary>
    /// <param name="target">The .NET object.</param>
    /// <param name="prototype">The prototype that exposes its members.</param>
    public JsHostObject NewHostObject(object target, JsObject prototype)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(prototype);
        return MakeHostObject(target, prototype, unchanged: false);
    }

    private JsHostObject MakeHostObject(object target, JsObject prototype, bool unchanged)
    {
        Engine.ChargeAllocation(64);
        var wrapper = new JsHostObject(prototype, target);
        Remember(target, wrapper, unchanged);
        return wrapper;
    }

    /// <summary>Creates a pending promise that C# settles with <see cref="JsPromise.Resolve"/> or <see cref="JsPromise.Reject"/>.</summary>
    public JsPromise NewPromise()
    {
        PromiseObject promise;
        if (Engine.AgentInternal.JobContextHook is null)
        {
            promise = Promises.NewPromise(_realm);
        }
        else
        {
            Agent.CurrentOrNull?.Alloc(Promises.PromiseBytes);
            promise = new HostPromiseObject(_realm.PromisePrototype) { MadeUnder = new(Engine.AgentInternal.CaptureJobContext()) };
        }

        return new(this, promise);
    }

    /// <summary>Returns the promise a value is, or <see langword="null"/> if it is not a promise.</summary>
    /// <param name="value">Any value.</param>
    public JsPromise? AsPromise(JsValue value) => value.Ref is PromiseObject p ? new JsPromise(this, p) : null;

    // ---- inspecting values -------------------------------------------------------------------------

    /// <summary>Whether the value can be called.</summary>
    public static bool IsCallable(JsValue value) => Ops.IsCallable(value);

    /// <summary>Whether the value is an array (<c>Array.isArray</c>, so a proxy of an array counts).</summary>
    public bool IsArray(JsValue value) => Run(() => Ops.IsArray(value));

    /// <summary>Converts a value to a string the way <c>String(value)</c> does; symbols give <c>Symbol(description)</c>.</summary>
    /// <exception cref="JsException">A <c>toString</c> or <c>valueOf</c> threw.</exception>
    public string ToDisplayString(JsValue value) => Engine.ToDisplayString(value);

    /// <summary>Converts a value to a number the way <c>Number(value)</c> does.</summary>
    /// <exception cref="JsException">A <c>valueOf</c> threw, or the value is a symbol or BigInt.</exception>
    public double ToNumber(JsValue value) => value.IsNumber ? value.AsNumber : ToNumberSlow(value);

    // Apart from the caller so that the closure the guarded path needs is not allocated for a number.
    private double ToNumberSlow(JsValue value)
        => value.IsObject ? Engine.HostOp(OpKind.ToNum, new OpArgs { Realm = Index, A = value }).AsNumber : Run(() => Ops.ToNumber(value));

    /// <summary>Converts a value to a boolean (JavaScript truthiness).</summary>
    public static bool ToBoolean(JsValue value) => Ops.ToBoolean(value);

    /// <summary>A short description of a value for messages: <c>number 5</c>, <c>string "abc"</c>, <c>an array of 3 items</c>, <c>an object with keys id, total</c>.</summary>
    public string Describe(JsValue value) => Run(() => JsMarshal.Describe(value));

    // ---- properties ---------------------------------------------------------------------------------

    /// <summary>Reads a property (running getters).</summary>
    /// <param name="target">The object.</param>
    /// <param name="name">The property name.</param>
    public JsValue Get(JsObject target, string name)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(name);
        return Engine.HostOp(OpKind.Get, new OpArgs { Realm = Index, A = JsValue.FromObject(target), S1 = name });
    }

    /// <summary>
    /// Reads a data property of an ordinary object, own or inherited, without running any script: no getter, no proxy trap, no host handler.
    /// Nothing is allocated and nothing is logged, so it is the cheap way to read plain fields of objects the host created or knows well.
    /// </summary>
    /// <param name="target">The object.</param>
    /// <param name="name">The property name.</param>
    /// <param name="value">The value; <c>undefined</c> when the property exists nowhere on the prototype chain.</param>
    /// <returns>
    /// <see langword="true"/> when the answer is the one <see cref="Get(JsObject, string)"/> would give. <see langword="false"/> when finding it
    /// would run script or host code (an accessor, a proxy, a platform object with legacy handlers or any other exotic object on the chain) or a walk of more than 1,000 prototypes,
    /// and also, while the run is recorded, when the value is an object the record log has not numbered yet: use <see cref="Get(JsObject, string)"/>
    /// for that, so the log stays complete.
    /// </returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">Called from a thread that is not running this engine.</exception>
    public bool TryGetData(JsObject target, string name, out JsValue value)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(name);
        return Engine.TryReadData(_realm, target, name, out value);
    }

    /// <summary>Reads a property by key (a string or symbol value).</summary>
    public JsValue Get(JsObject target, JsValue key)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (key.IsString)
        {
            return Get(target, key.AsString);
        }

        Engine.NoteNotReplayable("a property was read by a key that is not a string");
        return Run(() => target.Get(Ops.ToPropertyKey(key)));
    }

    /// <summary>Writes a property with sloppy-mode semantics (a refused write is ignored); returns whether it took effect.</summary>
    public bool Set(JsObject target, string name, JsValue value)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(name);
        return Engine.HostOp(OpKind.Set, new OpArgs { Realm = Index, A = JsValue.FromObject(target), S1 = name, B = value }).IsTrue;
    }

    /// <summary>Whether the object or its prototype chain has the property.</summary>
    public bool Has(JsObject target, string name)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(name);
        return Engine.HostOp(OpKind.Has, new OpArgs { Realm = Index, A = JsValue.FromObject(target), S1 = name }).IsTrue;
    }

    /// <summary>Deletes an own property; returns false if it is not configurable.</summary>
    public bool Delete(JsObject target, string name)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(name);
        return Engine.HostOp(OpKind.Delete, new OpArgs { Realm = Index, A = JsValue.FromObject(target), S1 = name }).IsTrue;
    }

    /// <summary>Defines (or redefines) an own data property.</summary>
    /// <param name="target">The object.</param>
    /// <param name="name">The property name.</param>
    /// <param name="value">The value.</param>
    /// <param name="attributes">Attributes; default <see cref="JsAttributes.All"/>.</param>
    /// <exception cref="JsException">The property exists and is not configurable.</exception>
    public void DefineData(JsObject target, string name, JsValue value, JsAttributes attributes = JsAttributes.All)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(name);
        DefineData(target, JsValue.FromString(name), value, attributes);
    }

    /// <summary>Defines an own data property by key (a string or symbol value).</summary>
    public void DefineData(JsObject target, JsValue key, JsValue value, JsAttributes attributes = JsAttributes.All)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (IsBuilding)
        {
            // Inside a global factory: host code that runs again in a replay and is never logged; the realm has no global or built-ins to guard with.
            target.DefinePropertyOrThrow(Ops.ToPropertyKey(key), PropertyDescriptor.Data(value, ToFlags(attributes)));
            return;
        }

        if (key.IsString)
        {
            Engine.HostOp(OpKind.DefineData, new OpArgs { Realm = Index, A = JsValue.FromObject(target), S1 = key.AsString, B = value, Flag = (int)attributes });
            return;
        }

        Engine.AgentInternal.ThrowIfAsking();
        Engine.NoteNotReplayable("a property was defined by a key that is not a string");
        Run(() =>
        {
            using Agent.HostChangeScope change = Engine.AgentInternal.EnterHostChange();
            target.DefinePropertyOrThrow(Ops.ToPropertyKey(key), PropertyDescriptor.Data(value, ToFlags(attributes)));
            return default(JsValue);
        });
    }

    /// <summary>Defines an own accessor property.</summary>
    /// <param name="target">The object.</param>
    /// <param name="key">The property key: a string or symbol value.</param>
    /// <param name="getter">The getter function (from <see cref="NewFunction(string, int, HostFunction)"/>), or <see langword="null"/>.</param>
    /// <param name="setter">The setter function, or <see langword="null"/>.</param>
    /// <param name="attributes">Only <see cref="JsAttributes.Enumerable"/> and <see cref="JsAttributes.Configurable"/> apply. Default: configurable.</param>
    public void DefineAccessor(JsObject target, JsValue key, JsObject? getter, JsObject? setter, JsAttributes attributes = JsAttributes.Configurable)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (IsBuilding)
        {
            target.DefinePropertyOrThrow(Ops.ToPropertyKey(key), PropertyDescriptor.Accessor(getter is null ? default : JsValue.FromObject(getter), setter is null ? default : JsValue.FromObject(setter), ToFlags(attributes) & ~PropFlags.Writable));
            return;
        }

        if (key.IsString)
        {
            Engine.HostOp(OpKind.DefineAccessor, new OpArgs { Realm = Index, A = JsValue.FromObject(target), S1 = key.AsString, B = getter is null ? default : JsValue.FromObject(getter), C = setter is null ? default : JsValue.FromObject(setter), Flag = (int)attributes });
            return;
        }

        Engine.AgentInternal.ThrowIfAsking();
        Engine.NoteNotReplayable("an accessor was defined by a key that is not a string");
        Run(() =>
        {
            PropFlags f = ToFlags(attributes) & ~PropFlags.Writable;
            using Agent.HostChangeScope change = Engine.AgentInternal.EnterHostChange();
            target.DefinePropertyOrThrow(Ops.ToPropertyKey(key), PropertyDescriptor.Accessor(getter is null ? default : JsValue.FromObject(getter), setter is null ? default : JsValue.FromObject(setter), f));
            return default(JsValue);
        });
    }

    /// <summary>Defines an own accessor property by name.</summary>
    public void DefineAccessor(JsObject target, string name, JsObject? getter, JsObject? setter, JsAttributes attributes = JsAttributes.Configurable)
        => DefineAccessor(target, JsValue.FromString(name), getter, setter, attributes);

    /// <summary>
    /// Guards an object: before script changes its own state, <paramref name="guard"/> is asked, and a change it refuses by throwing is
    /// not made. Covered are its properties, prototype and extensibility (by every route: assignment, <c>delete</c>, <c>Object</c> and
    /// <c>Reflect</c>, array methods, inherited and <c>super</c> writes, writes through a proxy of it), the entries of a <c>Map</c>,
    /// <c>Set</c>, <c>WeakMap</c> or <c>WeakSet</c>, the resources of a <c>DisposableStack</c> or <c>AsyncDisposableStack</c>, the
    /// registrations of a <c>FinalizationRegistry</c>, a <c>Date</c>'s time and a <c>RegExp</c>'s pattern and <c>lastIndex</c>. The contents of
    /// buffers, typed arrays and <c>DataView</c>s are not covered; see <c>docs/host-api.md</c> for the full list. Changes the host makes
    /// through this API are not asked about; script they run is. Guarding again replaces the guard. Guarding a proxy guards its target,
    /// and guarding a window proxy guards its current global. The guard lasts as long as the object, or until the realm it was made
    /// through is released. An object that is not guarded costs nothing.
    /// </summary>
    /// <param name="target">
    /// The object. To stay replayable it must be one script has received, or be guarded in <see cref="ScriptEngineOptions.Configure"/>.
    /// </param>
    /// <param name="guard">Called with each change before it is made. It must not run script or call into the engine.</param>
    /// <exception cref="InvalidOperationException">Called from a guard or from the job context hook.</exception>
    public void GuardObject(JsObject target, JsMutationGuard guard)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(guard);
        if (IsBuilding)
        {
            Engine.AgentInternal.Guard(target, guard, _realm);
            return;
        }

        Engine.HostOp(OpKind.GuardObject, new OpArgs { Realm = Index, A = JsValue.FromObject(target), Guard = guard });
    }

    /// <summary>
    /// Makes <paramref name="target"/> an immutable prototype exotic object (ECMA-262 10.4.7), as Web IDL asks of the global object and the
    /// interface prototype objects of a <c>[Global]</c> interface: <c>Object.setPrototypeOf</c> and <c>__proto__</c> with another prototype
    /// throw a <c>TypeError</c> and <c>Reflect.setPrototypeOf</c> returns false. It cannot be undone and costs nothing on other operations.
    /// It has no effect on a proxy.
    /// </summary>
    /// <param name="target">The object. To stay replayable it must be one script has received, or be fixed in <see cref="ScriptEngineOptions.Configure"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="target"/> is null.</exception>
    public void SetImmutablePrototype(JsObject target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (IsBuilding)
        {
            target.FixPrototype();
            return;
        }

        Engine.HostOp(OpKind.SetImmutablePrototype, new OpArgs { Realm = Index, A = JsValue.FromObject(target) });
    }

    /// <summary>Lists own property keys in the spec's order: integer keys ascending, then strings, then (if asked) symbols, in creation order.</summary>
    /// <param name="target">The object (a proxy runs its <c>ownKeys</c> trap).</param>
    /// <param name="onlyEnumerable">Keep only enumerable properties. Default true.</param>
    /// <param name="includeSymbols">Include symbol keys. Default false.</param>
    /// <returns>String and symbol values.</returns>
    public IReadOnlyList<JsValue> OwnKeys(JsObject target, bool onlyEnumerable = true, bool includeSymbols = false)
    {
        ArgumentNullException.ThrowIfNull(target);
        JsValue arr = Engine.HostOp(OpKind.OwnKeys, new OpArgs { Realm = Index, A = JsValue.FromObject(target), Flag = (onlyEnumerable ? 1 : 0) | (includeSymbols ? 2 : 0) });
        return Run(() =>
        {
            var o = (JsObject)arr.Ref!;
            int n = (int)Ops.LengthOfArrayLike(o);
            var result = new List<JsValue>(n);
            for (int i = 0; i < n; i++)
            {
                result.Add(o.Get(i.ToString(System.Globalization.NumberFormatInfo.InvariantInfo)));
            }

            return (IReadOnlyList<JsValue>)result;
        });
    }

    /// <summary>The object's prototype, or <see langword="null"/>.</summary>
    public JsObject? GetPrototypeOf(JsObject target)
    {
        ArgumentNullException.ThrowIfNull(target);
        JsValue p = Engine.HostOp(OpKind.GetPrototypeOf, new OpArgs { Realm = Index, A = JsValue.FromObject(target) });
        return p.Ref as JsObject;
    }

    // ---- calling ----------------------------------------------------------------------------------------

    /// <summary>Calls a function value (ECMA-262 Call). Must be called on the engine's thread.</summary>
    /// <remarks>
    /// Between entry calls the call is made with this realm as the current realm. Made while script is running (inside a host function), it
    /// does not change the current realm, which stays that of the function that is running. A function runs in its own realm either way,
    /// but an error the engine raises before it reaches one (not a function, a revoked proxy) is of the current realm. To have such an
    /// error of a particular realm from inside a host function, call that realm's <c>Reflect.apply</c>.
    /// </remarks>
    /// <param name="function">The function; anything else throws a TypeError.</param>
    /// <param name="thisValue">The <c>this</c> value.</param>
    /// <param name="args">The arguments.</param>
    /// <exception cref="JsException">The function threw.</exception>
    /// <exception cref="InvalidOperationException">Called from a thread that is not running this engine.</exception>
    public JsValue Call(JsValue function, JsValue thisValue, params ReadOnlySpan<JsValue> args)
    {
        JsValue[] copy = Engine.RentArgs(args);
        try
        {
            return Engine.CallFromHost(_realm, function, thisValue, copy, default);
        }
        finally
        {
            Engine.ReturnArgs(copy);
        }
    }

    /// <summary>Calls a constructor with <c>new</c>.</summary>
    /// <param name="constructor">The constructor.</param>
    /// <param name="args">The arguments.</param>
    /// <exception cref="JsException">Not a constructor, or it threw.</exception>
    public JsValue Construct(JsValue constructor, params ReadOnlySpan<JsValue> args)
    {
        JsValue[] copy = Engine.RentArgs(args);
        try
        {
            return Engine.HostOp(OpKind.Construct, new OpArgs { Realm = Index, A = constructor, List = copy });
        }
        finally
        {
            Engine.ReturnArgs(copy);
        }
    }

    // ---- .NET objects in script ---------------------------------------------------------------------

    /// <summary>
    /// Returns the script object for a .NET object whose class was installed with <see cref="Install"/>: the same object every time
    /// for the same target, with the members the class exports. After <see cref="ScriptEngine.ReleaseRealm(JsRealm)"/> of this realm, or
    /// <see cref="ScriptEngine.ReleaseWrappers"/>, every call makes a new object. A wrapper the host keeps is returned through
    /// <see cref="SetWrapperResolver"/>.
    /// </summary>
    /// <param name="target">The .NET object; <see langword="null"/> gives <c>null</c>.</param>
    /// <exception cref="InvalidOperationException">The object's class (or a base class or interface of it) was not installed in this realm, the engine is in use on another thread, or the wrapper resolver broke its contract.</exception>
    public JsValue Wrap(object? target)
    {
        if (target is null)
        {
            return JsValue.Null;
        }

        Engine.CheckThread();
        if (TryFindWrapper(target, out JsHostObject? existing))
        {
            return JsValue.FromObject(existing);
        }

        JsObject? proto = null;
        for (Type? t = target.GetType(); t is not null && proto is null; t = t.BaseType)
        {
            proto = _hostTypes.TryGetValue(t, out JsHostTypeState? st) ? st.Prototype : null;
        }

        if (proto is null)
        {
            foreach (KeyValuePair<Type, JsHostTypeState> kv in _hostTypes)
            {
                if (kv.Key.IsInterface && kv.Key.IsInstanceOfType(target))
                {
                    proto = kv.Value.Prototype;
                    break;
                }
            }
        }

        if (proto is null)
        {
            throw Faults.Usage(new InvalidOperationException("The .NET type " + target.GetType().FullName + " has not been installed in this realm. Mark it [JsExport] and call the generated JsExports.InstallAll(realm), or install its JsHostType."));
        }

        // The prototype is the installed one, which the realm holds.
        return JsValue.FromObject(MakeHostObject(target, proto, unchanged: true));
    }

    /// <summary>Installs an exported .NET type: creates its constructor and prototype, defines the class as a global, and returns its prototype. Does nothing if already installed here.</summary>
    /// <param name="type">The type, from a generated binding's <c>JsType</c> field.</param>
    /// <returns>The prototype object of the type's instances (the constructor object for a static class).</returns>
    /// <exception cref="InvalidOperationException">
    /// A platform object for a target of this type was made in this realm with <c>remember: false</c>
    /// (<see cref="JsInterface.NewObject(object, JsObject?, bool)"/>) and the realm has no <see cref="SetWrapperResolver">resolver</see>.
    /// </exception>
    public JsObject Install(JsHostType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (_hostTypes.TryGetValue(type.ClrType, out JsHostTypeState? st))
        {
            return st.Prototype;
        }

        RequireNoneUnremembered(type.ClrType);

        // Register before running the installer so types that refer to each other do not recurse.
        st = new JsHostTypeState();
        _hostTypes[type.ClrType] = st;
        st.Prototype = Run(() => type.InstallCore(this, st));
        return st.Prototype;
    }

    /// <summary>Whether the type is installed in this realm.</summary>
    public bool IsInstalled(JsHostType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return _hostTypes.ContainsKey(type.ClrType);
    }

    internal static PropFlags ToFlags(JsAttributes a)
    {
        PropFlags f = PropFlags.None;
        if ((a & JsAttributes.Writable) != 0)
        {
            f |= PropFlags.Writable;
        }

        if ((a & JsAttributes.Enumerable) != 0)
        {
            f |= PropFlags.Enumerable;
        }

        if ((a & JsAttributes.Configurable) != 0)
        {
            f |= PropFlags.Configurable;
        }

        return f;
    }

    internal static JsValue FromBigInt(BigInteger b) => JsValue.FromBigInt(b);
}

internal sealed class JsHostTypeState
{
    internal JsObject Prototype = null!;
}

/// <summary>
/// An exported .NET type, as generated by <c>[JsExport]</c>. Generated code creates one per type; install it into a realm with
/// <see cref="JsRealm.Install"/>.
/// </summary>
public sealed class JsHostType
{
    private readonly Func<JsRealm, JsObject> _install;

    /// <summary>Creates a descriptor. Generated code calls this.</summary>
    /// <param name="clrType">The .NET type.</param>
    /// <param name="jsName">The global name in script.</param>
    /// <param name="install">Builds the constructor, prototype and members in the given realm and returns the prototype.</param>
    public JsHostType(Type clrType, string jsName, Func<JsRealm, JsObject> install)
    {
        ClrType = clrType;
        JsName = jsName;
        _install = install;
    }

    /// <summary>The .NET type.</summary>
    public Type ClrType { get; }

    /// <summary>The name of the class in script.</summary>
    public string JsName { get; }

    internal JsObject InstallCore(JsRealm realm, JsHostTypeState state)
    {
        try
        {
            return _install(realm);
        }
        catch (Exception e) when (Faults.NoteHost(e, nameof(JsHostType)))
        {
            throw; // the filter declines: never reached
        }
    }
}
