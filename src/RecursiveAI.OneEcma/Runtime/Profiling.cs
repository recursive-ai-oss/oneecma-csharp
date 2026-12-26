using System.Diagnostics;

namespace RecursiveAI.OneEcma;

/// <summary>Why compiled code handed a frame back to the interpreter, or did not take it.</summary>
internal enum ProfileExit
{
    CalleeNotCompiled,
    CalleeLeft,
    NoHostStack,
    Caught,
    Instruction,
    PartNotCompiled,
}

/// <summary>
/// What a script function makes the engine do, counted for the profiler in <c>tools/OneEcma.Profile</c>. The hooks exist only in a
/// build made with <c>ONEECMA_PROFILE</c>: in every other build the compiler drops the calls, arguments and all, so they cost
/// nothing. They only count; nothing a script, a limit or a recording can see depends on them. One script thread at a time.
/// </summary>
internal static class Profiling
{
    private const string Symbol = "ONEECMA_PROFILE";

#if ONEECMA_PROFILE
    internal sealed class Counts
    {
        internal long Calls;

        /// <summary>Those of <see cref="Calls"/> that ran without a frame (Jit/Frameless.cs).</summary>
        internal long FreeCalls;
        internal long NewFrames;
        internal readonly Dictionary<(ProfileExit Why, object? Other), long> Exits = [];
        internal readonly Dictionary<(string Name, bool Write), long> Misses = [];
        internal readonly Dictionary<NativeFunction, long> Builtins = new(ReferenceEqualityComparer.Instance);
        internal readonly Dictionary<string, long> HostCalls = new(StringComparer.Ordinal);
    }

    /// <summary>
    /// Null until the profiler asks for counts: the table keeps the code it counts alive, which a build of this kind running
    /// anything else must not do.
    /// </summary>
    internal static Dictionary<FunctionCode, Counts>? Functions;

    private static readonly Lock s_gate = new();

    private static int s_names;

    // Under s_gate. Engines on several threads share the table.
    private static Counts? Of(FunctionCode code)
    {
        if (Functions is not { } functions)
        {
            return null;
        }

        if (!functions.TryGetValue(code, out Counts? counts))
        {
            functions[code] = counts = new Counts();
        }

        return counts;
    }

    private static void Count<TKey>(FunctionCode code, Func<Counts, Dictionary<TKey, long>> of, TKey key, int times = 1)
        where TKey : notnull
    {
        lock (s_gate)
        {
            if (Of(code) is { } counts)
            {
                Dictionary<TKey, long> map = of(counts);
                map.TryGetValue(key, out long n);
                map[key] = n + times;
            }
        }
    }
#endif

#if ONEECMA_PROFILE
    /// <summary>
    /// The code of the innermost activation: a call without a frame above the running frame (Jit/Frameless.cs), else that frame's.
    /// On the script's own thread.
    /// </summary>
    private static FunctionCode? Running(Agent agent) =>
        agent.Frame is not { } f ? null : agent.CallDepth > f.Depth && agent.Acts[agent.CallDepth].Func is { } fn ? fn.Code : f.Code;

    /// <summary>
    /// The activations of an engine from the innermost out, those without a frame among them, for a sampler. It may run on another
    /// thread than the script, and then sees a call half made now and then: it is at worst one call off, and never fails.
    /// </summary>
    internal struct Walk
    {
        private readonly Act[]? _acts;
        private Frame? _frame;
        private int _depth;

        internal Walk(Agent agent)
        {
            _frame = agent.Frame;
            _acts = agent.Acts;
            _depth = Math.Min(agent.CallDepth, _acts.Length - 1);
        }

        /// <summary>The next activation's code, and whether it is in compiled code: one without a frame always is.</summary>
        internal bool Next(out FunctionCode? code, out bool compiled)
        {
            while (_frame is { } f)
            {
                if (_depth > f.Depth)
                {
                    // The records of calls without a frame lie between the depths of two frames. A look from another thread in the
                    // middle of a call can find a depth that no record has been made for yet.
                    Act? act = (uint)_depth < (uint)_acts!.Length ? _acts[_depth] : null;
                    _depth--;
                    if (act?.Func is { } fn)
                    {
                        (code, compiled) = (fn.Code, true);
                        return true;
                    }

                    continue;
                }

                _depth = f.Depth - 1;
                _frame = f.Caller;
                (code, compiled) = (f.Code, f.ProfileCompiled);
                return true;
            }

            (code, compiled) = (null, false);
            return false;
        }
    }

