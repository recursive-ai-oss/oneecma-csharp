using System.Globalization;
using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Jit;
using RecursiveAI.OneEcma.Jit.Opt;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>Compiled code that leaves for the interpreter in the middle of a function (Jit/Deopt.cs) is indistinguishable from interpreted code.</summary>
public sealed class DeoptTests
{
    public static TheoryData<string> Scripts => new()
    {
        "function f(a, b) { var s = a + b; for (var i = 0; i < 8; i++) { s += i % 3; } return s; } var r = []; for (var k = 0; k < 40; k++) r.push(f(k, 1)); r.join()",
        "function t(o) { try { try { if (o % 3 == 0) throw new Error('x' + o); return o; } finally { o++; } } catch (e) { return e.stack; } } var r = []; for (var i = 0; i < 40; i++) r.push(t(i)); r.join()",
        "function keys(o) { var s = ''; for (var k in o) { s += k; for (var j in o) { try { s += o[j] + 'é'; } catch (e) {} } if (typeof o[k] === 'number') s += '!'; } return s; } var r = []; for (var i = 0; i < 20; i++) r.push(keys({ a: i, b: 'q', c: [] })); r.join()",
        "function counter(n) { let c = n; const add = () => this.base + ++c; for (let i = 0; i < 4; i++) { let j = i; add(); (() => j + c)(); } return add(); } var base = 100; var r = []; for (var i = 0; i < 30; i++) r.push(counter.call({ base: i }, i)); r.join()",
        "function inner(a, b) { if (a > 30) { null.x; } return a * b; } function mid(a) { return inner(a, 2) + inner(a, 3); } function outer(n) { try { return mid(n); } catch (e) { return e.stack; } } var r = []; for (var i = 0; i < 40; i++) r.push(outer(i)); r.join()",
        "function fib(n) { return n < 2 ? n : fib(n - 1) + fib(n - 2); } fib(12)",
        "function args() { var s = arguments.length; for (var i = 0; i < arguments.length; i++) s += arguments[i]; return s; } function p(a, b, c) { var d = a; args(b); return d + b + c; } var r = []; for (var i = 0; i < 30; i++) r.push(args(i, 2, 3), p(i, i + 1, i + 2), p(i)); r.join()",
        "function cmp(v) { switch (v) { case 'alpha': return 1; case 'beta': return 2; default: return typeof v === 'string' ? v + 'x' : v === 'gamma' ? 3 : -v; } } [1, 'alpha', 'beta', 'delta', 2].concat([3, 'alpha', 9]).map(cmp).join()",
        "function P(x) { this.x = x; } P.prototype.get = function () { return this.x; }; function sum(list) { return list.map(function (p) { return p.get(); }).reduce(function (a, b) { return a + b; }, 0); } var r = []; for (var i = 0; i < 20; i++) r.push(sum([new P(i), new P(2)])); r.join()",
        "function deep(n) { return n == 0 ? new Error('bottom').stack : deep(n - 1); } var r; for (var i = 0; i < 5; i++) r = deep(20); r",
        "function boom(o) { var total = 0; for (var i = 0; i < o.items.length; i++) total += o.items[i].price; return total; } for (var i = 0; i < 20; i++) boom({ items: [{ price: i }] }); boom({ lineItems: [] })",
        "function ops(a, b) { return [a + b, a - b, a * b, a / b, a % b, a & b, a | b, a ^ b, a << b, a >> b, a >>> b, a < b, a > b, a <= b, a >= b].join(); } var r = []; for (var i = 0; i < 40; i++) r.push(ops(i, 3), ops('' + i, '2'), ops({ valueOf: function () { return i; } }, null)); r.join()",
        "function names(o) { var s = ''; for (var k in o) { s += k; } for (let j in o) s += j; return s; } var r = []; for (var i = 0; i < 60; i++) r.push(names({ a: 1, b: 2 }), names({}), names(null)); r.join()",
        "function forever(n) { return forever(n + 1) + 1; } try { forever(0) } catch (e) { e.stack }",
        // Reading past the end makes the arguments object; the next call at that depth is left before it has made its own.
        "function n() { 'use strict'; return arguments.length + '' + arguments[0] } function c(i) { return n(i, 2) + ' ' + n() } var r = []; for (var i = 0; i < 80; i++) r.push(c(i)); r.join()",
    };

    [Theory]
    [MemberData(nameof(Scripts))]
    public void LeavingCompiledCodeAnywhereChangesNothing(string source)
    {
        var limits = new EngineLimits();
        string interpreted = Run(source, limits, deoptEvery: -1, out _);
        foreach (int every in (int[])[1, 2, 3, 5, 7, 11, 23])
        {
            Assert.Equal(interpreted, Run(source, limits, every, out long forced));
            Assert.True(forced > 0, "no way out was forced");
        }
    }

