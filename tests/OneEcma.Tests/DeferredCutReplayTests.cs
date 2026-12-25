namespace RecursiveAI.OneEcma.Tests;

/// <summary>A limit can end script while the delegate of a deferred property runs; a replay has to end at the same place.</summary>
public class DeferredCutReplayTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public enum Cause
    {
        WallClock,
        Interrupt,
        Steps,
        Memory,
    }

    private static EngineLimits Limits(Cause end) => end switch
    {
        Cause.WallClock => new() { Fuel = long.MaxValue, MaxAllocatedBytes = long.MaxValue, WallClockMs = 150 },
        Cause.Interrupt => new() { Fuel = long.MaxValue, MaxAllocatedBytes = long.MaxValue },
        Cause.Steps => new() { Fuel = 20_000 },
        _ => new() { MaxAllocatedBytes = 1 << 21 },
    };

    // The first run of the delegate meets the limit; a later one returns.
    private static Action<ScriptEngine> Configure(Cause end, bool hostCatches) => engine =>
    {
        JsRealm realm = engine.MainRealm;
        JsObject box = realm.NewObject();
        int runs = 0;
        realm.DefineData(engine.Global, "box", JsValue.FromObject(box));
        realm.DefineDeferredData(box, "lazy", JsAttributes.All, r =>
        {
            if (runs++ == 0)
            {
                if (end == Cause.Interrupt)
                {
                    engine.Interrupt();
                }

                r.Evaluate(end == Cause.Memory ? "'y'.repeat(100000).split('')" : "for (;;) {}", "d.js", Ct);
            }

            return JsValue.FromString("v");
        });
        engine.DefineGlobalFunction("read", 0, (_, _) =>
        {
            try
            {
                return realm.Get(box, "lazy");
            }
            catch (JsLimitException) when (hostCatches)
            {
                return JsValue.FromString("caught");
            }
        });
        engine.DefineGlobalFunction("outer", 0, (_, _) => realm.Call(realm.Evaluate("(function () { return read(); })", "h.js", Ct), default));
    };

    private static string Outcome(ScriptEngine engine, string script)
    {
        try
        {
            return engine.ToDisplayString(engine.Evaluate(script, "t.js", Ct));
        }
        catch (JsLimitException e)
        {
            return e.Message;
        }
    }

    [Theory]
    [InlineData(Cause.WallClock)]
    [InlineData(Cause.Interrupt)]
    [InlineData(Cause.Steps)]
    [InlineData(Cause.Memory)]
    public void ALimitInsideTheDelegateReplays(Cause end)
    {
        string[] scripts = ["box.lazy", "read()", "outer()", "try { box.lazy } catch (e) {}", "try { read() } finally {}", "try { outer() } catch (e) {}"];
        foreach (string script in scripts)
        {
            foreach (bool hostCatches in new[] { false, true })
            {
                foreach (bool compiled in new[] { false, true })
                {
                    string label = $"{script}, host catches {hostCatches}, compiled {compiled}";
                    var options = new ScriptEngineOptions { Configure = Configure(end, hostCatches), Limits = Limits(end), CompileHotCode = compiled, CompileThreshold = compiled ? 1 : 0 };
                    var engine = new ScriptEngine(options);
                    string first = Outcome(engine, script);
                    engine.ClearInterrupt();

                    // Read again: where the limit is of the run's total, this ends at it once more. Not after the wall clock: whether
                    // a later call still notices that it is spent depends on timing, and a replay does not follow it.
                    string later = end == Cause.WallClock ? first : Outcome(engine, "box.lazy");
                    if (end == Cause.Interrupt)
                    {
                        Assert.True(later == "v", label + ": " + later);
                    }

                    // A host function that goes on after a stopped call cannot be replayed, and the log says so.
                    bool reads = !script.Contains("box.lazy", StringComparison.Ordinal);
                    if (hostCatches && reads && end is Cause.WallClock or Cause.Interrupt)
                    {
                        Assert.False(engine.RecordLog.IsReplayable, label);
                        continue;
                    }

                    Assert.True(engine.RecordLog.IsReplayable, label + ": " + engine.RecordLog.NotReplayableReason);
                    ReplayResult replay = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Configure = Configure(end, hostCatches), Limits = Limits(end) }, Ct);
                    Assert.True(replay.Divergence is null, label + ": " + replay.Divergence);
                    Assert.Equal(later, replay.Limit?.Message ?? replay.Engine.ToDisplayString(replay.Value));
                }
            }
        }
    }
}
