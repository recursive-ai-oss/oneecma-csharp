using RecursiveAI.OneEcma.Runtime;
using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Text;

using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma;

/// <summary>Which resource limit ended a run.</summary>
public enum LimitKind
{
    /// <summary>The step budget (calls, loop back-edges, long-running built-ins) ran out.</summary>
    Fuel,

    /// <summary>Allocation volume passed the configured budget.</summary>
    Memory,

    /// <summary>The wall-clock deadline (read through the host clock) passed.</summary>
    WallClock,

    /// <summary>The cancellation token was signalled.</summary>
    Cancelled,

    /// <summary>Built-ins or host functions called back into script too deeply (see <see cref="EngineLimits.MaxNativeDepth"/>).</summary>
    NativeDepth,

    /// <summary>The host ended the run from another thread with <see cref="ScriptEngine.Terminate"/> or <see cref="ScriptEngine.Interrupt"/>.</summary>
    Terminated,

    /// <summary>
    /// <see cref="ScriptEngineOptions.CaptureJobContext"/> threw. The work that was being set up is discarded, so nothing runs without its
    /// context; <see cref="Exception.InnerException"/> is what the hook threw.
    /// </summary>
    JobContext,
}

/// <summary>What one budget opened by the host holds; an <paramref name="AllocationLimit"/> below zero leaves the allocation count alone.</summary>
internal readonly record struct BudgetSpec(long Fuel, double WallClockMs, long AllocationLimit);

/// <summary>Resource limits for one engine. Hitting fuel, memory, wall clock, cancellation or native depth ends the run and cannot be caught by script.</summary>
public sealed class EngineLimits
{
    /// <summary>
    /// Step budget: one unit per call, per loop back-edge and per unit of work in long-running built-ins. BigInt arithmetic is charged
    /// by operand size before it runs (a multiplication of two <c>n</c>-word numbers costs about <c>n</c>-squared over 400 steps; division,
    /// parsing and conversion to digits are charged the same way), so one operation that would exceed what is left ends the run before
    /// it starts, and a long multiplication or exponentiation polls cancellation and the wall clock as it goes. Division and the
    /// digit conversion of numbers under 2,048 words cannot be interrupted, so one of those is refused above 100 million steps
    /// (about a second and a half). Comparing, hashing or collating strings of 4,096 characters or more costs fuel in proportion to their length (equality and ordering about one step per 64 characters, a collation compare 12 steps per character), so a loop of long compares reaches the wall-clock poll. Default 4e9.
    /// The budget covers the engine's whole life, except for work the host runs under <see cref="ScriptEngine.RunWithBudget{T}"/>, which gets this much of its own.
    /// </summary>
    public long Fuel { get; set; } = 4_000_000_000L;

    /// <summary>
    /// Allocation volume in bytes, counted cumulatively as bytes requested, not live bytes: nothing is ever given back. Before the engine
    /// allocates something whose size a script controls it adds the size to this total, and exceeding the limit ends the run with a
    /// <see cref="LimitKind.Memory"/> report instead of allocating. Charged: array element storage (16 bytes per slot of the new capacity
    /// each time it grows), typed-array and buffer bytes, collection entries, string characters (2 bytes each, when a rope is flattened or a
    /// string is built), lists gathered from iterators, and property storage past 32 properties per object. Also charged, at estimates of
    /// their real footprint: script and bound function objects (a closure about 220 bytes), environment records and call frames when a new
    /// one is made (frames and environments reused after a call are free), generator and async frames, arguments objects, promises,
    /// reactions and every queued job, global symbol registry entries, error objects with their captured stack, <c>WeakRef</c>, <c>Proxy</c>,
    /// RegExp compilation, Intl objects, the result of every BigInt operation on numbers over 64 words, the sort keys of a long collation compare while it runs, and every value a host function returns or a host task delivers (strings, BigInts, arrays and objects by size). A .NET <see cref="OutOfMemoryException"/> that reaches the engine ends the run as a memory limit too. Default 2 GiB.
    /// The count covers the engine's whole life. A host can instead give a piece of work a count of its own
    /// (<see cref="ScriptEngine.RunWithBudget{T}"/> with <c>freshAllocation</c>); the limit then bounds what that work requests, not what the engine holds.
    /// </summary>
    public long MaxAllocatedBytes { get; set; } = 2L << 30;

    /// <summary>
    /// Wall-clock budget in milliseconds measured with the host monotonic clock; zero or less means none. Default none. The time is
    /// counted from the creation of the engine, except for work the host runs under <see cref="ScriptEngine.RunWithBudget{T}"/>, which is timed from its start.
    /// </summary>
    public double WallClockMs { get; set; }

    /// <summary>Script call depth at which a catchable RangeError is thrown. Default 10,000.</summary>
    public int MaxCallDepth { get; set; } = 10_000;

    /// <summary>
    /// Stack in bytes that .NET code reached from script finds free: host functions, accessors, constructors, platform members, guards and
    /// <see cref="IJsHost"/> members, however deeply script has recursed to get there. A function that needs more can still overflow the
    /// stack and end the process. Default <see langword="null"/>: what the thread allows, which is 64 KiB on a thread with 256 KiB of
    /// stack, 192 KiB with 512 KiB, 400 KiB with 1 MiB, 512 KiB with 1.5 MiB and 1 MiB from 2 MiB up. Script recursion that would leave
    /// less ends in a catchable RangeError, or, between script functions, continues without using host stack. A value set here is kept
    /// free on any thread large enough: a thread gives at most half of its stack (for a value above 512 KiB, all but 256 KiB), so that
    /// script keeps a share and host functions can always be called from code that has not recursed, and a thread with less than 384 KiB
    /// keeps what <c>RuntimeHelpers.EnsureSufficientExecutionStack</c> keeps, about 96 KiB at the call. A larger value leaves script
    /// less depth. The size of a thread is what lies below the highest point at which the host has entered an engine on it.
    /// </summary>
    public int? HostStackReserve { get; set; }

    internal const int SmallThreadStackReserve = 512 << 10;

    /// <summary>
    /// Keeps the .NET collector from stalling over chains of wrappers. Off by default; turn it on when you run scripts you do not trust
    /// and they can reach .NET objects of yours. Read when the engine is created.
    /// <para>
    /// A script can link wrapped objects into a chain through references between the .NET objects themselves, and a full collection
    /// over such a chain takes quadratic time with every thread stopped, which no other limit can end. With this set, the engine holds
    /// some changed wrappers strongly for a while, which cuts the chains.
    /// </para>
    /// <para>
    /// The price is memory: a .NET object you drop is freed later, and a group of dropped objects whose wrappers lead to each other
    /// can stay until the realm is released. An engine dropped without <see cref="ScriptEngine.ReleaseWrappers"/> while a wrapped object
    /// lives on keeps what it held. See "Chains of wrappers and the collector" in the host API documentation.
    /// </para>
    /// </summary>
    public bool BoundWrapperChains { get; set; }

    /// <summary>
    /// How deeply built-ins, host functions, accessors, proxy traps and engine operations may call into script, one call inside another.
    /// All of them are counted together. The call past the bound ends in one of two ways. Where a built-in (other than
    /// <c>Reflect.get</c> and <c>Reflect.set</c>) or a host function makes it,
    /// the run ends with a <see cref="LimitKind.NativeDepth"/> limit the script cannot catch. Where the script's own property read or
    /// write, operator or proxy operation makes it, it throws a RangeError ("Maximum call stack size exceeded") the script can catch,
    /// as recursion between functions does. Default <see cref="int.MaxValue"/>: no count of its own, so such recursion ends
    /// as recursion between script functions does, in a RangeError the script can catch, at <see cref="MaxCallDepth"/> or when the
    /// calling thread's stack is nearly used up.
    /// </summary>
    public int MaxNativeDepth { get; set; } = int.MaxValue;

