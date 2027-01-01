namespace RecursiveAI.OneEcma.Tests;

/// <summary>Characters that a script can keep alive count against the allocation limit, however the string that holds them was made.</summary>
public sealed class CopiedStringBillingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static EngineLimits Limits() => new() { MaxAllocatedBytes = 16L << 20 };

    // Every loop keeps 200 strings of about 100,000 characters: 40 MB, past the limit, unless the copies went uncounted.
    [Theory]
    [InlineData("m.set(s.slice(i), 1)")]
    [InlineData("set.add(s.substring(i))")]
    [InlineData("o[s.slice(i)] = 1")]
    [InlineData("var p = s.slice(i); p === s.slice(i); keep.push(p)")]
    [InlineData("var p = s.slice(i); /y/.test(p); keep.push(p)")]
    [InlineData("keep.push(s.substr(i % 7, 40000), s.substr(i % 7, 40000), s.substr(i % 7, 40000))")]
    [InlineData("keep.push(s.concat(i))")]
    [InlineData("keep.push(''.concat(s, i, i))")]
    [InlineData("keep.push(s.toUpperCase())")]
    [InlineData("keep.push((i + s).toLowerCase())")]
    [InlineData("keep.push(encodeURI(s))")]
    [InlineData("keep.push(unescape(s))")]
    [InlineData("keep.push(String.raw({ raw: [s, ''] }, i))")]
    [InlineData("keep.push(s.bold())")]
    [InlineData("keep.push(/x+(?=x)/.exec(s)[0])")]
    [InlineData("keep.push(/y|(x+)x/.exec(s)[1])")]
    [InlineData("keep.push(s.replace(/x+/, (m) => { keep.push(m); return ''; }))")]
    [InlineData("keep.push(f.toString())")]
    [InlineData("keep.push(Object.prototype.toString.call({ [Symbol.toStringTag]: s }))")]
    [InlineData("keep.push(Symbol(s).toString())")]
    [InlineData("var g = { get [s]() { return 1; } }; keep.push(Object.getOwnPropertyDescriptor(g, s).get.name)")]
    [InlineData("keep.push(new Uint8Array(2).join(s))")]
    [InlineData("keep.push(new Intl.Segmenter('en', { granularity: 'word' }).segment(i + ' ' + s).containing(10).segment)")]
    public void CopiesThatAreKeptReachTheLimit(string step)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = Limits() });
        var limit = Assert.Throws<JsLimitException>(() => engine.Evaluate(
            "var s = 'x'.repeat(100000), keep = [], m = new Map(), set = new Set(), o = {}; s.charCodeAt(0); var f = eval('(function () { \"' + s + '\"; })');"
            + "for (var i = 0; i < 200; i++) { " + step + "; } 'done'",
            cancellationToken: Ct));
        Assert.Equal(LimitKind.Memory, limit.Kind);
        Assert.StartsWith("Execution exceeded the allocation limit", limit.Message, StringComparison.Ordinal);
    }

    // Hashing makes a string held in parts flat: the limit leaves the table as a whole, and is reported like any other.
    [Theory]
    [InlineData(0)]
    [InlineData(20)]
    public void ALimitFoundWhileAKeyIsHashedLeavesTheTableWhole(int before)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = Limits() });
        engine.Evaluate("var s = 'x'.repeat(3000000), m = new Map(); s.charCodeAt(0); for (var i = 0; i < " + before + "; i++) m.set('k' + i, i);", "t.js", Ct);
        var limit = Assert.Throws<JsLimitException>(() => engine.RunWithBudget(
            () => engine.Evaluate("for (var i = 1; i < 100; i++) m.set(s.slice(i), i);", "t.js", Ct), freshAllocation: true));
        Assert.Equal(LimitKind.Memory, limit.Kind);
        Assert.NotNull(limit.Report);

        // The entries that were added are all there, and no half-added one is.
        JsValue whole = engine.RunWithBudget(
            () => engine.Evaluate("var n = 0; m.forEach((v, k) => { if (m.get(k) === v) n++; }); n === m.size", "t.js", Ct), freshAllocation: true);
        Assert.Equal(JsValue.True, whole);
    }

    [Fact]
    public void AScannerThatOnlyReadsWhereThePartsLieIsNotBilledForThem()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { MaxAllocatedBytes = 8L << 20 } });
        JsValue n = engine.Evaluate(
            "var s = 'abc;'.repeat(50000), n = 0; while (s.length) { if (s.startsWith('abc') && s[0] === 'a') n++; s = s.slice(s.indexOf(';') + 1); } n",
            cancellationToken: Ct);
        Assert.Equal(50000, n.AsNumber);
    }

    // What a host reads it is not billed for, and what it hands back, a replay reads as a plain string: the bills must still agree.
    [Theory]
    [InlineData("var p = s.slice(i); read(p); m.set(p, 1);")]
    [InlineData("var p = s + i; read(p); m.set(p, 1);")]
    [InlineData("var p = echo(s.slice(i)); m.set(p, 1);")]
    [InlineData("var p = echo(s + i); m.set(p, 1);")]
    [InlineData("call((p) => { m.set(p, 1); }, s.slice(i));")]
    [InlineData("call((p) => { m.set(p, 1); }, s + i);")]
    [InlineData("var p = s.slice(i); call((q) => { m.set(q, 1); }, p); keep.push(p);")]
    public void AHostThatHandlesAStringHeldInPartsDoesNotMoveTheLimit(string step)
    {
        static void Configure(ScriptEngine e)
        {
            e.DefineGlobalFunction("read", 1, (_, a) => JsValue.FromNumber(a[0].AsString.Length + a[0].AsString.GetHashCode(StringComparison.Ordinal) % 1));
            e.DefineGlobalFunction("echo", 1, (_, a) => a[0]);
            e.DefineGlobalFunction("call", 2, (_, a) => e.MainRealm.Call(a[0], JsValue.Undefined, a[1]));
        }

        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = Limits(), Configure = Configure });
        JsLimitException recorded = Assert.Throws<JsLimitException>(() => engine.Evaluate(
            "var s = 'x'.repeat(100000), keep = [], m = new Map(); s.charCodeAt(0); for (var i = 0; ; i++) { " + step + " }",
            "t.js",
            Ct));
        Assert.Equal(LimitKind.Memory, recorded.Kind);
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);

        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Limits = Limits(), Configure = Configure }, Ct);
        Assert.Null(r.Divergence);
        Assert.Equal(recorded.Message, r.Limit?.Message);
        Assert.Equal(recorded.Report?.ToString(), r.Limit?.Report?.ToString());
    }

    // The text of `stack` is rendered again when first read, with whatever name and message the error has by then.
    [Theory]
    [InlineData("var e = new Error('a'); e.name = s; keep.push(e.stack)")]
    [InlineData("var e = new Error('a'); e.message = s; keep.push(e.stack)")]
    [InlineData("var e = new RangeError(); e.name = s; keep.push(e.stack)")]
    [InlineData("class E extends Error {} E.prototype.name = s; keep.push(new E('a').stack)")]
    [InlineData("var e = new Error('a'); e.name = s; keep.push(Object.getOwnPropertyDescriptor(e, 'stack').value)")]
    public void AStackRenderedAfterANameIsSetCountsAgainstTheLimit(string step)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = Limits() });
        var limit = Assert.Throws<JsLimitException>(() => engine.Evaluate(
            "var s = 'x'.repeat(100000), keep = []; s.charCodeAt(0); for (var i = 0; i < 200; i++) { " + step + "; } 'done'", cancellationToken: Ct));
        Assert.Equal(LimitKind.Memory, limit.Kind);
    }

    [Theory]
    [InlineData("keepHost(r)")]
    [InlineData("var p = s + i; keepHost(p)")]
    [InlineData("var p = s.slice(i); keepHost(p)")]
    public void WhatAHostKeepsOfAStringInPartsIsBounded(string step)
    {
        var kept = new HashSet<string>(ReferenceEqualityComparer.Instance);
        var engine = new ScriptEngine(new ScriptEngineOptions
        {
            Limits = Limits(),
            Configure = e => e.DefineGlobalFunction("keepHost", 1, (_, a) =>
            {
                kept.Add(a[0].AsString);
                return JsValue.Undefined;
            }),
        });
        string script = "var s = 'x'.repeat(100000), r = s + 'q'; s.charCodeAt(0); for (var i = 0; i < 2000; i++) { " + step + "; } 'done'";
        if (step == "keepHost(r)")
        {
            // One rope read again and again: one copy, paid once.
            Assert.Equal("done", engine.Evaluate(script, cancellationToken: Ct).AsString);
            Assert.Single(kept);
        }
        else
        {
            Assert.Equal(LimitKind.Memory, Assert.Throws<JsLimitException>(() => engine.Evaluate(script, cancellationToken: Ct)).Kind);
            Assert.InRange(kept.Sum(k => 2L * k.Length), 0, 17L << 20);
        }
    }

    // A host that reads and passes strings on, over and over, at every kind of boundary: the replay ends where the recording did.
    [Theory]
    [InlineData("var p = s + i; call((q) => q.length, p); m.set(p, 1);")]
    [InlineData("var p = s + i; call((q) => { m.set(q, 1); }, p); m.set(p + 'y', 1);")]
    [InlineData("var p = s + i; read(p); read(p); call((q) => q.length, p); m.set(p, 1);")]
    [InlineData("var p = s + i; var q = echo(p); m.set(p, 1); m.set(q + 'z', 1);")]
    [InlineData("var p = s.slice(i); m.set(p, read(p)); read(s.slice(i + 1));")]
    [InlineData("var p = s + i; read(p); again(p); again(s + i + 'b'); m.set(p, 1);")]
    [InlineData("var p = s + i; again(p); read(p); again(p); m.set(p, 1);")]
    public void ReplayEndsWhereTheRecordingDidWhenAHostHandlesStringsInParts(string step)
    {
        static void Configure(ScriptEngine e)
        {
            e.DefineGlobalFunction("read", 1, (_, a) => JsValue.FromNumber(a[0].AsString.Length));
            e.DefineGlobalFunction("echo", 1, (_, a) => a[0]);
            e.DefineGlobalFunction("call", 2, (_, a) => e.MainRealm.Call(a[0], JsValue.Undefined, a[1]));

            // What it returns is not data, so a replay runs it again.
            e.DefineGlobalFunction("again", 1, (_, a) =>
            {
                int length = a[0].AsString.Length;
                return JsValue.FromObject(e.MainRealm.NewFunction("f", 0, (_, _) => JsValue.FromNumber(length)));
            });
        }

        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = Limits(), Configure = Configure });
        JsLimitException recorded = Assert.Throws<JsLimitException>(() => engine.Evaluate(
            "var s = 'x'.repeat(100000), m = new Map(); s.charCodeAt(0); for (var i = 0; ; i++) { " + step + " }", "t.js", Ct));
        Assert.Equal(LimitKind.Memory, recorded.Kind);
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);

        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Limits = Limits(), Configure = Configure }, Ct);
        Assert.Null(r.Divergence);
        Assert.Equal(recorded.Message, r.Limit?.Message);
        Assert.Equal(recorded.Report?.ToString(), r.Limit?.Report?.ToString());
    }
}
