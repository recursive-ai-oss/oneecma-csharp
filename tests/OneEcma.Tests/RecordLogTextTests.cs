namespace RecursiveAI.OneEcma.Tests;

/// <summary>The log keeps a long source by reference and encodes it when it is read; the bytes are the same either way.</summary>
public sealed class RecordLogTextTests
{
    [Fact]
    public void LongSourcesSerializeAndReplayBetweenShortEntries()
    {
        var ct = TestContext.Current.CancellationToken;
        var engine = new ScriptEngine();
        string padding = new('\u00e9', 5000);
        engine.Evaluate("var n = 1; n", "a.js", ct);
        engine.Evaluate($"var s = '{padding}'; n += s.length", "b.js", ct);
        engine.Evaluate($"/*{padding}*/ n += 1", "c.js", ct);
        JsValue last = engine.Evaluate("n", "d.js", ct);

        byte[] bytes = engine.RecordLog.ToArray();
        Assert.True(bytes.Length > 20000);
        Assert.Equal(bytes, RecordLog.FromArray(bytes).ToArray());
        foreach (RecordLog log in new[] { RecordLog.FromArray(bytes), engine.RecordLog })
        {
            ReplayResult r = ScriptEngine.Replay(log, new ReplayOptions { Trace = false }, ct);
            Assert.Null(r.Divergence);
            Assert.Equal(last.ToString(), r.Value.ToString());
        }

        // Reading the log for a replay must not change what it serializes to.
        Assert.Equal(bytes, engine.RecordLog.ToArray());
    }
}
