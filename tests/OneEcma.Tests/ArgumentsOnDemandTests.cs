namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A function makes its arguments object only when it asks for more than a length, an element or <c>apply</c>. Both execution modes and
/// compiled code must answer alike; friendly mode always makes the object on entry.
/// </summary>
public class ArgumentsOnDemandTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Eval(string source, ExecutionMode mode, int compileAfter = 0)
    {
        var e = new ScriptEngine(new ScriptEngineOptions { Mode = mode, CompileHotCode = compileAfter > 0, CompileThreshold = compileAfter });
        return e.ToDisplayString(e.Evaluate(source, "t.js", Ct));
    }

    [Theory]
    [InlineData("function f() { return arguments.length + ':' + arguments[0] + arguments[1] + arguments[2]; } f(1, 2)", "2:12undefined")]
    [InlineData("function f(a, b) { a = 'A'; var i = 1; return [arguments[0], arguments[i], arguments[2], a, b].join(); } f(1, 2, 3)", "A,2,3,A,2")]
    [InlineData("function f(a) { a = 'A'; return [arguments[0], arguments[1], a].join(); } f()", ",,A")]
    [InlineData("function f(a, a) { a = 'A'; return [arguments[0], arguments[1]].join(); } f(1, 2)", "1,A")]
    [InlineData("function f(a) { 'use strict'; a = 'A'; return arguments[0]; } f(1)", "1")]
    [InlineData("function f(a) { var g = () => { a = 'by closure'; }; g(); return arguments[0]; } f(1)", "by closure")]
    [InlineData("function f() { return [arguments['0'], arguments['length'], typeof arguments['callee'], arguments[-1], arguments[0.5]].join(); } f(7)", "7,1,function,,")]
    [InlineData("Object.prototype[3] = 'inherited'; function f() { return arguments[3]; } f(1)", "inherited")]
    // A getter on a prototype receives the object, keeps it and changes it: later reads see the change.
    [InlineData("var seen; Object.defineProperty(Object.prototype, 9, { get() { seen = this; this[0] = 'changed'; return 'got'; } }); function f(a) { var x = arguments[9]; return [x, arguments[0], a, arguments.length, seen.length].join(); } f(1)", "got,changed,changed,1,1")]
    [InlineData("function g(x, y) { return [this.k, x, y, arguments.length].join(); } function f() { return g.apply({ k: 'K' }, arguments); } f(1, 2)", "K,1,2,2")]
    [InlineData("function g(x, y) { return [x, y].join(); } function f(a, b) { b = 'B'; return g.apply(null, arguments); } f(1, 2)", "1,B")]
    [InlineData("var kept; var o = { apply(t, a) { kept = a; a[0] = 'mine'; return 'user apply'; } }; function f(p) { var r = o.apply(null, arguments); return [r, p, arguments[0], kept.length].join(); } f(1)", "user apply,mine,mine,1")]
    [InlineData("function f() { return Math.max.apply(Math, arguments) + Array.prototype.push.apply([], arguments); } f(3, 9, 2)", "12")]
    [InlineData("var p = new Proxy(function () {}, { apply(t, self, args) { return args.join('+'); } }); function f() { return p.apply(null, arguments); } f(1, 2)", "1+2")]
    [InlineData("function f() { return arguments.apply; } String(f())", "undefined")]
    [InlineData("function f() { var o = arguments[0]; return o.m(); } f({ m() { return 'called'; } })", "called")]
    [InlineData("function f() { try { arguments[0].x; } catch (e) { return e.message; } } f()", "Cannot read properties of undefined (reading 'x')")]
    [InlineData("function f() { return arguments[0](); } f(function () { return this.length; })", "1")]
    [InlineData("function f() { [arguments[0]] = ['d']; ({ a: arguments[1] } = { a: 'e' }); for (arguments[2] of ['g']) {} delete arguments[3]; arguments[4]++; return [].slice.call(arguments).join(); } f(1, 2, 3, 4, 5)", "d,e,g,,6")]
    [InlineData("function count() { return arguments.length; } function f() { return count.apply(null, arguments); } var s = 0; for (var i = 0; i < 100; i++) s += f(1, 2, 3) + f(); s", "300")]
    // The object made after entry: parameters written before are seen through the mapping, and writes go both ways.
    [InlineData("function f(a, b) { a = 'A'; var x = arguments; x[1] = 'B'; var seen = [x[0], b]; a = 'A2'; b = 'B2'; return seen.concat(x[0], x[1], arguments[0], arguments === x).join(); } f(1, 2)", "A,B,A2,B2,A2,true")]
    [InlineData("function f(a, b) { 'use strict'; a = 'A'; var x = arguments; x[1] = 'B'; return [x[0], b, x[1], x === arguments].join(); } f(1, 2)", "1,2,B,true")]
    [InlineData("function f(a, b) { a = 'A'; var x = arguments; b = 'B'; return [x[0], x[1], x.length, b].join(); } f(1)", "A,,1,B")]
    [InlineData("function f() { return arguments; } var x = f(1, 2), y = f(3); [x.length, x[0], x[1], y.length, y[0], x === y, Object.prototype.toString.call(x)].join()", "2,1,2,1,3,false,[object Arguments]")]
    [InlineData("function f(a) { var x = arguments; return function () { x[0]++; return a + x[0]; }; } var g = f(1); g(); g()", "6")]
    [InlineData("function f(a) { var g = function () { return a; }; var x = arguments; x[0] = 'new'; return g; } f('old')()", "new")]
    [InlineData("function f(a) { return () => [arguments[0], a, arguments.length].join(); } f(7)()", "7,7,1")]
    [InlineData("function f(a) { return eval('arguments[0] = 2; a'); } f(1)", "2")]
    [InlineData("function f(a) { delete arguments[0]; a = 'A'; return [arguments[0], 0 in arguments, arguments.length].join(); } f(1)", ",false,1")]
    [InlineData("function f(a) { arguments[2] = 'c'; arguments.length = 3; return [a, arguments.length, Array.prototype.join.call(arguments, '')].join(); } f('a', 'b')", "a,3,abc")]
    // A block function named "arguments" assigns to the binding when it is evaluated (B.3.2.1).
    [InlineData("function f(a) { var n = arguments.length, x = arguments[0]; { function arguments() {} } return [n, x, typeof arguments, arguments.length, arguments[0]].join(); } f('p', 'q')", "2,p,function,0,")]
    [InlineData("function g() { return arguments.length; } function f(run) { if (run) { function arguments() {} } return g.apply(null, arguments); } [f(true, 2), f(false, 2)].join()", "0,2")]
    [InlineData("function f(a) { Object.defineProperty(arguments, 0, { value: 'd', writable: false }); a = 'A'; return [a, arguments[0]].join(); } f(1)", "A,d")]
    [InlineData("function f() { var s = ''; for (var v of arguments) s += v; var [p, q] = arguments; return [s, [...arguments].length, p + q, Math.max(...arguments)].join(); } f(1, 2, 3)", "123,3,3,3")]
    [InlineData("function f() { return [arguments.callee === f, typeof arguments, Object.keys(arguments).join(''), JSON.stringify(arguments)].join(); } f(4)", "true,object,0,{\"0\":4}")]
    [InlineData("function f() { 'use strict'; try { return arguments.callee; } catch (e) { return e.constructor.name; } } f()", "TypeError")]
    [InlineData("function f() { return arguments.length > 2 && [].slice.call(arguments, 2).join(); } [f(1), f(1, 2), f(1, 2, 3, 4)].join(';')", "false;false;3,4")]
    [InlineData("function f(a) { var n = arguments.length; arguments = 'other'; return [n, arguments, arguments.length, arguments[0], a].join(); } f(1)", "1,other,5,o,1")]
    [InlineData("function f() { var x = arguments[0]; return [x, arguments?.length, arguments?.[1], arguments.length.toString()].join(); } f(1, 2)", "1,2,2,2")]
    [InlineData("function f(a) { var o = [arguments[(arguments[0] = 'k', 0)], arguments[(arguments, 0)], a]; return o.join(); } f(1)", "k,k,k")]
    [InlineData("function g() { return [].slice.call(arguments).join(''); } function f(a) { var x = arguments; a = 9; return g.apply(null, arguments) + g.apply(x, x) + g.apply(arguments, arguments); } f(1, 2)", "929292")]
    [InlineData("var kept = []; function f(n) { if (n > 0) f(n - 1); kept.push(arguments); return arguments.length; } f(3, 'x'); kept.map(function (k) { return k[0] + ':' + k[1]; }).join()", "0:undefined,1:undefined,2:undefined,3:x")]
    [InlineData("[[1, 2]].map(function () { var s = arguments; [9].map(function () { return arguments; }); return s[0] + ':' + s[1] + ':' + s.length; }).join()", "1,2:0:3")]
    public void BothModesAgree(string source, string expected)
    {
        Assert.Equal(expected, Eval(source, ExecutionMode.Fast));
        Assert.Equal(expected, Eval(source, ExecutionMode.Friendly));
        Assert.Equal(expected, Eval(source, ExecutionMode.Fast, compileAfter: 1));
    }

    // The object is billed on entry whether or not it is ever made, so every budget ends all three runs at the same place.
    [Theory]
    [InlineData("var kept = []; function f(a) { if (arguments.length > 2) kept.push([].slice.call(arguments, 2)); else if (arguments.length > 1) kept.push(arguments); return a; } for (var i = 0; i < 200; i++) { f(i); f(i, 1); f(i, 1, 2, 3); } kept.length")]
    // The parameters' environment is reused by calls that make no object, and billed to each of them as if it were held.
    [InlineData("var n = 0; function f(a, b) { n += arguments.length; return a; } for (var i = 0; i < 600; i++) f(i, 1); n")]
    // A closure that holds it, and an object made after that, pay for it no second time.
    [InlineData("var kept = []; function f(a) { if (arguments.length > 1) { let k = a; kept.push(() => k + a, function () { return a; }); if (a % 2) kept.push(arguments); } return arguments[0]; } for (var i = 0; i < 300; i++) { f(i); f(i, 1); } kept.length")]
    public void EveryModeBillsAlike(string source)
    {
        foreach (long bytes in (long[])[2_000, 20_000, 100_000, 180_000, 1 << 20])
        {
            var limits = new EngineLimits { MaxAllocatedBytes = bytes };
            string friendly = Billed(source, limits, ExecutionMode.Friendly, 0);
            Assert.Equal(friendly, Billed(source, limits, ExecutionMode.Fast, 0));
            Assert.Equal(friendly, Billed(source, limits, ExecutionMode.Fast, 1));
        }
    }

    // Whatever outlives a call keeps its own parameters while the calls around it reuse environments.
    [Theory]
    [InlineData("var kept = []; function f(a, b) { var n = arguments.length; if (a % 3 == 0) kept.push(arguments); else if (a % 3 == 1) kept.push(function () { return b; }); return n + arguments[0]; } for (var i = 0; i < 12; i++) f(i, 'b' + i); kept.map(function (k) { return typeof k == 'function' ? k() : k[0] + k[1]; }).join()", "0b0,b1,3b3,b4,6b6,b7,9b9,b10")]
    [InlineData("var x; function f(a) { if (a == 'keep') { x = arguments; a = 'changed'; } return arguments.length; } f('keep'); for (var i = 0; i < 50; i++) f(i); x[0]", "changed")]
    [InlineData("var x; function f(a, deeper) { var n = arguments.length; if (deeper) { f('inner'); x = arguments; a = 'later'; } return arguments[0]; } var r = [f('outer', true)]; for (var i = 0; i < 50; i++) f(i); r.concat(x[0], x.length).join()", "later,later,2")]
    public void HeldEnvironmentsAreNotReused(string source, string expected) => BothModesAgree(source, expected);

    [Theory]
    [InlineData("function f(a) { return arguments.length; }")]
    [InlineData("function f(a) { return arguments[0]; }")]
    [InlineData("function g() {} function f(a) { return g.apply(null, arguments); }")]
    public void ReadingWithoutTheObjectAllocatesNoEnvironment(string function)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = false });
        engine.Evaluate(function + " function run() { for (var i = 0; i < 1000; i++) f(i); }", "t.js", Ct);
        engine.Evaluate("run()", "t.js", Ct);
        long before = GC.GetAllocatedBytesForCurrentThread();
        engine.Evaluate("run()", "t.js", Ct);
        long perCall = (GC.GetAllocatedBytesForCurrentThread() - before) / 1000;
        // `apply` copies the arguments into a list; an environment on top of that would be another 90 bytes or so.
        Assert.InRange(perCall, 0, function.Contains("apply", StringComparison.Ordinal) ? 60 : 20);
    }

    private static string Billed(string source, EngineLimits limits, ExecutionMode mode, int compileAfter)
    {
        ScriptEngine? engine = null;
        string outcome;
        try
        {
            engine = new ScriptEngine(new ScriptEngineOptions { Mode = mode, Limits = limits, CompileHotCode = compileAfter > 0, CompileThreshold = compileAfter });
            outcome = engine.Evaluate(source, "t.js", Ct).ToString();
        }
        catch (JsLimitException e)
        {
            outcome = "limit " + e.Kind + " " + e.Report;
        }

        return outcome + "\nbilled " + engine?.AgentInternal.Allocated;
    }

    [Theory]
    [InlineData("function f() { var x = { a: 1, b: 2, c: 3 }; return Object.keys(x).join() + x.a + x.b + x.c; } f(); f()", "a,b,c123")]
    [InlineData("function f(v) { return { a: v, b: v, a: 'again', 1: 'one', ['c']: 3, __proto__: null, d: 4 }; } f(1); var o = f(2); Object.keys(o).join() + o.a + o.b + Object.getPrototypeOf(o)", "1,a,b,c,dagain2null")]
    [InlineData("var out = []; for (var i = 0; i < 3; i++) { var o = { __proto__: i === 1 ? { z: 'z' } : Object.prototype, k: i }; out.push(o.k + '' + o.z); } out.join()", "0undefined,1z,2undefined")]
    public void LiteralsFromOneSite(string source, string expected) => Assert.Equal(expected, Eval(source, ExecutionMode.Fast));
}