    [Theory]
    [InlineData(300, 1L << 30)]
    [InlineData(1_000, 1L << 30)]
    [InlineData(100_000_000, 40_000)]
    public void LimitsAreMetAtTheSameInstruction(long fuel, long bytes)
    {
        const string source = "function f(n) { var a = []; for (var i = 0; i < n; i++) { a.push({ i: i, g: function () { return i; } }); } return a.length; } var t = 0; for (var k = 0; k < 500; k++) t += f(20); t";
        var limits = new EngineLimits { Fuel = fuel, MaxAllocatedBytes = bytes };
        string interpreted = Run(source, limits, deoptEvery: -1, out _);
        Assert.StartsWith("limit", interpreted, StringComparison.Ordinal);
        foreach (int every in (int[])[1, 3, 11])
        {
            Assert.Equal(interpreted, Run(source, limits, every, out _));
        }
    }

    // outer and mid are one optimized method, written by hand, with inner compiled into it or called from it.
    private const string Chain = "function mid(a) { return inner(a, 1) + 10; } function outer(x) { return mid(x) + 100; } var r = [0, 1, 2, 3, 4, 5, 6, 7, 8].map(outer); r.join('|')";

    public static TheoryData<string> Inners => new()
    {
        "function inner(a, b) { var s = a + b; if (s > 5) { try { null.x; } catch (e) { return e.stack; } } return s * 2; }",
        "function inner(a, b) { var s = a + b; return s > 5 ? new Error('at ' + s).stack : s * 2; }",
        "function inner(a, b) { var s = a + b; if (s > 5) { a.b.c = s; } return s * 2; }",
    };

    public static TheoryData<string, string> Leaves()
    {
        var data = new TheoryData<string, string>();
        foreach (string inner in (string[])[.. Inners.Select(row => row.Data)])
        {
            foreach (string leave in (string[])["at the start of inner", "in the middle of inner", "in mid", "from a callee"])
            {
                data.Add(inner, leave);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Leaves))]
    public void LeavingAnOptimizedMethodWithCallsCompiledIntoItChangesNothing(string inner, string leave)
    {
        // A try statement keeps a function from having a frameless form, which a method that calls it can do without.
        if (inner.Contains("try", StringComparison.Ordinal) && leave != "at the start of inner" && leave != "in the middle of inner")
        {
            return;
        }

        var limits = new EngineLimits();
        string source = inner + " " + Chain;
        Assert.Equal(Run(source, limits, deoptEvery: -1, out _), RunByHand(source, leave, limits));
    }

