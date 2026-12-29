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
        "var s = Symbol('k'); function f(i) { var o = { a: i, b: [i], [s]: i, get c() { if (i === 33) null.p; return this.a + 1; }, 2: 'two' }; var k = 'b'; var { a, [k]: b, ...rest } = o; return a + b.length + Object.keys(rest) + rest.c + rest[s]; } var t = []; try { for (var i = 0; i < 40; i++) t.push(f(i)); } catch (e) { t.push(e.message, e.stack); } t.join()",
        "function f(n, v) { var t = n + 0.5, u = n * 2; var { length, ...r } = v; return t + u + length + Object.values(r).join(''); } function g({ x, ...y }) { return x + JSON.stringify(y); } var t = []; try { for (var i = 0; i < 40; i++) t.push(f(i, i % 2 ? 'ab' : [i, i]), g(i < 35 ? { x: i, y: i + 1 } : i < 37 ? new Proxy({ x: 1, z: 2 }, {}) : null)); } catch (e) { t.push(e.message, e.stack); } t.join()",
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
        // Functions called from native code (callbacks, getters, call): a compiled one is entered without the interpreter loop.
        "var o = { get p() { return this.q.r; }, q: { r: 1 } }; var t = []; try { for (var i = 0; i < 40; i++) { if (i === 30) o.q = null; t.push(o.p); } } catch (e) { t.push(e.message, e.stack); } t.join()",
        "function cb(x) { try { if (x % 3 === 0) null.p; return x; } catch (e) { return -x; } finally { x++; } } var a = []; for (var i = 0; i < 30; i++) a.push(i); a.map(cb).map(cb).join()",
        "function thr(x) { if (x > 20) throw new Error('at ' + x); return x; } var t = []; for (var k = 0; k < 2; k++) { try { [1, 2, 25, 3].forEach(function each(x) { t.push(thr(x + k)); }); } catch (e) { t.push(e.stack); } } t.join()",
        "var n = 0; function late(x) { return x + 1; } function cb(x) { return x < 25 ? x : late(x) + inner(x); } function inner(x) { var s = 0; for (var i = 0; i < 3; i++) s += x; return s; } var a = []; for (var i = 0; i < 40; i++) a.push(i); String(a.map(cb))",
        "function thr(x) { if (x === 33) null.p; return x; } function cb(x) { return thr(x) + 1; } function g(x) { try { return cb.call(null, x); } catch (e) { return e.stack; } } var t = []; for (var i = 0; i < 40; i++) t.push(g(i)); t.join()",
        "function down(n) { return n === 0 ? 0 : 1 + [n - 1].map(down1)[0]; } function down1(n) { return down(n); } var t = []; for (var i = 0; i < 20; i++) t.push(down(5)); try { t.push(down(5000)); } catch (e) { t.push(e.message); } t.join()",
        "function rec(n) { return n === 0 ? 0 : rec.call(null, n - 1); } var o = { get d() { return deep(0); } }; function deep(n) { return deep(n + 1) + 1; } var t = []; for (var i = 0; i < 20; i++) t.push(rec(3)); try { o.d } catch (e) { t.push(e.message, e.stack.length) } t.join()",
        "async function af(x) { await x; if (x === 3) throw x; return x; } function cb(x) { return af(x); } var out = []; [1, 2, 3].map(cb).forEach(p => p.then(v => out.push(v), e => out.push('r' + e))); out",
        "var g = 0; let h = 0; const k = 1; function f(i) { 'use strict'; g = i; h += i; if (i === 30) Object.defineProperty(globalThis, 'g2', { value: 1 }); if (i > 30) g2 = i; } var t = []; try { for (var i = 0; i < 40; i++) f(i); } catch (e) { t.push(e.message, e.stack); } [g, h, t].join()",
        "class A { constructor(x) { this.x = x; } } class B extends A { constructor(x) { this.y = x; super(x); } } var t = []; for (var i = 0; i < 30; i++) { try { new B(i); } catch (e) { t.push(e.stack); } } t.join()",
        "class A {} class B extends A { constructor(i) { super(); if (i % 3 === 0) super(); this.i = i; } } var t = []; for (var i = 0; i < 30; i++) { try { t.push(new B(i).i); } catch (e) { t.push(e.stack); } } t.join()",
        "class A {} class B extends A { constructor(i) { if (i < 20) super(); if (i % 4 === 1) return {r: i}; if (i % 4 === 2) return i; if (i % 4 === 3) return undefined; } } var t = []; for (var i = 0; i < 30; i++) { try { t.push(Object.keys(new B(i))); } catch (e) { t.push(e.stack); } } t.join()",
        "class A { constructor() { this.n = new.target.name; } } class B extends A { #p = 1; q = this.#p + 1; constructor(...r) { try { super(...r); } finally { this.done = true; } } get p() { return this.#p; } set p(v) { this.#p = v; } has(o) { return #p in o; } } var t = []; for (var i = 0; i < 30; i++) { const b = new B(); b.p += i; t.push(b.n, b.p, b.q, b.has(b), b.has({}), Reflect.construct(B, [], A).constructor.name); try { b.has.call(b, 1); } catch (e) { t.push(e.stack); } } t.join()",
        "class A { m(x) { return x + 1; } get v() { return this.k; } set v(n) { this.k = n; } } class B extends A { m(x) { const k = 'm'; return super.m(x) + super[k](x) + super['m'].call(this, x); } w(i) { super.v = i; super.v += 2; super['v'] += 3; super.v ||= 9; return super.v; } } var o = new B(), t = []; for (var i = 0; i < 40; i++) t.push(o.m(i), o.w(i)); Object.setPrototypeOf(B.prototype, null); try { o.m(1); } catch (e) { t.push(e.stack); } t.join()",
        "class E extends Error {} class R extends Array {} class M extends Map { constructor(k) { super(); this.set(k, 1); } } class P extends Promise {} var t = []; for (var i = 0; i < 30; i++) { t.push(new E('x' + i).message, new R(1, 2, i).length, new M(i).size, new P(r => r(i)) instanceof P); } t.join()",
        "class A { constructor(i) { if (i > 25) null.p; } } class B extends A { constructor(i) { try { super(i); } catch (e) { super(0); this.e = e.stack; } } } var t = []; for (var i = 0; i < 40; i++) t.push(new B(i).e); t.join()",
        "class A { constructor(n) { if (n > 0) this.next = new B(n - 1); } } class B extends A {} var t = []; for (var i = 0; i < 20; i++) t.push(typeof new B(5).next); try { new B(5000); } catch (e) { t.push(e.message); } t.join()",
        "class A {} class B extends A { constructor() { super(); } } var t = []; for (var i = 0; i < 20; i++) t.push(new B() instanceof A); Object.setPrototypeOf(B, {}); try { new B(); } catch (e) { t.push(e.stack); } Object.setPrototypeOf(B, function () { return { other: 1 }; }); t.push(new B().other); t.join()",
        "class A { get g() { return this.v; } set g(x) { this.v = x; } } class B extends A { #p = 0; m(i) { this.v = i % 3 === 0 ? 0 : i % 3 === 1 ? null : i; var k = 'g'; var d = (super[k] ||= 5); var e = (super[k] &&= d + 1); var n = (super[k] ??= 7); super[k] ||= 9; super.g ||= 2; this.#p ||= i; this.#p &&= this.#p + 1; this.#p ??= 3; var r = [super[k] ||= 1, super[k] &&= 2, super[k] ??= 3, super.g ||= 4, this.#p ||= 6, [super[k] ||= super[k] &&= 8]]; try { r.push(super[k] ||= null.x, f(super[k] ??= 4, super[k] ||= 5)); } catch (x) { r.push(x.message); } function f(a, b) { return a + b; } return [d, e, n, f(super[k] ||= 1, super[k] &&= 6), r].join(); } } var o = new B(), t = []; for (var i = 0; i < 30; i++) t.push(o.m(i)); t.join(';')",
        "class P { constructor(...a) { this.a = a.join(); } } class Q { constructor() { this.a = 'Q'; } } function f(x) { return x; } class C extends P { constructor(o) { super(f(o.v), o.v); } } class D extends P { constructor(...r) { super(...r); } } var t = []; for (var i = 0; i < 30; i++) t.push(new C({ v: i }).a, new D(i, 2).a); t.push(new C({ get v() { Object.setPrototypeOf(C, Q); return 9; } }).a, new C({ v: 1 }).a); Object.setPrototypeOf(C, {}); try { new C({ v: 1 }); } catch (e) { t.push(e.stack); } t.join()",
        // A method and a derived constructor too large for one compiled method: each is compiled as several, over ranges of its bytecode.
        LongFunctions,
        LongTry,
        LongLoop,
        LongScript,
        LongTypeof,
    ];

    /// <summary>
    /// A class whose method and constructor are each cut into several compiled methods (Jit/SplitCode.cs), with what has to survive a
    /// jump from one to the next: locals, operands, a scope a closure holds, handlers, loops, <c>super</c> and a private field.
    /// </summary>
    internal static string LongFunctions
    {
        get
        {
            var method = new System.Text.StringBuilder();
            var constructor = new System.Text.StringBuilder();
            for (int k = 0; k < 60; k++)
            {
                method.Append($"if ((i + j) % 5 === {k % 5}) {{ s += o.a + super.m({k}) + this.#p; t += f({k}); }} else {{ try {{ if (i + j === {k}) null.p; n++; }} catch (e) {{ s -= e.message.length; }} }} ");
                constructor.Append($"if (i % 4 === {k % 4}) {{ s += o.a + f({k}).length; }} else {{ t += f(i + {k}); }} ");
            }

            return "function f(x) { return x % 3 ? '' : String(x % 10); } class A { constructor(k) { this.k = k; } m(x) { return x + this.k; } } "
                + "class B extends A { #p = 2; constructor(i, o) { var s = 0, t = ''; " + constructor + "super(s + i); " + constructor + "this.r = s + '|' + t + '|' + this.#p + super.m(1); } "
                + "big(i, o) { var s = 0, t = '', n = 0; for (let j = 0; j < 2; j++) { const g = () => j + n; " + method + "s += g(); } for (var k in o) { t += k; } return s + '|' + t + '|' + n; } } "
                + "var out = []; for (var i = 0; i < 12; i++) { var b = new B(i, { a: i, b: 'x' }); out.push(b.r, b.big(i, { a: 1, q: 2 })); } out.join()";
        }
    }

    /// <summary>
    /// A function cut inside a <c>try</c> block whose <c>catch</c> reads a local that nothing after the cut reads. The method entered at
    /// the cut holds nothing of that local, and it leaves for the interpreter (the call of a generator function) before the throw:
    /// what the frame holds of the local must still be there for the handler.
    /// </summary>
    internal static string LongTry
    {
        get
        {
            var blocks = new System.Text.StringBuilder();
            for (int k = 0; k < 60; k++)
            {
                blocks.Append($"if (i % 5 === {k % 5}) {{ s += o.a + f({k}).length; }} else {{ t += f(i + {k}); }} ");
            }

            return "function f(x) { return x % 3 ? '' : String(x % 10); } function* cold(i) { yield i; } "
                + "function wide(i, o) { var keep = 'k' + i, s = 0, t = ''; try { " + blocks + "if (i < 0) keep = 'never'; s += cold(i).next().value; if (i % 4 === 1) null.p; } catch (e) { return keep + s; } return s + t; } "
                + "var out = []; for (var i = 0; i < 12; i++) out.push(wide(i, { a: i })); out.join()";
        }
    }

    /// <summary>
    /// A function cut inside a <c>for-of</c> loop, which keeps its iterator among the operands, and whose last statements leave
    /// constants where those operands were: the jump back to the loop from the last method must store the operands themselves.
    /// <see cref="LongScript"/> is the same loop as the code of a script.
    /// </summary>
    internal static string LongLoop
    {
        get
        {
            var blocks = new System.Text.StringBuilder();
            for (int k = 0; k < 60; k++)
            {
                blocks.Append($"if ((a + b) % 5 === {k % 5}) {{ s += o.a + f({k}).length; }} else {{ t += f(a + {k}); }} ");
            }

            return "function f(x) { return x % 3 ? '' : String(x % 10); } function g(x) { return x; } var out = []; "
                + "function loop(list, o) { var s = 0, t = '', u; for (const [a, b] of list) { " + blocks + "} g(1); u = void 0; out.push(s + '|' + t); return null; } "
                + "for (var i = 0; i < 12; i++) loop([[i, 1], [2, i], [3, 4]], { a: i }); out.join()";
        }
    }

    private static string LongScript
    {
        get
        {
            var blocks = new System.Text.StringBuilder();
            for (int k = 0; k < 60; k++)
            {
                blocks.Append($"if ((a + b) % 5 === {k % 5}) {{ s += f({k}).length; }} else {{ t += f(a + {k}); }} ");
            }

            return "function f(x) { return x % 3 ? '' : String(x % 10); } var s = 0, t = ''; "
                + "for (const [a, b] of [[1, 2], [3, 4], [5, 6], [7, 8], [9, 10], [11, 12]]) { " + blocks + "} s + '|' + t";
        }
    }

    /// <summary>
    /// A function whose cheapest cut is between <c>typeof</c> and the literal it is compared with, which are translated as one
    /// instruction where a method holds both: the loop after them is expensive to cut, the statements before them are not enough
    /// for a method of their own.
    /// </summary>
    private static string LongTypeof =>
        "function probe(o) { var s = 0; " + string.Concat(Enumerable.Repeat("s += o.x; ", 60)) + "if (typeof o === \"object\") do { "
        + string.Concat(Enumerable.Repeat("s += o.x; ", 208)) + "} while (s < 0); return \"\" + s; } "
        + "var out = []; for (var i = 0; i < 12; i++) out.push(probe({ x: i })); out.join()";

    [Theory]
    [InlineData("LongFunctions", "B", "B.prototype.big")]
    [InlineData("LongTry", "wide")]
    [InlineData("LongLoop", "loop")]
    [InlineData("LongScript")]
    [InlineData("LongTypeof", "probe")]
    public void AFunctionTooLargeForOneMethodIsCompiledAsSeveral(string script, params string[] functions)
    {
        string source = script == "LongTry" ? LongTry : script == "LongLoop" ? LongLoop : script == "LongScript" ? LongScript
            : script == "LongTypeof" ? LongTypeof : LongFunctions;
        var ct = TestContext.Current.CancellationToken;
        var interpreted = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = false });
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = true, CompileThreshold = 1 });

        Assert.Equal(interpreted.Evaluate(source, cancellationToken: ct).ToString(), engine.Evaluate(source, cancellationToken: ct).ToString());
        foreach (string name in functions)
        {
            var function = (ScriptFunction)engine.Evaluate(name, cancellationToken: ct).Ref!;
            Assert.IsType<Jit.SplitCode>(function.Code.Compiled?.Target);
        }
    }

    // The second engine's threshold is out of reach, so compiled code it has can only be what the first one made.
    [Theory]
    [InlineData("function adopted(a, b) { return a * b + 3141; } var t = 0; for (var i = 0; i < 40; i++) t += adopted(i, 2); t")]
    [InlineData("function adopted(a) { return Array.isArray(a) ? 2718 : 1; } var t = 0; for (var i = 0; i < 80; i++) t += adopted(i % 2 ? [] : i); t")]
    public void CodeCompiledBeforeIsTakenUpLongBeforeTheThreshold(string source)
    {
        var ct = TestContext.Current.CancellationToken;
        var first = new ScriptEngine(new ScriptEngineOptions { CompileThreshold = 30 });
        var second = new ScriptEngine(new ScriptEngineOptions { CompileThreshold = 1_000_000 });

        string expected = first.Evaluate(source, cancellationToken: ct).ToString();
        Assert.Equal(expected, second.Evaluate(source, cancellationToken: ct).ToString());

        var function = (ScriptFunction)second.Evaluate("adopted", cancellationToken: ct).Ref!;
        Assert.NotNull(function.Code.Compiled);
        var interpreted = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = false });
        interpreted.Evaluate(source, cancellationToken: ct);
        interpreted.Evaluate("adopted", cancellationToken: ct);
        Assert.Equal(interpreted.AgentInternal.Allocated, second.AgentInternal.Allocated);
    }

    public static TheoryData<int> Cases()
    {
        var data = new TheoryData<int>();
        for (int i = 0; i < Scripts.Length; i++)
        {
            data.Add(i);
        }

        return data;
    }

    // What Node prints: the tiers agreeing would not show a wrong answer they share.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void ALogicalAssignmentToAComputedSuperPropertyLeavesOneValue(int compileAfter)
    {
        const string source = "class A { get g() { return 1; } set g(x) {} } class B extends A { m() { var d = (super['g'] ||= 5); return [d, super['g'] ||= 6, super['g'] &&= 7, super['g'] ??= 8, 9].join(); } } var o = new B(), r; for (var i = 0; i < 5; i++) r = o.m(); r";
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = compileAfter > 0, CompileThreshold = compileAfter });

        Assert.Equal("1,1,7,1,9", engine.Evaluate(source, cancellationToken: TestContext.Current.CancellationToken).ToString());
    }

    [Fact]
    public void ASuperCallWhoseArgumentsRunCodeStillCompiles()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = false });
        var ct = TestContext.Current.CancellationToken;
        engine.Evaluate("function f() {} class P {} class A extends P { constructor() { super(f()); } } class B extends P { constructor(...r) { super(...r); } } new A(); new B();", cancellationToken: ct);

        foreach (string name in (string[])["A", "B"])
        {
            var constructor = (ScriptFunction)engine.Evaluate(name, cancellationToken: ct).Ref!;
            Assert.NotNull(Jit.Analysis.Of(constructor.Code));
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void BothTiersAgreeUnderEveryBudget(int script)
    {
        foreach (long fuel in (long[])[1, 7, 53, 211, 1009, 20_000, 2_000_000])
        {
            Compare(Scripts[script], new EngineLimits { Fuel = fuel, MaxAllocatedBytes = 4 << 20, MaxNativeDepth = 120 });
        }

        foreach (long bytes in (long[])[600, 3_000, 9_000, 40_000, 250_000])
        {
            Compare(Scripts[script], new EngineLimits { Fuel = 2_000_000, MaxAllocatedBytes = bytes, MaxNativeDepth = 120 });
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
