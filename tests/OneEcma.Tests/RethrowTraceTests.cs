using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>What the boundaries between script and .NET do to the stack trace of what passes through them.</summary>
public sealed class RethrowTraceTests
{
    [Fact]
    public void AnInstanceThrownASecondTimeGetsANewStackTrace()
    {
        var cached = new FormatException("cached");
        Exception first = Assert.ThrowsAny<Exception>(() => Unwind.Hold(Thrown(ThrowsFromOnePlace, cached)).Throw());
        Assert.Contains(nameof(ThrowsFromOnePlace), first.StackTrace, StringComparison.Ordinal);
        Exception second = Thrown(ThrowsFromAnother, cached);
        Unwind.Hold(second);
        Exception again = Assert.ThrowsAny<Exception>(() => Unwind.Hold(second).Throw());
        Assert.Contains(nameof(ThrowsFromAnother), again.StackTrace, StringComparison.Ordinal);
        Assert.DoesNotContain(nameof(ThrowsFromOnePlace), again.StackTrace, StringComparison.Ordinal);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowsFromOnePlace(Exception e) => throw e;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowsFromAnother(Exception e) => throw e;

    private static Exception Thrown(Action<Exception> how, Exception e)
    {
        try
        {
            how(e);
        }
        catch (Exception caught)
        {
            return caught;
        }

        throw new InvalidOperationException("nothing was thrown");
    }
}