    /// <summary>
    /// Every engine of the process, once a profiler that watches all of them has asked by setting the list; they stay alive, so
    /// it is null otherwise, like <see cref="Functions"/>.
    /// </summary>
    internal static List<Agent>? Engines;

    /// <summary>The counts so far, copied so that they can be read while the engines go on.</summary>
    internal static Dictionary<FunctionCode, Counts> Snapshot()
    {
        var copy = new Dictionary<FunctionCode, Counts>(ReferenceEqualityComparer.Instance);
        lock (s_gate)
        {
            foreach ((FunctionCode code, Counts c) in Functions ?? [])
            {
                var one = new Counts { Calls = c.Calls, FreeCalls = c.FreeCalls, NewFrames = c.NewFrames };
                foreach ((var key, long n) in c.Exits)
                {
                    one.Exits[key] = n;
                }

                foreach ((var key, long n) in c.Misses)
                {
                    one.Misses[key] = n;
                }

                foreach ((NativeFunction key, long n) in c.Builtins)
                {
                    one.Builtins[key] = n;
                }

                foreach ((var key, long n) in c.HostCalls)
                {
                    one.HostCalls[key] = n;
                }

                copy[code] = one;
            }
        }

        return copy;
    }
#endif

    [Conditional(Symbol)]
    internal static void Engine(Agent agent)
    {
#if ONEECMA_PROFILE
        if (Engines is { } engines)
        {
            lock (engines)
            {
                engines.Add(agent);
            }
        }
#endif
    }

    /// <summary>
    /// A host function is entered (<paramref name="member"/> names it), or, with null, script is entered from native code, whose time
    /// is script's again.
    /// </summary>
    [Conditional(Symbol)]
    internal static void HostEnter(Agent agent, string? member)
    {
#if ONEECMA_PROFILE
        (agent.ProfileHosts ??= new Stack<string?>()).Push(agent.ProfileHost);
        agent.ProfileHost = member;
        agent.ProfileThread = Thread.CurrentThread;
        if (member is not null && Running(agent) is { } code)
        {
            Count(code, static c => c.HostCalls, member);
        }
#endif
    }

    [Conditional(Symbol)]
    internal static void HostLeave(Agent agent)
    {
#if ONEECMA_PROFILE
        agent.ProfileHost = agent.ProfileHosts!.Pop();
#endif
    }

    [Conditional(Symbol)]
    internal static void Call(Frame f)
    {
#if ONEECMA_PROFILE
        // A function with a compiled form runs it from its first instruction, so the time spent setting up the call is its too.
        f.ProfileCompiled = f.Code.Compiled is not null;
        lock (s_gate)
        {
            if (Of(f.Code) is { } counts)
            {
                counts.Calls++;
            }
        }
#endif
    }

    /// <summary>
    /// A call without a frame starts (Jit/Frameless.cs): one call more, as <see cref="Call"/> counts one with a frame. It is in
    /// compiled code for as long as it has no frame.
    /// </summary>
    [Conditional(Symbol)]
    internal static void FreeCall(FunctionCode code)
    {
#if ONEECMA_PROFILE
        lock (s_gate)
        {
            if (Of(code) is { } counts)
            {
                counts.Calls++;
                counts.FreeCalls++;
            }
        }
#endif
    }

    /// <summary>
    /// A call counted by <see cref="FreeCall"/> found no host stack to run on and got the frame <paramref name="f"/> before its first
    /// instruction: it is a call with a frame after all, which the interpreter runs.
    /// </summary>
    [Conditional(Symbol)]
    internal static void FreeFramed(Frame f)
    {
#if ONEECMA_PROFILE
        f.ProfileCompiled = false;
        lock (s_gate)
        {
            if (Of(f.Code) is { } counts)
            {
                counts.FreeCalls--;
            }
        }
#endif
    }

