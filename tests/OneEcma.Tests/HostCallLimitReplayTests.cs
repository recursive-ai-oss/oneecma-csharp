namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A limit can be reached by what the engine does inside a host call, such as making the promise of a task. A replay does not run the
/// host function, and has to raise the limit all the same.
/// </summary>
public sealed class HostCallLimitReplayTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static EngineLimits Limits() => new() { MaxAllocatedBytes = 1 << 20 };

    private static void Install(ScriptEngine engine)
    {
        JsRealm realm = engine.MainRealm;
        realm.DefineData(realm.Global, "task", JsValue.FromObject(realm.NewFunction("task", 0, (_, _) => JsMarshal.FromTask(realm, "task", () => Task.CompletedTask))));
    }

    // The padding moves the point where the limit is reached through the steps of the host call.
    [Theory]
    [InlineData("var a = []; for (;;) a.push(task())")]
    [InlineData("var a = []; for (;;) { try { a.push(task()) } finally { } }")]
    public void AMemoryLimitInsideAHostCallReplays(string script)
    {
        for (int pad = 0; pad < 1024; pad += 61)
        {
            var engine = new ScriptEngine(new ScriptEngineOptions { Configure = Install, Limits = Limits() });
            var limit = Assert.Throws<JsLimitException>(() => engine.Evaluate("var p = 'x'.repeat(" + pad + ").split(''); " + script, cancellationToken: Ct));
            Assert.Equal(LimitKind.Memory, limit.Kind);
            // What was used up stays used up: the next entry call ends as it did.
            var next = Assert.Throws<JsLimitException>(() => engine.Evaluate("'y'.repeat(4000).split('')", cancellationToken: Ct));

            ReplayResult replay = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Configure = Install, Limits = Limits() }, Ct);
            Assert.True(replay.Divergence is null, pad + ": " + replay.Divergence);
            Assert.Equal(next.Message, replay.Limit?.Message);
        }
    }

    // Every call of a task here makes two more, so the run ends at the limit inside one of them or between two.
    [Fact]
    public void ATreeOfAsyncCallsThatEndsAtTheLimitReplays()
    {
        const string Body = "async function f() { await task(); f(); f() }\nreturn await f();";
        for (int bytes = 1 << 19; bytes < (1 << 19) + 4096; bytes += 251)
        {
            var limits = new EngineLimits { MaxAllocatedBytes = bytes };
            var engine = new ScriptEngine(new ScriptEngineOptions { Configure = Install, Limits = limits });
            Assert.Throws<JsLimitException>(() => engine.EvaluateAsyncBody(Body, cancellationToken: Ct));
            ReplayResult replay = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Configure = Install, Limits = limits }, Ct);
            Assert.True(replay.Divergence is null, bytes + ": " + replay.Divergence);
            Assert.Equal(LimitKind.Memory, replay.Limit?.Kind);
        }
    }
}
