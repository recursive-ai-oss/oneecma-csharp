using System.Runtime.ExceptionServices;

namespace RecursiveAI.OneEcma.Runtime;

/// <summary>
/// Parsing, tree analysis and compiling recurse over source that can nest deeply. When the caller's thread has too little stack left,
/// the same work runs again on a thread with a large one, so that what loads, and what a replay of a run does, does not depend on where
/// the engine was entered from. The nesting limit and, on the large thread, the stack check still bound hostile input.
/// </summary>
internal static class DeepStack
{
    /// <summary>Room for the default nesting limit several times over; only the pages the work touches are committed.</summary>
    private const int StackBytes = 32 << 20;

    [ThreadStatic]
    private static bool t_deep;

    /// <summary>False on the large thread itself, and where there are no threads.</summary>
    internal static bool CanSwitch => !t_deep && !OperatingSystem.IsBrowser() && !OperatingSystem.IsWasi();

    /// <summary>Unwinds work that found the stack nearly full, up to where it can be run again with <see cref="Run{T}"/>.</summary>
    internal sealed class Needed : Exception
    {
    }

    /// <summary>Runs <paramref name="work"/> on a thread with a large stack while this one waits; what it throws is thrown here.</summary>
    internal static T Run<T>(Func<T> work, int stackBytes = StackBytes)
    {
        Agent? agent = Agent.CurrentOrNull;
        T result = default!;
        ExceptionDispatchInfo? error = null;
        var thread = new Thread(
            () =>
            {
                t_deep = true;
                if (agent is not null)
                {
                    Agent.Enter(agent);
                }

                try
                {
                    result = work();
                }
                catch (Exception e)
                {
                    error = ExceptionDispatchInfo.Capture(e);
                }
            },
            stackBytes)
        { IsBackground = true };

        // Where this thread's stack ends says nothing about the other one's, and the other way round.
        agent?.ForgetStackStop();
        thread.Start();
        thread.Join();
        agent?.ForgetStackStop();
        error?.Throw();
        return result;
    }
}