    /// <summary>
    /// Compiled code hands <paramref name="f"/> to the interpreter at a call, because the frame <paramref name="above"/> of the callee went
    /// there: for want of host stack if the callee has not started, else because it left compiled code itself.
    /// </summary>
    [Conditional(Symbol)]
    internal static void ExitAt(Frame f, Frame above)
    {
#if ONEECMA_PROFILE
        Exit(f, above.Pc == 0 ? ProfileExit.NoHostStack : ProfileExit.CalleeLeft, above.Code);
#endif
    }

    /// <summary>
    /// The interpreter takes over a call that built-in code made without a frame. If it has not started, it found no host stack to
    /// run on, as where an entry frame finds none for its compiled code.
    /// </summary>
    [Conditional(Symbol)]
    internal static void ExitToLoop(Frame f)
    {
#if ONEECMA_PROFILE
        if (f.Pc == 0)
        {
            Exit(f, ProfileExit.NoHostStack);
        }
#endif
    }

    [Conditional(Symbol)]
    internal static void NewFrame(FunctionCode code)
    {
#if ONEECMA_PROFILE
        lock (s_gate)
        {
            if (Of(code) is { } counts)
            {
                counts.NewFrames++;
            }
        }
#endif
    }

    /// <summary>The tier <paramref name="f"/> runs in from here; the sampler reads it from another thread.</summary>
    [Conditional(Symbol)]
    internal static void Tier(Frame f, bool compiled)
    {
#if ONEECMA_PROFILE
        f.ProfileCompiled = compiled;
#endif
    }

    [Conditional(Symbol)]
    internal static void Exit(Frame f, ProfileExit why, object? other = null)
    {
#if ONEECMA_PROFILE
        f.ProfileCompiled = false;
        Count(f.Code, static c => c.Exits, (why, other));
#endif
    }

#if ONEECMA_PROFILE
    /// <summary>Called by compiled code before an instruction only the interpreter runs.</summary>
    internal static void Leaves(Frame f, int op)
    {
        f.ProfileCompiled = false;
        Count(f.Code, static c => c.Exits, (ProfileExit.Instruction, (object?)((Op)op).ToString()));
    }
#endif

    [Conditional(Symbol)]
    internal static void Miss(string name, bool write)
    {
#if ONEECMA_PROFILE
        if (Agent.CurrentOrNull is { } agent && Running(agent) is { } code)
        {
            Count(code, static c => c.Misses, (name, write));
        }
#endif
    }

    [Conditional(Symbol)]
    internal static void Builtin(Agent agent, NativeFunction function)
    {
#if ONEECMA_PROFILE
        if (Running(agent) is { } code)
        {
            Count(code, static c => c.Builtins, function);
        }
#endif
    }

    /// <summary>Takes back a <see cref="Builtin"/>: the call goes on as an ordinary one, which counts itself.</summary>
    [Conditional(Symbol)]
    internal static void NotBuiltin(Agent agent, NativeFunction function)
    {
#if ONEECMA_PROFILE
        if (Running(agent) is { } code)
        {
            Count(code, static c => c.Builtins, function, -1);
        }
#endif
    }

    /// <summary>Gives each compiled method a name of its own, so the runtime's events about it can be told apart.</summary>
    [Conditional(Symbol)]
    internal static void UniqueName(ref string name)
    {
#if ONEECMA_PROFILE
        name += "#" + Interlocked.Increment(ref s_names).ToString(System.Globalization.NumberFormatInfo.InvariantInfo);
#endif
    }
}

#if ONEECMA_PROFILE
internal sealed partial class Frame
{
    internal bool ProfileCompiled;
}

internal sealed partial class Agent
{
    /// <summary>The host function the engine is in, if script is waiting for one.</summary>
    internal string? ProfileHost;
    internal Stack<string?>? ProfileHosts;
    internal Thread? ProfileThread;
}
#endif
