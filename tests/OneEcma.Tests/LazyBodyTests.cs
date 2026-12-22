using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Syntax;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>Function bodies the engine leaves out of the tree until the first call, and compiles then.</summary>
public sealed class LazyBodyTests
{
    // Long enough for a body to be left out.
    private const string Padding = "/* ............................................................................................................................ */";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Bodies are only left out of large sources; a long comment makes a small one large.
    private static readonly string Large = "\n//" + new string('.', 600_000);

    private static string Run(string source)
    {
        source += Large;
        var engine = new ScriptEngine();
        return engine.ToDisplayString(engine.Evaluate(source, "lazy.js", Ct));
    }

    [Fact]
    public void ABodyIsLeftOutOnlyByTheEnginesParse()
    {
        string source = "function f() { " + Padding + " return 1; }";
        var deferred = (FunctionDeclaration)JsParser.Parse(source, new ParseOptions { LazyBodies = true, LazySourceMinLength = 0 }, Ct).Program.Body[0];
        var whole = (FunctionDeclaration)JsParser.Parse(source, cancellationToken: Ct).Program.Body[0];

        Assert.NotNull(deferred.Function.Lazy);
        Assert.Empty(((BlockStatement)deferred.Function.Body).Body);
        Assert.Null(whole.Function.Lazy);
        Assert.Single(((BlockStatement)whole.Function.Body).Body);
    }

    [Fact]
    public void ADeferredBodyKeepsWhatSurroundsIt()
    {
        string source = $$"""
            class Base { hello() { return 'base'; } }
            class Box extends Base {
              #items = [1, 2, 3];
              constructor() { {{Padding}} super(); this.name = new.target.name; }
              hello() { {{Padding}} const total = () => this.#items.length + arguments.length; return super.hello() + total(); }
              static make() { {{Padding}} return new this(); }
            }
            function outer(a) {
              {{Padding}}
              let seen = a;
              function inner(b) { "use strict"; {{Padding}} return [this === undefined, seen + b]; }
              { function hoisted() { {{Padding}} return seen; } }
              const gen = function* () { {{Padding}} const yieldIt = () => 1; yield yieldIt() + seen; };
              return [...inner(1), hoisted(), ...gen()];
            }
            const b = Box.make();
            [b.name, b.hello(7, 8), ...outer(10), ...outer(20), outer.toString().length > 200].join()
            """;

        Assert.Equal("Box,base5,true,11,10,11,true,21,20,21,true", Run(source));
    }

    [Fact]
    public void AnEarlyErrorInAFunctionThatNeverRunsStopsTheScript()
    {
        string source = "globalThis.ran = true;\nfunction never() { " + Padding + " let x; let x; }" + Large;
        var engine = new ScriptEngine();

        JsException e = Assert.Throws<JsException>(() => engine.Evaluate(source, "lazy.js", Ct));
        Assert.Equal("Identifier 'x' has already been declared", e.Report!.Headline);
        Assert.Equal("undefined", engine.ToDisplayString(engine.Evaluate("typeof globalThis.ran", "after.js", Ct)));
    }

    [Theory]
    [InlineData(ExecutionMode.Fast)]
    [InlineData(ExecutionMode.Friendly)]
    public void AnErrorInADeferredBodyPointsIntoTheSource(ExecutionMode mode)
    {
        string source = "function total(order) {\n  " + Padding + "\n  return order.items.length;\n}\ntotal({ lineItems: [] });" + Large;
        var engine = new ScriptEngine(new ScriptEngineOptions { Mode = mode });

        JsException e = Assert.Throws<JsException>(() => engine.Evaluate(source, "lazy.js", Ct));
        string report = DiagnosticRenderer.Render(e.Report!);
        Assert.Contains("lazy.js:3:16", report, StringComparison.Ordinal);
        Assert.Contains("did you mean `order.lineItems`?", report, StringComparison.Ordinal);
    }

    [Fact]
    public void AMixingErrorStillPointsAtTheOperator()
    {
        ParseResult pr = JsParser.Parse("x = a ?? (b) /* && */ || c && d;", cancellationToken: Ct);

        Assert.Equal("Unexpected token '||'", pr.Diagnostics[0].Headline);
        Assert.Equal(22, pr.Diagnostics[0].PrimarySpan.Start);
    }
}
