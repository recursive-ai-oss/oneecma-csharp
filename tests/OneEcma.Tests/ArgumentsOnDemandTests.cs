namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A function that only reads its arguments object, or passes it to <c>apply</c>, makes the object on demand. Both execution modes must
/// answer alike; friendly mode always makes the object.
/// </summary>
public class ArgumentsOnDemandTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Eval(string source, ExecutionMode mode)
    {
        var e = new ScriptEngine(new ScriptEngineOptions { Mode = mode });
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
    public void BothModesAgree(string source, string expected)
    {
        Assert.Equal(expected, Eval(source, ExecutionMode.Fast));
        Assert.Equal(expected, Eval(source, ExecutionMode.Friendly));
    }

    [Theory]
    [InlineData("function f() { var x = { a: 1, b: 2, c: 3 }; return Object.keys(x).join() + x.a + x.b + x.c; } f(); f()", "a,b,c123")]
    [InlineData("function f(v) { return { a: v, b: v, a: 'again', 1: 'one', ['c']: 3, __proto__: null, d: 4 }; } f(1); var o = f(2); Object.keys(o).join() + o.a + o.b + Object.getPrototypeOf(o)", "1,a,b,c,dagain2null")]
    [InlineData("var out = []; for (var i = 0; i < 3; i++) { var o = { __proto__: i === 1 ? { z: 'z' } : Object.prototype, k: i }; out.push(o.k + '' + o.z); } out.join()", "0undefined,1z,2undefined")]
    public void LiteralsFromOneSite(string source, string expected) => Assert.Equal(expected, Eval(source, ExecutionMode.Fast));
}