    /// <summary>Longest string in UTF-16 code units; longer results throw RangeError "Invalid string length". Default 536,870,888.</summary>
    public int MaxStringLength { get; set; } = 536_870_888;
}

/// <summary>Thrown when a resource limit ends the run. Script cannot catch it.</summary>
public sealed class JsLimitException : Exception
{
    internal JsLimitException(LimitKind kind, string message, IReadOnlyList<StackFrameInfo> frames)
        : base(message)
    {
        Kind = kind;
        Frames = frames;
    }

    internal JsLimitException(LimitKind kind, string message, IReadOnlyList<StackFrameInfo> frames, Exception inner)
        : base(message, inner)
    {
        Kind = kind;
        Frames = frames;
    }

    /// <summary>The limit that was hit.</summary>
    public LimitKind Kind { get; }

    /// <summary>Script frames at the point of the limit, innermost first.</summary>
    public IReadOnlyList<StackFrameInfo> Frames { get; }

    /// <summary>The diagnostic describing the limit, set by the engine entry point.</summary>
    public Diagnostic? Report { get; internal set; }

    /// <summary>
    /// The job context of the work the limit ended (see <see cref="ScriptEngine.JobContext"/>): that of the running job, or of the
    /// entry call when the limit was noticed outside a job, also between two jobs. A job that had not started is not named. Null
    /// without <see cref="ScriptEngineOptions.CaptureJobContext"/>, in a replay, and when the process ran out of memory. A
    /// cancellation arrives as an <see cref="OperationCanceledException"/> with this exception inside it.
    /// </summary>
    public object? JobContext { get; internal set; }

    // True for an interrupt that leaves the engine's queued jobs.
    internal bool KeepsJobs { get; set; }
}

/// <summary>A script frame in a captured stack.</summary>
/// <param name="Function">The function name, empty for top-level code.</param>
/// <param name="Source">The source the frame's code came from.</param>
/// <param name="Span">The span of the executing operation.</param>
/// <param name="IsAsync">True for a frame stitched from an async function.</param>
/// <param name="IsConstruct">True when the frame is a <c>new</c> call.</param>
public sealed record StackFrameInfo(string Function, SourceText Source, Span Span, bool IsAsync = false, bool IsConstruct = false)
{
    /// <summary>True for a .NET frame between script frames (a host method); then <see cref="Function"/> is the member name, <see cref="Source"/> names the file when known and <see cref="HostLine"/> is its line (0 when unknown).</summary>
    public bool IsHost { get; init; }

    /// <summary>The 1-based line of a .NET frame, or 0 when the runtime has no line information.</summary>
    public int HostLine { get; init; }

    /// <summary>The offset a stack trace reports for this frame (V8 points at a property name, an operator or a callee, not at the start of the expression); -1 when the span start is used.</summary>
    public int Pos { get; init; } = -1;

    /// <summary>The receiver's type name for a method call (the <c>Array</c> of <c>Array.map</c>), or null for a plain call.</summary>
    public string? TypeName { get; init; }

    /// <summary>True for a built-in function between script frames, shown as <c>at Array.map (&lt;anonymous&gt;)</c>.</summary>
    public bool IsNative { get; init; }

    /// <summary>True for the top-level code of a script, module or eval, which a report shows as <c>&lt;top-level&gt;</c>.</summary>
    public bool IsTopLevel { get; init; }

    /// <summary>The bindings visible in this frame's function (or script) scope with a short preview of each value, present only in a report built by a traced replay; capped (see the JSON documentation).</summary>
    public IReadOnlyList<LocalInfo>? Locals { get; init; }

    /// <summary>The scope the frame was executing in, kept for the explainer of a traced replay.</summary>
    internal Env? ScopeEnv { get; init; }

    /// <summary>The frame's function when it has a name that no scope binds, for the explainer to offer.</summary>
    internal ScriptFunction? Unbound { get; init; }

    /// <summary>The realm of the frame, kept for the explainer of a traced replay.</summary>
    internal Realm? ScopeRealm { get; init; }

    /// <summary>The realm of the frame's function, held weakly.</summary>
    internal WeakReference<Realm>? Origin { get; init; }

    /// <summary>
    /// The realm of the function running in this frame, as one of the engine's <see cref="JsRealm"/>s: for a built-in's frame the
    /// realm that built-in belongs to, for code made by <c>eval</c> or <c>Function</c> the realm it was made in. It is read when asked,
    /// and is meant for the frames of <see cref="ScriptEngine.CaptureStack"/>, <see cref="JsException.Frames"/> and
    /// <see cref="JsLimitException.Frames"/>.
    /// </summary>
    /// <remarks>
    /// Null for a .NET frame; for a frame of a realm that has been released, also when its promise jobs go on, so a frame does not
    /// keep a realm alive or hand it out again; for async frames rebuilt from a record log; in a replay; and in the frames of a
    /// <see cref="Diagnostics.Diagnostic"/>.
    /// </remarks>
    public JsRealm? Realm => Origin is { } held && held.TryGetTarget(out Realm? realm) && !realm.IsReleased && realm.Agent.Recorder is not { Replaying: true }
        ? realm.HostRealm
        : null;

    /// <summary>The position in the original source when the host asked for source maps in stack traces and the generated position has a mapping; null otherwise. <see cref="Source"/> and <see cref="Span"/> stay the generated code's.</summary>
    public MappedLocation? Original { get; init; }

    /// <summary>The 1-based line and column V8 reports: <see cref="Pos"/> when known, else the span start.</summary>
    public LinePosition Position => Source.GetPosition(Pos >= 0 ? Pos : Span.Start);
}

/// <summary>
/// The state of one engine: host, limits, fuel, the job queue and the running frame. Entry points set the
/// current agent for the calling thread, so abstract operations can find the current realm without threading it
/// through every call.
/// </summary>
internal sealed partial class Agent
{
    /// <summary>Set when <see cref="EngineLimits.BoundWrapperChains"/> is: holds some changed wrappers strongly for a while.</summary>
    internal WrapperRetention? Retention;

    [ThreadStatic]
    private static Agent? t_current;

    private long _fuelTotal;
    private double _deadline;
    private long _allocated;
    // The part of _allocated the host charged itself (ScriptEngine.ChargeMemory) and has not given back.
    private long _hostCharged;
    private CancellationToken _cancel;

    // Budgets. The fields above and below are always those of the innermost budget; _budgets holds what each open one set aside.
    // Compiled and interpreted code rely on the following, so keep it true:
    // 1. Fuel is a long decremented in place, and Tick() (or Charge) is called when it goes below zero.
    // 2. A budget changes only when host code enters script, never while script runs between two calls. Closing it puts the outer
    //    budget back exactly, also when the work threw. Code that keeps Fuel in a local must write it back before a call out and
    //    read it again after.
    // 3. Refill points follow from the work done alone, so a replay stops at the same instruction.
    // The wall clock is the one limit that does not follow from the work: inside a budget the log notes where it ran out.
    private List<OpenBudget>? _budgets;
    private long? _fuelLimit;
    private double? _wallClockMs;
    private long? _allocationLimit;
    private int _allocationBudget;
    private int _lastAllocationBudget;
    private long _deadlinePolls;
    private long _budgetsOpened;
    private long _runsEndedByLimit;

    private readonly record struct OpenBudget(long Fuel, long FuelTotal, double Deadline, long? FuelLimit, double? WallClockMs, long Allocated, long? AllocationLimit, int AllocationBudget, bool FreshAllocation, bool Logged, long HostCharged, long Serial, bool OwnBefore);

    // Written by any thread (ScriptEngine.Terminate and the interrupts), read by the engine's thread at every fuel refill. 1 and 3 are
    // consumed when they end a run; 2 is permanent. One field, so that requests made at once settle on one: Terminate wins, then the
    // interrupt that drops the queued jobs.
    private int _stopRequest;

