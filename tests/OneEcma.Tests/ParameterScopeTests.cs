namespace RecursiveAI.OneEcma.Tests;

// A parameter list without a default value or computed key shares one environment with the body (ECMA-262 10.2.11),
// patterns and rest elements included. These are the results that sharing could change.
public class ParameterScopeTests
{
    [Theory]
    [InlineData("function f({a, b}) { return a + b; } f({a: 1, b: 2})", "3")]
    [InlineData("function f({a}, ...r) { const c = 10; return () => a + c + r.length; } f({a: 1}, 2, 3)()", "13")]
    [InlineData("function f([a, [b]], c) { var a; return () => [a, b, c].join(); } f([1, [2]], 3)()", "1,2,3")]
    [InlineData("function f({a}) { function a() {} return typeof a; } f({a: 1})", "function")]
    [InlineData("function f({a}) { let arguments = 1; return () => a + arguments; } f({a: 1})()", "2")]
    [InlineData("function f({a}) { return arguments.length + arguments[0].a; } f({a: 1})", "2")]
    [InlineData("function f({a}) { arguments[0] = 9; return a; } f({a: 1})", "1")]
    [InlineData("function f(...r) { eval('var r = 5'); return r; } f(1)", "5")]
    [InlineData("function f({a}) { eval('var v = a + 1'); return () => v; } f({a: 1})()", "2")]
    [InlineData("function* f({a}) { const c = 1; yield () => a + c; } f({a: 1}).next().value()", "2")]
    [InlineData("function f({a}) { for (let i = 0; i < 1; i++) { let a = 7; return () => a; } } f({a: 1})()", "7")]
    [InlineData("function f({a}, b = () => a) { var a = 2; return [a, b()].join(); } f({a: 1})", "2,1")]
    [InlineData("var k = 'x'; function f({[k]: a}) { var k = 'y'; return a; } f({x: 1, y: 2})", "1")]
    public void Result(string script, string expected) =>
        Assert.Equal(expected, new ScriptEngine().Evaluate(script, cancellationToken: TestContext.Current.CancellationToken).ToString());

    [Fact]
    public void ADeeplyNestedPatternIsCompiled()
    {
        string script = "function f(" + new string('[', 2000) + "a" + new string(']', 2000) + ") { return 1; } typeof f";
        Assert.Equal("function", new ScriptEngine().Evaluate(script, cancellationToken: TestContext.Current.CancellationToken).ToString());
    }
}
