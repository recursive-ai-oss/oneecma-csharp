namespace RecursiveAI.OneEcma.Tests;

/// <summary>The reviver's <c>context.source</c> is the text of the source, and a long one is copied only when it is used.</summary>
public sealed class JsonSourceTextTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Run(string source) => new ScriptEngine().Evaluate(source, cancellationToken: Ct).AsString;

    // A string literal, a number and a short string, each long or short enough to take its own path to the text.
    private const string Text = "var long = 'x'.repeat(40), num = '1234567890.1234567890123456789', text = JSON.stringify([long, 0]).slice(0, -2) + num + ',\"ab\",true,false,null,7,1e2,-0,1023,1024]';";

    [Fact]
    public void EveryPrimitiveHasTheTextItWasWrittenAs() => Assert.Equal(
        "\"" + new string('x', 40) + "\"|1234567890.1234567890123456789|\"ab\"|true|false|null|7|1e2|-0|1023|1024",
        Run(Text + "var seen = []; JSON.parse(text, (k, v, c) => { if (k !== '') seen.push(c.source); return v; }); seen.join('|')"));

    [Fact]
    public void TheSourceIsAnOrdinaryStringProperty() => Assert.Equal(
        "string,true,true,true,source,42,true,true,1,x,42",
        Run(Text + """
            var c0; JSON.parse(text, (k, v, c) => { if (k === '0') c0 = c; return v; });
            var d = Object.getOwnPropertyDescriptor(c0, 'source');
            [typeof d.value, d.writable, d.enumerable, d.configurable, Object.keys(c0).join(), d.value.length,
             d.value === '"' + long + '"', new Map([['"' + long + '"', true]]).get(c0.source),
             ({ [c0.source]: 1 })['"' + long + '"'], c0.source[1], ('<' + c0.source + '>').length - 2].join()
            """));

    [Fact]
    public void TheTextIsTheOriginalWhenTheReviverChangesTheHolderAndReadsLater() => Assert.Equal(
        "true,false,false,true",
        Run("""
            var a = 'a'.repeat(30), b = 'b'.repeat(30), kept = [];
            var out = JSON.parse(JSON.stringify([a, b, b]), function (k, v, c) {
              if (k === '0') { this[1] = 'changed'; }
              if (k !== '') kept.push(c);
              return k === '' ? v : 'gone';
            });
            [kept[0].source === '"' + a + '"', 'source' in kept[1], out[0] === a, kept[2].source === '"' + b + '"'].join()
            """));

    [Theory]
    [InlineData("(k, v) => v")]
    [InlineData("(k, v, c) => v")]
    [InlineData("(k, v, c) => (c.source, v)")]
    public void ALongStringIsNotCopiedForAReviverThatDoesNotUseIt(string reviver)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = false });
        engine.Evaluate(
            "var text = JSON.stringify(Array.from({ length: 100 }, () => 'x'.repeat(100000))); text.charCodeAt(0);"
            + "function plain() { JSON.parse(text); } function revived() { JSON.parse(text, " + reviver + "); }",
            "t.js",
            Ct);

        // The strings themselves are 20 MB in both; a second copy of their text would be another 20 MB.
        Assert.InRange(Allocated(engine, "revived()") - Allocated(engine, "plain()"), 0, 1_000_000);
    }

    [Fact]
    public void ALongStringIsCopiedWhenItsCharactersAreUsed()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = false });
        engine.Evaluate(
            "var text = JSON.stringify(Array.from({ length: 100 }, () => 'x'.repeat(100000))); text.charCodeAt(0);"
            + "function unread() { JSON.parse(text, (k, v, c) => v); }"
            + "function used() { JSON.parse(text, (k, v, c) => { if (k !== '') c.source.indexOf('y'); return v; }); }",
            "t.js",
            Ct);

        Assert.InRange(Allocated(engine, "used()") - Allocated(engine, "unread()"), 19_000_000, 22_000_000);
    }

    [Theory]
    [InlineData("c.source.indexOf('y')")]
    [InlineData("c.source.charCodeAt(5)")]
    [InlineData("c.source === c.source.slice(0)")]
    [InlineData("c.source.length")]
    public void EveryCopyOfALongSourceCountsAgainstTheAllocationLimit(string use)
    {
        // The text is charged once, but each parse of it gives a new source, and the script can keep them all.
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = false, Limits = new EngineLimits { MaxAllocatedBytes = 64L << 20 } });
        var limit = Assert.Throws<JsLimitException>(() => engine.Evaluate(
            "var text = '[' + '1'.repeat(1000000) + ']', keep = []; text.charCodeAt(0);"
            + "for (var i = 0; i < 400; i++) JSON.parse(text, (k, v, c) => { if (k !== '') { " + use + "; keep.push(c); } return v; });",
            cancellationToken: Ct));
        Assert.Equal(LimitKind.Memory, limit.Kind);
    }

    private static long Allocated(ScriptEngine engine, string script)
    {
        engine.Evaluate(script, "t.js", Ct);
        long before = GC.GetAllocatedBytesForCurrentThread();
        engine.Evaluate(script, "t.js", Ct);
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }
}