    internal const int NoStop = 0;
    internal const int InterruptStop = 1;
    internal const int TerminateStop = 2;
    internal const int InterruptKeepingJobsStop = 3;

    // Which kind of interrupt was consumed last (engine thread). The limit it raises can be made later than that: a host function's
    // stop token leads here again after the request is gone.
    private bool _interruptKeepsJobs;

    internal Agent(IJsHost host, EngineLimits limits)
    {
        Profiling.Engine(this);
        Host = host;
        Limits = limits;
        _fuelTotal = limits.Fuel;
        if (limits.WallClockMs > 0)
        {
            _deadline = (host is LoggedHost lh0 ? lh0.Inner.MonotonicMs() : host.MonotonicMs()) + limits.WallClockMs;
        }

        _scopeDeadline = _deadline;
        _scopeLimit = limits.WallClockMs;
        Fuel = 0;
        Refill();
        if (_deadline > 0)
        {
            ArmLook(limits.WallClockMs);
        }
    }

    internal static Agent Current => t_current ?? NotRunning();

    // Apart, so that the read of Current is small enough to be compiled into its callers.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Agent NotRunning() => throw Faults.Usage(new InvalidOperationException("No engine is running on this thread."));

    internal static Agent? CurrentOrNull => t_current;

    /// <summary>True once the host has opened a budget on this engine; a log then notes where a limit left a call into script.</summary>
    internal bool BudgetsUsed => _budgets is not null;

    /// <summary>The number of open budgets.</summary>
    internal int BudgetDepth => _budgets?.Count ?? 0;

    /// <summary>Which allocation count charges go to now: 0 for the engine's own, otherwise the fresh one of an open budget.</summary>
    internal int AllocationBudget => _allocationBudget;

    internal long FuelLimit => _fuelLimit ?? Limits.Fuel;

    /// <summary>
    /// Opens a budget and returns its depth, for <see cref="CloseBudget"/>. <paramref name="inScript"/> says script is waiting for this
    /// work to return: it then cannot run past the outer wall-clock deadline. A replay sets no deadline; the log says where one ran out.
    /// </summary>
    internal int OpenNewBudget(in BudgetSpec spec, bool inScript, bool logged, bool ofTask = false)
    {
        bool fresh = spec.AllocationLimit >= 0;
        _beforeUsedUp = null;
        (_budgets ??= []).Add(new OpenBudget(Fuel, _fuelTotal, _deadline, _fuelLimit, _wallClockMs, _allocated, _allocationLimit, _allocationBudget, fresh, logged, _hostCharged, ++_budgetsOpened, _scopeOwn));
        _fuelLimit = spec.Fuel;
        Fuel = Math.Clamp(spec.Fuel, 0, 4096);
        _fuelTotal = spec.Fuel - Fuel;
        double deadline = spec.WallClockMs > 0 && Recorder is not { Replaying: true } ? PollClock() + spec.WallClockMs : 0;
        if (inScript && _deadline > 0 && (deadline <= 0 || deadline > _deadline))
        {
            _wallClockMs ??= Limits.WallClockMs;
        }
        else
        {
            _deadline = deadline;
            _wallClockMs = spec.WallClockMs;
            if (deadline > 0)
            {
                ArmLook(spec.WallClockMs);
            }
        }

        EnterScope(_budgetsOpened, inScript || ofTask);
        if (fresh)
        {
            _allocated = 0;
            _hostCharged = 0;
            _allocationLimit = spec.AllocationLimit;
            _allocationBudget = ++_lastAllocationBudget;
        }

        return _budgets.Count;
    }

    /// <summary>What work started now belongs to: the innermost open budget (0 for none) and how many runs a limit has ended.</summary>
    internal (long Budget, long Limits) RunMark => (_budgets is { Count: > 0 } open ? open[^1].Serial : 0, _runsEndedByLimit);

    /// <summary>Whether that run or budget is over, so that a limit which arrives for it late has nothing left to end.</summary>
    internal bool IsOver((long Budget, long Limits) mark)
        => mark.Limits != _runsEndedByLimit || (mark.Budget != 0 && !(_budgets?.Exists(b => b.Serial == mark.Budget) ?? false));

    internal void NoteRunEndedByLimit() => _runsEndedByLimit++;

    /// <summary>Closes the budget at <paramref name="depth"/> and any left open inside it; true when the log has its start.</summary>
    internal bool CloseBudget(int depth)
    {
        bool logged = false;
        while (_budgets is { } open && open.Count >= depth)
        {
            OpenBudget outer = open[^1];
            open.RemoveAt(open.Count - 1);
            _beforeUsedUp = null;
            Fuel = outer.Fuel;
            _fuelTotal = outer.FuelTotal;
            _deadline = outer.Deadline;
            _fuelLimit = outer.FuelLimit;
            _wallClockMs = outer.WallClockMs;
            if (outer.FreshAllocation)
            {
                _allocated = outer.Allocated;
                _hostCharged = outer.HostCharged;
                _allocationLimit = outer.AllocationLimit;
                _allocationBudget = outer.AllocationBudget;
            }

            logged = outer.Logged;
            if (Stop is { } signal)
            {
                lock (signal.Gate)
                {
                    signal.Close(outer.Serial);
                }
            }

            EnterScope(open.Count > 0 ? open[^1].Serial : 0, outer.OwnBefore);
        }

        // The alarm was set for the budget that closed: the next look reads the clock and sets it for this one.
        if (_deadline > 0)
        {
            Alarm.Ring();
        }

        return logged;
    }

    internal IJsHost Host { get; }

    internal EngineLimits Limits { get; }

    internal Realm Realm = null!;

    /// <summary>The next ticket of [[AsyncEvaluationOrder]] (16.2.1.5.3): modules waiting on top-level await run their dependents in ticket order.</summary>
    internal long ModuleAsyncCounter;

    /// <summary>The root of shapes for objects with a null prototype; per agent so engines on different threads share no mutable shape state.</summary>
    internal Shape NullProtoRoot => _nullProtoRoot ??= new(null, default, 0, null, false);

    private Shape? _nullProtoRoot;

    internal Frame? Frame;

    /// <summary>The engine this agent belongs to (set once, right after construction); shared-memory waiters use it to post to the engine's thread.</summary>
    internal ScriptEngine Engine = null!;

    /// <summary>Atomics wait bookkeeping of this engine; created on first use.</summary>
    internal AtomicsBuiltin.WaitState? AtomicsState;

    /// <summary>Records (or replays) everything the run takes from the host; null only inside a replay-free internal engine.</summary>
    internal Recorder? Recorder;

    /// <summary>True for a run in fast mode: code is compiled with frame-slot bindings. Never set together with <see cref="Trace"/>.</summary>
    internal bool FastMode;

    /// <summary>A finished <c>for-in</c> walk, kept for the next loop.</summary>
    internal ForInState? SpareForIn;

    /// <summary>Calls plus loop back-edges after which a function is compiled to IL; 0 keeps everything interpreted.</summary>
    internal int CompileThreshold;

    /// <summary>
    /// How often compiled code must go on being called before it gets its further forms (CodeCache): the frameless one, and the one
    /// that calls frameless functions directly. <see cref="ScriptEngine.HotFactor"/> times the compile threshold, unless a test or a
    /// measurement sets it.
    /// </summary>
    internal int HotThreshold;

    /// <summary>Whether compilation runs on a pool thread while the interpreter carries on; tests turn it off so compiled code surely runs.</summary>
    internal bool CompileInBackground;

    /// <summary>The optimizing tier, when it is on for this engine.</summary>
    internal RecursiveAI.OneEcma.Jit.Opt.OptSettings? Opt;

    /// <summary>The traced-replay state, or null for a normal run.</summary>
    internal TraceState? Trace;

    // Limit polling reads the real clock without logging it: how often it is read depends on fuel, not on the script.
    internal double PollClock() => Host is LoggedHost lh ? lh.Inner.MonotonicMs() : Host.MonotonicMs();

