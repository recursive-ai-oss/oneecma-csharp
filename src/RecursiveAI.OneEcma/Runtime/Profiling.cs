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

    private static void Count<TKey>(FunctionCode code, Func<Counts, Dictionary<TKey, long>> of, TKey key)
        where TKey : notnull
    {
        lock (s_gate)
        {
            if (Of(code) is { } counts)
            {
                Dictionary<TKey, long> map = of(counts);
                map.TryGetValue(key, out long n);
                map[key] = n + 1;
            }
        }
    }
#endif

#if ONEECMA_PROFILE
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
                var one = new Counts { Calls = c.Calls, NewFrames = c.NewFrames };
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
        if (member is not null && agent.Frame is { } f)
        {
            Count(f.Code, static c => c.HostCalls, member);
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
        if (Agent.CurrentOrNull?.Frame is { } f)
        {
            Count(f.Code, static c => c.Misses, (name, write));
        }
#endif
    }

    [Conditional(Symbol)]
    internal static void Builtin(Agent agent, NativeFunction function)
    {
#if ONEECMA_PROFILE
        if (agent.Frame is { } f)
        {
            Count(f.Code, static c => c.Builtins, function);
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
