using RecursiveAI.OneEcma.Jit.Opt;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>Scripts run with every function optimized as early as it can be: they must do what the interpreter does.</summary>
public class OptimizedRunTests
{
    public static TheoryData<string> Scripts =>
    [
        "function f(a, b) { return a + b * 2 - a / b % 3 } var t = []; for (var i = 1; i < 60; i++) t.push(f(i, i + 1)); t.push(f('a', 2)); t.join()",
        // Each binary and unary operator, on numbers and then on what is not one.
        "function f(a, b) { var c = a; c++; var d = b; d--; return [a - b, a * b, a / b, a % b, a ** b, a & b, a | b, a ^ b, a << b, a >> b, a >>> b, -a, +a, ~a, c, d, typeof a, a < b, a <= b, a > b, a >= b, a == b, a != b, a === b, a !== b].join() } var t = []; for (var i = 1; i < 40; i++) t.push(f(-i, i + 1)); t.push(f('7', 2), f(null, {}), f({ valueOf() { return 5 } }, '3')); t.join()",
        "function add(a, b) { return a + b } function f(n) { var s = 0; for (var i = 0; i < n; i++) s = add(s, i); return s } var t = []; for (var i = 0; i < 40; i++) t.push(f(20)); t.push(f('5')); t.join()",
        "function V(x, y) { this.x = x; this.y = y } V.prototype.len = function () { return this.x * this.x + this.y * this.y }; function f(v) { return v.len() } var t = 0; for (var i = 0; i < 60; i++) t += f(new V(i, 1)); t += f({ x: 1, y: 2, len: V.prototype.len }); V.prototype.len = function () { return -1 }; t += f(new V(1, 1)); t",
        "function f(o) { o.n = o.n + 1; return o.n } var a = { n: 0 }, b = { m: 1, n: 100 }, t = []; for (var i = 0; i < 40; i++) t.push(f(a)); t.push(f(b), f(a)); t.join()",
        "function f(i) { var p = { x: i, y: [i, i + 1] }; return p.x + p.y[1] + p.y.length + Math.abs(-i) } var t = []; for (var i = 0; i < 60; i++) t.push(f(i)); t.join()",
        "function g(o) { return o.a.b } function f(o) { return g(o) } var t = []; for (var i = 0; i < 40; i++) t.push(f({ a: { b: i } })); try { f({}) ; f({ a: null }) } catch (e) { t.push(e.message, e.stack) } t.join()",
        "function f(n) { let fs = []; for (let i = 0; i < n; i++) { const sq = i * i; fs.push(() => sq + i) } return fs.reduce((a, g) => a + g(), 0) } var t = []; for (var i = 0; i < 40; i++) t.push(f(6)); t.join()",
        "var count = 0; function f(o, k) { count = count + 1; var had = k in o; delete o[k]; return had + ' ' + (k in o) + typeof o[k] + !o + (o ? 1 : 0) + +'3' } var t = []; for (var i = 0; i < 40; i++) t.push(f({ a: 1 }, i % 2 ? 'a' : 'b')); t.push(count); t.join()",
        "function thr(i) { if (i > 30) { throw new Error('at ' + i) } return i } function f(i) { return thr(i) + 1 } var t = []; for (var i = 0; i < 60; i++) { try { t.push(f(i)) } catch (e) { t.push(e.stack) } } t.join()",
        "function f(a, i) { a[i] = (a[i] || 0) + i; return a[i] } var a = [], o = {}, t = []; for (var i = 0; i < 60; i++) t.push(f(a, i % 7), f(o, 'k' + i % 3)); t.join()",
        "function f(n) { return f2(n) } function f2(n) { return n > 0 ? f(n - 1) + 1 : 0 } var t = []; for (var i = 0; i < 40; i++) t.push(f(20)); try { f(1e6) } catch (e) { t.push(e.constructor.name) } t.join()",
        // An object in dictionary mode keeps its shape object while keys are added and its prototype changes; removing a key or
        // changing what a property is must still be seen by the guard of code made before.
        "function f(o, i) { o.x = i; return o.x } function dict() { var o = { x: 0 }; for (var k = 0; k < 40; k++) o['k' + k] = k; delete o.k0; return o } var t = []; var changes = [o => { delete o.k1 }, o => { o.added = 1 }, o => Object.setPrototypeOf(o, { y: 1 }), o => Object.defineProperty(o, 'x', { writable: false }), o => Object.defineProperty(o, 'x', { get() { return 'got' }, set(v) { t.push('set ' + v) }, configurable: true }), o => { delete o.x }, o => Object.freeze(o)]; for (var c of changes) { var o = dict(); for (var i = 0; i < 20; i++) f(o, i); c(o); t.push(f(o, 99), o.x, Object.keys(o).length) } t.join()",

        // A guard passed for a read says nothing about a write, nor about anything after a call.
        "function f(o, g) { var v = o.x; g(o); o.x = v + 1; var w = o.x; o.x = w + 1; return o.x } function no() { } var t = []; var changes = [o => Object.freeze(o), o => Object.defineProperty(o, 'x', { writable: false }), o => { delete o.x }, o => Object.defineProperty(o, 'x', { set(v) { t.push('set ' + v) } }), o => { o.z = 1 }]; for (var c of changes) { var o = { x: 1 }; for (var i = 0; i < 20; i++) f(o, no); t.push(f(o, c), o.x, Object.keys(o).join('')) } t.join()",

        // A literal of constants reads one store until it is written to: each way of writing one, by the maker and by a callee, must
        // leave the next array the literal as written.
        "function lit() { return [1, -2, 'c', !0, null, void 0] } function set(a, k, v) { a[k] = v; return a } function f(i) { var a = lit(), b = [4, 5, 6], c = [7, 8], d = [9, 10, 11]; set(a, i % 8, i); b.push(i); b[0] += i; c.length = i % 3; delete d[1]; var e = [3, 1, 2]; e.sort(); e.reverse(); var g = [1, 2, 3]; g.splice(1, 1, i); var h = [1, 2]; h.pop(); h.unshift(i); return [a.join(), b.join(), c.join(), d.join(), 1 in d, e.join(), g.join(), h.join(), lit().join(), [4, 5, 6].join(), [7, 8].join(), [9, 10, 11].join()].join(';') } var t = []; for (var i = 0; i < 60; i++) t.push(f(i)); t.join('\\n')",
        "function f(i) { var t = []; for (var k = 0; k < 4; k++) { var a = [0, 0, 0, 0]; a[k] = a[k] + i; a[k] = a[k] + 1; t.push(a.join()) } return t.join('|') } var r = []; for (var i = 0; i < 50; i++) r.push(f(i)); r.join(';')",

        // Handlers: thrown by the function, by a callee, by an inlined callee and by the engine; nested, with a finally, with scopes entered
        // inside the block, and a return out of it.
        "function thr(x) { if (x % 7 == 0) throw new Error('no ' + x); return x } function f(i) { var a = i * 2, b = 'b'; try { a += thr(i); b += a } catch (e) { return [e.message, e.stack, a, b, i].join() } return a + b } var t = []; for (var i = 1; i < 60; i++) t.push(f(i)); t.join()",
        "function g(o) { return o.a.b } function f(o, n) { let r = n; try { r = g(o) + n } catch (e) { r = e.message + '|' + e.stack + '|' + n } return r } var t = []; for (var i = 0; i < 40; i++) t.push(f({ a: { b: i } }, i)); t.push(f({}, 1), f({ a: null }, 2), f(null, 3), f({ a: { b: 4 } }, 4)); t.join()",
        "var log = []; function thr(x) { if (x > 30 && x % 3 == 0) throw x; return x } function f(i) { var k = 'k' + i; try { try { thr(i) } finally { log.push(k) } return 'ok' + i } catch (e) { return 'caught ' + e + k } } var t = []; for (var i = 0; i < 60; i++) t.push(f(i)); t.join() + log.join()",
        "function thr(x) { if (x > 30) throw x; return x } function f(i) { let outer = i + 1; let fs = []; try { let inner = i + 2; { let deeper = i + 3; fs.push(() => outer + inner + deeper); thr(i) } } catch (e) { let mine = e; fs.push(() => mine + outer) } return fs.map(g => g()).join('/') + outer } var t = []; for (var i = 0; i < 60; i++) t.push(f(i)); t.join()",
        "function thr(x) { if (x % 2) throw new TypeError('t' + x); return x } function f(n) { var s = ''; for (let i = 0; i < n; i++) { try { s += thr(i) } catch { s += '!' } finally { s += ';' } if (i == 7) break } return s } var t = []; for (var i = 0; i < 40; i++) t.push(f(i % 12)); t.join()",
        "function thr(x) { throw new Error('out ' + x) } function f(i) { try { if (i < 30) return i } finally { i++ } return thr(i) } function g(i) { try { return f(i) } catch (e) { throw new RangeError(e.message) } } var t = []; for (var i = 0; i < 60; i++) { try { t.push(g(i)) } catch (e) { t.push(e.stack) } } t.join()",
        "function f(n) { try { return f(n + 1) } catch (e) { return n > 0 ? n + e.constructor.name : 'x' } } var t = []; for (var i = 0; i < 3; i++) t.push(typeof f(0)); t.join()",

        // for-in: over plain objects, arrays, prototypes and proxies; keys removed and added inside the loop, leaving it early, an inlined
        // one, a call that changes shapes and a throw from inside.
        "function keys(o) { var s = ''; for (var k in o) s += k; return s } function f(o) { var s = keys(o) + '|'; for (var k in o) { if (k == 'b') continue; if (k == 'd') break; s += k + o[k] } return s } var p = Object.create({ z: 1 }); p.a = 2; var t = []; for (var i = 0; i < 40; i++) t.push(f({ a: i, b: 2, c: 3, d: 4 }), f([i, i]), f(p), f('xy'), f(null), f(undefined), f({})); t.join()",
        "var log = []; function f(o, g) { var s = ''; for (var k in o) { g(o, k); s += k + ';' } return s } function g(o, k) { if (k == 'a') { delete o.b; o.later = 1 } } var t = []; for (var i = 0; i < 40; i++) t.push(f({ a: 1, b: 2, c: 3 }, g)); t.push(f(new Proxy({ a: 1, b: 2 }, { ownKeys(x) { log.push('keys'); return Reflect.ownKeys(x) } }), g)); t.join() + log.join()",
        "function f(o) { var n = 0; try { for (var k in o) { n++; if (o[k].x > 30) n += o.none.x } } catch (e) { return e.stack + n } return n } var t = []; for (var i = 0; i < 60; i++) t.push(f({ q: { x: 1 }, r: { x: i } })); t.join()",

        // Arrows read their maker's receiver: inlined and not, and before a derived constructor has one.
        "var o = { n: 3, run(k) { var g = x => this.n + x; var s = 0; for (var i = 0; i < k; i++) s += g(i); return [s, g] } }; var t = []; for (var i = 0; i < 40; i++) { var [s, g] = o.run(5); t.push(s, g(i)) } t.join()",
        "class A {} class B extends A { constructor(early) { var g = () => this; if (early) g(); super(); this.me = g() === this } } var t = []; for (var i = 0; i < 40; i++) t.push(new B(false).me); try { new B(true) } catch (e) { t.push(e.message, e.stack) } t.join()",

        // charCodeAt and element reads answered in place, and everything that is not their case.
        "function f(s, i) { return s.charCodeAt(i) } var t = []; for (var i = 0; i < 40; i++) t.push(f('abc', i % 3)); var r = 'ab'; r += 'c'.repeat(100); t.push(f(r, 50), f('abc', 9), f('abc', -1), f('abc', 1.5), f('abc', '1'), f(new String('xyz'), 1), f({ charCodeAt: ''.charCodeAt, toString() { return 'q' } }, 0), f({ charCodeAt(i) { return 'own' + i } }, 2)); try { f({ charCodeAt: ''.charCodeAt, toString() { throw new Error('ts') } }, 0) } catch (e) { t.push(e.message, e.stack) } t.join()",
        "function f(a, i) { return a[i] } var t = []; for (var i = 0; i < 40; i++) t.push(f([1, 2, 3], i % 3)); Array.prototype[1] = 'proto'; t.push(f([0, , 2], 1), f([1], 5), f([1], -1), f([1], 0.5), f([1], '0'), f(new Int8Array([7]), 0), f('str', 1), f({ 0: 'o' }, 0)); delete Array.prototype[1]; try { f(null, 0) } catch (e) { t.push(e.message, e.stack) } t.join()",

        // A method read from a prototype that changes while the code runs, over and over.
        "function P() {} P.prototype.m = function () { return 1 }; function f(o) { return o.m() } var o = new P(), t = []; for (var r = 0; r < 12; r++) { for (var i = 0; i < 20; i++) t.push(f(o)); P.prototype['k' + r] = r; if (r % 3 == 0) P.prototype.m = function () { return r } } t.join()",

        // Equality with a constant is answered in place where it can be: every kind of constant against every kind of value.
        "function f0(x) { var r = [x == void 0, x != void 0, x === void 0, x !== void 0, void 0 == x, void 0 === x, typeof x === void 0 ? 1 : 0]; switch (x) { case void 0: r.push('case') } if (x === void 0) r.push('if'); return r.join() } function f1(x) { var r = [x == null, x != null, x === null, x !== null, null == x, null === x, typeof x === null ? 1 : 0]; switch (x) { case null: r.push('case') } if (x === null) r.push('if'); return r.join() } function f2(x) { var r = [x == true, x != true, x === true, x !== true, true == x, true === x, typeof x === true ? 1 : 0]; switch (x) { case true: r.push('case') } if (x === true) r.push('if'); return r.join() } function f3(x) { var r = [x == false, x != false, x === false, x !== false, false == x, false === x, typeof x === false ? 1 : 0]; switch (x) { case false: r.push('case') } if (x === false) r.push('if'); return r.join() } function f4(x) { var r = [x == 0, x != 0, x === 0, x !== 0, 0 == x, 0 === x, typeof x === 0 ? 1 : 0]; switch (x) { case 0: r.push('case') } if (x === 0) r.push('if'); return r.join() } function f5(x) { var r = [x == -0, x != -0, x === -0, x !== -0, -0 == x, -0 === x, typeof x === -0 ? 1 : 0]; switch (x) { case -0: r.push('case') } if (x === -0) r.push('if'); return r.join() } function f6(x) { var r = [x == 1, x != 1, x === 1, x !== 1, 1 == x, 1 === x, typeof x === 1 ? 1 : 0]; switch (x) { case 1: r.push('case') } if (x === 1) r.push('if'); return r.join() } function f7(x) { var r = [x == 1.5, x != 1.5, x === 1.5, x !== 1.5, 1.5 == x, 1.5 === x, typeof x === 1.5 ? 1 : 0]; switch (x) { case 1.5: r.push('case') } if (x === 1.5) r.push('if'); return r.join() } function f8(x) { var r = [x == Infinity, x != Infinity, x === Infinity, x !== Infinity, Infinity == x, Infinity === x, typeof x === Infinity ? 1 : 0]; switch (x) { case Infinity: r.push('case') } if (x === Infinity) r.push('if'); return r.join() } function f9(x) { var r = [x == NaN, x != NaN, x === NaN, x !== NaN, NaN == x, NaN === x, typeof x === NaN ? 1 : 0]; switch (x) { case NaN: r.push('case') } if (x === NaN) r.push('if'); return r.join() } function f10(x) { var r = [x == '', x != '', x === '', x !== '', '' == x, '' === x, typeof x === '' ? 1 : 0]; switch (x) { case '': r.push('case') } if (x === '') r.push('if'); return r.join() } function f11(x) { var r = [x == 'a', x != 'a', x === 'a', x !== 'a', 'a' == x, 'a' === x, typeof x === 'a' ? 1 : 0]; switch (x) { case 'a': r.push('case') } if (x === 'a') r.push('if'); return r.join() } function f12(x) { var r = [x == 'ab', x != 'ab', x === 'ab', x !== 'ab', 'ab' == x, 'ab' === x, typeof x === 'ab' ? 1 : 0]; switch (x) { case 'ab': r.push('case') } if (x === 'ab') r.push('if'); return r.join() } function f13(x) { var r = [x == '1', x != '1', x === '1', x !== '1', '1' == x, '1' === x, typeof x === '1' ? 1 : 0]; switch (x) { case '1': r.push('case') } if (x === '1') r.push('if'); return r.join() } function f14(x) { var r = [x == 'string', x != 'string', x === 'string', x !== 'string', 'string' == x, 'string' === x, typeof x === 'string' ? 1 : 0]; switch (x) { case 'string': r.push('case') } if (x === 'string') r.push('if'); return r.join() } function f15(x) { var r = [x == 'symbol', x != 'symbol', x === 'symbol', x !== 'symbol', 'symbol' == x, 'symbol' === x, typeof x === 'symbol' ? 1 : 0]; switch (x) { case 'symbol': r.push('case') } if (x === 'symbol') r.push('if'); return r.join() } function f16(x) { var r = [x == 'object', x != 'object', x === 'object', x !== 'object', 'object' == x, 'object' === x, typeof x === 'object' ? 1 : 0]; switch (x) { case 'object': r.push('case') } if (x === 'object') r.push('if'); return r.join() } function f17(x) { var r = [x == 'function', x != 'function', x === 'function', x !== 'function', 'function' == x, 'function' === x, typeof x === 'function' ? 1 : 0]; switch (x) { case 'function': r.push('case') } if (x === 'function') r.push('if'); return r.join() } function f18(x) { var r = [x == 'undefined', x != 'undefined', x === 'undefined', x !== 'undefined', 'undefined' == x, 'undefined' === x, typeof x === 'undefined' ? 1 : 0]; switch (x) { case 'undefined': r.push('case') } if (x === 'undefined') r.push('if'); return r.join() } var fs = [f0, f1, f2, f3, f4, f5, f6, f7, f8, f9, f10, f11, f12, f13, f14, f15, f16, f17, f18]; var t = []; for (var v of [void 0, null, true, false, 0, -0, 1, 1.5, -1.5, Infinity, NaN, '', 'a', 'b', 'ab', 'abc', '1', '1.5', '0', 'string', 'strinx', 'symbol', 'object', 'function', 'undefined', 'a' + 'b'.repeat(0), ('x'.repeat(40) + 'y').slice(40), {}, [], [1], f0, Symbol(), 10n, 0n, 1n, new String('a'), new Number(1), new Boolean(false), { valueOf() { return 1 } }, { toString() { return 'ab' } }]) for (var f of fs) for (var i = 0; i < 3; i++) t.push(f(v)); var r = 'a'; r += 'b'; for (var f of fs) t.push(f(r), f(r), f(typeof r), f(typeof f)); t.join(';')",

        // Counters stepped up and down, from whole numbers, fractions, -0 and past 2^53, and stepped values that are not numbers.
        "function f(n, s) { var t = []; for (var j = 0; j < n; j++) t.push(j); for (var k = n; k > 0; k--) t.push(k); var z = -0; z++; var y = -0; y--; var big = 9007199254740992; big++; var h = 0.5; h++; h--; h--; var m = s; var was = m++; return t.join() + [z, y, big, h, j, k, j < n, j == n, m, was].join() } var r = []; for (var i = 0; i < 40; i++) r.push(f(i % 5, i)); r.push(f(2, '5'), f(2, 2n), f(2, { valueOf() { return 7 } }), f(2, undefined), f('3', null)); r.join('/')",

        // Numbers merged by loops and branches, kept as doubles: swapped between each other, read by an exit, a handler and a key, and
        // NaN and -0 among them.
        "function f(n, o) { var a = 0, b = 1, z = -0, q = 0 / 0, s = 0, w = 0; for (var i = 0; i < n; i++) { var c = a; a = b; b = c + b; z = z * 1; q = q + 1; s += o.k; w = i % 2 ? w - 0.5 : z } try { if (n > 3) o.none.x } catch (e) { return [a, b, z, 1 / z, q, s, w, 1 / w, i, e.message].join() } return [a, b, 1 / z, q, s, w, 1 / w, i, [7, 8, 9][i]].join() } var t = []; for (var j = 0; j < 40; j++) t.push(f(j % 6, { k: j })); t.push(f(5, { k: 'x' }), f(3, { k: 2n === 2n ? 1.5 : 0 }), f(2, { j: 0, k: -0 }), f('4', { k: 1 })); t.join('/')",

        // Destructuring of nothing is the interpreter's to report.
        "function f(o) { var { a, b } = o; return a + b } var t = []; for (var i = 0; i < 40; i++) t.push(f({ a: i, b: 1 })); for (var v of [null, undefined]) { try { f(v) } catch (e) { t.push(e.message, e.stack) } } t.join()",
    ];