    /// <summary>The built-in function whose body is running (null while script runs), with its receiver and whether it was called with <c>new</c>; stack traces show it as a frame.</summary>
    internal NativeFunction? CurrentNative;

    internal JsValue CurrentNativeThis;

    internal bool CurrentNativeNew;

    /// <summary>The getter a read of the interpreter loop is about to run as a frame: set by the read and taken by its caller at once.</summary>
    internal ScriptFunction? Entering;

    /// <summary>When set, new realms get the test-harness globals (<c>print</c>, <c>$262</c>).</summary>
    internal bool InstallTest262Host;

    /// <summary>Whether calls in tail position of strict code reuse the frame (<see cref="ScriptEngineOptions.ProperTailCalls"/>).</summary>
    internal bool ProperTailCalls;

    internal int CallDepth;

    internal int NativeDepth;

    /// <summary>Named property visibility walks under way, one inside another, and what the inner ones found (<see cref="JsLegacyHostObject.HeldBelow"/>).</summary>
    internal int VisibilityWalks;

    internal Dictionary<(JsObject Start, string Name), bool>? VisibilityFound;

    /// <summary>
    /// How deeply built-ins, proxies and engine walks over run-time structures may nest on the host stack. A script chooses how long
    /// such a chain is (proxies of proxies, iterator helpers, a built-in handed to another as its callback), and none of them passes
    /// through a script frame, so <see cref="EngineLimits.MaxCallDepth"/> does not see them. Walks that can be loops are loops and pay nothing.
    /// </summary>
    internal const int MaxNesting = 600;

    private int _nesting;

    /// <summary>
    /// Counts one level of recursion on the host stack; every <c>Descend</c> is paired with <see cref="Ascend"/> in a <c>finally</c>.
    /// Past <see cref="MaxNesting"/>, or earlier when the thread is about to run out of stack, the script gets the RangeError it gets for
    /// calls that go too deep.
    /// </summary>
    internal void Descend()
    {
        if (_nesting >= MaxNesting)
        {
            throw Errors.Range("Maximum call stack size exceeded");
        }

        if (!HasStack())
        {
            throw StackRanOut();
        }

        _nesting++;
    }

    internal void Ascend() => _nesting--;

    /// <summary>
    /// The levels held now, for an entry into script to put back with <see cref="RestoreNesting"/>: a limit passes the interpreter
    /// loop without unwinding its frames, and so past what would give back the level a Proxy trap run as a frame holds.
    /// </summary>
    internal int Nesting => _nesting;

    internal void RestoreNesting(int held) => _nesting = held;

    /// <summary><see cref="Descend"/> for a walk that has an answer of its own for too deep, and so must not build an error to say so.</summary>
    internal bool TryDescend()
    {
        if (_nesting >= MaxNesting)
        {
            return false;
        }

        if (!HasStack())
        {
            return false;
        }

        _nesting++;
        return true;
    }

    /// <summary>
    /// What a call into script past <see cref="EngineLimits.MaxNativeDepth"/> throws. Where the script itself made the call, by reading
    /// or writing a property or by an operator, it is the RangeError of deep recursion; where a built-in or a host function calls back,
    /// it is the limit the script cannot catch. <c>Reflect.get</c> and <c>Reflect.set</c> are the script's own read and write.
    /// </summary>
    internal Exception NativeDepthReached() => CurrentNative is null or { Known: KnownBuiltin.ReflectGet or KnownBuiltin.ReflectSet }
        ? StackRanOut()
        : Limit(LimitKind.NativeDepth, "Native code re-entered the interpreter more than " + Limits.MaxNativeDepth + " levels deep");

    /// <summary>The RangeError of calls nested too deeply, thrown after <see cref="HasStack"/> said no.</summary>
    internal static JsException StackRanOut() => Errors.Range("Maximum call stack size exceeded");

    /// <summary>Fuel left in the current chunk; the hot path decrements this.</summary>
    internal long Fuel;

    /// <summary>Fuel the current budget has left, whether or not it is in the chunk at hand; compared across execution tiers.</summary>
    internal long FuelRemaining => _fuelTotal + Fuel;

    /// <summary>The engine's own job queue; each job remembers the allocation count its slot was charged to.</summary>
    internal readonly Queue<(object Run, int AllocationBudget, Realm? Realm)> Jobs = new();

    /// <summary>Set when the host owns the job queue (<see cref="IJsJobQueueHost"/>): jobs go to it instead of <see cref="Jobs"/>.</summary>
    internal LoggedJobs? JobHost;

    /// <summary>Called when the job queue is empty; returns true if it made progress (queued jobs or settled promises), so the loop runs again. Atomics.waitAsync uses it to expire timeouts on virtual time.</summary>
    internal Func<bool>? IdleHook;

    /// <summary>Weak-reference bookkeeping (WeakRef, FinalizationRegistry).</summary>
    internal WeakTracker Weak => _weak ??= new();

    private WeakTracker? _weak;

    /// <summary>Promises rejected while nobody was waiting on them, in rejection order; the entry point reports what is left after the jobs ran.</summary>
    internal readonly List<PromiseObject> UnhandledRejections = [];

    /// <summary>The throw site of the exception being unwound.</summary>
    internal ThrowPoint Unwinding;

    /// <summary>The throw site to give a promise rejected by the call in progress (<see cref="Promises.CallReject"/>).</summary>
    internal ThrowPoint RejectingAt;

    /// <summary>The throw site of the reason the running rejection handler was given.</summary>
    internal ThrowPoint ReactionReasonAt;

    /// <summary>Estimated bytes of one global-symbol-registry entry besides the key's characters: the symbol (with its description reference), the dictionary entry and the key string header.</summary>
    internal const int SymbolRegistryEntryBytes = 160;

    /// <summary>Estimated bytes one queued job holds: the queue slot, the delegate and the closure it captures.</summary>
    internal const int JobBytes = 128;

    internal Dictionary<string, JsSymbol> SymbolRegistry => _symbolRegistry ??= new(StringComparer.Ordinal);

    private Dictionary<string, JsSymbol>? _symbolRegistry;

    internal long Allocated => _allocated;

    /// <summary>While a deferred value is being made: what to take back if that fails.</summary>
    internal List<Action>? DeferredJournal;

    /// <summary>The builder the last JSON.stringify left for the next one, so that each call does not grow its own.</summary>
    internal System.Text.StringBuilder? SpareJson;

    /// <summary>For engine work a script did not cause: what is allocated until <see cref="ResumeAllocationBilling"/> is not counted.</summary>
    internal (long, long?) SuspendAllocationBilling()
    {
        (long, long?) saved = (_allocated, _allocationLimit);
        _allocationLimit = long.MaxValue;
        return saved;
    }

    internal void ResumeAllocationBilling((long Allocated, long? Limit) saved) => (_allocated, _allocationLimit) = saved;

    internal static Agent? Enter(Agent a)
    {
        Agent? old = t_current;
        t_current = a;
        return old;
    }

    internal static void Leave(Agent? old) => t_current = old;

    internal void SetCancellation(CancellationToken t) => _cancel = t;

    /// <summary>Asks the running script to stop at its next fuel check; callable from any thread.</summary>
    internal void RequestStop(int request)
    {
        RequestStopAndFire(request);
        Alarm.Ring();
        AtomicsBuiltin.WakeAgent(this);
    }

    internal bool IsTerminated => Volatile.Read(ref _stopRequest) == 2;

    internal bool StopRequested => Volatile.Read(ref _stopRequest) != 0;

    internal bool InterruptPending => IsInterrupt(Volatile.Read(ref _stopRequest));

    private static bool IsInterrupt(int request) => request is InterruptStop or InterruptKeepingJobsStop;

