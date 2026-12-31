using RecursiveAI.OneEcma.Jit.Opt;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>With <c>LoopsOnly</c>, a function without a loop is neither recorded for nor optimized.</summary>
public sealed class OptimizedPolicyTests
{
    [Fact]
    public void OnlyFunctionsWithALoopAreOptimized()
    {
        const string source = "function flat(a) { return a + 1 } function looped(n) { var t = 0; for (var i = 0; i < n; i++) t += flat(i); return t } var s = 0; for (var k = 0; k < 60; k++) s += looped(5); s";
        var limits = new EngineLimits();
        List<string> log = [];
        OptSettings.ForThisThread = new OptSettings { Threshold = 8, LoopsOnly = true, Backend = new Backend { Background = false }, Log = log };
        string optimized;
        try
        {
            optimized = DeoptTests.Run(source, limits, deoptEvery: 0, out _);
        }
        finally
        {
            OptSettings.ForThisThread = null;
        }

        Assert.Equal(DeoptTests.Run(source, limits, deoptEvery: -1, out _), optimized);
        Assert.Contains(log, line => line.StartsWith("made looped ", StringComparison.Ordinal));
        Assert.DoesNotContain(log, line => line.Contains(" flat ", StringComparison.Ordinal));
    }
}
