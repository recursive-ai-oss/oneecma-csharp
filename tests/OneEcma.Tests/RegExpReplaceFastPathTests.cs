namespace RecursiveAI.OneEcma.Tests;

[Collection(nameof(ManagedMemorySensitive))]
public sealed class RegExpReplaceFastPathTests
{
    [Fact]
    public void ReplaceTakesTheDirectPathOnAFreshEngineAndNotAfterTheRegExpIsTouched()
    {
        int before = RegExpBuiltins.PristineReplaces;
        var engine = new ScriptEngine();
        Assert.Equal("a&amp;b", engine.ToDisplayString(engine.Evaluate("'a&b'.replace(/&/g, '&amp;')", cancellationToken: TestContext.Current.CancellationToken)));
        Assert.True(RegExpBuiltins.PristineReplaces > before, "the direct path did not run");

        // A replaced exec, or an own property, must go through the generic algorithm and still behave as the script defined.
        int mid = RegExpBuiltins.PristineReplaces;
        string r = engine.ToDisplayString(engine.Evaluate(
            "var calls = 0; var orig = RegExp.prototype.exec; RegExp.prototype.exec = function (s) { calls++; return orig.call(this, s); }; 'axbx'.replace(/x/g, '-') + calls", cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("a-b-3", r);
        Assert.Equal(mid, RegExpBuiltins.PristineReplaces);
    }

    [Fact]
    public void SplitTakesTheDirectPathOnAFreshEngine()
    {
        int before = RegExpBuiltins.PristineSplits;
        var engine = new ScriptEngine();
        Assert.Equal("a,b,c", engine.ToDisplayString(engine.Evaluate("String('a b  c'.split(/\\s+/))", cancellationToken: TestContext.Current.CancellationToken)));
        Assert.True(RegExpBuiltins.PristineSplits > before, "the direct path did not run");
    }
}
