using RecursiveAI.OneEcma.Diagnostics;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>A stop found at a built-in call is logged with the call's number, so every way of running must number the calls alike.</summary>
public sealed class NativeCallNumberTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] Entries =
    [
        """
        var m = new Map([[1, 2]]), s = 'abcdef', a = [3, 1, 2], seen = 0;
        function f(x) { return Math.abs(x) + s.charCodeAt(1) + s.charCodeAt(99) + s.slice(1).length + m.get(1) + m.size + a.map(Number).length; }
        function g() { return Math.max.apply(null, arguments); }
        class R extends RegExp {}
        for (var i = 0; i < 40; i++) {
          var [p, q] = [i, i]; [p, q] = [q, p]; var [o] = [p, q];
          f(i); g(i, 2); new R('a').test(s); eval('Math.abs(i)'); Reflect.apply(Math.abs, null, [i]); Math.abs.call(null, 1); Math.abs.bind(null)(1);
          a.push(1); a.sort((x, y) => Math.sign(x - y)); [...a].join(); host({ toString() { return String(1); } }); new Proxy({}, Reflect).z;
          try { JSON.parse('{') } catch (e) {} try { null.x } catch (e) {}
        }
        """,
        "function* gen() { yield Math.abs(1); } [...gen()]; Promise.resolve(1).then(Math.abs).then(() => f(1)); (async () => { await 0; f(2); })();",
        "for (var j = 0; j < 40; j++) f(j);",
        "var r = [1, 2, 3].filter(Boolean).find(x => Math.abs(x) > 1); r.missing.deeper;",
    ];

    private static List<long> Run(ExecutionMode mode, bool compile, out ScriptEngine engine)
    {
        ScriptEngine e = engine = new ScriptEngine(new ScriptEngineOptions { Mode = mode, CompileHotCode = compile, CompileThreshold = compile ? 1 : 0 });
        e.DefineGlobalFunction("host", 1, (_, a) => JsValue.FromString(e.ToDisplayString(a[0])));
        var counts = new List<long>();
        foreach (string source in Entries)
        {
            try
            {
                e.Evaluate(source, "n.js", Ct);
            }
            catch (JsException x)
            {
                Assert.NotEmpty(x.Report!.ToString()!);
            }

            counts.Add(e.AgentInternal.NativeCalls);

            // Reads between entry calls, which call built-ins. None after the last, so the count stays that entry's.
            if (source != Entries[^1])
            {
                e.ToDisplayString(e.Evaluate("new Error('x')", "o.js", Ct));
            }
        }

        return counts;
    }

    [Fact]
    public void EveryModeNumbersBuiltinCallsAlikeAndSoDoesAReplay()
    {
        List<long> expected = Run(ExecutionMode.Fast, compile: false, out ScriptEngine engine);
        Assert.True(expected[0] > 500, expected[0].ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(expected, Run(ExecutionMode.Fast, compile: true, out _));
        Assert.Equal(expected, Run(ExecutionMode.Friendly, compile: false, out _));

        foreach (bool trace in (bool[])[false, true])
        {
            ReplayResult replay = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Trace = trace }, Ct);
            Assert.Null(replay.Divergence);
            Assert.Equal(expected[^1], replay.Engine.AgentInternal.NativeCalls);
        }
    }
}
