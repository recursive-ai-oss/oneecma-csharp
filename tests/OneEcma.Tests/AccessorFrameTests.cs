namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Getters and Proxy "get" traps that the interpreter runs as frames of its own loop: deep and endless chains on a small thread end
/// as recursion does, the checks of a trap's result still happen, and what a trap holds is given back however its frame is left.
/// </summary>
public sealed class AccessorFrameTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    // A chain that ends: deeper than a call from .NET per level fits on a thread of 1 MB, when the interpreter runs it.
    [InlineData("var head = null; for (var i = 0; i < 5000; i++) head = { next: head, get depth() { return this.next ? 1 + this.next.depth : 1 } }; '' + head.depth", "5000", false)]
    [InlineData("var head = null; for (var i = 0; i < 5000; i++) head = { next: head, get depth() { if (!this.next) throw new Error('bottom'); return this.next.depth } }; try { head.depth } catch (e) { e.message }", "bottom", false)]
    // Endless ones: getters, traps, setters, and all three in turn.
    [InlineData("var o = { get x() { return o.x } }; try { o.x } catch (e) { e.message }", "Maximum call stack size exceeded", true)]
    [InlineData("var p = new Proxy({}, { get() { return p.x } }); try { p.x } catch (e) { e.message }", "Maximum call stack size exceeded", true)]
    [InlineData("var o = { set x(v) { o.x = v } }; try { o.x = 1 } catch (e) { e.message }", "Maximum call stack size exceeded", true)]
    [InlineData("var o = { get x() { return p.y }, set z(v) { o.x } }; var p = new Proxy({}, { get() { o.z = 1 } }); try { o.x } catch (e) { e.message }", "Maximum call stack size exceeded", true)]
    // A trap's level of nesting is given back when it throws, when it cannot be entered and when its result is refused.
    [InlineData("var p = new Proxy({}, { get() { throw 1 } }); var n = 0; for (var i = 0; i < 2000; i++) { try { p.a } catch (e) { n += e } } '' + n", "2000", true)]
    [InlineData("var p = new Proxy(Object.freeze({ a: 1 }), { get() { return 2 } }); var m; for (var i = 0; i < 2000; i++) { try { p.a } catch (e) { m = e.constructor.name } } m", "TypeError", true)]
    [InlineData("var p = new Proxy({}, { get() { return p.x } }); var m; for (var i = 0; i < 3; i++) { try { p.x } catch (e) { m = e.message } } var q = new Proxy({ a: 'ok' }, { get(t, k) { return t[k] } }); q.a", "ok", true)]
    // A trap that a tail call leaves still has its result checked; one that ends in an async or generator function is called.
    [InlineData("'use strict'; function two() { return 2 } var p = new Proxy(Object.freeze({ a: 1 }), { get() { return two() } }); var m; for (var i = 0; i < 2000; i++) { try { p.a } catch (e) { m = e.constructor.name } } m", "TypeError", true)]
    [InlineData("'use strict'; async function later() {} function* many() {} var p = new Proxy({}, { get(t, k) { return k === 'a' ? later() : many() } }); var s; for (var i = 0; i < 2000; i++) s = typeof p.a.then + ' ' + typeof p.g.next; s", "function function", true)]
    public void ChainsOnASmallThread(string source, string expected, bool alsoCompiled)
    {
        foreach (int threshold in (int[])[0, 1, 17])
        {
            if (threshold > 0 && !alsoCompiled)
            {
                continue;
            }

            foreach (bool tailCalls in (bool[])[false, true])
            {
                ScriptEngine? engine = null;
                string outcome = OnThread(() =>
                {
                    engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = threshold > 0, CompileThreshold = threshold, ProperTailCalls = tailCalls });
                    return engine.Evaluate(source, cancellationToken: Ct).ToString()!;
                });
                Assert.Equal(expected, outcome);
                Assert.Equal("same", OnThread(() => ScriptEngine.Replay(engine!.RecordLog, new ReplayOptions { Trace = false }, Ct).Divergence ?? "same"));
            }
        }
    }

    // Under a host's bound on the native depth, what the script's own reads and writes run ends in the RangeError at that bound or before.
    [Theory]
    [InlineData("var o = { get x() { n++; return o.x } }; function go() { return o.x }")]
    [InlineData("var o = { set x(v) { n++; o.x = v } }; function go() { o.x = 1 }")]
    [InlineData("var o = new Proxy({}, { get() { n++; return o.x } }); function go() { return o.x }")]
    [InlineData("var o = { get x() { n++; return p.y } }; var p = new Proxy({}, { get() { o.z = 1 } }); Object.defineProperty(o, 'z', { set: function () { o.x } }); function go() { return o.x }")]
    [InlineData("var o = { valueOf() { n++; return o + 1 } }; function go() { return o + 1 }")]
    [InlineData("var o = new Proxy({}, { get(t, k, r) { n++; return Reflect.get(o, k, r) } }); function go() { return o.x }")]
    [InlineData("var t = { get x() { n++; return Reflect.get(p, 'x') } }; var p = new Proxy(t, { get(t, k, r) { return Reflect.get(t, k, r) } }); function go() { return p.x }")]
    [InlineData("var o = new Proxy({}, { set(t, k, v) { n++; return Reflect.set(o, k, v) } }); function go() { o.x = 1 }")]
    public void DeepChainsUnderANativeDepthAreCatchable(string declare)
    {
        // Twice over, and then a short chain: every level was given back.
        string source = "var n = 0; " + declare + " var m = []; for (var i = 0; i < 2; i++) { n = 0; try { go() } catch (e) { m.push(e.name, e.message, n <= 600) } } "
            + "var h = null; for (var i = 0; i < 40; i++) h = { next: h, get d() { return this.next ? 1 + this.next.d : 1 } }; m.push(h.d); '' + m";
        const string expected = "RangeError,Maximum call stack size exceeded,true,RangeError,Maximum call stack size exceeded,true,40";
        foreach (int kb in (int[])[256, 1024])
        {
            foreach (int threshold in (int[])[0, 1, 17])
            {
                foreach (int bound in (int[])[500, int.MaxValue])
                {
                    var limits = new EngineLimits { MaxNativeDepth = bound };
                    ScriptEngine? engine = null;
                    string outcome = OnThread(
                        () =>
                        {
                            engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = threshold > 0, CompileThreshold = threshold, Limits = limits });
                            return engine.Evaluate(source, cancellationToken: Ct).ToString()!;
                        },
                        kb);
                    // Without the bound a getter chain runs on to the call depth, which the count in the script does not look for.
                    Assert.Equal(bound == int.MaxValue ? expected.Replace("true", "x") : expected, bound == int.MaxValue ? outcome.Replace("true", "x").Replace("false", "x") : outcome);
                    Assert.Equal("same", OnThread(() => ScriptEngine.Replay(engine!.RecordLog, new ReplayOptions { Limits = limits }, Ct).Divergence ?? "same", kb));
                }
            }
        }
    }

    // The bound counts getters and traps the same in every mode, with the built-ins among them, and the trace at it is the same.
    [Theory]
    [InlineData("var o = { get x() { n++; return o.x } };")]
    [InlineData("var o = new Proxy({}, { get() { n++; return o.x } });")]
    [InlineData("var p = { get y() { n++; return o.x } }; var o = { get x() { n++; return p.y } };")]
    public void TheNativeDepthEndsAChainAtTheSameReadInEveryMode(string declare)
    {
        string source = "var n = 0; " + declare + "\ntry { o.x } catch (e) { n + e.stack }";
        var results = new List<string>();
        foreach (int threshold in (int[])[0, 1, 5])
        {
            var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = threshold > 0, CompileThreshold = threshold, Limits = new EngineLimits { MaxNativeDepth = 30 } });
            results.Add(engine.Evaluate(source, cancellationToken: Ct).ToString()!);
            Assert.Null(ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Limits = new EngineLimits { MaxNativeDepth = 30 } }, Ct).Divergence);
        }

        Assert.All(results, r => Assert.Equal(results[0], r));
        // The script that reads holds one level itself.
        Assert.StartsWith("29RangeError: Maximum call stack size exceeded\n", results[0], StringComparison.Ordinal);
    }

    // Getters and built-ins share the count: which of the two makes the call past the bound decides how it ends.
    [Fact]
    public void ABuiltInPastTheNativeDepthStillEndsTheRun()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { MaxNativeDepth = 20 } });
        var e = Assert.Throws<JsLimitException>(() => engine.Evaluate("function f() { return [1].map(g) } function g() { return o.x } var o = { get x() { return o.y }, get y() { return f() } }; var n = 0; var p = { get a() { n++; return n < 19 ? p.a : [1].map(f) } }; try { p.a } catch (x) {}", cancellationToken: Ct));
        Assert.Equal(LimitKind.NativeDepth, e.Kind);
        Assert.Equal("1", engine.Evaluate("var q = { get a() { return 1 } }; '' + q.a", cancellationToken: Ct).ToString());
    }

    [Fact]
    public void ALimitInsideATrapLeavesNoNestingBehind()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = false, ExplainErrors = false, Limits = new EngineLimits { Fuel = 100_000_000 } });
        engine.Evaluate("var spin = true; var p = new Proxy({}, { get() { while (spin) { } return 1 } }); var q = new Proxy({}, { get() { return 'ok' } })", cancellationToken: Ct);

        // More times than the levels there are to hold.
        for (int i = 0; i < 700; i++)
        {
            using var source = new CancellationTokenSource();
            source.Cancel();
            Assert.ThrowsAny<OperationCanceledException>(() => engine.Evaluate("p.a", cancellationToken: source.Token));
        }

        var host = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = false, ExplainErrors = false, Limits = new EngineLimits { MaxCallDepth = 50 } });
        Assert.Equal("ok", host.Evaluate("var p = new Proxy({}, { get() { return p.x } }); for (var i = 0; i < 700; i++) { try { p.x } catch (e) { } } new Proxy({ a: 'ok' }, { get(t, k) { return t[k] } }).a", cancellationToken: Ct).ToString());
    }

    [Fact]
    public void TheTraceOfAGetterAndATrapIsThatOfTheReads()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = false });
        string stack = engine.Evaluate(
            "var o = { get x() { throw new Error('deep') } }; var p = new Proxy(o, { get(t, k) { return t[k] } });\nfunction f() { return p.x }\ntry { f() } catch (e) { e.stack }",
            cancellationToken: Ct).ToString()!;
        Assert.Equal("Error: deep\n    at get x (<anonymous>:1:27)\n    at Object.get (<anonymous>:1:93)\n    at f (<anonymous>:2:25)\n    at <anonymous>:3:7", stack);
    }

    // Node's trace of endless recursion through a getter begins in the getter that could not be entered, and so does ours.
    [Theory]
    [InlineData("var o = { get x() { n(); return o.x } };")]
    [InlineData("var o = { get x() { return o.y }, get y() { n(); return o.x } };")]
    [InlineData("var o = new Proxy({}, { get() { n(); return o.x } });")]
    public void TheTraceAtTheCallDepthIsTheSameInEveryMode(string declare)
    {
        string source = declare + " function n() {}\ntry { o.x } catch (e) { e.stack }";
        var traces = new List<string>();
        foreach (int threshold in (int[])[0, 1])
        {
            foreach (int nativeDepth in (int[])[int.MaxValue, 1000])
            {
                var engine = new ScriptEngine(new ScriptEngineOptions
                {
                    CompileHotCode = threshold > 0,
                    CompileThreshold = threshold,
                    Limits = new EngineLimits { MaxCallDepth = 6, MaxNativeDepth = nativeDepth },
                });
                traces.Add(engine.Evaluate(source, cancellationToken: Ct).ToString()!);
                Assert.Null(ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Trace = false }, Ct).Divergence);
                Assert.Null(ScriptEngine.Replay(engine.RecordLog, new ReplayOptions(), Ct).Divergence);
            }
        }

        Assert.All(traces, t => Assert.Equal(traces[^1], t));
        string[] lines = traces[0].Split('\n');
        Assert.Equal("RangeError: Maximum call stack size exceeded", lines[0]);
        Assert.NotEqual(lines[2], lines[1]);
    }

    private static string OnThread(Func<string> work, int kb = 1024)
    {
        string result = "";
        var thread = new Thread(
            () =>
            {
                try
                {
                    result = work();
                }
                catch (Exception e)
                {
                    result = e.GetType().Name + ": " + e.Message.Split('\n')[0];
                }
            },
            kb * 1024);
        thread.Start();
        thread.Join();
        return result;
    }
}
