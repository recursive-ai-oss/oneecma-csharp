using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Syntax;
using RecursiveAI.OneEcma.Text;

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

    [Theory]
    [InlineData("const f = new Function('a', body); [f.toString(), f.name, (() => { try { f({}) } catch (e) { return e.stack.split('\\n').slice(0, 3).join('|') } })(), f({ items: [1, 2] })].join()")]
    [InlineData("try { new Function('function never() { let x; let x; }') } catch (e) { e.message }")]
    [InlineData("try { new Function('a', '\"use strict\"; ' + body + '; let a') } catch (e) { e.message }")]
    [InlineData("try { new Function('}) , (function(){') } catch (e) { e.message }")]
    [InlineData("try { new Function('a){}, function(b', body) } catch (e) { e.message }")]
    [InlineData("try { new Function('/*', '*/){ return 1') } catch (e) { e.message }")]
    public void TextGivenToFunctionReadsTheSameOnceBodiesAreLeftOut(string script)
    {
        // An engine that has parsed this much leaves bodies out of everything it parses afterwards.
        string source = "const body = `function total(order) { /* " + new string('.', 100) + " */\n  return order.items.length;\n}\nreturn total(a);`;\n" + script;
        var fresh = new ScriptEngine();
        var grown = new ScriptEngine();
        grown.Evaluate(Large, "large.js", Ct);

        Assert.Equal(
            fresh.ToDisplayString(fresh.Evaluate(source, "text.js", Ct)),
            grown.ToDisplayString(grown.Evaluate(source, "text.js", Ct)));
    }

    [Fact]
    public void AMixingErrorStillPointsAtTheOperator()
    {
        ParseResult pr = JsParser.Parse("x = a ?? (b) /* && */ || c && d;", cancellationToken: Ct);

        Assert.Equal("Unexpected token '||'", pr.Diagnostics[0].Headline);
        Assert.Equal(22, pr.Diagnostics[0].PrimarySpan.Start);
    }

    // The parser reads a body it is going to leave out into objects it then uses again, so what is kept must not be among them.
    [Fact]
    public void WhatIsKeptIsNotChangedByTheBodiesLeftOutAfterIt()
    {
        var source = new System.Text.StringBuilder("let seen = [];\n");
        for (int i = 0; i < 40; i++)
        {
            source.Append($$"""
                var v{{i}} = [...[{{i}}], (function () { {{Padding}} let a = { k{{i}}: [{{i}}, 'x\n'] }; return a; }), ...[]];
                function f{{i}}(p, q = () => { {{Padding}} return p + {{i}}; }) { {{Padding}}
                  for (let j = 0; j < 1; j++) { const inner = (z) => { {{Padding}} with_{{i}}: return `t${z}`; }; seen.push(inner(j)); }
                  { function g{{i}}() { {{Padding}} return q(); } }
                  return g{{i}}();
                }

                """);
        }

        string text = source.ToString();
        var options = new ParseOptions { LazyBodies = true, LazySourceMinLength = 0 };
        ParseResult deferred = JsParser.Parse(text, options, Ct);
        ParseResult whole = JsParser.Parse(text, cancellationToken: Ct);
        Assert.False(deferred.HasErrors);
        AssertSameTree(new SourceText(text, "x"), whole.Program, deferred.Program);
    }

    // A literal with a comma after its spread is remembered, as it cannot become a pattern. The memory must not pass to whatever
    // the parser makes of the same object in a later body.
    [Theory]
    [InlineData("x = {...a,}", "({b, ...c} = d)")]
    [InlineData("x = [...a,]", "[b, ...c] = d")]
    [InlineData("x = {...a,}", "x = ({b, ...c}) => 1")]
    [InlineData("x = [...a,]", "for ([b, ...c] of d);")]
    public void ALiteralOfABodyLeftOutIsForgotten(string first, string second)
    {
        string text = $"function f() {{ {Padding} {first} }} function g() {{ {Padding} {second} }}";
        var options = new ParseOptions { LazyBodies = true, LazySourceMinLength = 0 };

        // The parser itself: <see cref="JsParser"/> would hide a false report by parsing everything again.
        ParseResult result = new Parser(new SourceText(text, "x"), options, Ct).Run();

        Assert.Empty(result.Diagnostics);
        Assert.All(result.Program.Body, s => Assert.NotNull(((FunctionDeclaration)s).Function.Lazy));
    }

    // A module loader is handed the code it runs; what such a function holds itself is read once.
    [Theory]
    [InlineData(70_000, false)]
    [InlineData(1_000, true)]
    public void ALargeFunctionPassedToACallKeepsItsBody(int ownCode, bool leftOut)
    {
        string source = "load(1, function () { var a = 0;" + string.Concat(Enumerable.Repeat("a++;", ownCode / 4)) + "});";
        ParseResult result = JsParser.Parse(source, new ParseOptions { LazyBodies = true, LazySourceMinLength = 0 }, Ct);
        var call = (CallExpression)((ExpressionStatement)result.Program.Body[0]).Expression;

        Assert.Equal(leftOut, ((FunctionNode)call.Arguments[1]).Lazy is not null);
    }

    private static void AssertSameTree(SourceText source, Node whole, Node deferred)
    {
        var pending = new Stack<(Node Whole, Node Deferred)>([(whole, deferred)]);
        List<Node?> a = [], b = [];
        while (pending.TryPop(out (Node Whole, Node Deferred) pair))
        {
            (Node x, Node y) = pair;
            if (y is FunctionNode { Lazy: not null } left)
            {
                y = Parser.Reparse(source, left)!;
            }

            Assert.Equal((x.Kind, x.Start, x.End), (y.Kind, y.Start, y.End));
            Assert.True(NodeShape.SameScalars(x, y), $"{x.Kind} at {x.Start}");
            a.Clear();
            b.Clear();
            NodeShape.Children(x, a);
            NodeShape.Children(y, b);
            Assert.Equal(a.Count, b.Count);
            foreach ((Node? first, Node? second) in a.Zip(b))
            {
                Assert.Equal(first is null, second is null);
                if (first is not null)
                {
                    pending.Push((first, second!));
                }
            }
        }
    }
}