    // Removes a pending interrupt and returns what it was, or NoStop. A termination stays.
    private int RemoveInterrupt()
    {
        while (true)
        {
            int s = Volatile.Read(ref _stopRequest);
            if (!IsInterrupt(s))
            {
                return NoStop;
            }

            if (Interlocked.CompareExchange(ref _stopRequest, NoStop, s) == s)
            {
                return s;
            }
        }
    }

    // The run is about to end for a pending interrupt.
    private void TakeInterrupt()
    {
        if (RemoveInterrupt() is var s && s != NoStop)
        {
            _interruptKeepsJobs = s == InterruptKeepingJobsStop;
        }
    }

    /// <summary>Withdraws a pending interrupt (not a termination); true when there was one.</summary>
    internal bool ClearInterrupt(bool running)
        => Stop is { } signal ? ClearInterrupt(running, signal) : RemoveInterrupt() != NoStop;

    // Both are full barriers, so that a thread which makes the first token after this sees the request.
    private void SetStopRequest(int request)
    {
        // Merged in one swap, tried again when the field moved: the engine may consume a pending request at any moment, and a
        // second step that found it gone would lose this one. The swap is made even when nothing changes, for its barrier.
        while (true)
        {
            int pending = Volatile.Read(ref _stopRequest);
            int merged = pending == TerminateStop || request == TerminateStop ? TerminateStop
                : pending == InterruptStop || request == InterruptStop ? InterruptStop
                : InterruptKeepingJobsStop;
            if (Interlocked.CompareExchange(ref _stopRequest, merged, pending) == pending)
            {
                return;
            }
        }
    }

    /// <summary>The number of errors the host has made on this engine (see <see cref="JsError.HostStamp"/>).</summary>
    internal long HostErrorsMade;

    // How many stop checks this engine has made. A stop is logged with its number, and a replay stops at the same check.
    private long _stopChecks;

    /// <summary>Throws the termination limit when a stop was requested; an interrupt is consumed by the throw.</summary>
    internal void CheckStop()
    {
        long n = ++_stopChecks;
        if (Recorder is { Reader: { } reader })
        {
            ReplayCut(reader, CutAt.Check, n - EntryChecks);

            // A replay is never asked to stop by a thread; it stops where the recording did.
            if (reader.Peek == LogTag.Stop)
            {
                long at = reader.PeekVarintAfterTag();
                if (n >= (at >> 1))
                {
                    reader.Tag();
                    reader.Varint();
                    throw Stopped((at & 1) != 0);
                }
            }

            return;
        }

        int s = Volatile.Read(ref _stopRequest);
        if (s == 0)
        {
            return;
        }

        TakeInterrupt();

        if (Recorder is { } rec)
        {
            if (rec.Deferring)
            {
                rec.Log.MarkNotReplayable("a stop request ended script inside a host call");
            }
            else
            {
                rec.Log.Tag(LogTag.Stop);
                rec.Log.Varint((ulong)((n << 1) | (s == 2 ? 1L : 0L)));
            }
        }

        throw Stopped(s == TerminateStop);
    }

    /// <summary>Drops the jobs the engine's own queue still holds, as a browser does when it kills a runaway script; a host-owned queue is the host's to clear.</summary>
    internal void DropJobs()
    {
        foreach ((object _, int owner, Realm? _) in Jobs)
        {
            Release(JobBytes, owner);
        }

        Jobs.Clear();
        UnhandledRejections.Clear();
    }

    /// <summary>Spends one unit; at the end of a chunk polls the clock and cancellation.</summary>
    internal void Tick()
    {
        if (--Fuel < 0)
        {
            Refill();
        }
    }

    /// <summary>
    /// <paramref name="count"/> calls of <see cref="Tick"/> at once: the fuel runs out, and the clock is polled, exactly where they
    /// would, in time proportional to the number of chunks and not to the count.
    /// </summary>
    internal void Ticks(long count)
    {
        // While a limit is being described a refill gives nothing, so a chunk may be overdrawn: then one unit goes at a time.
        while (count > 0 && count > Fuel)
        {
            count -= Math.Max(Fuel, 0) + 1;
            Fuel = 0;
            Tick();
        }

        Fuel -= count;
    }

    internal void Charge(long units)
    {
        Fuel -= units;
        if (Fuel < 0)
        {
            Refill();
        }
    }

    // A script chooses how long a prototype chain, a chain of bound functions or proxies, or a chain of scopes is, and walking one is
    // work that must reach the clock and cancellation like any other. The first links are free, so programs of ordinary shape are
    // billed as if there were no such rule, and so are the walks the property caches remember (they are far shorter): the bill never
    // depends on whether a cache answered.

    /// <summary>Links of a chain that one walk follows without spending fuel; each link after them costs a step.</summary>
    internal const int FreeLinks = 64;

    /// <summary>Called for each link a walk follows, with the walk's own count.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Link(ref int links)
    {
        if (++links > FreeLinks)
        {
            ChargeChain(1);
        }
    }

    /// <summary>For a shortcut that walked <paramref name="links"/> links and succeeded; one that gives up charges nothing, the general path then does.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Links(int links)
    {
        if (links > FreeLinks)
        {
            ChargeChain(links - FreeLinks);
        }
    }

    // Not while a limit is being described (the report walks chains too, and there is nothing left to spend), nor for what the
    // tracer of a replay reads: the recorded run did not read it, so it must not move the replay's limits.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ChargeChain(int steps)
    {
        if (t_current is { _describingLimit: 0, Observing: 0 } agent)
        {
            agent.Charge(steps);
        }
    }

    /// <summary>The headline of a run that ended on a real out-of-memory failure; it names no figure, because the budget did not trip.</summary>
    internal const string MemoryExhaustedHeadline = "Execution ran out of memory: the process could not allocate more";

    /// <summary>
    /// The limit that stands for a .NET <see cref="OutOfMemoryException"/> reaching the engine: the host or the runtime could not
    /// satisfy an allocation the budget did not cover. Script cannot catch it, and the run ends like any other memory limit.
    /// </summary>
    internal JsLimitException MemoryExhausted()
    {
        Recorder?.Log.MarkNotReplayable("the process ran out of memory");
        return Limit(LimitKind.Memory, MemoryExhaustedHeadline);
    }

    /// <summary>Strings at least this long cost fuel in proportion to their length when compared, hashed, converted to a number or used as a key.</summary>
    internal const int LongTextChars = 4096;

    /// <summary>Charges the running engine for reading a long string; like a chain walk, not while a report is built or the tracer looks.</summary>
    internal static void ChargeText(int steps) => ChargeChain(steps);

    // The fewest keys, listed from a length alone, that are accounted for before the list is made, and the bytes of each.
    private const int ManyIndexKeys = 1 << 20;
    private const long IndexKeyBytes = 40;

    /// <summary>
    /// Accounts for the keys of a string or typed array before they are listed: a length can stand for hundreds of millions of
    /// keys, which one operator would otherwise make, with no look at any limit, until the process has no memory left.
    /// </summary>
    internal static void AllocIndexKeys(int count)
    {
        if (count >= ManyIndexKeys && t_current is { Observing: 0 } agent)
        {
            agent.Alloc(count * IndexKeyBytes);
        }
    }

    private JsLimitException WallClockLimit(double ms) => Limit(LimitKind.WallClock, "Execution exceeded the wall-clock limit of " + ms.ToString(System.Globalization.NumberFormatInfo.InvariantInfo) + " ms");

    internal bool InScript => NativeDepth > 0 || CurrentNative is not null || Settling;

    /// <summary>True while the engine settles a promise itself where a resolving function, then the current built-in, used to.</summary>
    internal bool Settling;

