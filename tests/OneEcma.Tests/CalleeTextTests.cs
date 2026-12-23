namespace RecursiveAI.OneEcma.Tests;

/// <summary>Message and position for a failed call or iteration, as the reference Node prints them.</summary>
public sealed class CalleeTextTests
{
    // The last column is the 1-based column of the first stack line, counted in the case's own source.
    [Theory]
    [InlineData("const a = {}; a?.b();", "a?.b is not a function", 18)]
    [InlineData("const a = [1], i = 0; a[i]();", "a[i] is not a function", 27)]
    [InlineData("const a = {}; a['x-y']();", "a.x-y is not a function", 23)]
    [InlineData("const a = {}, k = 'q'; a[k + 'r']();", "a[(k + \"r\")] is not a function", 34)]
    [InlineData("const a = {}; a[Symbol.iterator]();", "a[Symbol.iterator] is not a function", 33)]
    [InlineData("(1, 2)();", "(1 , 2) is not a function", 7)]
    [InlineData("const a = {}; (a.b)();", "a.b is not a function", 20)]
    [InlineData("const a = {}, z = 0; (a.b || z)();", "(a.b || z) is not a function", 32)]
    [InlineData("[1, 2].foo();", "[1,2].foo is not a function", 8)]
    [InlineData("class A {} class B extends A { m() { super.zip(); } } new B().m();", "(intermediate value).zip is not a function", 44)]
    [InlineData("class A { #p = 1; m() { this.#p(); } } new A().m();", "this[#p] is not a function", 32)]
    [InlineData("const a = {}; a.if();", "a.if is not a function", 19)]
    [InlineData("let z = 0; (z + 1 + 2 * 3)();", "(z + 1 + 6) is not a function", 27)]
    [InlineData("let z = 0; (z ? 1 : 2)();", "(intermediate value)(intermediate value)(intermediate value) is not a function", 23)]
    [InlineData("({ x: 1, y: 2 })();", "{(intermediate value)(intermediate value)} is not a function", 17)]
    [InlineData("`a${'k'}b`();", "\"k\" is not a function", 11)]
    [InlineData("const a = {}; new (a?.b)();", "(intermediate value) is not a constructor", 15)]
    [InlineData("const a = {}; a.b`x`;", "a.b is not a function", 18)]
    [InlineData("const u = 1; for (const q of u()) {}", "u is not a function or its return value is not iterable", 30)]
    [InlineData("const o = { u: 1 }; let q; [q] = o.u();", "o.u is not a function or its return value is not iterable", 36)]
    [InlineData("const a = {}; [...a.u];", "a.u is not iterable", 21)]
    public void MessageAndColumnMatch(string source, string message, int column)
    {
        foreach (ExecutionMode mode in new[] { ExecutionMode.Fast, ExecutionMode.Friendly })
        {
            var engine = new ScriptEngine(new ScriptEngineOptions { Mode = mode });

            JsException e = Assert.Throws<JsException>(() => engine.Evaluate(source, "case.js", TestContext.Current.CancellationToken));

            Assert.Equal(message, e.Report!.Headline);
            Assert.Equal(column, e.ThrowSite!.Position.Column);
        }
    }
}
