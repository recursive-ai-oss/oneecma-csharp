using System.Globalization;
using RecursiveAI.OneEcma.Diagnostics;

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
        "function forever(n) { return forever(n + 1) + 1; } try { forever(0) } catch (e) { e.stack }",
    };

    [Theory]
    [MemberData(nameof(Scripts))]
    public void LeavingCompiledCodeAnywhereChangesNothing(string source)
    {
        var limits = new EngineLimits();
        string interpreted = Run(source, limits, deoptEvery: -1, out _);
        foreach (int every in (int[])[1, 2, 5, 23])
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

    [Theory]
    [InlineData("function inner(a, b) { var s = a + b; if (s > 5) { throw new Error('big ' + s); } return s * 2; }", 1)]
    [InlineData("function inner(a, b) { var s = a + b; if (s > 5) { throw new Error('big ' + s); } return s * 2; }", 9)]
    [InlineData("function inner(a, b) { var s = a + b; return arguments.length + s + new Error('at').stack; }", 9)]
    public void AnActivationThatIsPartOfAMethodGetsItsFrame(string inner, int x)
    {
        string source = inner + " function outer(x) { try { return inner(x, 1) + 100; } catch (e) { return e.stack; } } outer(" + x.ToString(CultureInfo.InvariantCulture) + ")";

        // Where to leave inner: before anything, and after its first statement.
        var limits = new EngineLimits();
        string interpreted = RunInlined(source, x, leave: null, limits);
        Assert.Equal(interpreted, RunInlined(source, x, leave: false, limits));
        Assert.Equal(interpreted, RunInlined(source, x, leave: true, limits));
    }

    // outer as a method with inner compiled into it: outer up to the call by hand, the call's prologue, then out in the middle of inner.
    private static string RunInlined(string source, int x, bool? leave, EngineLimits limits)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = limits, CompileThreshold = int.MaxValue });
        CancellationToken ct = TestContext.Current.CancellationToken;
        int cut = source.LastIndexOf(" outer(", StringComparison.Ordinal);
        engine.Evaluate(source[..cut], "setup.js", ct);
        ScriptFunction Function(string name) => (ScriptFunction)engine.Evaluate(name, cancellationToken: ct).Ref!;
        ScriptFunction inner = Function("inner"), outer = Function("outer");
        int taken = 0;
        Compiler.CompilePending(outer.Code);
        Compiler.CompilePending(inner.Code);
        CompiledCode byHand = (ag, f, entry) =>
        {
            if (entry != 0)
            {
                return Vm.Jit.Exit();
            }

            taken++;
            Instr[] ops = f.Code.Ops;
            int call = Array.FindIndex(ops, i => i.Op == Op.Call);
            int tried = Array.FindIndex(ops, i => i.Op == Op.TryEnter);
            JsValue argument = f.ArgArr![f.ArgOff];

            // outer's frame as at the call: the callee, this and the arguments above the stack pointer.
            (f.Handlers ??= []).Add(new Handler { Pc = ops[tried].A, Sp = f.Code.NumLocals, Env = f.Env });
            f.Pc = call;
            f.Sp = f.Code.NumLocals;

            // The call, as far as a call without a frame goes.
            Vm.Jit.FreeCharge(ag, inner);
            JsValue self = Vm.Jit.FreeSloppyThis(inner, default);
            Vm.Jit.FreeRecord(ag, inner, self);

            // Out, in inner.
            int pc = 0;
            if (leave == true)
            {
                int added = Array.FindIndex(inner.Code.Ops, i => i.Op == Op.Add);
                pc = Array.FindIndex(inner.Code.Ops, added, i => i.Op is Op.StoreLocal or Op.StoreLocalChecked or Op.StoreSlot or Op.StoreSlotChecked or Op.InitSlot) + 1;
                Assert.True(pc > 0);
            }

            Frame made = Vm.Jit.DeoptInlined(ag, f, null, null, pc, inner.Code.NumLocals);
            JsValue[] args = Vm.Jit.DeoptArgs(made, 2);
            args[0] = argument;
            args[1] = JsValue.FromNumber(1);
            if (leave == true)
            {
                Instr store = inner.Code.Ops[pc - 1];
                JsValue sum = JsValue.FromNumber(argument.Num + 1);
                if (store.Op is Op.StoreLocal or Op.StoreLocalChecked)
                {
                    made.Stack[store.A] = sum;
                }
                else
                {
                    Assert.Fail("s is expected in a local");
                }
            }

            return Vm.Jit.Exit();
        };

        if (leave is not null)
        {
            outer.Code.Compiled = byHand;
        }

        string result = Outcome(engine, source[cut..], ct) + Billed(engine, limits);
        Assert.Equal(leave is null ? 0 : 1, taken);
        return result;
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
    private static string Run(string source, EngineLimits limits, int deoptEvery, out long forced)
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
        string outcome = Outcome(engine, source, ct);
        forced = engine.AgentInternal.ForcedDeopts;
        outcome += Billed(engine, limits);

        ReplayResult replay = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Limits = limits }, ct);
        Assert.Null(replay.Divergence);
        return outcome;
    }
}
