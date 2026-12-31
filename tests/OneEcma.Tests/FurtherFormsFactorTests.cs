namespace RecursiveAI.OneEcma.Tests;

/// <summary>The <c>AppContext</c> value that says how early compiled code gets its further forms.</summary>
[CollectionDefinition(nameof(FurtherFormsFactorTests), DisableParallelization = true)]
[Collection(nameof(FurtherFormsFactorTests))]
public class FurtherFormsFactorTests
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
