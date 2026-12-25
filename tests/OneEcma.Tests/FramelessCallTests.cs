using System.Globalization;
using System.Runtime.ExceptionServices;
using RecursiveAI.OneEcma.Diagnostics;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A compiled function that needs no frame runs without one (Jit/Frameless.cs). Nothing a script or a host can see may tell: what an error
/// says and where it was thrown, the stack, who the caller is, where a limit stops the run, and what a replay of the run reports. Each
/// script runs interpreted and compiled from several call counts on, so that the activations of an error are now all frames, now
/// all frameless, now mixed.
/// </summary>
public sealed class FramelessCallTests
{
    private static readonly string[] Scripts =
    [
        // An error the engine raises, and one a script throws, two frameless calls down.
        "function a(o) { return o.x.y; } function b(o) { return a(o) + 1; } function c(o) { return b(o) * 2; }\nfor (var i = 0; i < 20; i++) c(i < 19 ? { x: {} } : {});",
        "function t(i) { if (i === 15) throw new Error('boom ' + i); return i; } function m(i) { return t(i) + 1; }\nvar s = 0; for (var i = 0; i < 20; i++) s += m(i);",
        "function g(i) { if (i === 15) throw 'text'; } function f(i) { g(i); }\nfor (var i = 0; i < 20; i++) f(i);",

        // Through a built-in that calls back, a getter, a setter, a constructor, a bound function and a proxy.
        "function cb(x) { if (x === 15) throw new RangeError('cb'); } function run(i) { [i].forEach(cb); }\nfor (var i = 0; i < 20; i++) run(i);",
        "function inner(n) { if (n === 15) null.p; return n; } var o = { get g() { return inner(this.n); }, n: 0 }; function read() { return o.g; }\nfor (var i = 0; i < 20; i++) { o.n = i; read(); }",
        "function inner(n) { if (n === 15) undefined.q = 1; } var o = { set s(v) { inner(v); } }; function write(i) { o.s = i; }\nfor (var i = 0; i < 20; i++) write(i);",
        "function check(i) { if (i === 15) throw new TypeError('ctor'); return i; } function P(i) { this.v = check(i); } function make(i) { return new P(i).v; }\nfor (var i = 0; i < 20; i++) make(i);",
        "function t(i) { if (i === 15) throw new Error('bound'); return this.k + i; } var h = t.bind({ k: 1 }); function f(i) { return h(i); }\nfor (var i = 0; i < 20; i++) f(i);",
        "function t(i) { if (i === 15) throw new Error('trap'); return i; } var p = new Proxy({}, { get(o, k) { return t(n); } }), n = 0; function f() { return p.x; }\nfor (; n < 20; n++) f();",
        "function t(i) { if (i === 15) throw new Error('sorted'); return 0; } function cmp(a, b) { return t(n); } var n = 0; function f() { return [2, 1].sort(cmp); }\nfor (; n < 20; n++) f();",

        // try, catch and finally in frameless code: thrown on, thrown again, and left by return.
        "var k = 0; function g(i) { if (i === 15) throw new Error('fin'); } function f(i) { try { g(i); } finally { k++; } }\nfor (var i = 0; i < 20; i++) f(i);",
        "function g(i) { if (i === 15) throw new Error('again'); } function f(i) { try { g(i); } catch (e) { throw e; } }\nfor (var i = 0; i < 20; i++) f(i);",
        "function g(i) { if (i > 14) throw new Error('first ' + i); } function f(i) { try { g(i); } catch (e) { if (i === 17) null.z; return 1; } finally { if (i === 18) return 2; } }\nvar s = 0; for (var i = 0; i < 20; i++) s += f(i);",
        "function g(i) { if (i % 3 === 0) throw i; return i; } function f(i) { try { return g(i); } catch (e) { return -e; } finally { n++; } } var n = 0, s = 0;\nfor (var i = 0; i < 40; i++) s += f(i); [s, n].join()",

        // The call-depth limit: plain, through a built-in, through a getter, and refused inside a callback of a callback.
        "function r(n) { return r(n + 1) + 1; }\nr(0);",
        "function r(n) { return [n].map(r)[0]; }\nr(0);",
        "var o = { get g() { return r(); } }; function r() { return o.g; }\nr();",
        "function each(x) { return cmp(1, 2); } function cmp(a, b) { [1].forEach(each); return a - b; }\n[2, 1].sort(cmp);",
        "function r(n) { try { return r(n + 1); } catch (e) { return n + ' ' + e.message + ' ' + e.stack.split('\\n').length; } }\nr(0)",
        "var d = 0; function r() { d++; try { [1].forEach(r); } catch (e) { if (!(e instanceof RangeError)) throw e; } }\nr(); d",

        // What a script reads of its own stack.
        "function t(i) { if (i === 15) throw new Error('at ' + i); return i; } function m(i) { return t(i); } function top() { for (var i = 0; i < 20; i++) m(i); }\ntry { top(); } catch (e) { e.stack }",
        "function leaf() { return new Error('x').stack; } var holder = { get g() { return leaf(); } }; function viaCall() { return leaf(); } function viaMap() { return [1].map(leaf)[0]; }\nfunction viaGet() { return holder.g; } function C() { this.s = leaf(); } function viaNew() { return new C().s; }\nvar last; for (var i = 0; i < 20; i++) last = [viaCall(), viaMap(), viaGet(), viaNew()].join('\\n--\\n'); last",
        "function who() { var c = who.caller; return c === null ? 'null' : c.name; } function mid() { return who(); } function viaEval() { return eval('who()'); } function viaMap() { return [1].map(who)[0]; }\nfunction strict() { 'use strict'; return who(); } var out; for (var i = 0; i < 20; i++) out = [mid(), viaEval(), viaMap(), strict(), who()]; out.join()",
        "function mk(i) { return new Function('return new Error(\"in \" + ' + i + ').stack')(); }\nvar s; for (var i = 0; i < 20; i++) s = mk(i); s",
        "function f(i) { return [() => this.k + i, function () { return this === undefined; }]; } var o = { k: 1, f };\nvar t = 0; for (var i = 0; i < 20; i++) { var fs = o.f(i); t += fs[0]() + (fs[1]() ? 1 : 0); } t",

        // Rejections name where they were made; a getter that runs while its caller is stepping down to wait.
        "function rej(i) { return Promise.reject(new Error('r' + i)); } function f(i) { return rej(i); }\nfor (var i = 0; i < 20; i++) f(i).catch(() => {}); f(99);",
        "var n = 0; function probe() { return n++ === 18 ? null.x : undefined; } var hot = { get then() { return probe(); } };\nasync function main() { for (var i = 0; i < 20; i++) { await hot; } }\nmain();",
        "var n = 0; function probe() { return n++ === 18 ? new Error('seen').stack : undefined; } var seen = []; var hot = { get then() { var s = probe(); if (s) seen.push(s); } };\nasync function main() { for (var i = 0; i < 20; i++) { await hot; } return seen.join(); }\nvar out; main().then(v => { out = v; }); out",
        "var n = 0; function probe() { if (n++ === 18) throw new Error('resolved with'); } var hot = { get then() { probe(); } };\nasync function f() { return hot; }\nfor (var i = 0; i < 20; i++) f().catch(() => {}); f();",
    ];

