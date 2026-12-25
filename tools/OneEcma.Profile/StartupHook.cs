using RecursiveAI.OneEcma.Profile;

/// <summary>
/// Puts the profiler into a program that hosts the engine, without a change to it: run it with
/// <c>DOTNET_STARTUP_HOOKS=&lt;this assembly&gt;</c> and <c>ONEECMA_PROFILE_OUT=&lt;directory&gt;</c>, built against an engine made with
/// <c>OneEcmaProfile=true</c>. The runtime finds this class by its name, outside every namespace.
/// </summary>
#pragma warning disable CA1050
internal static class StartupHook
#pragma warning restore CA1050
{
    public static void Initialize()
    {
        if (Environment.GetEnvironmentVariable("ONEECMA_PROFILE_OUT") is { Length: > 0 } directory)
        {
            HostProfiler.Start(directory);
        }
    }
}
