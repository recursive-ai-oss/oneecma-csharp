namespace RecursiveAI.OneEcma.TypeScript.Types;

/// <summary>
/// The token of the check this thread is running. It belongs to the running check and not to anything the check makes, so a
/// result that is kept, or a type resolved from it later, never depends on a token that was cancelled afterwards.
/// <para>
/// Reading the built-in library holds cancellation back altogether: stopped half way it would stay half read for everyone.
/// Work on what else earlier checks left (committed cells, kept modules) holds it back too, except where a type is
/// instantiated. A limit can stop the check there as well, so what it unwinds through can take it, and only there can work
/// go on without end.
/// </para>
/// </summary>
internal static class CheckCancellation
{
    [ThreadStatic]
    private static CancellationToken t_token;

    [ThreadStatic]
    private static Action? t_probe;

    [ThreadStatic]
    private static int t_held;

    // how many of the holds keep instantiation from being cancelled too
    [ThreadStatic]
    private static int t_whole;

    [ThreadStatic]
    private static bool t_checking;

    // the store of the running check, whose size is looked at wherever the check can be cancelled
    [ThreadStatic]
    private static TypeStore? t_store;

    /// <summary>Whether this thread is parsing or checking, and not only reading what a check left.</summary>
    public static bool IsChecking => t_checking;

    /// <summary>Stops the check if it was cancelled. Cheap enough to call at every step of checking.</summary>
    public static void Poll()
    {
        if (t_held == 0)
        {
            Stop();
        }
    }

    /// <summary><see cref="Poll"/> for where a type is instantiated: it also stops work on what earlier checks left.</summary>
    public static void PollInstantiation()
    {
        if (t_whole == 0)
        {
            Stop();
        }
    }

    private static void Stop()
    {
        t_probe?.Invoke();
        t_token.ThrowIfCancellationRequested();
        t_store?.CheckSize();
    }

    /// <param name="token">The token to watch until the scope is left.</param>
    /// <param name="probe">Called at every poll, so that a test can cancel at a chosen one.</param>
    public static CheckScope Enter(Action? probe, CancellationToken token)
    {
        var scope = Capture();
        (t_token, t_probe, t_held, t_whole, t_checking, t_store) = (token, probe, 0, 0, true, null);
        return scope;
    }

    /// <summary>From here to the end of the scope, a poll also stops a check that has made more than the store allows.</summary>
    public static void Limit(TypeStore store) => t_store = store;

    /// <summary>Whether this thread is running the check of <paramref name="store"/>.</summary>
    public static bool Limits(TypeStore store) => t_store == store;

    /// <summary>What this thread watches, for work it hands to another thread and waits for.</summary>
    public static CheckScope Capture() => new(t_probe, t_held, t_whole, t_checking, t_store, t_token);

    public static CheckScope Resume(CheckScope captured)
    {
        var scope = Capture();
        captured.Dispose();
        return scope;
    }

    /// <summary>Holds every poll back until the scope is left.</summary>
    public static HoldScope Hold()
    {
        t_held++;
        t_whole++;
        return new HoldScope(whole: true);
    }

    /// <summary>Holds <see cref="Poll"/> back until the scope is left, but not <see cref="PollInstantiation"/>.</summary>
    public static HoldScope HoldShared()
    {
        t_held++;
        return new HoldScope(whole: false);
    }

    public readonly struct CheckScope(Action? probe, int held, int whole, bool checking, TypeStore? store, CancellationToken token) : IDisposable
    {
        public void Dispose() => (t_token, t_probe, t_held, t_whole, t_checking, t_store) = (token, probe, held, whole, checking, store);
    }

    public readonly struct HoldScope(bool whole) : IDisposable
    {
        public void Dispose()
        {
            t_held--;
            if (whole)
            {
                t_whole--;
            }
        }
    }
}
