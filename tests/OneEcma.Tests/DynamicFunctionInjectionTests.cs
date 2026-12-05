namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// CreateDynamicFunction (ECMA-262 20.2.1.1.1): the parameter text and the body text must each be valid on their own, so text that
/// closes the parameter list or the body early cannot run anything at construction. All four constructors, both execution modes.
/// </summary>
public sealed class DynamicFunctionInjectionTests
{
    private static readonly string[] Ctors =
    [
        "Function",
        "Object.getPrototypeOf(function*(){}).constructor",
        "Object.getPrototypeOf(async function(){}).constructor",
        "Object.getPrototypeOf(async function*(){}).constructor",
    ];

    // (parameters, body) pairs that must throw SyntaxError.
    private static readonly (string Params, string Body)[] Breakouts =
    [
        ("event", "}); globalThis.zz = 1; (function(){"),
        ("", "}); globalThis.zz = 1; (function(){"),
        ("", "} globalThis.zz = 1; function g(){"),
        ("", "}, globalThis.zz = 1, function(){"),
        ("a) { globalThis.zz = 1; } (function(b", ""),
        ("a", "} ) ; globalThis.zz = 1; ("),
        ("a /*", "*/) { globalThis.zz = 1; } function g() {"),
        ("a //", "globalThis.zz = 1 }) ; (function() {"),
        ("a = 1 /*", "*/ , b"),
        ("a", "/* \n}); globalThis.zz = 1; (function(){ /*"),
        ("a", "<!-- \n}); globalThis.zz = 1; (function(){"),
        ("a", "-->\n}); globalThis.zz = 1; (function(){"),
        ("a <!--", "\n) { globalThis.zz = 1 } function g( ) {"),
        ("`", "`) { globalThis.zz = 1; } (function() {"),
        ("a = `", "` ; globalThis.zz = 1; `"),
        ("a = /", "/ ) { globalThis.zz = 1; } (function() {"),
        ("a = '", "') { globalThis.zz = 1; } (function() {'"),
    ];

    public static IEnumerable<TheoryDataRow<string, string, string, string>> BreakoutCases()
    {
        foreach (string mode in new[] { "Fast", "Friendly" })
        {
            foreach (string ctor in Ctors)
            {
                foreach ((string p, string b) in Breakouts)
                {
                    yield return new TheoryDataRow<string, string, string, string>(mode, ctor, p, b);
                }
            }
        }
    }

    private static ScriptEngine Make(string mode) => new(new ScriptEngineOptions { Mode = mode == "Fast" ? ExecutionMode.Fast : ExecutionMode.Friendly });

    private static string Js(string s) => "'" + s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal) + "'";

    [Theory]
    [MemberData(nameof(BreakoutCases))]
    public void BreakoutsThrowSyntaxErrorAndRunNothing(string mode, string ctor, string parameters, string body)
    {
        ScriptEngine engine = Make(mode);
        string script = "var r; try { new (" + ctor + ")(" + Js(parameters) + ", " + Js(body) + "); r = 'constructed'; } catch (e) { r = e.name; }"
            + " r + ':' + typeof globalThis.zz";
        JsValue v = engine.Evaluate(script, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("SyntaxError:undefined", engine.ToDisplayString(v));
    }

    public static IEnumerable<TheoryDataRow<string, string, string>> LegitimateCases()
    {
        (string Source, string Expected)[] cases =
        [
            ("new Function('a = 1', '{b}', '...c', 'return a + b + c.length')(undefined, {b: 2}, 7, 8)", "5"),
            ("new Function('a, b', 'c', 'return a + b + c')(1, 2, 3)", "6"),
            ("new Function('a,b', 'return a + b // trailing comment')(1, 2)", "3"),
            ("new Function('a', 'b', 'return a * b //')(3, 4)", "12"),
            ("new Function('a // note', 'return a')(9)", "9"),
            ("new Function('a /* c */', 'return a')(8)", "8"),
            ("new Function('a', '\"use strict\"; return this === undefined')(1)", "true"),
            ("(function(){ try { new Function('a = 1', '\"use strict\"'); } catch (e) { return e.name; } })()", "SyntaxError"),
            ("new Function('a', 'b', 'return 1').toString()", "function anonymous(a,b\n) {\nreturn 1\n}"),
            ("new Function().toString()", "function anonymous(\n) {\n\n}"),
            ("new Function('a', '-->  comment\\nreturn a')(4)", "4"),
            ("Object.getPrototypeOf(function*(){}).constructor('a', 'yield a; yield 2').call(null, 1).next().value", "1"),
            ("typeof Object.getPrototypeOf(async function(){}).constructor('a', 'return await a')(1).then", "function"),
            ("Object.getPrototypeOf(async function*(){}).constructor('a', 'yield a').toString()", "async function* anonymous(a\n) {\nyield a\n}"),
        ];
        foreach ((string src, string expected) in cases)
        {
            foreach (string mode in new[] { "Fast", "Friendly" })
            {
                yield return new TheoryDataRow<string, string, string>(mode, src, expected);
            }
        }
    }

    [Theory]
    [MemberData(nameof(LegitimateCases))]
    public void LegitimateFunctionsStillWork(string mode, string source, string expected)
    {
        ScriptEngine engine = Make(mode);
        JsValue v = engine.Evaluate(source, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(expected, engine.ToDisplayString(v));
    }

    [Theory]
    [InlineData("Fast")]
    [InlineData("Friendly")]
    public void ReplayOfAScriptThatConstructsFunctionsExplainsTheLaterError(string mode)
    {
        ScriptEngine engine = Make(mode);
        const string script = "var f = new Function('a', 'return a'); try { new Function('}); globalThis.zz = 1; (function(){'); } catch (e) {}\n"
            + "var o = undefined;\nf(1) + o.x;";
        JsException e = Assert.Throws<JsException>(() => engine.Evaluate(script, "replay.js", TestContext.Current.CancellationToken));
        Assert.NotNull(e.Report);
        Assert.Contains("reading 'x'", e.Report.Headline, StringComparison.Ordinal);
        Assert.Equal("undefined", engine.ToDisplayString(engine.Evaluate("typeof globalThis.zz", cancellationToken: TestContext.Current.CancellationToken)));
    }
}
