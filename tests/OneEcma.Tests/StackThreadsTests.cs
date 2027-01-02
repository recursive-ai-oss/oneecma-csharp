namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// An engine that compiled code has learnt one thread's stack in, entered again on another: what it learnt is of no use there, and
/// deep recursion must still end in the RangeError.
/// </summary>
public sealed class StackThreadsTests
{
    // Compiled calls between frames, and a built-in calling back, which is what takes host stack at every level.
    private const string Script = """
        var D = 0;
        function plain(n) { return n < 3000 ? plain(n + 1) + 0 : 0 }
        function mixed() { D++; if (D % 2) mixed(); else [1].forEach(mixed) }
        function run() { plain(0); D = 0; try { mixed() } catch (e) { return e.name + (D > 10) } return "returned" }
        """;

    [Theory]
    [InlineData(1)]
    [InlineData(3_000)]
    public void EachThreadGetsItsOwnStackLimit(int compileThreshold)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileThreshold = compileThreshold, HotThreshold = int.MaxValue });
        engine.Evaluate(Script, cancellationToken: TestContext.Current.CancellationToken);
        foreach (int kilobytes in (int[])[16384, 256, 1024, 16384, 512, 256])
        {
            string? outcome = null;
            Exception? failed = null;
            var thread = new Thread(
                () =>
                {
                    try
                    {
                        for (int i = 0; i < 3; i++)
                        {
                            outcome = engine.Evaluate("run()", cancellationToken: CancellationToken.None).AsString;
                        }
                    }
                    catch (Exception e)
                    {
                        failed = e;
                    }
                },
                kilobytes << 10);
            thread.Start();
            thread.Join();
            Assert.Null(failed);
            Assert.Equal("RangeErrortrue", outcome);
        }
    }
}