    private static string RunByHand(string source, string leave, EngineLimits limits)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = limits, CompileThreshold = int.MaxValue });
        int cut = source.IndexOf(" var r = [0,", StringComparison.Ordinal);
        engine.Evaluate(source[..cut], "case.js", ct);
        ScriptFunction Function(string name) => (ScriptFunction)engine.Evaluate(name, cancellationToken: ct).Ref!;
        ScriptFunction inner = Function("inner"), mid = Function("mid"), outer = Function("outer");
        foreach (ScriptFunction fn in (ScriptFunction[])[inner, mid, outer])
        {
            Compiler.CompilePending(fn.Code);
        }

        static int Call(ScriptFunction fn) => Array.FindIndex(fn.Code.Ops, i => i.Op == Op.Call);
        static JsValue[] State(FunctionCode code, params ReadOnlySpan<JsValue> args)
        {
            var values = new JsValue[code.NumLocals + args.Length];
            args.CopyTo(values.AsSpan(code.NumLocals));
            return values;
        }

        // A state after the first instructions has the parameters in the locals they are copied to.
        static JsValue[] Copied(FunctionCode code, JsValue[] values, params ReadOnlySpan<JsValue> parameters)
        {
            for (int pc = 0; pc + 1 < code.Ops.Length; pc++)
            {
                if (code.Ops[pc].Op == Op.LoadArg && code.Ops[pc + 1].Op is Op.StoreLocal or Op.StoreLocalChecked)
                {
                    values[code.Ops[pc + 1].A] = parameters[code.Ops[pc].A];
                }
            }

            return values;
        }

        // inner before an instruction: at the start, or after it has stored a + b.
        int middle = Array.FindIndex(inner.Code.Ops, Array.FindIndex(inner.Code.Ops, i => i.Op == Op.Add), i => i.Op is Op.StoreLocal or Op.StoreLocalChecked) + 1;
        DeoptFrame InnerFrame(int pc) => new(inner.Code, pc, inner.Code.NumLocals, 0, 2);
        DeoptFrame MidFrame(int pc, int stack, int args) => new(mid.Code, pc, mid.Code.NumLocals, stack, args);
        var outerFrame = new DeoptFrame(outer.Code, Call(outer), outer.Code.NumLocals, 0, 1);
        int taken = 0;
        OptData data = null!;

        FreeCode1 method = (ag, fn, self, x) =>
        {
            taken++;
            Vm.Jit.FreeCharge(ag, fn);
            Act act = Vm.Jit.FreeRecord(ag, fn, self);
            act.Pc = Call(outer);

            // mid, compiled in.
            Vm.Jit.FreeCharge(ag, mid);
            Act midAct = Vm.Jit.FreeRecord(ag, mid, Vm.Jit.FreeSloppyThis(mid, default));
            JsValue one = JsValue.FromNumber(1);
            if (leave == "in mid")
            {
                // Before the call, its operands on the stack.
                JsValue[] operands = [JsValue.FromObject(inner), default, x, one];
                data.Points = [new DeoptPoint(DeoptReason.Stress, [outerFrame, MidFrame(Call(mid), operands.Length, 1)])];
                Vm.Jit.Deoptimize(ag, data, 0, [.. Copied(outer.Code, State(outer.Code), x), x, .. Copied(mid.Code, State(mid.Code, operands), x), x]);
                return Vm.Jit.Exit();
            }

            midAct.Pc = Call(mid);
            if (leave == "from a callee")
            {
                JsValue result = Vm.Jit.FreeCall2(ag, JsValue.FromObject(inner), default, x, one);
                Assert.True(Vm.Jit.IsExit(result));
                data.Points = [new DeoptPoint(DeoptReason.Stress, [outerFrame, MidFrame(Call(mid), 0, 1)])];
                Vm.Jit.LeaveAtCall(ag, data, 0, [.. Copied(outer.Code, State(outer.Code), x), x, .. Copied(mid.Code, State(mid.Code), x), x]);
                return Vm.Jit.Exit();
            }

            // inner, compiled into mid.
            Vm.Jit.FreeCharge(ag, inner);
            Vm.Jit.FreeRecord(ag, inner, Vm.Jit.FreeSloppyThis(inner, default));
            bool late = leave == "in the middle of inner";
            JsValue[] locals = State(inner.Code);
            if (late)
            {
                Copied(inner.Code, locals, x, one);
                locals[inner.Code.Ops[middle - 1].A] = JsValue.FromNumber(x.Num + 1);
            }

            data.Points = [new DeoptPoint(DeoptReason.Stress, [outerFrame, MidFrame(Call(mid), 0, 1), InnerFrame(late ? middle : 0)])];
            Vm.Jit.Deoptimize(ag, data, 0, [.. Copied(outer.Code, State(outer.Code), x), x, .. Copied(mid.Code, State(mid.Code), x), x, .. locals, x, one]);
            return Vm.Jit.Exit();
        };

        // A callee that leaves before its first instruction, for the method to follow.
        FreeCode2 leaving = (ag, fn, self, a, b) =>
        {
            Vm.Jit.FreeCharge(ag, fn);
            Vm.Jit.FreeRecord(ag, fn, self);
            var its = new OptData(fn.Code, method) { Points = [new DeoptPoint(DeoptReason.Stress, [InnerFrame(0)])] };
            Vm.Jit.Deoptimize(ag, its, 0, [.. State(inner.Code), a, b]);
            return Vm.Jit.Exit();
        };

        data = new OptData(outer.Code, method);
        outer.Code.Free = method;
        inner.Code.Free = leave == "from a callee" ? leaving : null;
        string result = Outcome(engine, source[cut..], ct) + Billed(engine, limits);
        Assert.True(taken > 0);
        return result;
    }

    [Fact]
    public void AMethodThatKeepsFailingIsPutBack()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileThreshold = int.MaxValue });
        engine.Evaluate("function twice(x) { return x * 2; }", "case.js", ct);
        FunctionCode code = ((ScriptFunction)engine.Evaluate("twice", cancellationToken: ct).Ref!).Code;
        Compiler.CompilePending(code);
        var points = new DeoptPoint[] { new(DeoptReason.Type, [new DeoptFrame(code, 0, code.NumLocals, 0, 1)]) };

        // Both leave before the first instruction. The method is bound to its data, as a compiled one is.
        var before = new OptData(code, new FreeCode1((_, _, _, _) => default)) { Points = [new(DeoptReason.Stress, points[0].Frames)] };
        FreeCode1 baseline = before.LeaveAtOnce;
        var data = new OptData(code, baseline) { Points = points };
        code.Free = new FreeCode1(data.LeaveAtOnce);

        Assert.Equal("870", engine.ToDisplayString(engine.Evaluate("var t = 0; for (var i = 0; i < 3; i++) t += [0,1,2,3,4,5,6,7,8,9].map(twice).reduce((a, b) => a + b); t + 600", "case.js", ct)));
        Assert.Equal(Vm.Jit.DeoptsPerPoint, data.Deopts);
        Assert.Same(baseline, code.Free);
        Assert.Equal(1, code.OptDiscards);

        // What was still compiling for the code is not installed after this.
        Assert.Equal(1, code.OptEpoch);
        Assert.Contains(0, code.FailedGuesses!);
    }

    [Fact]
    public void ThrowsAreCountedApartAndTheMethodIsNotMadeAgain()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileThreshold = int.MaxValue });
        engine.Evaluate("function refuse(x) { throw x; }", "case.js", ct);
        FunctionCode code = ((ScriptFunction)engine.Evaluate("refuse", cancellationToken: ct).Ref!).Code;
        Compiler.CompilePending(code);
        int at = Array.FindIndex(code.Ops, i => i.Op == Op.Throw);
        var points = new DeoptPoint[] { new(DeoptReason.Unseen, [new DeoptFrame(code, at, code.NumLocals, 1, 1)]) };
        var before = new OptData(code, new FreeCode1((_, _, _, _) => default)) { Points = [new(DeoptReason.Stress, points[0].Frames)] };
        FreeCode1 baseline = before.LeaveAtOnce;
        var data = new OptData(code, baseline) { Points = points };
        FreeCode1 method = data.LeaveAtOnce;
        code.Free = method;
        string Sum(int calls) => engine.ToDisplayString(engine.Evaluate(
            "var t = 0; [...Array(" + calls.ToString(CultureInfo.InvariantCulture) + ").keys()].forEach(i => { try { [i].forEach(refuse); } catch (e) { t += e; } }); t", "case.js", ct));

        Assert.Equal("19900", Sum(Vm.MaxFreeThrows));
        Assert.Same(method, code.Free);
        Assert.Equal("6", Sum(4));
        Assert.Same(baseline, code.Free);
        Assert.Equal(0, code.OptCountdown);
        Assert.True(code.CallsSettled);
        Assert.Null(code.FailedGuesses);
        Assert.Equal(0, data.Deopts);
    }

    // A function with a scope of its own has made an environment when it leaves: the frame gets that one, not the function's.
    private const string Scoped = "function f(x) { var r; { let a = x + 1; r = function () { return a; }; a++; } return r() * 100 + x; }";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheEnvironmentOfAScopeGoesWithTheFrame(bool inlined)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var limits = new EngineLimits();
        string Run(bool byHand)
        {
            var engine = new ScriptEngine(new ScriptEngineOptions { Limits = limits, CompileThreshold = int.MaxValue });
            engine.Evaluate(Scoped + " function g(x) { return f(x) + 1; }", "case.js", ct);
            ScriptFunction Function(string name) => (ScriptFunction)engine.Evaluate(name, cancellationToken: ct).Ref!;
            ScriptFunction f = Function("f"), g = Function("g");
            Compiler.CompilePending(f.Code);
            Compiler.CompilePending(g.Code);
            if (byHand)
            {
                int push = Array.FindIndex(f.Code.Ops, i => i.Op == Op.PushScope);
                Assert.True(push >= 0);
                OptData data = null!;

                // f up to having entered its block, or g with that compiled into it.
                JsValue[] Enter(Agent ag, JsValue x)
                {
                    Vm.Jit.FreeRecord(ag, f, Vm.Jit.FreeSloppyThis(f, default));
                    Env scope = Vm.Jit.FreePushScope(f.Env!, f.Code, f.Code.Ops[push].A);
                    var values = new JsValue[f.Code.NumLocals + 2];
                    for (int pc = 0; pc < push; pc++)
                    {
                        if (f.Code.Ops[pc].Op == Op.LoadArg && f.Code.Ops[pc + 1].Op is Op.StoreLocal or Op.StoreLocalChecked)
                        {
                            values[f.Code.Ops[pc + 1].A] = x;
                        }
                    }

                    values[^2] = x;
                    values[^1] = Vm.Jit.EnvValue(scope);
                    return values;
                }

                var inF = new DeoptFrame(f.Code, push + 1, f.Code.NumLocals, 0, 1, Env: true);
                FreeCode1 alone = (ag, fn, self, x) =>
                {
                    Vm.Jit.FreeCharge(ag, fn);
                    JsValue[] values = Enter(ag, x);
                    Vm.Jit.Deoptimize(ag, data, 0, values);
                    return Vm.Jit.Exit();
                };
                FreeCode1 around = (ag, fn, self, x) =>
                {
                    Vm.Jit.FreeCharge(ag, fn);
                    Act act = Vm.Jit.FreeRecord(ag, fn, Vm.Jit.FreeSloppyThis(fn, self));
                    act.Pc = Array.FindIndex(fn.Code.Ops, i => i.Op == Op.Call);
                    Vm.Jit.FreeCharge(ag, f);
                    var its = new JsValue[fn.Code.NumLocals + 1];
                    Array.Fill(its, x);
                    Vm.Jit.Deoptimize(ag, data, 0, [.. its, .. Enter(ag, x)]);
                    return Vm.Jit.Exit();
                };
                FreeCode1 method = inlined ? around : alone;
                var inG = new DeoptFrame(g.Code, Array.FindIndex(g.Code.Ops, i => i.Op == Op.Call), g.Code.NumLocals, 0, 1);
                data = new OptData(inlined ? g.Code : f.Code, method) { Points = [new(DeoptReason.Stress, inlined ? [inG, inF] : [inF])] };
                (inlined ? g : f).Code.Free = method;
            }

            return Outcome(engine, "[1, 2, 3].map(" + (inlined ? "g" : "f") + ").join()", ct) + Billed(engine, limits);
        }

        string interpreted = Run(byHand: false);
        Assert.StartsWith(inlined ? "value 302," : "value 301,", interpreted, StringComparison.Ordinal);
        Assert.Equal(interpreted, Run(byHand: true));
    }

    private static string Outcome(ScriptEngine engine, string source, CancellationToken ct)
    {
        try
        {
            return "value " + engine.ToDisplayString(engine.Evaluate(source, "case.js", ct));
        }
        catch (JsException e)
        {
            return "error " + e.Message + "\n" + (e.Report is null ? "" : DiagnosticRenderer.Render(e.Report));
        }
        catch (JsLimitException e)
        {
            return "limit " + e.Kind + " " + string.Join(" < ", e.Frames.Select(f => f.Function + " " + f.Position.Line + ":" + f.Position.Column));
        }
    }

    private static string Billed(ScriptEngine engine, EngineLimits limits) =>
        "\nbilled " + engine.AgentInternal.Allocated.ToString(CultureInfo.InvariantCulture)
        + "\nsteps " + (limits.Fuel - engine.AgentInternal.FuelRemaining).ToString(CultureInfo.InvariantCulture)
        + "\nlog " + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(engine.RecordLog.ToArray()));

    // Everything a host can see of a run and of its replay. deoptEvery below 0: interpreted.
    internal static string Run(string source, EngineLimits limits, int deoptEvery, out long forced)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        bool compiled = deoptEvery >= 0;
        var engine = new ScriptEngine(new ScriptEngineOptions
        {
            Limits = limits,
            CompileHotCode = compiled,
            CompileThreshold = compiled ? 1 : 0,
            HotThreshold = compiled ? 2 : 0,
            DeoptEvery = Math.Max(0, deoptEvery),
        });
        int cut = source.IndexOf(" var r = [0,", StringComparison.Ordinal);
        if (cut > 0)
        {
            engine.Evaluate(source[..cut], "case.js", ct);
            foreach (string name in (string[])["inner", "mid", "outer"])
            {
                engine.Evaluate(name, cancellationToken: ct);
            }
        }

        string outcome = Outcome(engine, cut > 0 ? source[cut..] : source, ct);
        forced = engine.AgentInternal.ForcedDeopts;
        outcome += Billed(engine, limits);

        ReplayResult replay = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Limits = limits }, ct);
        Assert.Null(replay.Divergence);
        return outcome;
    }
}

/// <summary>A method written by hand that takes the place of a frameless form, bound to its <see cref="OptData"/> as an emitted one is.</summary>
internal static class LeavingByHand
{
    internal static JsValue LeaveAtOnce(this OptData data, Agent ag, ScriptFunction fn, JsValue self, JsValue x)
    {
        Vm.Jit.FreeCharge(ag, fn);
        Vm.Jit.FreeRecord(ag, fn, Vm.Jit.FreeSloppyThis(fn, self));
        // Every local, operand and argument the point has is the one argument.
        var values = new JsValue[fn.Code.NumLocals + data.Points[0].Frames[0].Stack + 1];
        Array.Fill(values, x);
        Vm.Jit.Deoptimize(ag, data, 0, values);
        return Vm.Jit.Exit();
    }
}
