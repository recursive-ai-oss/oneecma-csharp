using System.Text.RegularExpressions;
using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Syntax;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A function expression called where it stands that names nothing of the function around it holds none of that function's
/// environments, and a strict one is one object for all its calls. No program can tell.
/// </summary>
public sealed class CalledInPlaceTests
{
    private static readonly string Padding = "/*" + new string('.', 80) + "*/";

    [Theory]
    // Names of the function around, in every place a name can stand.
    [InlineData("var a = 1; return function () { return a }()", "1")]
    [InlineData("var a = 1; return function () { return { a } }().a", "1")]
    [InlineData("var a = 'k'; return function () { return { [a]: 2 } }().k", "2")]
    [InlineData("var a = 'k'; return function (o) { return o[a] }({ k: 3 })", "3")]
    [InlineData("let a = 1; return function () { a = 2; return 0 }() + a", "2")]
    [InlineData("let a = 1; return function () { ({ x: a } = { x: 5 }) }(), a", "5")]
    [InlineData("var a = 1; return function () { for (const b of [a]) return b }()", "1")]
    [InlineData("var a = 1; return function () { { let a = 2 } return a }()", "1")]
    [InlineData("var a = 1; return function () { switch (a) { case 1: let a = 2; return a } }()", "2")]
    [InlineData("var a = 1; return function () { try { throw 0 } catch (a) {} return a }()", "1")]
    [InlineData("var a = 1; return function () { return `${a}` }()", "1")]
    [InlineData("{ let a = 'block'; return function () { return a }() }", "block")]
    [InlineData("var r = []; for (let i = 0; i < 3; i++) r.push(function () { return i }()); return r", "0,1,2")]
    [InlineData("var r = []; for (let i = 0; i < 3; i++) r.push(function (x) { return x + 1 }(i)); return r", "1,2,3")]
    [InlineData("var x = 'x'; return (function g(y) { return y }(x))", "x")]
    [InlineData("var x = 1; return [(p, q = function () { return p }()) => q][0](7)", "7")]
    [InlineData("var p = 1; return (async (p, q = function () { 'use strict'; return typeof p }()) => q) && 'ok'", "ok")]
    [InlineData("var o = { a: 'w' }; with (o) { return function () { return a }() }", "w")]
    [InlineData("eval('var late = 9'); return function () { return late }()", "9")]
    [InlineData("var late = 1; return function () { return eval('late') }()", "1")]
    [InlineData("class C { #p = 'p'; m() { return function (o) { return o.#p }(this) } } return new C().m()", "p")]
    [InlineData("class C { #p; m() { return function (o) { return #p in o }(this) } } return new C().m()", "true")]
    [InlineData("let r = 'x'; class C { [function () { return r }()]() { return 1 } } return new C().x()", "1")]
    public void NamesResolveAsBefore(string body, string expected) => BothWays(body, expected);

    [Theory]
    [InlineData("var r = []; for (var i = 0; i < 3; i++) r.push(function (n) { 'use strict'; return n * 2 }(i)); return r", "0,2,4")]
    [InlineData("var n = 0; function g(d) { return function (x) { 'use strict'; return x < 3 ? g(x + 1) : x }(d) } return g(0)", "3")]
    [InlineData("var r = []; for (var i = 0; i < 2; i++) r.push(function () { 'use strict'; return typeof this + new.target }()); return r", "undefinedundefined,undefinedundefined")]
    [InlineData("function s() { return s.caller } return function () { 'use strict'; return s() }()", "null")]
    [InlineData("var r = []; function s() { var c = s.caller; c.n = (c.n || 0) + 1; r.push(c.n) } for (var i = 0; i < 2; i++) (function () { s() }()); return r", "1,1")]
    [InlineData("var r = []; for (var i = 0; i < 2; i++) r.push(function () { return arguments.callee }()); return r[0] !== r[1]", "true")]
    public void NothingTellsOneObjectFromAnother(string body, string expected) => BothWays(body, expected);

    [Theory]
    [InlineData("x = function () { return y }()", true)]
    [InlineData("x = (function () { return y })()", true)]
    [InlineData("x = (function () { return y_ })()", false)]
    [InlineData("x = function () { return q }()", false)]
    [InlineData("x = function (q) { return q.q }(1)", true)]
    [InlineData("x = function (a) { for (let q = 0; q < a; q++) {} return { q: 1 } }(1)", true)]
    [InlineData("x = function () { return function () {} }()", false)]
    [InlineData("x = function () { return () => 1 }()", false)]
    [InlineData("x = function (a = 1) { return a }()", false)]
    [InlineData("x = function () { return eval('1') }()", false)]
    [InlineData("x = function g() { return g }()", false)]
    [InlineData("x = function () { return 1 }", false)]
    public void TheParserSaysWhatHoldsNothing(string call, bool expected)
    {
        ParseResult result = JsParser.Parse($"function outer() {{ let q; var y_; {call} }}", cancellationToken: TestContext.Current.CancellationToken);
        var body = (BlockStatement)((FunctionDeclaration)result.Program.Body[0]).Function.Body;
        var right = ((AssignmentExpression)((ExpressionStatement)body.Body[2]).Expression).Right;
        var function = (FunctionNode)(right is CallExpression made ? made.Callee : right);

        Assert.Equal(expected, function.Detached);
    }

