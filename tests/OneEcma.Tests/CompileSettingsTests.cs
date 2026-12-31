using RecursiveAI.OneEcma.Runtime;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>The <c>AppContext</c> values that say how early code is compiled, and how early it gets its further forms.</summary>
[CollectionDefinition(nameof(CompileSettingsTests), DisableParallelization = true)]
[Collection(nameof(CompileSettingsTests))]
public class CompileSettingsTests
{
    [Theory]
    [InlineData(null, 3)]
    [InlineData(1, 1)]
    [InlineData("1", 1)]
    [InlineData("2", 2)]
    [InlineData("100", 100)]
    [InlineData(0, 3)]
    [InlineData(-1, 3)]
    [InlineData(101, 3)]
    [InlineData("0", 3)]
    [InlineData("101", 3)]
    [InlineData("-1", 3)]
    [InlineData(" 1", 3)]
    [InlineData("1.5", 3)]
    [InlineData("99999999999", 3)]
    [InlineData("", 3)]
    [InlineData(true, 3)]
    public void TheValueIsAWholeNumberInRange(object? value, int factor) => Assert.Equal(factor, ScriptEngine.HotFactorFrom(value));

    [Theory]
    [InlineData(null, 10_000)]
    [InlineData(100, 100)]
    [InlineData("100", 100)]
    [InlineData("3000", 3000)]
    [InlineData("1000000", 1_000_000)]
    [InlineData(99, 10_000)]
    [InlineData("1000001", 10_000)]
    [InlineData("0", 10_000)]
    [InlineData("-100", 10_000)]
    [InlineData("3000.0", 10_000)]
    [InlineData("3,000", 10_000)]
    [InlineData(" 3000", 10_000)]
    [InlineData("99999999999", 10_000)]
    [InlineData("", 10_000)]
    [InlineData(3000.0, 10_000)]
    public void TheThresholdIsAWholeNumberInRange(object? value, int threshold)
    {
        // The test tools replace the default to run everything compiled.
        Assert.Equal(threshold == 10_000 ? ScriptEngine.DefaultCompileThreshold : threshold, ScriptEngine.CompileThresholdFrom(value));
    }

    [Theory]
    [InlineData("500", 500)]
    [InlineData("no", null)]
    [InlineData(null, null)]
    public void AnEngineReadsTheThresholdWhenItIsMade(string? value, int? expected)
    {
        object? before = AppContext.GetData(ScriptEngine.CompileThresholdSetting);
        try
        {
            AppContext.SetData(ScriptEngine.CompileThresholdSetting, value);
            int threshold = expected ?? ScriptEngine.DefaultCompileThreshold;
            var engine = new ScriptEngine();
            Assert.Equal(threshold, engine.RealmForTests.Agent.CompileThreshold);

            // An engine's own setting wins.
            var own = new ScriptEngine(new ScriptEngineOptions { CompileThreshold = 7 });
            Assert.Equal(7, own.RealmForTests.Agent.CompileThreshold);
        }
        finally
        {
            AppContext.SetData(ScriptEngine.CompileThresholdSetting, before);
        }
    }

    [Theory]
    [InlineData(null, 5_000_011)]
    [InlineData("100", 5_000_023)]
    public void TheThresholdDecidesWhatIsCompiled(string? value, int own)
    {
        object? before = AppContext.GetData(ScriptEngine.CompileThresholdSetting);
        try
        {
            AppContext.SetData(ScriptEngine.CompileThresholdSetting, value);
            var engine = new ScriptEngine();
            CancellationToken ct = TestContext.Current.CancellationToken;

            // A number of its own, so no other engine's compiled code is taken up.
            engine.Evaluate($"function add(x) {{ return x + {own}; }} for (let i = 0; i < 500; i++) add(i);", cancellationToken: ct);
            var code = ((ScriptFunction)engine.Evaluate("add", cancellationToken: ct).Ref!).Code;

            // A function sent to the compiler stops counting at the largest number.
            bool sent = ScriptEngine.CompileThresholdFrom(value) <= 500;
            Assert.Equal(sent, code.Heat == int.MaxValue);
        }
        finally
        {
            AppContext.SetData(ScriptEngine.CompileThresholdSetting, before);
        }
    }

    [Theory]
    [InlineData(null, 300)]
    [InlineData("1", 100)]
    [InlineData("7", 700)]
    [InlineData("no", 300)]
    public void AnEngineReadsItWhenItIsMade(string? value, int expected)
    {
        object? before = AppContext.GetData(ScriptEngine.HotFactorSetting);
        try
        {
            AppContext.SetData(ScriptEngine.HotFactorSetting, value);
            var engine = new ScriptEngine(new ScriptEngineOptions { CompileThreshold = 100 });
            Assert.Equal(expected, engine.RealmForTests.Agent.HotThreshold);

            // An engine's own setting wins.
            var own = new ScriptEngine(new ScriptEngineOptions { CompileThreshold = 100, HotThreshold = 5 });
            Assert.Equal(5, own.RealmForTests.Agent.HotThreshold);
        }
        finally
        {
            AppContext.SetData(ScriptEngine.HotFactorSetting, before);
        }
    }
}
