using System.Diagnostics.CodeAnalysis;

namespace RecursiveAI.OneEcma.Jit.Opt;

/// <summary>Makes the method for a finished graph.</summary>
internal interface IBackend
{
    /// <summary>
    /// The method that takes the place of <see cref="OptData.Baseline"/>: a delegate of the same type, bound to <paramref name="data"/>,
    /// with <see cref="OptData.Constants"/> and <see cref="OptData.Points"/> filled in. Null when the graph holds something it does not
    /// do, in which case the function keeps what it has.
    /// </summary>
    [RequiresDynamicCode("Emits IL.")]
    Delegate? Compile(Graph graph, OptData data);
}

/// <summary>Turns the optimizing tier on for an engine. Without one nothing differs in any way.</summary>
internal sealed class OptSettings
{
    /// <summary>Calls, counted from the request to compile the code, after which a function is optimized.</summary>
    internal int Threshold = 30_000;

    /// <summary>Testing: every guard of this many fails, and a failing one is added before each observable node; 0 for never.</summary>
    internal int StressEvery;

    /// <summary>Counted down by the stress guards.</summary>
    internal int StressCount;

    internal IBackend? Backend;

    /// <summary>Null: the builder reads what the interpreter's own caches hold.</summary>
    internal IFeedback? Feedback;

    /// <summary>What engines made on this thread are given. Set by tests and measuring harnesses.</summary>
    [ThreadStatic]
    internal static OptSettings? ForThisThread;

    /// <summary>A forced run: every function that can be is optimized as early as it can be.</summary>
    internal static OptSettings Forced(IBackend backend) => new() { Threshold = 2, Backend = backend };
}

/// <summary>Where the decision to optimize is taken and the result installed.</summary>
internal static class Optimizer
{
    /// <summary>
    /// Called on the engine's thread from the prologue of a frameless call whose countdown ran out. Runs no script and bills nothing.
    /// </summary>
    internal static void Consider(Agent ag, ScriptFunction fn)
    {
        // The graph builder comes next; until then nothing is replaced.
        _ = ag;
        _ = fn;
    }
}
