namespace RecursiveAI.OneEcma.TypeScript.Types;

/// <summary>
/// The token of the check this thread is running. It belongs to the running check and not to anything the check makes, so a
/// result that is kept, or a type resolved from it later, never depends on a token that was cancelled afterwards.
/// <para>
/// Work on what earlier checks and other sessions share (the built-in lib, committed cells, kept modules) holds cancellation
/// back: stopped half way it would stay half done for everyone.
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

    /// <summary>Stops the check if it was cancelled. Cheap enough to call at every step of checking.</summary>
    public static void Poll()
    {
        if (t_held == 0)
        {
            t_probe?.Invoke();
            t_token.ThrowIfCancellationRequested();
        }
    }

    /// <param name="token">The token to watch until the scope is left.</param>
    /// <param name="probe">Called at every poll, so that a test can cancel at a chosen one.</param>
    public static CheckScope Enter(Action? probe, CancellationToken token)
    {
        var scope = new CheckScope(t_probe, t_held, t_token);
        (t_token, t_probe, t_held) = (token, probe, 0);
        return scope;
    }

    /// <summary>What this thread watches, for work it hands to another thread and waits for.</summary>
    public static CheckScope Capture() => new(t_probe, t_held, t_token);

    public static CheckScope Resume(CheckScope captured)
    {
        var scope = Capture();
        captured.Dispose();
        return scope;
    }

    public static HoldScope Hold()
    {
        t_held++;
        return default;
    }

    public readonly struct CheckScope(Action? probe, int held, CancellationToken token) : IDisposable
    {
        public void Dispose() => (t_token, t_probe, t_held) = (token, probe, held);
    }

    public readonly struct HoldScope : IDisposable
    {
        public void Dispose() => t_held--;
    }
}
