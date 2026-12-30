namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A stop request is logged with the number of the stop check that found it, and memory limits follow from the bytes billed: a
/// replay has to count what the recording counted.
/// </summary>
public sealed class LoggedCountReplayTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void Define(ScriptEngine engine)
    {
        engine.DefineGlobalFunction("stop", 0, (_, _) =>
        {
            engine.Interrupt();
            return default;
        });
        engine.DefineGlobalFunction("boom", 0, static (_, _) => throw new InvalidOperationException("no"));
        engine.DefineGlobalFunction("later", 0, static (_, _) => throw new InvalidOperationException("never"));
    }

    private static ReplayResult Replay(ScriptEngine engine)
    {
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);
        ReplayResult replay = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Trace = false, Configure = Define }, Ct);
        Assert.Null(replay.Divergence);
        return replay;
    }

    // Making text of a string that is still in pieces is a call into the engine that the log does not hold. It counts a stop
    // check, and the script below reaches just one more after stop().
    [Fact]
    public void AStopAfterACallTheLogDoesNotHoldReplays()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = Define });
        JsValue pieces = engine.Evaluate("var s = ''; for (var i = 0; i < 100; i++) s += 'abcdefgh'; s", "a.js", Ct);
        Assert.Equal(800, engine.ToDisplayString(pieces).Length);

        JsLimitException stopped = Assert.Throws<JsLimitException>(() => engine.Evaluate("stop(); for (var j = 0; j < 5000; j++) {}", "b.js", Ct));
        Assert.Equal(LimitKind.Terminated, stopped.Kind);
        engine.ClearInterrupt();

        Assert.Equal(LimitKind.Terminated, Replay(engine).Limit?.Kind);
    }

    [Theory]
    [InlineData("for (var i = 0; i < 20; i++) { try { boom() } catch (e) {} }")]
    [InlineData("var n = 0; [1, 2].forEach(() => { try { boom() } catch (e) { n++ } }); n")]
    public void TheErrorOfAHostExceptionIsBilledInTheReplay(string source)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = Define });
        engine.Evaluate(source, "a.js", Ct);

        Assert.Equal(engine.AgentInternal.Allocated, Replay(engine).Engine.AgentInternal.Allocated);
    }
}
