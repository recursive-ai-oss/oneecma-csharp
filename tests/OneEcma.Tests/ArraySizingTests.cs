namespace RecursiveAI.OneEcma.Tests;

/// <summary>Arrays whose final size is known are allocated once; what a script sees does not depend on that.</summary>
public sealed class ArraySizingTests
{
    [Theory]
    [InlineData("[1, 2, 3]", 3)]
    [InlineData("[1, , 3]", 3)]
    [InlineData("(function (a, ...rest) { return rest; })(0, 1, 2, 3, 4, 5)", 5)]
    [InlineData("[1, 2, 3, 4, 5].map(x => x)", 5)]
    [InlineData("[...[1, 2, 3, 4, 5]]", 5)]
    [InlineData("[1, 2, 3].concat([4, 5, 6])", 6)]
    [InlineData("var a = []; a.push(1, 2, 3, 4, 5, 6, 7); a", 7)]
    [InlineData("var a = []; a.push.apply(a, [1, 2, 3, 4, 5, 6, 7, 8, 9]); a", 9)]
    [InlineData("Array.from({ length: 9 }, (_, i) => i)", 9)]
    public void KnownSizesAreExact(string source, int length)
    {
        var array = (JsArray)Run(source).AsObject!;
        Assert.Equal((uint)length, array.Length);
        Assert.Equal(length, array.Dense!.Length);
    }

    [Theory]
    [InlineData("JSON.stringify([1, , 3].map(x => x * 2))", "[2,null,6]")]
    [InlineData("var a = [1, 2, 3, 4]; String(a.map((x, i) => { a.length = 2; return x; })) + '|' + a.length", "1,2,,|2")]
    [InlineData("var a = [1, , 3]; var b = a.concat(a); b.length + ':' + (1 in b) + (4 in b) + String(b)", "6:falsefalse1,,3,1,,3")]
    [InlineData("var a = [1, , 3]; Object.defineProperty(a, 1, { get() { a.push(4); return 'g'; }, configurable: true }); String((function (...x) { return x; }).apply(null, a)) + '|' + a.length", "1,g,3|4")]
    [InlineData("var a = [0, 1]; a.push(...a, ...a); String(a)", "0,1,0,1,0,1")]
    public void SizingDoesNotChangeBehaviour(string source, string expected) => Assert.Equal(expected, Run(source).AsString);

    private static JsValue Run(string source) => new ScriptEngine().Evaluate(source, cancellationToken: TestContext.Current.CancellationToken);
}
