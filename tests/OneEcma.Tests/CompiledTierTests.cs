namespace RecursiveAI.OneEcma.Tests;

/// <summary>Compiled code and the interpreter must be indistinguishable: results, errors and stacks, and where a limit stops a script.</summary>
public class CompiledTierTests
{
    private static readonly string[] Scripts =
    [
        "function fib(n) { return n < 2 ? n : fib(n - 1) + fib(n - 2); } fib(15)",
        "function f() { var s = 0; for (var i = 0; i < 200; i++) { for (var j = 0; j < 20; j++) { s = (s + i * j) % 1009; } } return s; } f()",
        "var s = ''; for (var i = 0; i < 100; i++) { s += i % 7 === 0 ? 'x' : i; } s",
        "function f() { var x; var n = x + 1; x = 2; for (var i = 0; i < 50; i++) { x += i; } return [n, x, typeof x]; } '' + f()",
        "function f(a) { var t = 0; for (var i = 0; i < a.length; i++) { t += a[i]; } return t; } f([1, 2, 3]) + f(['a', 'b']) + f([1n].map(Number))",
        "function V(x) { this.x = x; } V.prototype.add = function (o) { return new V(this.x + o.x); }; var v = new V(0); for (var i = 0; i < 100; i++) v = v.add(new V(i)); v.x",
        "function f(i) { return i > 40 ? null.x : i; } var t = 0; for (var i = 0; i < 100; i++) t += f(i); t",
        "function inner(o) { return o.a.b; } function outer(n) { for (var i = 0; i < n; i++) { inner(i < 30 ? { a: {} } : {}); } } outer(60)",
        "function f(n) { return f(n + 1) + 1; } f(0)",
        "function f(n) { try { return f(n + 1); } catch (e) { return n; } } function g(n) { return n === 0 ? 0 : 1 + g(n - 1); } [f(0), g(9000)].join()",
        "function thrower(i) { if (i === 25) { throw new Error('at ' + i); } return i; } function f() { for (var i = 0; i < 100; i++) thrower(i); } try { f(); } catch (e) { e.stack }",
        "function f() { var fs = []; for (let i = 0; i < 40; i++) { fs.push(() => i * 2); } return fs.reduce((a, g) => a + g(), 0); } f()",
        "function f() { let total = 0; for (let i = 0; i < 40; i++) { const sq = i * i; total += sq; } return total; } f()",
        "function f(a, b) { return a - b; } var r = 0; for (var i = 0; i < 60; i++) r = f(r, i < 50 ? 1 : 1n); r",
        "function f(n) { var s = 'a'; for (var i = 0; i < n; i++) s = s + s; return s.length; } f(40)",
        "var a = []; function f(x) { a.push({ x }); return a.length; } for (;;) f(a.length)",
        "function f() { var i = 0; while (true) { i = i + 1; } } f()",
        "function f() { var q = [3, 1, 2]; for (var k = 0; k < 30; k++) q.sort((x, y) => k % 2 ? x - y : y - x); return q.join(); } f()",
        "function f(o) { return o?.p ?? (o || 'none'); } var out = []; for (var i = 0; i < 30; i++) out.push(f(i % 3 === 0 ? null : i % 3 === 1 ? { p: i } : 0)); out.join()",
        "function f(x) { switch (x % 4) { case 0: return 'a'; case 1: return 'b'; default: return 'c'; } } var s = ''; for (var i = 0; i < 40; i++) s += f(i); s",
        "function t(x) { try { if (x % 3 === 0) null.p; return x; } catch (e) { return -1; } } function f() { var a = 1, b = 'b', s = 0; for (var i = 0; i < 40; i++) { s = s + a + t(i) + b.length; } return s + b; } f()",
        "function thr() { throw 1; } function mid() { var k = 5; thr(); return k; } function c(i) { var keep = i * 2, z = [i]; try { keep++; mid(); } catch (e) { return keep + z[0] + e; } } var s = 0; for (var i = 0; i < 30; i++) s += i + c(i); s",
        "function f(i) { var n = i, m = 0; try { try { m = n + 1; if (i % 2) throw m; } finally { m += 10; } } catch (e) { m += e; } return m + n; } var s = 0; for (var i = 0; i < 30; i++) s += f(i); s",
        "function f(o) { var out = ''; for (var k in o) { out += k; } for (const v of [o.a, o.b]) { out += v; } var { a, ...rest } = o; var [p, , q = 9] = [a, 2]; return out + p + q + Object.keys(rest); } var r; for (var i = 0; i < 20; i++) r = f({ a: i, b: 's' }); r",
        "function g(x) { if (x === 7) return; for (const y of x === 5 ? 5 : [x]) return y; } var out = []; try { for (var i = 0; i < 12; i++) out.push(g(i)); } catch (e) { out.push(e.message, e.stack); } out.join()",
        "function* gen() { yield 1; yield 2; } function f() { var t = 0, l = 100; for (var i = 0; i < 20; i++) { for (const x of gen()) { if (x === 2) break; t += x + l; } } return t; } f()",
        "function f(i, ...r) { var a = [i, i, i, i, i]; a.push(i, i); return [...a, , ...r].map(x => x).concat(a).length; } var t = 0; for (var i = 0; i < 60; i++) t += f(i, 1, 2); t",
        "function g() { return arguments.length + this.k; } function f(a) { var t = arguments.length; for (var i = 0; i < arguments.length; i++) t += arguments[i]; return t + g.apply({ k: a }, arguments) + arguments[9]; } var s = []; for (var i = 0; i < 40; i++) s.push(f(i, 2, 3)); s.join()",
        "function inner() { return arguments[0].x; } function outer() { return inner.apply(null, arguments); } var t = 0; for (var i = 0; i < 40; i++) t += outer(i < 30 ? { x: i } : undefined); t",
        "function f(o, i) { var s = typeof o + typeof i + typeof o.q; s += ('a' in o) + ',' + (i in [1, 2]); s += ~i + ~~(i + 0.5); var { a, b: { c } = {} } = o; for (var k in o) { for (var j in { x: 1, y: k }) { s += k + j; } } return s + a + c; } var r; for (var i = 0; i < 20; i++) r = f({ a: i, b: { c: 2 }, z: ~5n }, i); r",
        "function f(i) { var v = { type: 'li', key: i, props: { n: i, nested: { d: [i] } }, i }; return v.key + v.props.nested.d[0] + Object.keys(v).join(); } var t = ''; for (var i = 0; i < 60; i++) t = f(i); t",
        "function f(k, o) { return k in o; } var t = []; try { for (var i = 0; i < 40; i++) t.push(f('a', i < 30 ? { a: 1 } : 'str')); } catch (e) { t.push(e.message, e.stack); } t.join()",
        "function f(o) { var { a, b } = o; return a + b; } var t = []; try { for (var i = 0; i < 40; i++) t.push(f(i < 30 ? { a: i, b: 1 } : null)); } catch (e) { t.push(e.message, e.stack); } t.join()",
        "function f(x) { return ~x; } var t = []; try { for (var i = 0; i < 40; i++) t.push(f(i < 30 ? i : i < 35 ? 2n : Symbol())); } catch (e) { t.push(e.message); } t.join()",
        "function f(i) { return [() => i, () => this, () => () => arguments[0]]; } var t = []; for (var i = 0; i < 60; i++) t.push(f(i)); t[5][0]() + t[9][2]()() + typeof t[0][1]()",
        "class A {} class B extends A { constructor(i) { const a = () => this; super(); this.i = a() === this; } } function f(i) { return new B(i).i; } var t = 0; for (var i = 0; i < 60; i++) t += f(i); t",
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
    public void BothTiersAgreeUnderEveryBudget(int script)
    {
        foreach (long fuel in (long[])[1, 7, 53, 211, 1009, 20_000, 2_000_000])
        {
            Compare(Scripts[script], new EngineLimits { Fuel = fuel, MaxAllocatedBytes = 4 << 20 });
        }

        foreach (long bytes in (long[])[600, 3_000, 9_000, 40_000, 250_000])
        {
            Compare(Scripts[script], new EngineLimits { Fuel = 2_000_000, MaxAllocatedBytes = bytes });
        }
    }

    private static void Compare(string source, EngineLimits limits)
    {
        string interpreted = Run(source, limits, compileAfter: 0);
        foreach (int threshold in (int[])[1, 3, 17])
        {
            Assert.Equal(interpreted, Run(source, limits, threshold));
        }
    }

    // Everything a host can see of a run: the value or error with its report (which holds the position), and the bytes billed.
    private static string Run(string source, EngineLimits limits, int compileAfter)
    {
        ScriptEngine? engine = null;
        string outcome;
        try
        {
            engine = new ScriptEngine(new ScriptEngineOptions { Limits = limits, CompileHotCode = compileAfter > 0, CompileThreshold = compileAfter });
            outcome = engine.Evaluate(source).ToString();
        }
        catch (JsException e)
        {
            outcome = "error " + e.Report;
        }
        catch (JsLimitException e)
        {
            outcome = "limit " + e.Kind + " " + e.Report;
        }

        return outcome + "\nbilled " + engine?.AgentInternal.Allocated;
    }
}
