namespace RecursiveAI.OneEcma;

/// <summary>One script function on a sampled stack (<see cref="ScriptEngine.RequestStackSample()"/>).</summary>
/// <param name="Realm">The function's realm; null for a realm the host has no object for.</param>
/// <param name="Function">The function's name as a stack trace shows it; empty for an anonymous function and for a script or module.</param>
/// <param name="SourceName">The name its source was run under.</param>
/// <param name="Line">The 1-based line where the function is: the start of its parameters, or 1 for a script or module.</param>
/// <param name="Column">The 1-based column, likewise.</param>
public readonly record struct SampledFrame(JsRealm? Realm, string Function, string SourceName, int Line, int Column);

public sealed partial class ScriptEngine
{
    /// <summary>The most frames a sample holds; a deeper stack loses its outermost ones.</summary>
    public const int MaxSampledFrames = 128;

    /// <summary>
    /// Told the stack each time a <see cref="RequestStackSample()"/> is answered: the script functions that are running, innermost first, without
    /// built-in and host functions. Called on the engine's thread in the middle of running script, which goes on when it returns. It must
    /// not call into the engine; what it throws is ignored. Set it on the engine's thread.
    /// </summary>
    public Action<IReadOnlyList<SampledFrame>>? StackSampled
    {
        get => _agent.StackSampled;
        set => _agent.SetStackSampled(value);
    }

    /// <summary>
    /// Asks for the running script's stack, for a sampling profiler. <see cref="StackSampled"/> gets it at the script's next safepoint;
    /// requests made before that are answered once. While no script runs the request waits for the next that does. Any thread.
    /// An engine nobody asks pays nothing. A replay takes no samples.
    /// </summary>
    public void RequestStackSample() => _agent.RequestSample();

    /// <summary>
    /// <see cref="RequestStackSample()"/> once <paramref name="delay"/> has passed, however busy the engine's thread and the host's are then: the
    /// wait is the engine's own. A later call takes the place of one still waiting, and setting <see cref="StackSampled"/> to null drops it.
    /// A profiler asks again from <see cref="StackSampled"/>. On the engine's thread.
    /// </summary>
    /// <param name="delay">How long from now; zero or less asks at once.</param>
    public void RequestStackSample(TimeSpan delay) => _agent.RequestSample(delay);
}