    // Throws when the deadline has passed (or will have, <aheadMs> from now). While a budget is open the engine can go on after such a
    // limit, so the log notes at which poll it fired and a replay fires at that poll.
    // numbered: a stop check was made just before, so a place in the log can name it.
    private void CheckDeadline(double aheadMs = 0, bool numbered = true)
    {
        bool budgeted = _budgets is { Count: > 0 } && _describingLimit == 0;
        if (budgeted)
        {
            _deadlinePolls++;
            if (Recorder is { Reader: { } reader } && reader.Peek == LogTag.Deadline && _deadlinePolls >= reader.PeekVarintAfterTag())
            {
                reader.Tag();
                reader.Varint();
                throw WallClockLimit(reader.Double());
            }
        }

        // A replay that will be told where to end does not end by its own clock before it gets there.
        if (_deadline > 0 && PollClock() + aheadMs > _deadline && Recorder?.CutAhead() != true)
        {
            double ms = _wallClockMs ?? Limits.WallClockMs;
            if (budgeted && Recorder is { Replaying: false } rec && rec.Log.IsReplayable)
            {
                rec.Log.Tag(LogTag.Deadline);
                rec.Log.Varint((ulong)_deadlinePolls);
                rec.Log.Double(ms);
            }
            else if (!budgeted)
            {
                if (numbered)
                {
                    NoteCut(CutAt.Check, _stopChecks - EntryChecks, StopCause.WallClock, ms);
                }
                else if (Recorder is { Replaying: false, Deferring: true } inHost)
                {
                    inHost.Log.MarkNotReplayable("a BigInt operation that could not end before the wall-clock limit was refused inside a host call");
                }
            }

            throw WallClockLimit(ms);
        }
    }

    /// <summary>
    /// Polls cancellation and the wall clock without spending fuel; long native kernels call it between pieces of work.
    /// <paramref name="waiting"/> marks a poll of a blocked wait, whose number depends on timing and so cannot be replayed.
    /// </summary>
    internal void CheckInterrupts(bool waiting = false)
    {
        if (_describingLimit > 0)
        {
            return;
        }

        if (UnnumberedPolls)
        {
            PollUnnumbered();
            return;
        }

        CheckStop();
        if (_cancel.IsCancellationRequested)
        {
            NoteCut(CutAt.Check, _stopChecks - EntryChecks, StopCause.Cancel, 0);
            throw Limit(LimitKind.Cancelled, "Execution was cancelled");
        }

        if (!waiting)
        {
            CheckDeadline();
        }
        else if (_deadline > 0 && PollClock() > _deadline)
        {
            if (_budgets is { Count: > 0 } && InScript)
            {
                Recorder?.Log.MarkNotReplayable("the wall-clock limit ran out while script was blocked in a wait");
            }

            throw WallClockLimit(_wallClockMs ?? Limits.WallClockMs);
        }
    }

    /// <summary>Whether <see cref="CheckInterrupts"/> of a blocked wait would end it for a stop request or the wall clock. Any thread.</summary>
    internal bool StopDueWhileWaiting => StopRequested || (_deadline > 0 && PollClock() > _deadline);

    /// <summary>Largest amount of work (in steps) one kernel that cannot be interrupted midway may be charged; about a second and a half.</summary>
    internal const long MaxUninterruptibleWork = 100_000_000;

    // Roughly what one step costs in wall time, used to refuse a kernel that cannot finish before the deadline.
    private const double MsPerStep = 0.000015;

    /// <summary>
    /// Charges <paramref name="steps"/> of fuel for a native kernel whose cost grows with its operands, before it runs. A kernel that
    /// would exceed the remaining fuel never starts. One that cannot be interrupted midway (<paramref name="interruptible"/> false)
    /// is also refused when it is larger than <see cref="MaxUninterruptibleWork"/> or could not finish before the wall-clock deadline;
    /// an interruptible one polls <see cref="CheckInterrupts"/> itself between pieces.
    /// </summary>
    internal void ChargeWork(long steps, bool interruptible)
    {
        if (_describingLimit > 0 || steps <= 0)
        {
            return;
        }

        if (!interruptible)
        {
            if (steps > MaxUninterruptibleWork)
            {
                throw Limit(LimitKind.Fuel, "Execution exceeded the step limit: one BigInt operation needs about " + steps.ToString(System.Globalization.NumberFormatInfo.InvariantInfo) + " steps and may take at most " + MaxUninterruptibleWork.ToString(System.Globalization.NumberFormatInfo.InvariantInfo));
            }

            if (steps > 65536)
            {
                CheckDeadline(steps * MsPerStep, numbered: false);
            }
        }

        Charge(steps);
    }

    private void Refill()
    {
        // A report reads values after a limit is spent; a limit raised from inside its own description would be described again, without end.
        if (_describingLimit > 0)
        {
            return;
        }

        // Give back what the finished chunk did not use (negative overshoot is consumed).
        // Not without end: many runs on a spent engine must not wrap the count around.
        _fuelTotal += Fuel < 0 && _fuelTotal > long.MinValue / 2 ? Fuel : 0;
        CheckStop();
        if (_sampleRequested != 0)
        {
            Sample();
        }

        if (_cancel.IsCancellationRequested)
        {
            NoteCut(CutAt.Check, _stopChecks - EntryChecks, StopCause.Cancel, 0);
            throw Limit(LimitKind.Cancelled, "Execution was cancelled");
        }

        CheckDeadline();
        if (_fuelTotal <= 0)
        {
            throw Limit(LimitKind.Fuel, "Execution exceeded the step limit of " + FuelLimit.ToString(System.Globalization.NumberFormatInfo.InvariantInfo) + " steps");
        }

        long take = Math.Min(_fuelTotal, 4096);
        _fuelTotal -= take;
        Fuel = take;
        ForgetActs(CallDepth);
    }

    /// <summary>Accounts for an allocation of about <paramref name="bytes"/> bytes before it happens.</summary>
    internal void Alloc(long bytes)
    {
        if (_describingLimit > 0)
        {
            return;
        }

        _allocated += bytes;
        if (_allocated > (_allocationLimit ?? Limits.MaxAllocatedBytes))
        {
            throw AllocationLimitReached();
        }

        // A built-in that copies or lists something long costs a step or so however long it is, so a loop of them would reach the
        // clock and cancellation only every few thousand times round. What they allocate grows with the length: poll by that too.
        // Polling spends no fuel, and allocations are the same in a replay, so bills and stopping points do not change.
        if (Observing == 0 && (_unpolled += Math.Min(bytes, BytesPerPoll)) >= BytesPerPoll)
        {
            _unpolled = 0;
            CheckInterrupts();
        }
    }

    private const long BytesPerPoll = 1 << 20;

    /// <summary>Whether <paramref name="bytes"/> more would be within the allocation limit.</summary>
    internal bool CanAlloc(long bytes) => _describingLimit > 0 || _allocated + bytes <= (_allocationLimit ?? Limits.MaxAllocatedBytes);

    /// <summary>
    /// Whether what reads a value now is a host function, which a replay does not run (one that it runs again counts too, so that both
    /// runs answer alike).
    /// </summary>
    internal bool ReadsForHost => Recorder is { } rec && (rec.Replaying ? rec.LiveDepth > 0 : rec.InHostFn);

    /// <summary>
    /// Charges the running engine for a string of <paramref name="length"/> characters copied out of others, which script can keep.
    /// Short ones are not counted: what holds them is, and they are no larger than a small multiple of that.
    /// </summary>
    internal static void AllocCopy(int length)
    {
        if (length >= SliceRope.Shortest)
        {
            t_current?.Alloc(2L * length);
        }
    }

    /// <summary><see cref="Alloc"/> when that neither polls nor reaches the limit; else false, and nothing is accounted for.</summary>
    internal bool TryAlloc(long bytes)
    {
        long allocated = _allocated + bytes;
        long unpolled = _unpolled + bytes;
        if (unpolled >= BytesPerPoll || allocated > (_allocationLimit ?? Limits.MaxAllocatedBytes) || _describingLimit > 0 || Observing != 0)
        {
            return false;
        }

        _allocated = allocated;
        _unpolled = unpolled;
        return true;
    }

