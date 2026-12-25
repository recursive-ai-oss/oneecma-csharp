namespace RecursiveAI.OneEcma.Tests;

/// <summary>Explaining a syntax error must not copy the line it is on: in minified code that line is the whole file.</summary>
public sealed class SyntaxHintAllocationTests
{
    [Theory]
    [InlineData("a b")]
    [InlineData("f(a: 1)")]
    [InlineData("a )")]
    public void ALongLineCostsNoMoreThanAShortOne(string mistake)
    {
        string filler = "var s = \"" + new string('x', 400_000) + "\";";
        long onItsOwnLine = Allocated(filler + "\n" + mistake);
        long onTheLongLine = Allocated(filler + mistake);

        Assert.InRange(onTheLongLine - onItsOwnLine, long.MinValue, 200_000);
    }

    private static long Allocated(string source)
    {
        ScriptEngine.Check(source, cancellationToken: TestContext.Current.CancellationToken);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.NotEmpty(ScriptEngine.Check(source, cancellationToken: TestContext.Current.CancellationToken));
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }
}
