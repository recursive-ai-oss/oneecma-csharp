using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma.Jit.Opt;

/// <summary>Makes the method for a finished graph.</summary>
internal interface IBackend
{
    /// <summary>
    /// The method that takes the place of <see cref="OptData.Baseline"/>: a delegate of the same type, bound to <paramref name="data"/>,
    /// with <see cref="OptData.Constants"/> and <see cref="OptData.Points"/> filled in. Null when the graph holds something it does not
    /// do, in which case the function keeps what it has, or when the method is still being compiled and will install itself
    /// (<see cref="OptData.Pending"/>).
    /// </summary>
    [RequiresDynamicCode("Emits IL.")]
    Delegate? Compile(Graph graph, OptData data);
}

/// <summary>Turns the optimizing tier on for an engine. Without one nothing differs in any way.</summary>
internal sealed class OptSettings
{
    /// <summary>
    /// Calls, counted from the request to compile the code, after which a function is optimized. Low, so that the methods, and the
    /// compiler's own code with them, are compiled early in a process rather than while it works.
    /// </summary>
    internal int Threshold = 1_000;

    /// <summary>
    /// Calls that code makes before it is optimized when other code with its bytecode has already made <see cref="Threshold"/> calls:
    /// long enough for its own sites to have been seen. Never more than <see cref="Threshold"/>.
    /// </summary>
    internal int KnownThreshold = 200;

    /// <summary>Calls and loop turns of a function before the interpreter records what it sees there.</summary>
    internal int RecordAfter = CodeCache.AdoptAt;

    /// <summary>
    /// Levels of calls built into their caller, at most 3. 0, because with today's lowering an inlined call costs more than the call
    /// it replaces.
    /// </summary>
    internal int MaxInlineDepth;

    /// <summary>
    /// A call of a small function that only reads is replaced by its body (<see cref="Leaves"/>), at any depth. Off: no program has
    /// been measured to run faster with it.
    /// </summary>
    internal bool InlineLeaves;

    /// <summary>
    /// Only functions with a loop are recorded for and optimized. A call costs the same in an optimized method, so a body that runs
    /// once per call has little to win back for what its recording and compiling cost.
    /// </summary>
    internal bool LoopsOnly = true;

    /// <summary>Whether this tier is to do anything with <paramref name="code"/>.</summary>
    internal bool Wants(FunctionCode code) => !LoopsOnly || code.HasLoop;

    /// <summary>Testing: every guard of this many fails, and a failing one is added before each observable node; 0 for never.</summary>
    internal int StressEvery;

    /// <summary>Counted down by the stress guards.</summary>
    internal int StressCount;

    internal IBackend? Backend;

    /// <summary>When set, a line for every function considered and every guess that failed, for tests and measuring tools.</summary>
    internal List<string>? Log;

    /// <summary>Null: <see cref="RecordedFeedback"/>.</summary>
    internal IFeedback? Feedback;

    /// <summary>What engines made on this thread are given. Set by tests and measuring harnesses.</summary>
    [ThreadStatic]
    internal static OptSettings? ForThisThread;

    /// <summary>
    /// The <see cref="AppContext"/> switch with which an application turns the tier on, for measuring it, with the settings' defaults:
    /// set in the application's runtime configuration or by <see cref="AppContext.SetSwitch"/> before its engines are made. Off when
    /// absent.
    /// </summary>
    internal const string Switch = "RecursiveAI.OneEcma.OptimizingTier";

    /// <summary>The settings of an engine being made on this thread; null: without the tier.</summary>
    internal static OptSettings? ForNewEngine() =>
        ForThisThread ?? (AppContext.TryGetSwitch(Switch, out bool on) && on ? new OptSettings { Backend = new Backend() } : null);

    /// <summary>A forced run: every function that can be is optimized as early as it can be.</summary>
    internal static OptSettings Forced(IBackend backend) => new() { Threshold = 2, RecordAfter = 0, MaxInlineDepth = 3, InlineLeaves = true, LoopsOnly = false, Backend = backend };
}

/// <summary>Where the decision to optimize is taken and the result installed.</summary>
internal static class Optimizer
{
    /// <summary>
    /// Puts the frameless form back where an optimized method stands: what that method guesses at belongs to a realm being released.
    /// </summary>
    internal static void Discard(FunctionCode code)
    {
        lock (code)
        {
            code.OptEpoch++;
            code.NoteAgain();
            if (code.Free?.Target is OptData data)
            {
                code.Free = data.Baseline;
                code.OptCountdown = 0;
            }
        }
    }

    /// <summary>Nothing is to be made of this bytecode: its call sites need not note what they call, here or in code made later.</summary>
    internal static void GiveUp(FunctionCode code)
    {
        code.StopNoting();
        if (code.Share is { } share)
        {
            share.GivenUp = true;
        }
    }

    /// <summary>
    /// Called on the engine's thread from the prologue of a frameless call whose countdown ran out. Runs no script and bills nothing.
    /// </summary>
    internal static void Consider(Agent ag, ScriptFunction fn)
    {
        if (ag.Opt is not { Backend: { } backend } opt || fn.Code.Free is not { } baseline || !RuntimeFeature.IsDynamicCodeSupported)
        {
            return;
        }

        if (!ag.CountForOptimizer(opt, fn.Code))
        {
            return;
        }

        // The graph and its IL are made on this thread, at whatever depth the script is, even where the method is compiled on
        // another. Without room to spare that waits for a later call, as compiled code's further forms do.
        if (!ag.HasHostRoom(4 * Agent.CompiledMargin(fn.Code)))
        {
            Agent.OptimizeLater(fn.Code);
            return;
        }

        if (Builder.Build(fn.Code, opt.Feedback ?? RecordedFeedback.Instance, opt.StressEvery, ag, opt.MaxInlineDepth, opt.InlineLeaves) is not { } graph)
        {
            opt.Log?.Add("refused " + fn.Code.Name + ": " + Builder.Refusal(fn.Code));
            GiveUp(fn.Code);
            return;
        }

        Passes.Run(graph);
        var data = new OptData(fn.Code, baseline);
        bool made = backend.Compile(graph, data) is { } free && free.GetType() == baseline.GetType() && (fn.Code.Free = free) is not null;
        if (!made && !data.Pending)
        {
            GiveUp(fn.Code);
        }

        opt.Log?.Add((made ? "made " : data.Pending ? "queued " : "not lowered ") + fn.Code.Name + " inlined " + graph.MaxInlineDepth + " leaves " + graph.Leaves + " instructions " + fn.Code.Ops.Length);
    }
}