    [Theory]
    [InlineData("'use strict'; ")]
    [InlineData("")]
    public void ACallInPlaceCostsNoEnvironmentAndAStrictOneNoNewObject(string prologue)
    {
        string source = prologue + "function outer(a) { var b = a, c = a; return function (x) { return x + 1 }(b) + c } for (var i = 0; i < 20000; i++) outer(i)";
        long detached = Allocated(source);
        long held = Allocated(source.Replace("return x + 1", "return x + c", StringComparison.Ordinal));

        // An environment with three bindings is billed 100 bytes or more for each call that hands it to a closure.
        Assert.True(held - detached > 20000 * 90, $"{held} against {detached}");
    }

    // A prepared source leaves out every body of any length, so the called function's names are read before that. The first form
    // keeps nothing of the function around; in the second the padded function names it and must go on holding it.
    [Theory]
    [InlineData("function (x) {{ {0} return x + 1 }}(b)")]
    [InlineData("(function (x) {{ {0} return x + 1 }})(b)")]
    [InlineData("(function (x) {{ {0} return x + 1 }}\n)\n(b)")]
    [InlineData("((function (x) {{ {0} return x + 1 }}) /* ) */ // )\n)(b)")]
    [InlineData("(0, function (x) {{ {0} return x + 1 }}(b))")]
    public void ACallInPlaceInAPreparedSourceCostsNoEnvironment(string call)
    {
        string source = "function outer(a) { var b = a, c = a; var r = " + string.Format(System.Globalization.CultureInfo.InvariantCulture, call, Padding)
            + "; return r + c } var s = 0; for (var i = 0; i < 20000; i++) s += outer(i); String(s)";
        string naming = source.Replace("return x + 1", "return x + c", StringComparison.Ordinal);

        long detached = AllocatedPrepared(source, "400000000");
        long held = AllocatedPrepared(naming, "599970000");

        Assert.True(held - detached > 20000 * 90, $"{held} against {detached}");
    }

    private static long AllocatedPrepared(string source, string expected)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var engine = new ScriptEngine(new ScriptEngineOptions { ExplainErrors = false, Limits = new EngineLimits { MaxAllocatedBytes = long.MaxValue / 2 } });
        Assert.Equal(expected, engine.Evaluate(PreparedSource.Script(source, cancellationToken: ct), ct).AsString);
        return engine.RealmForTests.Agent.Allocated;
    }

    [Fact]
    public void AReportStillOffersWhatTheCallerHas()
    {
        var engine = new ScriptEngine();
        JsException e = Assert.Throws<JsException>(() => engine.Evaluate(
            "function total(subtotal) {\n  return function () { 'use strict'; return subtotl + 1 }();\n}\ntotal(3);", cancellationToken: TestContext.Current.CancellationToken));

        Diagnostic d = e.Report!;
        Assert.Contains(d.Suggestions, s => s.Name == "subtotal");
    }

    private static long Allocated(string source)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { ExplainErrors = false, Limits = new EngineLimits { MaxAllocatedBytes = long.MaxValue / 2 } });
        engine.Evaluate(source, cancellationToken: TestContext.Current.CancellationToken);
        return engine.RealmForTests.Agent.Allocated;
    }

    // Once as written, once inside a function whose body is left out and parsed again at its first call, and once with every
    // function long enough to be left out itself.
    private static void BothWays(string body, string expected)
    {
        string plain = $"String(function outer() {{ {body} }}())";
        Assert.Equal(expected, Run(plain));

        string wrapped = $"(function () {{ {Padding} return String([function outer() {{ {Padding} {body} }}][0]()); }})()";
        Assert.Equal(expected, Run(wrapped, PreparedSource.Script(wrapped, cancellationToken: TestContext.Current.CancellationToken)));

        string padded = Regex.Replace(wrapped, @"function\b[^(){}]*\((?:[^()]|\([^()]*\))*\)\s*\{", "$0" + Padding);
        Assert.Equal(expected, Run(padded, PreparedSource.Script(padded, cancellationToken: TestContext.Current.CancellationToken)));
    }

    private static string Run(string source, PreparedSource? prepared = null)
    {
        var engine = new ScriptEngine();
        CancellationToken ct = TestContext.Current.CancellationToken;
        JsValue v = prepared is null ? engine.Evaluate(source, cancellationToken: ct) : engine.Evaluate(prepared, ct);
        return v.AsString;
    }
}
