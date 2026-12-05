namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A host function that builds objects for script charges the allocation limit once, from what it returns. The replay does not run the
/// function, so the recording must not charge for the objects it builds along the way as well: it would reach a memory limit at an
/// earlier call than the replay and the two would disagree about where the run ended.
/// </summary>
public sealed class HostAllocationReplayTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void Configure(ScriptEngine e)
    {
        int calls = 0;
        e.DefineGlobalFunction("hostObj", 0, (_, _) =>
        {
            JsRealm realm = e.MainRealm;
            JsObject o = realm.NewObject();
            realm.DefineData(o, "id", JsValue.FromNumber(++calls));
            realm.DefineData(o, "items", JsValue.FromObject(realm.NewArray([JsValue.FromNumber(1), JsValue.FromNumber(2)])));
            return JsValue.FromObject(o);
        });

        // A task that is already complete: the objects its result builds are charged once, when it settles, in the recording and the replay.
        e.DefineGlobalFunction("hostTask", 1, (_, _) => JsMarshal.FromTask(e.MainRealm, "hostTask", () => Task.FromResult(1), (realm, n) =>
        {
            JsObject o = realm.NewObject();
            realm.DefineData(o, "id", JsValue.FromNumber(n));
            realm.DefineData(o, "items", JsValue.FromObject(realm.NewArray([JsValue.FromNumber(1), JsValue.FromNumber(2)])));
            return JsValue.FromObject(o);
        }));
    }

    private static EngineLimits Limits() => new() { Fuel = 300_000, MaxAllocatedBytes = 1 << 20, MaxCallDepth = 2000 };

    [Theory]
    [InlineData("var keep = []; for (;;) keep.push(hostObj());")]
    [InlineData("var n = 0; for (;;) { hostObj(); n++; }")]
    public void ALimitReachedWhileCallingAHostFunctionEndsAtTheSameCallInTheReplay(string source)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = Limits(), Configure = Configure });
        JsLimitException? recorded = Assert.Throws<JsLimitException>(() => engine.Evaluate(source, "t.js", Ct));
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);

        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Limits = Limits(), Configure = Configure }, Ct);
        Assert.Null(r.Divergence);
        Assert.NotNull(r.Limit);
        Assert.Equal(recorded.Kind, r.Limit!.Kind);
        Assert.Equal(recorded.Message, r.Limit.Message);
    }

    // The two scripts the replay fuzzer found: an async function that awaits a host object and calls itself again, so each job adds
    // host objects until the allocation limit ends the run.
    [Theory]
    [InlineData("async function g() { const a = await Promise.resolve(hostObj()); g(); return a.idd.toString(); } g();")]
    [InlineData("async function g() { const a = await Promise.resolve(hostObj()); return a.idd.toStrin = g(); } g();")]
    [InlineData("async function f(n) { const o = await hostTask(n); return o.nope([f(0), f(1)]); } return await Promise.all([f(0), f(1)]);")]
    public void ARecursiveAsyncFunctionThatReadsHostObjectsReplaysToTheSameOutcome(string source)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = Limits(), Configure = Configure, ThrowOnUnhandledRejection = false });
        string recorded;
        try
        {
            JsValue p = engine.EvaluateAsyncBody(source, "t.js", Ct);
            recorded = "value " + engine.ToDisplayString(engine.Await(p, Ct));
        }
        catch (JsLimitException e)
        {
            recorded = "limit " + e.Kind + ": " + e.Message;
        }
        catch (JsException e)
        {
            recorded = "throw " + e.Message;
        }

        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);
        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Limits = Limits(), Configure = Configure, ThrowOnUnhandledRejection = false }, Ct);
        Assert.Null(r.Divergence);
        string replayed = r.Limit is not null ? "limit " + r.Limit.Kind + ": " + r.Limit.Message
            : r.Exception is not null ? "throw " + r.Exception.Message
            : r.Engine.EntryPromise(0) is { } promise ? "value " + r.Engine.ToDisplayString(r.Engine.Await(JsValue.FromObject(promise), Ct)) : "value " + r.Engine.ToDisplayString(r.Value);
        Assert.Equal(recorded, replayed);
    }
}