    private JsLimitException AllocationLimitReached() => Limit(LimitKind.Memory, "Execution exceeded the allocation limit of " + (_allocationLimit ?? Limits.MaxAllocatedBytes).ToString(System.Globalization.NumberFormatInfo.InvariantInfo) + " bytes");

    /// <summary>See <see cref="ScriptEngine.ChargeSteps"/>.</summary>
    internal void ChargeHostSteps(long steps)
    {
        // One step past what is left ends the run like any other; charging more could overflow the counters.
        long left = Math.Max(0, FuelRemaining);
        Charge(steps <= left ? steps : left + 1);
    }

    /// <summary>See <see cref="ScriptEngine.ChargeMemory"/>.</summary>
    internal void ChargeHostMemory(long bytes)
    {
        if (_describingLimit > 0)
        {
            return;
        }

        // Compared by subtraction, and capped at half the range so that later additions to the count cannot overflow either.
        long limit = Math.Clamp(_allocationLimit ?? Limits.MaxAllocatedBytes, 0, long.MaxValue / 2);
        if (bytes > limit - _allocated)
        {
            throw AllocationLimitReached();
        }

        _hostCharged += bytes; // first: Alloc may end the run on a stop request after it has counted the bytes
        Alloc(bytes);
    }

    /// <summary>See <see cref="ScriptEngine.ReleaseMemory"/>.</summary>
    internal void ReleaseHostMemory(long bytes)
    {
        long given = Math.Min(bytes, _hostCharged);
        _hostCharged -= given;
        Release(given);
    }

    private long _unpolled;

    // Describing a limit or explaining an error reads frame locals and values, which can flatten ropes. That work belongs to the report,
    // not to the script: it is not charged (so it cannot raise a limit from inside its own description, nor make a traced replay hit a
    // limit the recorded run did not), and it leaves no cache behind that would hide a later charge.
    private int _describingLimit;

    /// <summary>True while a report is being built; allocation is not charged and ropes flatten without caching.</summary>
    internal bool Diagnosing => _describingLimit > 0;

    /// <summary>Above zero while the replay tracer looks at values: reads of host objects then neither call the host nor read the record log.</summary>
    internal int Observing;

    /// <summary>Runs <paramref name="work"/> as diagnostics work (see <see cref="Diagnosing"/>).</summary>
    internal T Diagnose<T>(Func<T> work)
    {
        _describingLimit++;
        long calls = NativeCalls;
        long checks = StackChecks;
        try
        {
            return work();
        }
        finally
        {
            NativeCalls = calls;
            StackChecks = checks;
            _describingLimit--;
        }
    }

    /// <summary>The kind of the limit whose message a failed entry call recorded, if it is one of the engine's limits.</summary>
    internal static LimitKind? LimitKindOf(string message) => message switch
    {
        _ when message.StartsWith("Execution exceeded the allocation limit", StringComparison.Ordinal) => LimitKind.Memory,
        _ when message.StartsWith("Execution ran out of memory", StringComparison.Ordinal) => LimitKind.Memory,
        _ when message.StartsWith("Execution exceeded the step limit", StringComparison.Ordinal) => LimitKind.Fuel,
        _ when message.StartsWith("Execution exceeded the wall-clock limit", StringComparison.Ordinal) => LimitKind.WallClock,
        _ => null,
    };

    /// <summary>
    /// The limit a replay raises where the recorded run reached it in work that a replay does not do. What it counts is left used up, as
    /// in the recorded run, for the entry calls that follow.
    /// </summary>
    internal JsLimitException LimitReachedInHostCall(LimitKind kind, string message)
    {
        _beforeUsedUp ??= (FuelRemaining, _allocated);
        if (kind == LimitKind.Memory)
        {
            _allocated = Math.Max(_allocated, (_allocationLimit ?? Limits.MaxAllocatedBytes) + 1);
        }
        else if (kind == LimitKind.Fuel)
        {
            _fuelTotal = 0;
            Fuel = 0;
        }

        return Limit(kind, message);
    }

    internal JsLimitException Limit(LimitKind kind, string message)
    {
        _describingLimit++;
        try
        {
            return new(kind, message, CaptureFrames(20)) { JobContext = JobContext };
        }
        finally
        {
            _describingLimit--;
        }
    }

    /// <summary>Walks the frame chain, innermost first.</summary>
    internal List<StackFrameInfo> CaptureFrames(int max, JsObject? skipUntil = null, bool map = true)
    {
        int room = skipUntil is null ? max : max + 16;
        int cut = -1;
        var list = new List<StackFrameInfo>();
        if (CurrentNative is { } top && !(CurrentNativeNew && HiddenConstructors.Contains(top.Slots[1].IsString ? top.Slots[1].AsString : string.Empty)) && NativeInfo(top, CurrentNativeThis, CurrentNativeNew) is { } topInfo)
        {
            list.Add(topInfo);
        }

        Frame? last = null;
        int depth = CallDepth;
        for (Frame? f = Frame; f is not null && list.Count < room; f = f.Caller)
        {
            // Frameless calls made above this frame (Frameless.cs): their records lie between its depth and that of the frame above.
            for (; depth > f.Depth && list.Count < room; depth--)
            {
                list.Add(Acts[depth].ToInfo());
                if (skipUntil is not null && ReferenceEquals(Acts[depth].Func, skipUntil))
                {
                    cut = list.Count - 1;
                }

                if (Acts[depth].NativeCaller is { } by && list.Count < room && NativeInfo(by, Acts[depth].NativeCallerThis, Acts[depth].NativeCallerNew) is { } byInfo)
                {
                    list.Add(byInfo);
                }
            }

            if (list.Count >= room)
            {
                break;
            }

            depth = f.Depth - 1;
            list.Add(f.ToInfo());
            if (skipUntil is not null && ReferenceEquals(f.Func, skipUntil))
            {
                cut = list.Count - 1;
            }

            last = f;
            if (f.NativeCaller is { } n && list.Count < room && NativeInfo(n, f.NativeCallerThis, f.NativeCallerNew) is { } ni)
            {
                list.Add(ni);
            }
        }

        // Async stack: the awaiting async functions behind the bottom frame, as V8 shows them ("at async main").
        if (last is { Owner: PromiseObject p } && last.Code.IsAsync)
        {
            int guard = 0;
            while (p.AwaitedBy is { State: FrameState.Awaiting } y && list.Count < room && guard++ < 1000)
            {
                list.Add(y.ToInfo(async: true));
                if (y.Owner is not PromiseObject next)
                {
                    break;
                }

                p = next;
            }
        }

        // Work a host task started: the frames that were running when it began, after the real ones, as async frames.
        if (AsyncStackContext.TailFor(this) is { } tail)
        {
            foreach (StackFrameInfo t in tail)
            {
                if (list.Count >= room)
                {
                    break;
                }

                list.Add(t.IsAsync ? t : t with { IsAsync = true });
            }
        }

        if (cut >= 0)
        {
            list.RemoveRange(0, cut + 1);
        }

        if (list.Count > max)
        {
            list.RemoveRange(max, list.Count - max);
        }

        if (StackMaps is not null && map)
        {
            ApplySourceMaps(list);
        }

        return list;
    }

    /// <summary>Finds the source map of a script by its name; null when the host has none. Set by <see cref="ScriptEngine.UseStackSourceMaps"/>.</summary>
    internal Func<string, SourceMaps.SourceMap?>? StackMaps;

    /// <summary>Texts of the scripts and modules run so far by name, so a replay can rebuild the frames of an async context it reads from the log.</summary>
    internal readonly Dictionary<string, SourceText> Sources = new(StringComparer.Ordinal);

    /// <summary>
    /// Code not yet compiled whose function still has its body in the tree, made since the last entry ended. Only scripts and modules
    /// add to it: code that script makes, by <c>eval</c> or <c>Function</c>, could fill it without bound within one entry.
    /// </summary>
    internal List<FunctionCode>? UncalledWithBodies;

