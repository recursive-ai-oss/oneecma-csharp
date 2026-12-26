using System.Globalization;
using System.Runtime.ExceptionServices;
using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Jit;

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

    // The scripts of the two theories below.
    private const string TailLoop = "function h() { 'use strict'; return 1; } function g() { 'use strict'; return h(); } function f() { g(); }\nfor (var i = 0; i < 50; i++) f();";
    private const string TailTry = "function f5() { 'use strict'; try { g(); } finally { } } function g() { 'use strict'; return h(); } function h() { return 1; }\nfunction f4() { for (var k in { a: 1, b: 2 }) { f5(); } }\nfor (var R = 0; R < 3; R++) f4();";
    private const string TailChain = "function k(n) { 'use strict'; return n; } function h(n) { 'use strict'; return k(n + 1); } function g(n) { 'use strict'; return h(n + 1); } function f(n) { return g(n) + 1; }\nvar s = 0; for (var i = 0; i < 30; i++) s += f(i) + [i].map(f)[0]; s";
    private const string CallbackSort = "var n = 0; function cmp(a, b) { return n > 30 ? a - b : deeper(); } function deeper() { n++; return [2, 1].sort(cmp)[0]; }\ndeeper()";
    private const string CallbackReduce = "function sum(acc, x) { return x > 30 ? acc : [x + 1].reduce(sum, acc + x); }\n[0].reduce(sum, 0)";
    private const string CallbackThis = "var big = 'x'.repeat(3000); function cb() { } function run(t) { [1].forEach(cb, t); }\nfor (var i = 0; i < 12; i++) run(big + i);";

    // Compiled code starts in its plain form and gets the frameless form, and the form whose call sites call frameless functions
    // directly, only when it has gone on being called (Jit/CodeCache.cs). The pairs are (compiled after, further forms after): they put
    // what a script's twenty rounds lead up to before the further forms, between the two of them, and after both.
    private static readonly (int Compile, int Hot)[] Steps = [(1, 1000), (1, 14), (1, 6), (2, 3), (1, 1), (9, 2)];

    public static TheoryData<string, bool> StepCases()
    {
        var data = new TheoryData<string, bool>();
        foreach (string script in Scripts)
        {
            data.Add(script, false);
        }

        foreach (string script in (string[])[TailLoop, TailTry, TailChain])
        {
            data.Add(script, true);
        }

        foreach (string script in (string[])[CallbackSort, CallbackReduce, CallbackThis])
        {
            data.Add(script, false);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(StepCases))]
    public void ARunIsTheSameAtEveryStepOfCompiling(string source, bool tailCalls)
    {
        foreach (long fuel in (long[])[0, 333, 2_500])
        {
            EngineLimits Limits() => fuel == 0 ? new EngineLimits { MaxCallDepth = 400 } : new EngineLimits { MaxCallDepth = 400, Fuel = fuel };
            string interpreted = Run(source, Limits(), compileAfter: 0, tailCalls);
            foreach ((int compile, int hot) in Steps)
            {
                Assert.Equal(interpreted, Run(source, Limits(), compile, tailCalls, hot));
            }
        }
    }

    [Fact]
    public void CompiledCodeGetsItsFurtherFormsWhenItGoesOnBeingCalled()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = true, CompileThreshold = 2, HotThreshold = 3 });
        CancellationToken ct = TestContext.Current.CancellationToken;
        // Engines that run the same code share its compiled forms (Jit/CodeCache.cs), other tests' engines too: the numbers make this code its own.
        engine.Evaluate("function leaf(a) { return a + 1048577; } function mid(a) { return leaf(a) * 16411; } function once(a) { return a - 2097169; } function top(n) { var s = 0; for (var i = 0; i < n; i++) s += mid(i) + 4194319; return s; }", "case.js", ct);
        FunctionCode Code(string name) => ((ScriptFunction)engine.Evaluate(name, cancellationToken: ct).Ref!).Code;
        (FunctionCode leaf, FunctionCode mid, FunctionCode once) = (Code("leaf"), Code("mid"), Code("once"));

        // Compiled at the second call, in the plain form alone.
        engine.Evaluate("top(2); once(1); once(2);", "case.js", ct);
        Assert.NotNull(leaf.Compiled);
        Assert.NotNull(mid.Compiled);
        Assert.NotNull(once.Compiled);
        Assert.Null(leaf.Free);
        Assert.Null(mid.Free);
        CompiledCode plain = mid.Compiled!;

        // Three more calls with a frame: the frameless forms. Until then mid's plain form has called no frameless function.
        engine.Evaluate("top(3)", "case.js", ct);
        Assert.NotNull(leaf.Free);
        Assert.NotNull(mid.Free);
        Assert.Same(plain, mid.Compiled);

        // top is called from the interpreter each time, so its plain form runs in a frame and goes on calling mid: at the third such
        // call it gets the form that calls mid directly. mid runs without a frame from here on and keeps its plain form.
        FunctionCode top = Code("top");
        CompiledCode first = top.Compiled!;
        Assert.Equal("51637223631", engine.ToDisplayString(engine.Evaluate("top(3)", "case.js", ct)));
        Assert.NotSame(first, top.Compiled);
        Assert.Same(plain, mid.Compiled);

        // A function that was compiled and not called again has the one form.
        Assert.Null(once.Free);
        Assert.Equal("688508459220", engine.ToDisplayString(engine.Evaluate("top(40)", "case.js", ct)));
    }

    // Calls from a loop, from a built-in and through a handler, with objects made on the way: 75 calls of mid, so that each count below
    // falls inside the run.
    private const string Moment = "function leaf(o, i) { o.n += i; return { v: o.n }; } function mid(o, i) { try { return leaf(o, i).v + [i].map(x => x + 1)[0]; } finally { o.k++; } }\n"
        + "function top(n) { var o = { n: 0, k: 0 }, s = 0; for (var i = 0; i < n; i++) s += mid(o, i); return s + o.k; }\nvar t = 0; for (var r = 0; r < 6; r++) t += top(10) + [r].map(top)[0]; t";

    // A host or a test may set the count at which compiled code gets its further forms, and compiling in the background moves the
    // moment anyway. Whenever it comes, the run is counted, billed and logged the same: its steps, its billed bytes, where a step limit
    // and a memory limit stop it (forty of each over the whole run, so before, at and after every moment tried), and its recording byte
    // for byte, so that a recording made with one count replays as one made with any other.
    [Fact]
    public void TheMomentOfTheFurtherFormsChangesNothingCounted()
    {
        int[] moments = [2, 9, 23, 47, 1000];
        string whole = Run(Moment, new EngineLimits { MaxCallDepth = 400 }, compileAfter: 0, counted: true);
        Assert.StartsWith("value ", whole, StringComparison.Ordinal);
        foreach (int hot in moments)
        {
            Assert.Equal(whole, Run(Moment, new EngineLimits { MaxCallDepth = 400 }, compileAfter: 1, hotAfter: hot, counted: true));
        }

        long Counted(string name)
        {
            int at = whole.LastIndexOf(name, StringComparison.Ordinal) + name.Length;
            return long.Parse(whole[at..whole.IndexOf('\n', at)], CultureInfo.InvariantCulture);
        }

        (long steps, long billed) = (Counted("\nsteps "), Counted("\nbilled "));
        for (int part = 1; part <= 40; part++)
        {
            foreach (bool memory in (bool[])[false, true])
            {
                EngineLimits Limits() => memory ? new EngineLimits { MaxCallDepth = 400, MaxAllocatedBytes = billed * part / 41 } : new EngineLimits { MaxCallDepth = 400, Fuel = steps * part / 41 };
                string interpreted = Run(Moment, Limits(), compileAfter: 0, counted: true);
                Assert.StartsWith(memory ? "limit Memory @ " : "limit Fuel @ ", interpreted, StringComparison.Ordinal);
                foreach (int hot in moments)
                {
                    Assert.Equal(interpreted, Run(Moment, Limits(), compileAfter: 1, hotAfter: hot, counted: true));
                }
            }
        }
    }

    // With proper tail calls a frame that frameless code made may be replaced before it returns: the frame given back is the one that
    // returned, as between two script frames, or the calls that follow are billed other frames than in the interpreter.
    [Theory]
    [InlineData(TailLoop)]
    [InlineData(TailTry)]
    [InlineData(TailChain)]
    public void BilledMemoryIsTheSameWithProperTailCalls(string source)
    {
        string interpreted = Run(source, new EngineLimits { MaxCallDepth = 400 }, compileAfter: 0, tailCalls: true);
        foreach (int threshold in (int[])[1, 2, 9])
        {
            Assert.Equal(interpreted, Run(source, new EngineLimits { MaxCallDepth = 400 }, threshold, tailCalls: true));
        }
    }

    // What a call from a built-in is billed (the callee's frame; a string flattened to be the `this` of a sloppy function) is billed
    // while the built-in is still the innermost activation, with a frame and without one: a memory limit met there names it first.
    // The limits tried are the last bytes of what the whole run is billed, close enough together to stop at every such bill.
    [Theory]
    [InlineData(CallbackSort)]
    [InlineData(CallbackReduce)]
    [InlineData(CallbackThis)]
    public void AMemoryLimitMetInACallbackNamesTheBuiltIn(string source)
    {
        string whole = Run(source, new EngineLimits { MaxCallDepth = 400 }, compileAfter: 0);
        const string Billed = "\nbilled ";
        int at = whole.LastIndexOf(Billed, StringComparison.Ordinal) + Billed.Length;
        int end = whole.IndexOf('\n', at);
        long billed = long.Parse(end < 0 ? whole[at..] : whole[at..end], CultureInfo.InvariantCulture);
        for (long limit = billed - 2_400; limit < billed; limit += 48)
        {
            string interpreted = Run(source, new EngineLimits { MaxCallDepth = 400, MaxAllocatedBytes = limit }, compileAfter: 0);
            Assert.StartsWith("limit Memory @ ", interpreted, StringComparison.Ordinal);
            foreach (int threshold in (int[])[1, 2])
            {
                Assert.Equal(interpreted, Run(source, new EngineLimits { MaxCallDepth = 400, MaxAllocatedBytes = limit }, threshold));
            }
        }
    }

    // Functions compiled as several methods (Jit/SplitCode.cs). Engines that run the same code share its compiled forms, so a run that is
    // to go through the steps itself needs code of its own: the number in each function.
    private static string Cut(string name, int own) => name switch
    {
        "wide" => CompiledTierTests.LongTry.Replace("function wide(i, o) {", $"function wide(i, o) {{ if (i > {own}) return;", StringComparison.Ordinal),
        "loop" => CompiledTierTests.LongLoop.Replace("function loop(list, o) {", $"function loop(list, o) {{ if (o.a > {own}) return;", StringComparison.Ordinal),
        // Reads and nothing that needs a frame, called through a built-in too. Within the JIT's limits as one method, though not as well
        // compiled as in several; and over them.
        "probe" => Reads(268, own),
        _ => Reads(1_500, own),
    };

    private static string Reads(int count, int own) =>
        "function probe(o) { if (o.x > " + own + ") return; var s = 0; " + string.Concat(Enumerable.Repeat("s += o.x; ", count)) + "if (s === 9 * " + count + ") null.p; return s; } "
        + "function call(o) { return probe(o) + " + own + "; } var out = []; for (var i = 0; i < 12; i++) { try { out.push(call({ x: i }), [{ x: i }].map(probe)[0]); } catch (e) { out.push(e.stack); } } out.join()";

    private static int s_own = 5_000_000;

    [Theory]
    [InlineData("wide", true)]
    [InlineData("loop", false)]
    [InlineData("probe", true)]
    [InlineData("over", false)]
    public void AFunctionCutIntoSeveralMethodsGetsItsFurtherForms(string name, bool frameless)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = true, CompileThreshold = 1, HotThreshold = 2 });
        engine.Evaluate(Cut(name, Interlocked.Increment(ref s_own)), "case.js", ct);
        FunctionCode Code(string of) => ((ScriptFunction)engine.Evaluate(of, cancellationToken: ct).Ref!).Code;
        FunctionCode code = Code(name == "over" ? "probe" : name);
        SplitCode methods = Assert.IsType<SplitCode>(code.Compiled?.Target);
        Assert.True(methods.Plan.Starts.Length > 1);

        // The form with direct call sites is cut like the plain one; the frameless form is one method, or there is none.
        Assert.Equal(name is "wide" or "loop", methods.Direct);
        Assert.Equal(frameless, code.Free is not null);
        if (name == "over")
        {
            // Its caller has a frameless form all the same, and calls it with a frame.
            Assert.NotNull(Code("call").Free);
        }
    }

    [Theory]
    [InlineData("wide")]
    [InlineData("loop")]
    [InlineData("probe")]
    [InlineData("over")]
    public void ACutFunctionRunsTheSameAtEveryStepOfCompiling(string name)
    {
        foreach (EngineLimits limits in (EngineLimits[])
        [
            new() { Fuel = 5_000_000 }, new() { Fuel = 700 }, new() { Fuel = 5_000 }, new() { Fuel = 30_001 },
            new() { Fuel = 5_000_000, MaxAllocatedBytes = 9_000 }, new() { Fuel = 5_000_000, MaxAllocatedBytes = 60_000 },
        ])
        {
            foreach ((int compile, int hot) in ((int, int)[])[(1, 100_000), (1, 1), (1, 7), (2, 150), (3, 5)])
            {
                string source = Cut(name, Interlocked.Increment(ref s_own));
                string interpreted = Run(source, limits, compileAfter: 0, counted: true);
                Assert.Equal(interpreted, Run(source, limits, compile, hotAfter: hot, counted: true));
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

    internal static string Run(string source, EngineLimits limits, int compileAfter, bool tailCalls = false, int hotAfter = 0, bool counted = false, int threadBytes = ThreadBytes)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string outcome = "";
        ExceptionDispatchInfo? failed = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    outcome = RunHere(source, limits, compileAfter, tailCalls, hotAfter, counted, ct);
                }
                catch (Exception e)
                {
                    failed = ExceptionDispatchInfo.Capture(e);
                }
            },
            threadBytes);
        thread.Start();
        thread.Join();
        failed?.Throw();
        return outcome;
    }

    /// <summary>
    /// Asserts that a run is the same interpreted and compiled, to the end and stopped by step and memory limits at <paramref name="parts"/>
    /// places each, spread over the run, and by low call-depth limits: value or error, <c>err.stack</c> where the script reads it, billed
    /// bytes, steps, recording, and both replays. Compiled code gets its further forms late, soon and at once.
    /// </summary>
    internal static void AssertSameAtEveryLimit(string source, int parts, int threadBytes = ThreadBytes)
    {
        const long Fuel = 100_000_000;
        string whole = Run(source, new EngineLimits { Fuel = Fuel }, compileAfter: 0, counted: true, threadBytes: threadBytes);
        Assert.StartsWith("value ", whole, StringComparison.Ordinal);
        foreach ((int compile, int hot) in ((int, int)[])[(1, 0), (1, 1_000), (1, 2), (5, 7), (60, 1)])
        {
            Assert.Equal(whole, Run(source, new EngineLimits { Fuel = Fuel }, compile, hotAfter: hot, counted: true, threadBytes: threadBytes));
        }

        long Counted(string name) => long.Parse(whole.Split('\n').Last(l => l.StartsWith(name, StringComparison.Ordinal))[name.Length..], CultureInfo.InvariantCulture);
        (long steps, long billed) = (Counted("steps "), Counted("billed "));
        var limits = new List<Func<EngineLimits>>();
        for (int i = 1; i <= parts; i++)
        {
            (long fuel, long bytes) = (Math.Max(1, steps * i / (parts + 1)), Math.Max(1, billed * i / (parts + 1)));
            limits.Add(() => new EngineLimits { Fuel = fuel });
            limits.Add(() => new EngineLimits { Fuel = Fuel, MaxAllocatedBytes = bytes });
        }

        foreach (int depth in (int[])[2, 3, 4, 5, 40])
        {
            limits.Add(() => new EngineLimits { Fuel = Fuel, MaxCallDepth = depth });
        }

        foreach (Func<EngineLimits> limit in limits)
        {
            string interpreted = Run(source, limit(), compileAfter: 0, counted: true, threadBytes: threadBytes);
            foreach ((int compile, int hot) in ((int, int)[])[(1, 1), (5, 7)])
            {
                Assert.Equal(interpreted, Run(source, limit(), compile, hotAfter: hot, counted: true, threadBytes: threadBytes));
            }
        }
    }

    // Everything a host can see of the run, then of its replay without and with a trace. A replay must name the place the recording named.
    private static string RunHere(string source, EngineLimits limits, int compileAfter, bool tailCalls, int hotAfter, bool counted, CancellationToken ct)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = limits, CompileHotCode = compileAfter > 0, CompileThreshold = compileAfter, HotThreshold = hotAfter, ProperTailCalls = tailCalls });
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
        if (counted)
        {
            // The steps taken, and the recording itself.
            outcome += "\nsteps " + (limits.Fuel - engine.AgentInternal.FuelRemaining).ToString(CultureInfo.InvariantCulture)
                + "\nlog " + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(engine.RecordLog.ToArray()));
        }

        if (!engine.RecordLog.IsReplayable)
        {
            return outcome + "\nnot replayable: " + engine.RecordLog.NotReplayableReason;
        }

        foreach (bool trace in (bool[])[false, true])
        {
            ReplayResult replay = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Trace = trace, Limits = limits, ProperTailCalls = tailCalls }, ct);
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
