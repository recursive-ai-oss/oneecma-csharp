namespace RecursiveAI.OneEcma.Tests;

/// <summary>A host's sampling profiler: <see cref="ScriptEngine.RequestStackSample"/>.</summary>
public sealed class StackSamplingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ScriptEngine Engine(bool compiled, List<IReadOnlyList<SampledFrame>> samples)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = compiled, CompileThreshold = compiled ? 1 : 0 });
        engine.StackSampled = samples.Add;
        engine.DefineGlobalFunction("ask", 0, (_, _) =>
        {
            // Both before the next safepoint: one answer.
            engine.RequestStackSample();
            engine.RequestStackSample();
            return JsValue.Undefined;
        });
        return engine;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARequestIsAnsweredOnceWithTheRunningFunctionsAndScriptGoesOn(bool compiled)
    {
        var samples = new List<IReadOnlyList<SampledFrame>>();
        ScriptEngine engine = Engine(compiled, samples);
        // No built-in is called after the request, so the loop's fuel refill is what answers it.
        const string source = "function spin(n) { let t = 0; for (let i = 0; i < n; i++) t += 1; return t }\n"
            + "const outer = x => { ask(); return spin(x) }\n"
            + "outer(100000)";
        Assert.Equal(100000, engine.Evaluate(source, "s.js", Ct).AsNumber);
        IReadOnlyList<SampledFrame> sample = Assert.Single(samples);
        Assert.Equal(["spin", "outer", ""], sample.Select(f => f.Function));
        Assert.All(sample, f => Assert.Equal("s.js", f.SourceName));
        Assert.All(sample, f => Assert.Same(engine.MainRealm, f.Realm));
        Assert.Equal([(1, 14), (2, 15), (1, 1)], sample.Select(f => (f.Line, f.Column)));
    }

    [Fact]
    public void ARequestFromAnotherThreadReachesALoopAndADeepStackIsCutAtTheLimit()
    {
        var samples = new List<IReadOnlyList<SampledFrame>>();
        ScriptEngine engine = Engine(false, samples);
        engine.StackSampled = s =>
        {
            samples.Add(s);
            throw new InvalidOperationException("a profiler's own fault");
        };
        engine.DefineGlobalFunction("sampled", 0, (_, _) => JsValue.FromBoolean(samples.Count > 0));
        var asking = new Thread(engine.RequestStackSample);
        engine.DefineGlobalFunction("start", 0, (_, _) =>
        {
            asking.Start();
            return JsValue.Undefined;
        });
        engine.Evaluate("function deep(n) { if (n) return deep(n - 1); start(); while (!sampled()) {} return 1 } deep(200)", "d.js", Ct);
        asking.Join();
        Assert.Equal(ScriptEngine.MaxSampledFrames, Assert.Single(samples).Count);
        Assert.All(samples[0], f => Assert.Equal("deep", f.Function));
    }

    [Fact]
    public void ADelayedRequestIsAnsweredInABusyLoopAndDroppedWithTheSampler()
    {
        var samples = new List<IReadOnlyList<SampledFrame>>();
        ScriptEngine engine = Engine(false, samples);
        engine.DefineGlobalFunction("sampled", 0, (_, _) => JsValue.FromBoolean(samples.Count > 0));
        engine.RequestStackSample(TimeSpan.FromMilliseconds(20));
        engine.Evaluate("function wait() { while (!sampled()) {} } wait()", "w.js", Ct);
        Assert.Equal("wait", Assert.Single(samples)[0].Function);

        engine.RequestStackSample(TimeSpan.FromMilliseconds(20));
        engine.StackSampled = null;
        engine.StackSampled = samples.Add;
        Thread.Sleep(60);
        engine.Evaluate("for (let i = 0; i < 100000; i++) sampled()", "v.js", Ct);
        Assert.Single(samples);
    }
}
