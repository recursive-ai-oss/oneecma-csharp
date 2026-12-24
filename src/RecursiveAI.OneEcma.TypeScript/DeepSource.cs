using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace RecursiveAI.OneEcma.TypeScript;

/// <summary>
/// Walks over a syntax tree or a type recurse as deep as the source nests (a long <c>a + b + c</c> chain is a deep tree). Work
/// on source that nests far, or started where little stack is left, runs on a thread with a large stack while the caller waits,
/// so what is accepted does not depend on the host's thread. Each recursive step still checks that stack is left, so source that
/// outgrows even that ends in an exception the entry points report, not a dead process.
/// <para>
/// No frame on such a path may catch an exception and throw it again: every second throw is dispatched on top of the stack below
/// it, so passing through a few hundred such frames overflows the very stack the check has just saved. Undo in a <c>finally</c>.
/// </para>
/// </summary>
internal static class DeepSource
{
    public const string Message = "The code is nested too deeply.";

    /// <summary>Source nested no further than this is handled on the caller's thread.</summary>
    internal const int ShallowNesting = 48;

    // only the pages the work touches are committed
    private const int StackBytes = 64 << 20;

    [ThreadStatic]
    private static bool t_large;

    /// <summary>False on the large thread itself, and where there are no threads.</summary>
    internal static bool CanSwitch => !t_large && !OperatingSystem.IsBrowser() && !OperatingSystem.IsWasi();

    /// <summary>
    /// What every recursive step asks: is stack left, and is the work still wanted. A cancellation is then seen in any walk.
    /// </summary>
    public static void Check()
    {
        RuntimeHelpers.EnsureSufficientExecutionStack();
        Types.CheckCancellation.Poll();
    }

    public static T Checked<T>(T value)
    {
        Check();
        return value;
    }

    /// <summary>True when this thread has a few hundred kilobytes of stack left, enough to check shallow source.</summary>
    internal static bool HasRoom() => Probe(48);

    // there is no way to ask how much stack is left, only whether a margin is: so go down some way and ask there
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Probe(int frames)
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            return false;
        }

        Frame frame = default;
        frame[frames] = 1;
        return frames == 0 || (Probe(frames - 1) && frame[frames] == 1);
    }

    [InlineArray(512)]
    private struct Frame
    {
        private long _slot;
    }

    /// <summary>
    /// Runs <paramref name="work"/> on a thread with a large stack while this one waits; what it throws is thrown here. The
    /// caller must hold no lock the work takes.
    /// </summary>
    internal static T Run<T>(Func<T> work)
    {
        T result = default!;
        ExceptionDispatchInfo? error = null;
        var cancellation = Types.CheckCancellation.Capture();
        var thread = new Thread(
            () =>
            {
                t_large = true;
                try
                {
                    using var watching = Types.CheckCancellation.Resume(cancellation);
                    result = work();
                }
                catch (Exception e)
                {
                    error = ExceptionDispatchInfo.Capture(e);
                }
            },
            StackBytes)
        { IsBackground = true };
        thread.Start();
        thread.Join();
        error?.Throw();
        return result;
    }

    /// <summary>
    /// Runs <paramref name="work"/> here and, if the stack runs out, again from the start on the large thread. Only for work that
    /// can be repeated: it must change nothing and call no host code.
    /// </summary>
    internal static T Retry<T>(Func<T> work)
    {
        try
        {
            return work();
        }
        catch (InsufficientExecutionStackException) when (CanSwitch)
        {
            return Run(work);
        }
    }
}
