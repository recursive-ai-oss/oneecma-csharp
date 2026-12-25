namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// An async <c>yield*</c> that an inner <c>return()</c> completes returns that value without awaiting it (ECMA-262 14.4.14), and a
/// recording made while it was awaited replays in its own order.
/// </summary>
public sealed class DelegatedReturnOrderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string Folder = Path.Combine(RepoPaths.Root, "testdata", "delegated-return");

    // What Node prints for order.js, and what the engine printed for it before.
    private const string Order = "1,2,finally,3,4,5,got again false,6,7,got r true";
    private const string EarlierOrder = "1,2,3,finally,4,5,6,got again false,7,got r true";

    [Theory]
    [InlineData(1)]
    [InlineData(int.MaxValue)]
    public void JobsRunAsInNodeAndTheRecordingReplays(int compileAfter)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileThreshold = compileAfter });
        engine.Evaluate(File.ReadAllText(Path.Combine(Folder, "order.js")), "order.js", Ct);
        Assert.Equal(Order, engine.Evaluate("log.join()", "out.js", Ct).AsString);

        ReplayResult replay = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Trace = false }, Ct);
        Assert.Null(replay.Divergence);
        Assert.Equal(Order, replay.Value.AsString);
    }

    [Fact]
    public void ARecordingOfTheEarlierOrderReplaysInIt()
    {
        // Recorded by version 1.6.0-preview.4 from order.js followed by log.join().
        var log = RecordLog.FromArray(Convert.FromBase64String(File.ReadAllText(Path.Combine(Folder, "recorded-by-1.6.0.b64")).Trim()));

        ReplayResult replay = ScriptEngine.Replay(log, new ReplayOptions { Trace = false }, Ct);

        Assert.Null(replay.Divergence);
        Assert.Equal(EarlierOrder, replay.Value.AsString);
    }

    [Fact]
    public void WithoutAnInnerReturnTheValueIsStillAwaited()
    {
        var engine = new ScriptEngine();
        engine.Evaluate(
            "var got; const inner = { [Symbol.asyncIterator]() { return this; }, next() { return { value: 1, done: false }; } };"
            + "async function* outer() { yield* inner; } const g = outer(); g.next().then(() => g.return(Promise.resolve('r'))).then(r => got = r.value);",
            "t.js",
            Ct);
        Assert.Equal("r", engine.Evaluate("got", "out.js", Ct).AsString);
    }
}