    private long _parsedChars;

    /// <summary>
    /// The <see cref="Syntax.ParseOptions.LazySourceMinLength"/> for the next source of <paramref name="length"/> characters. The tree of
    /// a function that has not been called is held until it is, and a page of many scripts holds all of theirs, so the limit is on
    /// what the engine has parsed altogether: a little code is kept whole and parsed once, and past that bodies are dropped.
    /// </summary>
    internal int TreeThreshold(int length)
    {
        _parsedChars += length;
        return _parsedChars < Syntax.ParseOptions.DefaultLazySourceMinLength ? int.MaxValue : 0;
    }

    private Dictionary<string, SourceMaps.SourceMap?>? _stackMapCacheTable;
    private Dictionary<string, SourceMaps.SourceMap?> _stackMapCache => _stackMapCacheTable ??= new(StringComparer.Ordinal);

    internal void ClearStackMapCache() => _stackMapCacheTable?.Clear();

    /// <summary>Adds the original position (ECMA-426 12.1) to every script frame whose source has a map with a mapping there.</summary>
    internal void ApplySourceMaps(List<StackFrameInfo> list)
    {
        for (int i = 0; i < list.Count; i++)
        {
            StackFrameInfo f = list[i];
            if (f.IsNative || f.IsHost || f.Original is not null)
            {
                continue;
            }

            string name = f.Source.Name;
            if (!_stackMapCache.TryGetValue(name, out SourceMaps.SourceMap? map))
            {
                try
                {
                    map = StackMaps!(name);
                }
                catch (Exception e) when (Faults.NoteHost(e, "source map resolver"))
                {
                    throw; // the filter declines: never reached
                }
                _stackMapCache[name] = map;
            }

            if (map is null)
            {
                continue;
            }

            LinePosition p = f.Position;
            if (map.TryGetOriginalPosition(p.Line - 1, p.Column - 1, out SourceMaps.OriginalPosition op))
            {
                list[i] = f with { Original = new MappedLocation(op.Source.Url ?? "<unknown>", op.Line + 1, op.Column + 1, op.Line + 1, op.Column + 1, op.Name) };
            }
        }
    }

    // V8 leaves these constructors out of the trace of the error they raise or create.
    private static readonly HashSet<string> HiddenConstructors =
    [
        "Error", "TypeError", "RangeError", "SyntaxError", "ReferenceError", "EvalError", "URIError", "AggregateError", "SuppressedError", "Array", "Proxy",
    ];

    private static StackFrameInfo? NativeInfo(NativeFunction fn, JsValue thisValue, bool isNew)
    {
        string name = fn.Slots[1].IsString ? fn.Slots[1].AsString : string.Empty;
        if (name.Length == 0)
        {
            return null!;
        }

        return new StackFrameInfo(name, Frame.NativeSource, new Span(0, 0), false, isNew) { Origin = fn.Realm.Weak, IsNative = true, TypeName = isNew || thisValue.IsNullish ? null : Frame.TypeNameOf(thisValue) };
    }

    /// <summary>Gives back bytes that were charged for something that has now gone (a job that ran, a reaction that fired); the total never goes below zero.</summary>
    internal void Release(long bytes)
    {
        if (_describingLimit > 0)
        {
            return;
        }

        _allocated = Math.Max(0, _allocated - bytes);
    }

    /// <summary>
    /// Gives bytes back to the count they were charged to, which need not be the current one: a job queued under one budget can run
    /// under another. Nothing happens when that budget has closed, so no budget ever gains room it did not pay for.
    /// </summary>
    internal void Release(long bytes, int allocationBudget)
    {
        if (allocationBudget == _allocationBudget)
        {
            Release(bytes);
            return;
        }

        if (_describingLimit > 0 || _budgets is not { } open)
        {
            return;
        }

        for (int i = open.Count - 1; i >= 0; i--)
        {
            OpenBudget b = open[i];
            if (b.FreshAllocation && b.AllocationBudget == allocationBudget)
            {
                open[i] = b with { Allocated = Math.Max(0, b.Allocated - bytes) };
                return;
            }
        }
    }

    internal void EnqueueJob(Action job, Realm? jobRealm = null) => EnqueueCaptured(JobContextHook is null ? job : UnderJobContext(CaptureJobContext(), job), jobRealm);

    /// <summary>Queues a job that makes its own job context current, having captured it when its work was set up.</summary>
    internal void EnqueueCaptured(object job, Realm? jobRealm = null, bool cleanup = false)
    {
        // HTML runs no job whose realm belongs to a document that is not fully active; 9.5 leaves when (and so whether) a job runs to the host,
        // which says so when it releases the realm.
        if (jobRealm?.DropsJob(cleanup) == true)
        {
            return;
        }

        // 9.5 HostEnqueuePromiseJob: a queued job is retained until it runs, so a loop that queues without yielding grows without bound.
        Alloc(JobBytes);
        if (JobHost is { } owner)
        {
            // 9.5, 9.13: the host owns the queue and decides when the job runs.
            owner.Enqueue(Realm, cleanup ? HostJobKind.FinalizationCleanup : HostJobKind.Promise, job, jobRealm);
            return;
        }

        Jobs.Enqueue((job, _allocationBudget, jobRealm));

        Host.JobEnqueued();
    }

    /// <summary>
    /// True while an await is queuing its resumption. Host code reached from there may evaluate or call, but the queue waits: the
    /// function is still on the stack, and must not be resumed, ended and its frame reused under itself.
    /// </summary>
    internal bool QueuingAwait;

    /// <summary>Runs a queued job: a promise reaction, or an action.</summary>
    internal static void RunQueued(object job)
    {
        if (job is PromiseJob reaction)
        {
            reaction.Run();
        }
        else
        {
            ((Action)job)();
        }
    }

    /// <summary>Runs queued jobs until the queue is empty (HostEnqueuePromiseJob consumer).</summary>
    internal void RunJobs()
    {
        // ClearKeptObjects (9.10.3): the synchronous run that led here has ended, and so has each job below. A host that owns the job
        // queue calls it itself, at the end of its microtask checkpoint.
        if (JobHost is null)
        {
            _weak?.ClearKept();
        }

        // Only loading a module drains while an await is queuing (see QueuingAwait): that needs its own jobs, and no function's.
        List<(object, int, Realm?)>? held = null;
        try
        {
            while (true)
            {
                while (Jobs.Count > 0)
                {
                    // Each job boundary is a stop point, so a chain of tiny jobs that queue each other is noticed (HTML: perform a microtask checkpoint).
                    CheckStop();
                    (object job, int owner, Realm? jobRealm) = Jobs.Dequeue();
                    if (QueuingAwait && job is AwaitReaction { Frame.Queuing: true })
                    {
                        (held ??= []).Add((job, owner, jobRealm));
                        continue;
                    }

                    Release(JobBytes, owner); // the queue holds a job only until it runs
                    Tick();
                    RunQueued(job);
                    _weak?.ClearKept();
                }

                if (IdleHook is not null && IdleHook())
                {
                    continue;
                }

                // A host-defined collection point at the end of the macrotask (9.10.4.1 note): without one a script that only
                // allocates WeakRef targets in a long run would pin them all. Collecting can queue cleanup jobs, which run next.
                if (_weak is { HasTargets: true } && Host.WantsWeakCollection())
                {
                    Weak.Collect(this, everything: false);
                    if (Jobs.Count > 0)
                    {
                        continue;
                    }
                }

                break;
            }
        }
        finally
        {
            if (held is not null)
            {
                // Back to the front, in the order they had.
                (object, int, Realm?)[] later = [.. Jobs];
                Jobs.Clear();
                foreach ((object, int, Realm?) job in held.Concat(later))
                {
                    Jobs.Enqueue(job);
                }
            }
        }
    }
}
