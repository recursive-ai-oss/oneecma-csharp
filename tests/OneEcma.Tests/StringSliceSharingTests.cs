namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A long part that <c>slice</c>, <c>substring</c>, <c>substr</c> or <c>trim</c> makes shares the characters of what it is cut from, when
/// it is at least half of it.
/// </summary>
public sealed class StringSliceSharingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Run(string source) => new ScriptEngine().Evaluate(source, cancellationToken: Ct).AsString;

    [Theory]
    [InlineData("s.slice(i + 1)")]
    [InlineData("s.substring(i + 1)")]
    [InlineData("s.substr(i + 1)")]
    public void LongPartsOfALongStringAreNotCopies(string part)
    {
        var engine = new ScriptEngine();
        engine.Evaluate(
            "var s = 'x'.repeat(1000000); s.charCodeAt(0); function f() { var n = 0; for (var i = 0; i < 1000; i++) n += " + part + ".length; return n; }",
            "t.js",
            Ct);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(999499500, engine.Evaluate("f()", "t.js", Ct).AsNumber);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 10L << 20);
    }

    [Fact]
    public void AScannerThatDropsWhatItHasReadCopiesLittle()
    {
        var engine = new ScriptEngine();
        engine.Evaluate(
            "var text = 'abc;'.repeat(50000); text.charCodeAt(0);"
            + "function scan() { var s = text, n = 0; while (s.length) { if (s.startsWith('abc') && s.charCodeAt(3) === 59 && s[0] === 'a') n++; s = s.slice(s.indexOf(';') + 1); } return n; }",
            "t.js",
            Ct);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(50000, engine.Evaluate("scan()", "t.js", Ct).AsNumber);

        // Copying what is left at every step would be 10,000 MB.
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 40L << 20);
    }

    // Each use is made on a shared part and on a copy of the same characters, before and after the shared one has been copied out.
    [Theory]
    [InlineData("return p.length")]
    [InlineData("return [p[0], p[1500], p[p.length - 1], p[p.length], p[-1]].join()")]
    [InlineData("var k = 'charAt'; return [p[k](7), p['length']].join()")]
    [InlineData("return [p.charAt(3), p.charAt(p.length), p.charAt(-1), p.charCodeAt(2), p.charCodeAt(p.length), p.codePointAt(1), p.codePointAt(p.length), p.at(-1), p.at(p.length)].join()")]
    [InlineData("return [p.indexOf('q'), p.indexOf('a'), p.indexOf('z', 2990), p.indexOf(''), p.includes('yz'), p.includes('!'), p.startsWith('<'), p.startsWith(p.charAt(5), 5), p.endsWith('>'), p.endsWith(p.charAt(9), 10)].join()")]
    [InlineData("return [p.slice(), p.slice(1), p.slice(-2000), p.slice(10, 20), p.substring(2000, 100), p.substr(-5), p.substr(100, 2500), p.slice(5, 5)].join('|')")]
    [InlineData("return [p.trim(), p.trimStart(), p.trimEnd(), p.slice(1).slice(1).slice(1, -1)].join('|')")]
    [InlineData("return [p === c, p == c, p < c, p + '!', '!' + p, p.concat(p), p.toUpperCase(), p.split('a').length, /b.d/.exec(p).index, p.replace('a', 'A')].join('|')")]
    [InlineData("var o = {}; o[p] = 1; return [o[c], new Set([p]).has(c), JSON.stringify(p), [...p].length, typeof p, p == String(p)].join()")]
    public void ASharedPartReadsLikeACopyOfIt(string use)
    {
        string source = "var s = '!!' + ' <' + 'abcdefghijklmnopqrstuvwxy\\uD83D\\uDE00z'.repeat(110) + '> ' + '!!', "
            + "c = s.split('').slice(2, -2).join(''), p = s.slice(2, -2); function use(p) { " + use + "; }"
            + "var a = String(use(p)), b = String(use(p)), e = String(use(c)); a === e && b === e ? 'same' : a + '\\n' + b + '\\n' + e";
        Assert.Equal("same", Run(source));
    }

    [Theory]
    [InlineData("s.slice(1)", true)]
    [InlineData("s.slice(4000)", true)]
    [InlineData("s.slice(2000).slice(1000)", true)]
    [InlineData("(' ' + s).trim()", true)]
    [InlineData("s.slice(4001)", false)]
    [InlineData("s.slice(2000).slice(2001)", false)]
    [InlineData("s.substr(0, 1500)", false)]
    public void APartKeepsAtMostTwiceItsSizeAlive(string part, bool shared)
    {
        JsValue v = new ScriptEngine().Evaluate("var s = 'x'.repeat(8000); " + part, cancellationToken: Ct);
        Assert.Equal(shared, v.Ref is SliceRope { BaseLength: > 0 });
    }

    [Theory]
    [InlineData("'x'.repeat(4000).slice(1)")]
    [InlineData("'x'.repeat(2000) + 'x'.repeat(1999)")]
    public void AStringHeldInPartsHashesAsItEquals(string source)
    {
        JsValue held = new ScriptEngine().Evaluate(source, cancellationToken: Ct), flat = JsValue.FromString(new string('x', 3999));
        Assert.Equal(flat, held);
        Assert.Equal(flat.GetHashCode(), held.GetHashCode());
    }

    [Fact]
    public void AShortStringIsAlwaysCopied() =>
        Assert.IsType<string>(new ScriptEngine().Evaluate("'x'.repeat(1024).slice(1)", cancellationToken: Ct).Ref);

    [Fact]
    public void EverySharedPartCountsAgainstTheAllocationLimit()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { MaxAllocatedBytes = 4L << 20 } });
        var limit = Assert.Throws<JsLimitException>(() => engine.Evaluate("var s = 'x'.repeat(100000), keep = []; for (;;) keep.push(s.slice(1));", cancellationToken: Ct));
        Assert.Equal(LimitKind.Memory, limit.Kind);
    }

    // A host that reads a value copies it out, and the replay does not run the host: neither may change what the script is billed.
    [Fact]
    public void AHostThatReadsASharedPartDoesNotChangeWhereALimitFalls()
    {
        static void Configure(ScriptEngine e) => e.DefineGlobalFunction("read", 1, (_, a) => JsValue.FromNumber(a[0].AsString.Length));
        static EngineLimits Limits() => new() { MaxAllocatedBytes = 4L << 20 };

        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = Limits(), Configure = Configure });
        JsLimitException recorded = Assert.Throws<JsLimitException>(() => engine.Evaluate(
            "var s = 'x'.repeat(100000), keep = []; for (;;) { var p = s.slice(1); read(p); keep.push(p, p.slice(1), p.slice(0), p.slice(60000), p.trim()); }",
            "t.js",
            Ct));
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);

        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Limits = Limits(), Configure = Configure }, Ct);
        Assert.Null(r.Divergence);
        Assert.Equal(recorded.Message, r.Limit?.Message);
    }
}