    public static TheoryData<int> Cases()
    {
        var data = new TheoryData<int>();
        for (int i = 0; i < Scripts.Length; i++)
        {
            data.Add(i);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void ARunIsTheSameWithAndWithoutFrames(int script)
    {
        string interpreted = Run(Scripts[script], new EngineLimits { MaxCallDepth = 400 }, compileAfter: 0);
        foreach (int threshold in (int[])[1, 2, 9])
        {
            Assert.Equal(interpreted, Run(Scripts[script], new EngineLimits { MaxCallDepth = 400 }, threshold));
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void ALimitStopsTheRunAtTheSameActivations(int script)
    {
        foreach (long fuel in (long[])[40, 333, 2_500])
        {
            var limits = new EngineLimits { MaxCallDepth = 400, Fuel = fuel };
            string interpreted = Run(Scripts[script], limits, compileAfter: 0);
            foreach (int threshold in (int[])[1, 2])
            {
                Assert.Equal(interpreted, Run(Scripts[script], new EngineLimits { MaxCallDepth = 400, Fuel = fuel }, threshold));
            }
        }
    }

    [Fact]
    public void CompilingAFunctionRaisesNoException()
    {
        // A host's debugger or first-chance handler would take an exception the engine raises and catches for a fault of the library.
        // With a threshold given, a function is compiled on the thread that runs the script.
        int thread = Environment.CurrentManagedThreadId;
        var raised = new List<string>();
        EventHandler<FirstChanceExceptionEventArgs> note = (_, e) =>
        {
            if (Environment.CurrentManagedThreadId == thread)
            {
                raised.Add(e.Exception.GetType().Name);
            }
        };
        AppDomain.CurrentDomain.FirstChanceException += note;
        try
        {
            var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = true, CompileThreshold = 1 });
            string source = "function leaf(a, b) { return a + b * 3; } function mid(i) { return leaf(i, 2) + 1; }\nvar s = 0; for (var i = 0; i < 20; i++) s += mid(i) + [i].map(mid)[0]; s";
            Assert.Equal("660", engine.ToDisplayString(engine.Evaluate(source, "case.js", TestContext.Current.CancellationToken)));
        }
        finally
        {
            AppDomain.CurrentDomain.FirstChanceException -= note;
        }

        Assert.Empty(raised);
    }

    // Each run on a thread of its own with stack to spare, so that what ends a recursion here is the engine's own limit of 400 calls, in
    // every tier and on every system. Where the stack of a thread ends a recursion through built-ins depends on the thread, the system
    // and the tier (Agent.Stack.cs): a test's thread has 1 MB on Windows, where the interpreter got 322 levels deep and compiled code
    // 259 or all 400. Runs that the stack ends are compared, by what a replay makes of them, in StackReplayTests.
    private const int ThreadBytes = 16 << 20;

    private static string Run(string source, EngineLimits limits, int compileAfter)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string outcome = "";
        ExceptionDispatchInfo? failed = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    outcome = RunHere(source, limits, compileAfter, ct);
                }
                catch (Exception e)
                {
                    failed = ExceptionDispatchInfo.Capture(e);
                }
            },
            ThreadBytes);
        thread.Start();
        thread.Join();
        failed?.Throw();
        return outcome;
    }

    // Everything a host can see of the run, then of its replay without and with a trace. A replay must name the place the recording named.
    private static string RunHere(string source, EngineLimits limits, int compileAfter, CancellationToken ct)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = limits, CompileHotCode = compileAfter > 0, CompileThreshold = compileAfter });
        string outcome;
        string place;
        try
        {
            outcome = "value " + engine.ToDisplayString(engine.Evaluate(source, "case.js", ct));
            place = "";
        }
        catch (JsException e)
        {
            place = Place(e);
            outcome = "error " + place + "\n" + (e.Report is null ? "" : DiagnosticRenderer.Render(e.Report));
        }
        catch (JsLimitException e)
        {
            place = Place(e);
            outcome = "limit " + place + "\n" + (e.Report is null ? "" : DiagnosticRenderer.Render(e.Report));
        }

        outcome += "\nbilled " + engine.AgentInternal.Allocated.ToString(CultureInfo.InvariantCulture);
        if (!engine.RecordLog.IsReplayable)
        {
            return outcome + "\nnot replayable: " + engine.RecordLog.NotReplayableReason;
        }

        foreach (bool trace in (bool[])[false, true])
        {
            ReplayResult replay = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Trace = trace, Limits = limits }, ct);
            string replayed = replay.Divergence is { } diverged ? "diverged: " + diverged
                : replay.Exception is { } thrown ? Place(thrown)
                : replay.Limit is { } stopped ? Place(stopped)
                : "";
            if (!replay.TraceBudgetExceeded)
            {
                Assert.Equal(place, replayed);
            }
        }

        return outcome;
    }

    private static string Place(JsException e) =>
        e.Message.Split('\n')[0] + " @ " + (e.ThrowSite is { } site ? site.Function + " " + site.Position.Line + ":" + site.Position.Column : "nowhere");

    private static string Place(JsLimitException e) =>
        e.Kind + " @ " + string.Join(" < ", e.Frames.Select(f => f.Function + " " + f.Position.Line + ":" + f.Position.Column));
}
