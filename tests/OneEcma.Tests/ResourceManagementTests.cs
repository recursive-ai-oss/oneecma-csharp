using RecursiveAI.OneEcma.Diagnostics;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>Explicit resource management, iterator chunking, joint iteration and Atomics.pause beyond what the conformance suite covers.</summary>
public sealed class ResourceManagementTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Run(string source)
    {
        var engine = new ScriptEngine();
        engine.Evaluate(source, "t.js", Ct);
        return engine.ToDisplayString(engine.Evaluate("String(out)", "read.js", Ct));
    }

    [Fact]
    public void ResourcesAreDisposedInReverseOrderOnEveryExit()
    {
        const string src = """
            var out = [];
            const r = n => ({ [Symbol.dispose]() { out.push(n); } });
            function ret() { using a = r("a"); using b = r("b"); return 1; }
            function thr() { try { using a = r("c"); throw 1; } catch { out.push("caught"); } }
            function* gen() { using g = r("g"); yield 1; yield 2; }
            for (let i = 0; i < 2; i++) { using l = r("l" + i); if (i === 0) continue; break; }
            ret(); thr();
            const it = gen(); it.next(); it.return();
            """;
        Assert.Equal("l0,l1,b,a,c,caught,g", Run(src));
    }

    [Fact]
    public void AsyncDisposalAwaitsEachResourceInOrder()
    {
        const string src = """
            var out = [];
            const r = (n, ms) => ({ async [Symbol.asyncDispose]() { out.push("start " + n); await null; await null; out.push("end " + n); } });
            (async () => { await using a = r("a"); await using b = r("b"); out.push("body"); })().then(() => out.push("done"));
            """;
        Assert.Equal("body,start b,end b,start a,end a,done", Run(src));
    }

    [Fact]
    public void ADisposalErrorAfterABodyErrorBecomesASuppressedError()
    {
        const string src = """
            var out;
            try { using x = { [Symbol.dispose]() { throw new Error("close"); } }; throw new Error("body"); }
            catch (e) { out = [e.name, e.error.message, e.suppressed.message, e instanceof SuppressedError].join(); }
            """;
        Assert.Equal("SuppressedError,close,body,true", Run(src));
    }

    [Fact]
    public void ADisposeLoopRunsUnderFuel()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { Fuel = 200_000 } });
        const string src = """
            function f() {
              using a = { [Symbol.dispose]() { for (;;) {} } };
            }
            f();
            """;
        var e = Assert.Throws<JsLimitException>(() => engine.Evaluate(src, "t.js", Ct));
        Assert.Equal(LimitKind.Fuel, e.Kind);
    }

    [Fact]
    public void ARunWithUsingReplaysToTheSameValue()
    {
        var engine = new ScriptEngine();
        string original = engine.ToDisplayString(engine.Evaluate(
            "const o = []; { using a = { [Symbol.dispose]() { o.push(Date.now() > 0); } }; o.push(Math.random() < 1); } o.join()", "t.js", Ct));
        ReplayResult r = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Trace = true }, Ct);
        Assert.Null(r.Divergence);
        Assert.Equal(original, r.Engine.ToDisplayString(r.Value));
    }

    [Fact]
    public void ADisposalChainIsListedInTheReport()
    {
        var engine = new ScriptEngine();
        const string src = """
            const bad = n => ({ [Symbol.dispose]() { throw new Error(n); } });
            { using a = bad("first"); using b = bad("second"); }
            """;
        string text = Assert.Throws<JsException>(() => engine.Evaluate(src, "chain.js", Ct)).Report!.ToString();
        Assert.Contains("disposal failed 2 times", text);
        Assert.Contains("1. Error: second (disposing `b`)", text);
        Assert.Contains("2. Error: first (disposing `a`)", text);
    }

    [Theory]
    [InlineData("[...[1,2,3,4,5].values().chunks(2)].join('|')", "1,2|3,4|5")]
    [InlineData("[...[1,2,3,4].values().windows(3)].join('|')", "1,2,3|2,3,4")]
    [InlineData("[1,2,3].values().includes(2) + ',' + [1,2,3].values().includes(5) + ',' + [1,2,3].values().includes(3, 2)", "true,false,true")]
    [InlineData("[1,2,3].values().join('-')", "1-2-3")]
    [InlineData("[...Iterator.zip([[1,2,3], ['a','b']])].join('|')", "1,a|2,b")]
    [InlineData("[...Iterator.zip([[1,2,3], ['a','b']], { mode: 'longest', padding: ['x', 'y'] })].join('|')", "1,a|2,b|3,y")]
    [InlineData("JSON.stringify([...Iterator.zipKeyed({ a: [1, 2], b: [3, 4] })])", "[{\"a\":1,\"b\":3},{\"a\":2,\"b\":4}]")]
    [InlineData("Atomics.pause() + ',' + Atomics.pause(5)", "undefined,undefined")]
    public void IteratorAdditionsGiveTheirValues(string expr, string expected)
    {
        Assert.Equal(expected, Run("var out = " + expr + ";"));
    }

    [Theory]
    [InlineData("[1].values().chunks(0)", "RangeError")]
    [InlineData("[1].values().windows(-1)", "RangeError")]
    [InlineData("Iterator.zip([[1],[2]], { mode: 'strict' }).toArray().length + Iterator.zip([[1],[2,3]], { mode: 'strict' }).toArray().length", "TypeError")]
    public void BadArgumentsThrowTheRightError(string expr, string error)
    {
        Assert.Equal(error, Run("var out; try { " + expr + "; } catch (e) { out = e.name; }"));
    }
}
