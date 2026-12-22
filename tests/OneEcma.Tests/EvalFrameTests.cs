namespace RecursiveAI.OneEcma.Tests;

/// <summary>Functions written inside eval code keep their bindings in the frame; the 32-bit operators on every kind of number.</summary>
public sealed class EvalFrameTests
{
    private static string Run(ExecutionMode mode, string source)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Mode = mode });
        try
        {
            return engine.ToDisplayString(engine.Evaluate(source));
        }
        catch (JsException e)
        {
            return e.Message + "\n" + (e.Report is null ? "" : Diagnostics.DiagnosticRenderer.Render(e.Report));
        }
    }

    [Theory]
    [InlineData("(0, eval)('var total = 0; function add(n) { var i = 0, s = 0; for (; i < n; i++) { let k = i; s += k; } return s; } total = add(10)')", "45")]
    [InlineData("eval('(function f(a) { var b = a + 1; { let c = b + 1; return c; } })')(1)", "3")]
    [InlineData("var o = 1; (function () { var p = 2; return eval('(function (q) { var r = 3; return o + p + q + r; })')(4); })()", "10")]
    [InlineData("eval('(function (x) { var y = x; return function () { return y; }; })')(5)()", "5")]
    [InlineData("eval('(function () { var z = 1; return eval(\"z + 1\"); })')()", "2")]
    [InlineData("eval('(function () { try { q; let q = 1; } catch (e) { return e.name; } })')()", "ReferenceError")]
    public void FunctionsInsideEvalBehaveTheSameInBothModes(string source, string expected)
    {
        Assert.Equal(expected, Run(ExecutionMode.Fast, source));
        Assert.Equal(expected, Run(ExecutionMode.Friendly, source));
    }

    [Fact]
    public void AnErrorInsideAnEvalFunctionReportsTheSameInBothModes()
    {
        const string Source = "eval('(function f(order) { var items = order.items; return items.length; })')({ id: 1 })";
        Assert.Equal(Run(ExecutionMode.Friendly, Source), Run(ExecutionMode.Fast, Source));
    }

    // ECMA-262 7.1.6 ToInt32 and 13.9 shift operators; the operands are read from an array so nothing is folded.
    [Theory]
    [InlineData("[4294967295, 0]", "-1,-1,4294967295,-1")]
    [InlineData("[-1.9, 33]", "-2,-1,2147483647,-1")]
    [InlineData("[9223372036854777856, 1]", "4096,1024,1024,2048")]
    [InlineData("[1e300, 1]", "0,0,0,0")]
    [InlineData("[-4294967299, 1]", "-6,-2,2147483646,-3")]
    [InlineData("[NaN, -Infinity]", "0,0,0,0")]
    [InlineData("['8', 1]", "16,4,4,8")]
    public void ShiftsAndToInt32(string operands, string expected) => Assert.Equal(
        expected,
        Run(ExecutionMode.Fast, $"var a = {operands}; [a[0] << a[1], a[0] >> a[1], a[0] >>> a[1], a[0] | 0].join()"));
}
