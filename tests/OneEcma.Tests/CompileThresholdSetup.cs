using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Lets a whole test run go through compiled code: set <c>ONEECMA_COMPILE_AFTER=1</c>. Every method compiled in a test run is
/// checked for what it carries in and out (Jit/CutCheck.cs), which a release build of the library leaves out by itself.
/// </summary>
internal static class CompileThresholdSetup
{
    [ModuleInitializer]
    internal static void Apply()
    {
        Jit.CutCheck.Enabled = true;
        Frame.CheckWipes = true;

        // With ONEECMA_PLAIN=1 no fused forms are written; with ONEECMA_COMPILE_AFTER=0 nothing is compiled.
        if (Environment.GetEnvironmentVariable("ONEECMA_PLAIN") == "1")
        {
            Compiler.Forms = false;
        }

        if (int.TryParse(Environment.GetEnvironmentVariable("ONEECMA_COMPILE_AFTER"), out int threshold) && threshold >= 0)
        {
            ScriptEngine.DefaultCompileThreshold = threshold > 0 ? threshold : int.MaxValue;
            ScriptEngine.DefaultCompileInBackground = false;
        }
        else if (OptimizeThresholdSetupAttribute.Requested)
        {
            // Only compiled code counts towards optimizing, and a test is too short for the usual threshold.
            ScriptEngine.DefaultCompileThreshold = 3;
            ScriptEngine.DefaultCompileInBackground = false;
        }

        // With ONEECMA_DEOPT_EVERY=n compiled code leaves for the interpreter about every n instructions.
        if (int.TryParse(Environment.GetEnvironmentVariable("ONEECMA_DEOPT_EVERY"), out int every) && every > 0)
        {
            ScriptEngine.DefaultDeoptEvery = every;
        }
    }
}
