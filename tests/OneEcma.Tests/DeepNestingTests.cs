using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Syntax;
using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>Source that nests as deeply as minified code does loads and runs, whatever stack the calling thread has.</summary>
public sealed class DeepNestingTests
{
    private const int Links = 2000;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static T OnSmallStack<T>(Func<T> work, int bytes = 256 * 1024)
    {
        T result = default!;
        Exception? error = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    result = work();
                }
                catch (Exception e)
                {
                    error = e;
                }
            },
            bytes);
        thread.Start();
        thread.Join();
        Assert.Null(error);
        return result;
    }

    private static string Repeat(string s, int n) => string.Concat(Enumerable.Repeat(s, n));

    private static string DeepFunction => "function deep() { var c = -1; return " + Repeat("c === 0 ? 'a' : ", Links) + "'none' } ";

    private static string Deep(string shape) => shape switch
    {
        // A table of names written as one conditional per entry.
        "conditional" => "var c = -1; var r = " + Repeat("c === 0 ? 'a' : ", Links) + "'none'; r",
        "else-if" => "var c = -1, r; " + Repeat("if (c === 0) { r = 'a' } else ", Links) + "{ r = 'none' } r",
        "assignment" => "var a, b; " + Repeat("a = b = ", Links / 2) + "'none'; a",
        _ => "var c = -1; (function () { return " + Repeat("c === 0 ? 'a' : ", Links) + "'none'; })()",
    };

    [Theory]
    [InlineData("conditional", ExecutionMode.Fast)]
    [InlineData("conditional", ExecutionMode.Friendly)]
    [InlineData("else-if", ExecutionMode.Fast)]
    [InlineData("else-if", ExecutionMode.Friendly)]
    [InlineData("assignment", ExecutionMode.Fast)]
    [InlineData("assignment", ExecutionMode.Friendly)]
    [InlineData("in a function", ExecutionMode.Fast)]
    [InlineData("in a function", ExecutionMode.Friendly)]
    public void DeepSourceRunsFromASmallStack(string shape, ExecutionMode mode)
    {
        string result = OnSmallStack(() =>
        {
            var engine = new ScriptEngine(new ScriptEngineOptions { Mode = mode });
            return engine.ToDisplayString(engine.Evaluate(Deep(shape), "deep.js", Ct));
        });
        Assert.Equal("none", result);
    }

    [Fact]
    public void AFailingDeepRunIsExplainedByItsReplay()
    {
        JsException error = OnSmallStack(() =>
        {
            var engine = new ScriptEngine();
            string source = Deep("in a function") + ";\nvar o = {};\no.missing.name";
            return Assert.Throws<JsException>(() => engine.Evaluate(source, "deep.js", Ct));
        });
        Assert.Equal("Cannot read properties of undefined (reading 'name')", error.Report!.Headline);
        Assert.DoesNotContain("explanation unavailable", error.Report.ToString());
    }

    // A large source keeps no tree for its function bodies: this one is parsed again, and compiled, at its first call.
    [Theory]
    [InlineData(ExecutionMode.Fast)]
    [InlineData(ExecutionMode.Friendly)]
    public void ADeepBodyOfALargeSourceIsParsedAgainFromASmallStack(ExecutionMode mode)
    {
        string source = "/*" + new string('.', 600_000) + "*/\n" + DeepFunction + "deep()";
        string result = OnSmallStack(() =>
        {
            var engine = new ScriptEngine(new ScriptEngineOptions { Mode = mode });
            return engine.ToDisplayString(engine.Evaluate(source, "deep.js", Ct));
        });
        Assert.Equal("none", result);
    }

    // The first call, and so the compile, happens with as little host stack left as a recursion can leave it: each level of
    // `map` enters the engine again, and hot code calls on the host stack until it runs low.
    [Theory]
    [InlineData("[n - 1].map(down)[0]", new[] { 10, 40, 80, 110 })]
    [InlineData("down(n - 1)", new[] { 10, 100, 400, 1600, 3200, 9000 })]
    public void ADeepBodyFirstCalledAtTheBottomOfARecursionCompiles(string step, int[] recursion)
    {
        foreach (int levels in recursion)
        {
            string source = DeepFunction + "function down(n) { return n > 0 ? " + step + " : deep() } var r; try { r = down(" + levels + ") } catch (e) { r = e.message } r";
            string result = OnSmallStack(() =>
            {
                var engine = new ScriptEngine();
                return engine.ToDisplayString(engine.Evaluate(source, "deep.js", Ct));
            }, 512 * 1024);

            // A thread this small may end the recursion itself; what gets to the bottom compiles the body there.
            Assert.True(result == "none" || result.StartsWith("Maximum call stack", StringComparison.Ordinal), levels + ": " + result);
            if (levels <= 10)
            {
                Assert.Equal("none", result);
            }
        }
    }

    // The compiler's own recursion, without a counter: a chain of calls is as deep in the tree as it is long.
    [Fact]
    public void ALongCallChainCompilesFromASmallStack()
    {
        string result = OnSmallStack(() =>
        {
            var engine = new ScriptEngine();
            return engine.ToDisplayString(engine.Evaluate("function f() { return f } typeof f" + Repeat("()", 3000), "deep.js", Ct));
        });
        Assert.Equal("function", result);
    }

    [Fact]
    public void HostileNestingEndsInADiagnosticFromASmallStack()
    {
        ParseResult result = OnSmallStack(() => JsParser.Parse(new string('[', 100_000), cancellationToken: Ct));
        Assert.Contains(result.Diagnostics, d => d.Code == "depth-limit");
    }

    [Fact]
    public void ADeepBuiltTreeRunsFromASmallStack()
    {
        var span = new Span(0, 1);
        Expression chain = SyntaxFactory.NumberLiteral(1, span);
        for (int i = 0; i < Links; i++)
        {
            chain = SyntaxFactory.ConditionalExpression(SyntaxFactory.NumberLiteral(0, span), SyntaxFactory.NumberLiteral(2, span), chain, span);
        }

        Program tree = SyntaxFactory.Program([SyntaxFactory.ExpressionStatement(chain, null, span)], false, span);
        double result = OnSmallStack(() => new ScriptEngine().Evaluate(tree, new SourceText("1", "t.js"), Ct).AsNumber);
        Assert.Equal(1, result);
    }
}
