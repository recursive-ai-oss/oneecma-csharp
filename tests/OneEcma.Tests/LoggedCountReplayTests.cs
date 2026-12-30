using RecursiveAI.OneEcma.Diagnostics;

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

    private static readonly EngineLimits Small = new() { Fuel = 1_000_000 };

    // The log with a CutState of these counts put in before the first event of a kind that stands at or after the n-th entry call.
    private static RecordLog Tamper(RecordLog log, LogTag before, int nth, params long[] counts)
    {
        var reader = new LogReader(log);
        for (int seen = 0; ; reader.SkipEvent())
        {
            if (reader.Peek == before && seen++ == nth)
            {
                break;
            }
        }

        byte[] bytes = log.ToArray();
        int at = bytes.Length - log.Length + reader.Pos;
        var event_ = new List<byte> { (byte)LogTag.CutState };
        foreach (long count in counts)
        {
            ulong v = (ulong)count;
            for (; v >= 0x80; v >>= 7)
            {
                event_.Add((byte)(v | 0x80));
            }

            event_.Add((byte)v);
        }

        return RecordLog.FromArray([.. bytes[..at], .. event_, .. bytes[at..]]);
    }

    private static RecordLog RecordSpin()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = Small });
        Assert.Equal(LimitKind.Fuel, Assert.Throws<JsLimitException>(() => engine.Evaluate("for (;;) {}", "spin.js", Ct)).Kind);
        Assert.Equal(LimitKind.Fuel, Assert.Throws<JsLimitException>(() => engine.Evaluate("for (let i = 0; i < 20000; i++) {}", "again.js", Ct)).Kind);
        return engine.RecordLog;
    }

    [Theory]
    [InlineData(0L, 0L, long.MaxValue, 0L, 0L)]
    [InlineData(0L, 1L << 40, 0L, 0L, 0L)]
    [InlineData(-1L, 0L, 0L, 0L, 0L)]
    [InlineData(0L, 0L, long.MinValue, 0L, 0L)]
    [InlineData(0L, 0L, 0L, -1L, 0L)]
    [InlineData(0L, 0L, 0L, 0L, -1L)]
    public void ACountOutOfRangeIsADamagedLog(long checks, long fuel, long total, long allocated, long unpolled)
    {
        foreach (LogTag before in new[] { LogTag.Eval, LogTag.EntryEnd })
        {
            RecordLog log = Tamper(RecordSpin(), before, 0, checks, fuel, total, allocated, unpolled);
            ReplayResult replay = ScriptEngine.Replay(log, new ReplayOptions { Trace = false, Limits = Small }, Ct);
            Assert.StartsWith("the log is damaged", replay.Divergence, StringComparison.Ordinal);
        }
    }

    // More fuel than the replay has left, within its limit or far above it: it is not given.
    [Theory]
    [InlineData(false, 1_000_000L)]
    [InlineData(true, 1_000_000L)]
    [InlineData(false, 1L << 62)]
    [InlineData(true, 1L << 62)]
    public void ACutStateDoesNotRefillASpentEngine(bool atEnd, long fuel)
    {
        RecordLog log = Tamper(RecordSpin(), atEnd ? LogTag.EntryEnd : LogTag.Eval, 1, 0, 0, fuel, 0, 0);
        ReplayResult replay = ScriptEngine.Replay(log, new ReplayOptions { Trace = false, Limits = Small }, Ct);
        Assert.Null(replay.Divergence);
        Assert.Equal(LimitKind.Fuel, replay.Limit?.Kind);
        Assert.True(replay.Engine.AgentInternal.FuelRemaining <= 0);
        Assert.True(replay.Engine.AgentInternal.Allocated > 0);
    }
}
