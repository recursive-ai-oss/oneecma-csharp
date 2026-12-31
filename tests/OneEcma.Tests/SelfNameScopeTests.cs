using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Syntax;
using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>A named function expression that never says its name gets no scope for it, and no program can tell.</summary>
public sealed class SelfNameScopeTests
{
    private static readonly string Padding = "/*" + new string('.', 80) + "*/";

    [Theory]
    [InlineData("var f = function g() { return 1 }; f() + f.name + typeof g", "1gundefined")]
    [InlineData("var f = function g(n) { return n ? n * g(n - 1) : 1 }; String(f(4))", "24")]
    [InlineData("var f = function g() { return () => g }; String(f()() === f)", "true")]
    [InlineData("var f = function g(a = g) { return a === f }; String(f())", "true")]
    [InlineData("var f = function g() { return { g } }; String(f().g === f)", "true")]
    [InlineData("var f = function g() { return `${typeof g}` }; f()", "function")]
    [InlineData("var f = function g() { return eval('g') }; String(f() === f)", "true")]
    [InlineData("var f = function g() { return function () { return eval('typeof g') } }; f()()", "function")]
    [InlineData("var f = function g() { class C extends Object { static x = g } return C.x }; String(f() === f)", "true")]
    [InlineData("var f = function g() { g = 1; return typeof g }; f()", "function")]
    [InlineData("var f = function g() { 'use strict'; try { g = 1 } catch (e) { return e.name } }; f()", "TypeError")]
    [InlineData("var f = function g() { var g = 2; return g }; String(f())", "2")]
    [InlineData("var g = 'outer'; var f = function g() { return typeof g }; f() + g", "functionouter")]
    [InlineData("var x = 'x'; var f = function g() { var y = 'y'; return function h() { return x + y } }; f()()", "xy")]
    [InlineData("var f = function a() { let p = 1; return function b() { let q = 2; return function c() { return a.name + p + q } } }; f()()()", "a12")]
    [InlineData("var o = []; for (let i = 0; i < 3; i++) o.push(function g() { return i }); o.map(h => h()).join()", "0,1,2")]
    [InlineData("var f = function g() { return \\u0067 }; String(f() === f)", "true")]
    public void BehaviourIsUnchanged(string source, string expected)
    {
        Assert.Equal(expected, Run(source));

        // The same inside a function whose body is left out and parsed again at its first call.
        int last = source.LastIndexOf(';');
        string wrapped = $"(function () {{ {Padding} {source[..(last + 1)]} return {source[(last + 1)..].Trim()}; }})()";
        Assert.Equal(expected, Run(wrapped, PreparedSource.Script(wrapped, cancellationToken: TestContext.Current.CancellationToken)));
    }

    [Theory]
    [InlineData("x = function g() { return 1 }", true)]
    [InlineData("x = function g(n) { return n && g(n - 1) }", false)]
    [InlineData("x = function g() { return function () { return g } }", false)]
    [InlineData("x = function g() { return eval('1') }", false)]
    [InlineData("x = async function* g() { yield 1 }", true)]
    public void TheParserSaysWhetherTheNameIsSaid(string source, bool unused)
    {
        ParseResult result = JsParser.Parse(source, cancellationToken: TestContext.Current.CancellationToken);
        var assignment = (AssignmentExpression)((ExpressionStatement)result.Program.Body[0]).Expression;

        Assert.Equal(unused, ((FunctionNode)assignment.Right).SelfNameUnused);
    }

    [Fact]
    public void ABodyLeftOutKeepsWhatTheFirstParseSaw()
    {
        // The inner body is stepped over when the outer one is parsed again, so only the first parse reads the recursive call.
        string source = $"function outer() {{ {Padding} return [function a() {{ {Padding} return a }}, function b() {{ {Padding} return 1 }}] }}";
        var text = new SourceText(source, "x");
        ParseResult result = JsParser.Parse(source, new ParseOptions { LazyBodies = true, LazySourceMinLength = 0 }, TestContext.Current.CancellationToken);
        FunctionNode outer = ((FunctionDeclaration)result.Program.Body[0]).Function;
        Assert.NotNull(outer.Lazy);

        FunctionNode again = Parser.Reparse(text, outer)!;
        var made = (ArrayLiteral)((ReturnStatement)((BlockStatement)again.Body).Body[0]).Argument!;

        Assert.False(((FunctionNode)made.Elements[0]!).SelfNameUnused);
        Assert.True(((FunctionNode)made.Elements[1]!).SelfNameUnused);
    }

    [Fact]
    public void AMisspelledRecursiveCallStillFindsTheName()
    {
        var engine = new ScriptEngine();
        JsException e = Assert.Throws<JsException>(() => engine.Evaluate(
            "var f = function factorial(n) { return n ? n * factorail(n - 1) : 1 };\nf(3);", cancellationToken: TestContext.Current.CancellationToken));

        Diagnostic d = e.Report!;
        Assert.Contains(d.Suggestions, s => s.Name == "factorial");
    }

    private static string Run(string source, PreparedSource? prepared = null)
    {
        var engine = new ScriptEngine();
        CancellationToken ct = TestContext.Current.CancellationToken;
        JsValue v = prepared is null ? engine.Evaluate(source, cancellationToken: ct) : engine.Evaluate(prepared, ct);
        return v.AsString;
    }
}
