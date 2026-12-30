using System.Reflection;
using RecursiveAI.OneEcma.Jit.Opt;
using Xunit.v3;

[assembly: RecursiveAI.OneEcma.Tests.OptimizeThresholdSetup]

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Lets a whole test run go through optimized code: set <c>ONEECMA_OPTIMIZE_AFTER=2</c>, and with it <c>ONEECMA_OPTIMIZE_STRESS=n</c>
/// for guards that fail on a schedule. The tier is set on the thread that runs each test, because engines take it from the thread
/// that makes them: an engine made on a thread of the test's own, or in the constructor of a test class, runs without it.
/// How many methods were optimized is written to <c>ONEECMA_OPTIMIZE_COUNT</c> when that names a file.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly)]
internal sealed class OptimizeThresholdSetupAttribute : BeforeAfterTestAttribute
{
    private static readonly int After_ = Number("ONEECMA_OPTIMIZE_AFTER");
    private static readonly int Stress = Number("ONEECMA_OPTIMIZE_STRESS");
    private static int s_optimized;

    static OptimizeThresholdSetupAttribute()
    {
        if (Environment.GetEnvironmentVariable("ONEECMA_OPTIMIZE_COUNT") is { Length: > 0 } file)
        {
            AppDomain.CurrentDomain.ProcessExit += (_, _) => File.WriteAllText(file, s_optimized.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    public override void Before(MethodInfo methodUnderTest, IXunitTest test)
    {
        if (After_ > 0 && System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported)
        {
            OptSettings.ForThisThread = new OptSettings { Threshold = After_, StressEvery = Stress, Backend = new Counting(new Backend { Background = false }) };
        }
    }

    public override void After(MethodInfo methodUnderTest, IXunitTest test)
    {
        if (After_ > 0)
        {
            OptSettings.ForThisThread = null;
        }
    }

    internal static bool Requested => After_ > 0;

    private static int Number(string name) => int.TryParse(Environment.GetEnvironmentVariable(name), out int n) && n > 0 ? n : 0;

    private sealed class Counting(IBackend backend) : IBackend
    {
        [System.Diagnostics.CodeAnalysis.RequiresDynamicCode("Emits IL.")]
        public Delegate? Compile(Graph graph, OptData data)
        {
            Delegate? method = backend.Compile(graph, data);
            if (method is not null)
            {
                Interlocked.Increment(ref s_optimized);
            }

            return method;
        }
    }
}