    [Theory]
    [MemberData(nameof(Scripts))]
    public void OptimizedCodeDoesWhatTheInterpreterDoes(string script)
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string expected = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = false }).Evaluate(script, cancellationToken: cancel).ToString();
        // The second time round, every method pools the values of its states, which otherwise only large ones do.
        foreach ((int stress, bool pooled) in new[] { (0, false), (3, false), (0, true), (3, true) })
        {
            var backend = new Counting();
            if (pooled)
            {
                backend.Backend.PooledOver = 0;
            }

            var settings = OptSettings.Forced(backend);
            settings.StressEvery = stress;
            OptSettings.ForThisThread = settings;
            try
            {
                var engine = new ScriptEngine(new ScriptEngineOptions { CompileThreshold = 1, HotThreshold = 1 });
                Assert.Equal(expected, engine.Evaluate(script, cancellationToken: cancel).ToString());
            }
            finally
            {
                OptSettings.ForThisThread = null;
            }

            Assert.True(backend.Made > 0 && backend.Refused == 0, "methods " + backend.Made + ", refused " + backend.Refused);
        }
    }

    /// <summary><c>f.call(...)</c> of a built-in with a short form, where the short form answers and where it declines.</summary>
    [Theory]
    // It answers, then declines: another kind of object, a key that is not a string, one that throws, no object.
    [InlineData("var has = Object.prototype.hasOwnProperty; function f(o, k) { return has.call(o, k) } var t = []; for (var i = 0; i < 200; i++) t.push(f({ a: 1 }, i % 2 ? 'a' : 'b')); t.push(f([1], 0), f('xy', '1'), f({ 1: 0 }, 1), f({ a: 1 }, { toString() { return 'a' } })); try { f(null, 'a') } catch (e) { t.push(e.message, e.stack) } try { f({}, { toString() { throw new Error('ts') } }) } catch (e) { t.push(e.stack) } t.join()")]
    // The guards: another function, and a call that is the function's own.
    [InlineData("var has = Object.prototype.hasOwnProperty; var g = has; function f(o) { return g.call(o, 'a') } var t = []; for (var i = 0; i < 200; i++) t.push(f({ a: 1 })); g = function (k) { return 'mine ' + k }; t.push(f({})); g = has; t.push(f({ a: 1 })); has.call = function () { return 'own call' }; t.push(f({})); t.join()")]
    // Each call through call that declines counts a level of nesting, so the limit is reached where it is without compiled code.
    [InlineData("var has = Object.prototype.hasOwnProperty; var deepest = 0; function f(k) { return has.call({ a: 1 }, k) } function r(n) { deepest = n; return f({ toString() { r(n + 1); return 'a' } }) } var t = []; for (var i = 0; i < 200; i++) t.push(f('a')); try { r(0) } catch (e) { t.push(e.name, e.message) } t.push(deepest); t.join()")]
    public void ACallThroughCallOfABuiltinIsTheCallItWas(string script)
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string Run(ScriptEngine engine)
        {
            string result = engine.Evaluate(script, cancellationToken: cancel).ToString();
            return result + " steps " + engine.AgentInternal.FuelRemaining;
        }

        var backend = new Counting();
        string? expected = null, actual = null;
        Exception? failure = null;
        // Recursion through a built-in also ends where the host stack does, which differs with the build, the system and the tier.
        // On a thread with room to spare both runs end at the engine's count of nested levels, which is what is compared.
        var thread = new Thread(
            () =>
            {
                try
                {
                    expected = Run(new ScriptEngine(new ScriptEngineOptions { CompileHotCode = false }));
                    OptSettings.ForThisThread = OptSettings.Forced(backend);
                    actual = Run(new ScriptEngine(new ScriptEngineOptions { CompileThreshold = 40, HotThreshold = 10 }));
                }
                catch (Exception e)
                {
                    failure = e;
                }
                finally
                {
                    OptSettings.ForThisThread = null;
                }
            },
            64 << 20);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
        Assert.Equal(expected, actual);
        Assert.True(backend.CalledThrough, "no call was made through call");
    }

    [Theory]
    [InlineData(256 << 10)]
    [InlineData(1 << 20)]
    [InlineData(16 << 20)]
    public void ALargeMethodRecursingEndsInARangeError(int stack)
    {
        // Enough nodes for the method to ask for more room than a usual frame takes, at every entry.
        string sum = string.Join(" + ", Enumerable.Range(0, 140).Select(i => "o.p" + (i % 4)));
        string script = "function f(o, n) { var s = " + sum + "; return n ? f(o, n - 1) + s : s } var o = { p0: 1, p1: 1, p2: 1, p3: 1 }; "
            + "for (var i = 0; i < 100; i++) f(o, 3); var name; try { f(o, 1e6) } catch (e) { name = e.name } name + f(o, 3)";
        var backend = new Counting();
        string? result = null;
        Exception? failure = null;
        CancellationToken cancel = TestContext.Current.CancellationToken;
        var thread = new Thread(
            () =>
            {
                try
                {
                    result = Optimized(backend, e => e.Evaluate(script, cancellationToken: cancel).ToString());
                }
                catch (Exception e)
                {
                    failure = e;
                }
            },
            stack);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
        Assert.Equal("RangeError560", result);
        Assert.Contains(backend.Data, d => d.Code.Name == "f");
    }

    private static T Optimized<T>(Counting backend, Func<ScriptEngine, T> run, int stress = 0)
    {
        var settings = OptSettings.Forced(backend);
        settings.StressEvery = stress;
        OptSettings.ForThisThread = settings;
        try
        {
            return run(new ScriptEngine(new ScriptEngineOptions { CompileThreshold = 1, HotThreshold = 1 }));
        }
        finally
        {
            OptSettings.ForThisThread = null;
        }
    }

    /// <summary>One script for each kind of node the graph scripts above do not surely make, with the node it is there for.</summary>
    public static TheoryData<string, int> Nodes => new()
    {
        { "function f(n) { let fs = []; for (let i = 0; i < n; i++) { fs.push(() => i) } return fs.map(g => g()).join() } var t; for (var i = 0; i < 40; i++) t = f(5); t", (int)IrOp.CopyScope },
        { "function f(n) { var t = 0; { let a = n; t += (() => a + n)() } return t } var t = 0; for (var i = 0; i < 40; i++) t += f(i); t", (int)IrOp.PushScope },
        { "function f(a) { let b = a; return function () { return b } } var t = 0; for (var i = 0; i < 40; i++) t += f(i)(); t", (int)IrOp.MakeClosure },
        { "var g = 0; function f(i) { g = g + i; return g } for (var i = 0; i < 40; i++) f(i); g", (int)IrOp.StoreGlobal },
        { "function h(late) { if (late) x; let x = 2; return x } var t = []; for (var i = 0; i < 40; i++) t.push(h(false)); try { h(true) } catch (e) { t.push(e.message, e.stack) } t.join()", (int)IrOp.GuardInitialized },
        { "function f(i) { if (i > 30) throw new RangeError('at ' + i); return i } var t = []; for (var i = 0; i < 45; i++) { try { t.push(f(i)) } catch (e) { t.push(e.stack) } } t.join()", (int)IrOp.Deopt },
        { "var o = { k: 'v', m() { return this.k } }; function f(n) { return o[n]() } var t; for (var i = 0; i < 40; i++) t = f('m'); t", (int)IrOp.GetElem },
        // A scope of an inlined callee, and a way out from inside one: its environment goes with its frame.
        { "function g(a) { let b = a.v; var h = () => b; return h() + a.w } function f(a) { return g(a) + 1 } var t = []; for (var i = 0; i < 40; i++) t.push(f({ v: i, w: 1 })); t.push(f({ w: 'x', v: 'y' })); t.join()", (int)IrOp.EnterInline },
    };

    [Theory]
    [MemberData(nameof(Nodes))]
    public void ANodeDoesWhatItsInstructionDoes(string script, int op)
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string expected = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = false }).Evaluate(script, cancellationToken: cancel).ToString();
        var backend = new Counting();
        foreach (int stress in new[] { 0, 3 })
        {
            Assert.Equal(expected, Optimized(backend, e => e.Evaluate(script, cancellationToken: cancel).ToString(), stress));
        }

        Assert.Contains((IrOp)op, backend.Ops);
    }

    // The same code of two programs' worth of objects: their own prototypes, globals and built-ins.
    private const string PerRealm = """
        function V(x) { this.x = x }
        V.prototype.tag = TAG;
        function g(v) { return v.tag + v.x + Math.abs(-v.x) + suffix }
        function f(v) { return g(v) }
        var suffix = TAG, t;
        for (var i = 0; i < 40; i++) t = f(new V(i));
        t
        """;

    [Fact]
    public void AnotherEngineBindsTheMethodWithItsOwnObjects()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string Run(Counting backend, string tag) => Optimized(backend, e => e.Evaluate(PerRealm.Replace("TAG", "'" + tag + "'", StringComparison.Ordinal), cancellationToken: cancel).ToString());
        Counting a = new(), b = new();
        Assert.Equal("a3939a", Run(a, "a"));
        int assembled = Backend.Assembled;
        Assert.Equal("b3939b", Run(b, "b"));

        // Other tests compile at the same time, so the count is compared through what was bound.
        Assert.Equal(a.Data.Count, b.Data.Count);
        Assert.All(a.Data.Zip(b.Data), pair =>
        {
            Assert.Same(pair.First, pair.First.Code.Free!.Target);
            Assert.Same(pair.Second, pair.Second.Code.Free!.Target);
            Assert.Equal(pair.First.Code.Free!.Method, pair.Second.Code.Free!.Method);
        });
        Assert.Superset(new HashSet<IrOp> { IrOp.GuardHolder, IrOp.GuardShape, IrOp.EnterInline }, b.Ops);
        Assert.True(Backend.Assembled >= assembled);
        AssertNothingShared(a, b);
    }

    [Fact]
    public void AnotherRealmBindsItsOwnObjects()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        var backend = new Counting();
        (string first, string second, int split) = Optimized(backend, e =>
        {
            string Run(string tag) => e.CreateRealm().Evaluate(PerRealm.Replace("TAG", "'" + tag + "'", StringComparison.Ordinal), cancellationToken: cancel).ToString();
            string a = Run("a");
            int made = backend.Data.Count;
            return (a, Run("b"), made);
        });

        Assert.Equal(("a3939a", "b3939b"), (first, second));
        var one = new Counting();
        var other = new Counting();
        one.Data.AddRange(backend.Data.Take(split));
        other.Data.AddRange(backend.Data.Skip(split));
        Assert.NotEmpty(other.Data);
        AssertNothingShared(one, other);
    }

    private static void AssertNothingShared(Counting a, Counting b)
    {
        static IEnumerable<object> Own(Counting c) => c.Data.SelectMany(d => d.Constants).Where(o => o is not (string or JsValue { IsObject: false }))
            .Select(o => o is JsValue v ? v.Ref! : o);
        var first = new HashSet<object>(Own(a), ReferenceEqualityComparer.Instance);
        Assert.NotEmpty(first);
        Assert.DoesNotContain(Own(b), first.Contains);
    }

    [Fact]
    public void CodeTakenOverFromAnotherEngineIsOptimizedToo()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;

        // Source of its own, so that only the first engine here has compiled it. It has the tier on too: compiled code is shared
        // among engines of one setting, as only the forms made with it on note what they see, and only those of an engine
        // that inlines note what they call.
        const string source = "function taken(a) { return a * 7717 + 1 } var t; for (var i = 0; i < 3000; i++) t = taken(i); t";
        OptSettings.ForThisThread = new OptSettings { LoopsOnly = false, Threshold = int.MaxValue, MaxInlineDepth = OptSettings.Forced(new Counting()).MaxInlineDepth };
        new ScriptEngine(new ScriptEngineOptions { CompileThreshold = 1 }).Evaluate(source, cancellationToken: cancel);
        var backend = new Counting();
        OptSettings.ForThisThread = OptSettings.Forced(backend);
        try
        {
            // Far fewer calls than this engine would compile after, so only what it takes over can be optimized.
            var engine = new ScriptEngine(new ScriptEngineOptions { CompileThreshold = 1_000_000 });
            Assert.Equal((2999 * 7717) + 1, engine.Evaluate(source, cancellationToken: cancel).AsNumber);
        }
        finally
        {
            OptSettings.ForThisThread = null;
        }

        Assert.True(backend.Made > 0, "nothing was optimized");
    }

    [Theory]
    // Thrown by a built-in: in the function, in an inlined callee, twice over, and outside every handler.
    [InlineData("function f(s, i) { var a = i; try { a += JSON.parse(s).v } catch (e) { return e.message + e.stack + a } return a } var t = []; for (var i = 0; i < 60; i++) t.push(f(i % 5 ? '{\"v\":1}' : '{', i)); t.join()", true)]
    [InlineData("function g(s) { return JSON.parse(s).v } function f(s, i) { let a = 'a' + i; try { a += g(s); try { a += g(s + ' ') } finally { a += '.' } } catch (e) { return e.stack + a } return a } var t = []; for (var i = 0; i < 60; i++) t.push(f(i % 5 ? '{\"v\":1}' : '{', i)); t.join()", true)]
    [InlineData("function f(s, n) { var v = JSON.parse(s); try { n++ } catch (e) { } return n > 300 ? v : f(n == 300 ? '{' : s, n) } var t = []; for (var i = 0; i < 4; i++) { try { f('1', 0) } catch (e) { t.push(e.message, e.stack) } } t.join()", false)]
    public void AThrowInOptimizedCodeReachesItsHandler(string script, bool caught)
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string expected = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = false }).Evaluate(script, cancellationToken: cancel).ToString();
        var backend = new Counting();
        Assert.Equal(expected, Optimized(backend, e => e.Evaluate(script, cancellationToken: cancel).ToString()));
        Assert.Contains(backend.Data, d => d.CatchPoints.Count > 0);
        Assert.Equal(caught, backend.Data.SelectMany(d => d.Points).Any(p => p.Reason == DeoptReason.Catch && p.Count > 0));
    }

    [Fact]
    public void AMethodCompiledInTheBackgroundIsInstalled()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        var backend = new Counting();
        backend.Backend.Background = true;

        // Source of its own, so that no other test has compiled its method.
        const string source = "function f(a) { return a * 31337 + 7 } var t; for (var i = 0; i < 40; i++) t = f(i); t";
        ScriptEngine engine = Optimized(backend, e =>
        {
            Assert.Equal((39 * 31337) + 7, e.Evaluate(source, cancellationToken: cancel).AsNumber);
            return e;
        });

        var f = (ScriptFunction)engine.Evaluate("f", cancellationToken: cancel).Ref!;
        Assert.True(SpinWait.SpinUntil(() => f.Code.Free?.Target is OptData, TimeSpan.FromSeconds(30)));
        Assert.Equal(62681, engine.Evaluate("Reflect.apply(f, null, [2])", cancellationToken: cancel).AsNumber);
        Assert.Equal(0, backend.Backend.BackgroundFailures);
    }

    private sealed class Counting : IBackend
    {
        internal int Made;
        internal int Refused;
        internal readonly List<OptData> Data = [];
        internal readonly HashSet<IrOp> Ops = [];
        internal bool CalledThrough;
        internal readonly Backend Backend = new() { Background = false };

        [System.Diagnostics.CodeAnalysis.RequiresDynamicCode("Emits IL.")]
        public Delegate? Compile(Graph graph, OptData data)
        {
            Delegate? method = Backend.Compile(graph, data);
            if (method is not null)
            {
                Data.Add(data);
                CalledThrough |= graph.Blocks.SelectMany(b => b.Nodes).Any(n => n.Op == IrOp.CallBuiltin && n.Imm == 1);
                Ops.UnionWith(graph.Blocks.SelectMany(b => b.Phis.Concat(b.Nodes)).Select(n => n.Op));
            }

            _ = method is null ? Refused++ : Made++;
            return method;
        }
    }
}
