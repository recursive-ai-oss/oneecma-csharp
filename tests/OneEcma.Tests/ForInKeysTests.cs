using RecursiveAI.OneEcma.Jit;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Compiled code walks the keys of a plain object's shape itself in a <c>for</c>...<c>in</c> loop, and gives the loop to the engine's walk
/// when the object changes, a prototype has a key to add, a handler is set in the loop, or the interpreter goes on with the frame
/// (Jit/ForInKeys.cs). The keys, their order, what is billed and where a limit stops the loop must be the engine's.
/// </summary>
public sealed class ForInKeysTests
{
    // Every kind of object.
    private const string Objects =
        """
        function keys(o) { var s = ''; for (var k in o) s += k + '=' + o[k] + ';'; return s; }
        function framed(o) { var s = arguments.length, a = [].slice.call(arguments); for (var k in o) s += k + '=' + o[k] + ';'; return s + a.length; }
        class C { constructor() { this.x = 1; this.y = 2; } m() {} }
        function P() { this.own = 1; } P.prototype.up = function () { return 'u'; }; P.prototype.own = 0;
        var sym = {}; sym[Symbol.iterator] = 1; sym.a = 2;
        var dict = { a: 1, b: 2, c: 3 }; delete dict.a; dict.a = 4;
        var hidden = { a: 1, c: 3 }; Object.defineProperty(hidden, 'b', { value: 2, enumerable: false }); hidden.d = 4;
        var deep = Object.create({ p: 1, a: 'shadowed' }); deep.a = 2; deep.b = 3;
        var hides = Object.create({ h: 1, i: 2 }); Object.defineProperty(hides, 'h', { value: 1, enumerable: false }); hides.z = 1;
        var nul = Object.create(null); nul.q = 1;
        var trace = [];
        var proxy = new Proxy({ a: 1, b: 2 }, { ownKeys: function (t) { trace.push('ownKeys'); return Reflect.ownKeys(t); }, getOwnPropertyDescriptor: function (t, k) { trace.push('desc ' + String(k)); return Reflect.getOwnPropertyDescriptor(t, k); }, getPrototypeOf: function (t) { trace.push('proto'); return null; } });
        var overProxy = Object.create(proxy); overProxy.own = 1;
        var all = [{}, { a: 1 }, { a: 1, b: 2, c: 3 }, { 2: 'b', 1: 'a', z: 0 }, { get a() { return 'g'; }, b: 1 }, [1, 2, , 4], [], 'str', '', 5, true, null, undefined, new C(), new P(), sym, dict, hidden, deep, hides, nul, proxy, overProxy, function f() {}, new String('ab'), new Map(), Object('x'),
          Object.create([1, 2], { own: { value: 1, enumerable: true } }), Object.create(new String('ab')), Object.create((function () { return arguments; })(1, 2)), Object.create(Object.create({ far: 1 })), Object.create(new Uint8Array(2))];
        var out = [];
        for (var r = 0; r < 12; r++) for (var i = 0; i < all.length; i++) { out.push(keys(all[i])); out.push(framed(all[i], 1, 2)); }
        out.join('\n') + trace.join()
        """;

    // The object changes under the loop, or a prototype gets a key.
    private const string Changing =
        """
        function walk(o, at, change) { var s = ''; for (var k in o) { s += k + ','; if (k === at) change(o); } return s; }
        function walkFramed(o, at, change) { var n = arguments.length, s = ''; for (var k in o) { s += k + ','; if (k === at) change.apply(null, arguments); } return s + n; }
        var changes = [function (o) { o.late = 1; }, function (o) { delete o.c; }, function (o) { delete o.a; o.a = 1; }, function (o) { o.b = 'new'; }, function (o) { Object.defineProperty(o, 'c', { enumerable: false }); },
          function (o) { Object.setPrototypeOf(o, { up: 1, a: 2 }); }, function (o) { for (var i = 0; i < 140; i++) o['n' + i] = i; delete o.d; }, function (o) { Object.freeze(o); }, function (o) { o[0] = 1; delete o.b; },
          function (o) { Object.defineProperty(o, 'd', { get: function () { return 1; }, enumerable: true }); }, function (o) { delete o.d; delete o.c; delete o.b; delete o.a; }, function (o) { Object.prototype.zz = 1; }, function (o) { delete Object.prototype.zz; },
          function (o) { Object.prototype[7] = 1; }, function (o) { delete Object.prototype[7]; }, function (o) { Object.defineProperty(Object.prototype, 'yy', { value: 1, enumerable: false, configurable: true }); },
          function (o) { Object.defineProperty(Object.prototype, 'yy', { enumerable: true }); }, function (o) { Object.defineProperty(Object.prototype, 'yy', { enumerable: false }); }, function (o) { delete Object.prototype.yy; }];
        var out = [];
        for (var r = 0; r < 8; r++) for (var c = 0; c < changes.length; c++) for (var at of ['a', 'b', 'd']) { out.push(walk({ a: 1, b: 2, c: 3, d: 4 }, at, changes[c])); out.push(walkFramed({ a: 1, b: 2, c: 3, d: 4 }, at, changes[c])); }
        delete Object.prototype.zz;
        out.join('\n')
        """;

    // Callees that have no compiled code yet; loops in loops, after each other, and in expressions with operands below them.
    private const string Callees =
        """
        function nested(o, p, f) { var s = '', n = 0; for (var k in o) { for (var j in p) { n += 1.5; s += k + j + f(n) + ' '; for (var i in o) { if (i === 'b') break; s += i + f(i); } } s += '|'; } for (var q in p) s += q + f(q); return s + n; }
        function below(o, f) { return 'x' + [1, function () { var s = ''; for (var k in o) s += k + f(k); return s; }(), 2].join() + f(3); }
        function nestedFramed(o, p, f) { var a = arguments.length, s = '', n = 0; for (var k in o) { for (var j in p) { n += 1.5; s += k + j + f(n) + ' '; } s += f.apply(null, [k]) + '|'; } return s + n + a; }
        var out = [], src = 'return typeof x + (x === undefined ? 0 : 1)';
        for (var r = 0; r < 30; r++) { var f = r % 3 ? new Function('x', src + ' /*' + r + '*/') : function (x) { return x; }; var o = { a: 1, b: 2, c: 3 }, p = { x: 1, y: 2 }; out.push(nested(o, p, f), below(o, f), nestedFramed(o, p, f)); }
        out.join('\n')
        """;

    // break, continue, labels, return, finally, and errors caught in the loop and around it.
    private const string Leaving =
        """
        function leave(o, how, f) {
          var s = '';
          outer: for (var k in o) {
            try { for (var j in o) { if (how === 1 && j === 'b') continue outer; if (how === 2 && j === 'b') break outer; if (how === 3 && k === 'b') return s + 'ret'; if (how === 4 && j === 'b') throw new Error(k); s += k + j + f(j); } }
            catch (e) { s += 'caught ' + e.message; if (k === 'c') o.late = 1; }
            finally { s += '!'; for (var z in o) { s += z; if (how === 5) break; } }
          }
          return s;
        }
        function leaveFramed(o, how, f) {
          var s = '', n = arguments.length;
          for (var k in o) { try { s += k; if (how === 4 && k === 'b') f(null, how); if (how === 2 && k === 'b') break; if (how === 1) continue; if (how === 3 && k === 'c') return s; s += f.apply(null, [k]); if (how === 6) o.late = 1; } catch (e) { s += 'c:' + e.message; delete o.c; } finally { s += '!'; } }
          return s + n;
        }
        var out = [];
        for (var r = 0; r < 40; r++) { var f = r % 4 ? new Function('x', 'h', 'if (h === 4) throw new Error("in " + x); return x + ' + r) : function (x, h) { if (h === 4) throw new TypeError('t' + x); return x; }; out.push(leave({ a: 1, b: 2, c: 3 }, r % 7, f), leaveFramed({ a: 1, b: 2, c: 3 }, r % 7, f)); }
        out.join('\n')
        """;

    // What a loop does with its key: getters, keys that change the object while read, variables assigned in the loop, replaced helpers.
    private const string Elements =
        """
        var has = Object.prototype.hasOwnProperty;
        function copy(o) { var t = {}; for (var k in o) if (has.call(o, k)) t[k] = o[k]; return t; }
        function copyFramed(o) { var n = arguments.length, t = {}; for (var k in o) if (has.call(o, k) && k !== 'skip') t[k] = o[k]; t.n = n; return t; }
        function swaps(o, other) { var s = ''; for (var k in o) { s += k + o[k]; if (k === 'b') o = other; if (k === 'c') { k = 'a'; s += o[k]; } } return s; }
        function sets(o) { var s = 0; for (var k in o) { o[k] = o[k] + 1; s += o[k]; if (k === 'b') { delete o.b; s += o[k] === undefined ? 100 : 0; } } return s; }
        function captured(o) { var fs = []; for (let k in o) fs.push(function () { return k + o[k]; }); return fs.map(function (f) { return f(); }).join(); }
        function assigned(o) { var s = '', k; function set() { k = 'a'; o = { a: 'other' }; } for (k in o) { if (k === 'b') set(); s += k + o[k]; } return s; }
        var out = [], evil = { toString: function () { return 'e'; } };
        for (var r = 0; r < 24; r++) {
          if (r === 18) has = function () { return false; }; if (r === 19) has = { call: function (o, k) { return k !== 'b'; } }; if (r === 20) has = Object.prototype.hasOwnProperty;
          if (r === 21) Function.prototype.call = function (o, k) { return k === 'c'; }; if (r === 22) delete Function.prototype.call;
          try { out.push(JSON.stringify([copy({ a: 1, b: evil, c: 3 }), copyFramed({ a: 1, skip: 2, c: 3 }, 1), swaps({ a: 1, b: 2, c: 3 }, { a: 7, c: 9 }), sets({ a: 1, b: 2, c: 3 }), captured({ a: 1, b: 2 }), assigned({ a: 1, b: 2, c: 3 }), copy(Object.create({ up: 1 }, { own: { value: 1, enumerable: true } }))])); } catch (e) { out.push(e.message); }
        }
        out.join('\n')
        """;

    // Loops with one place on the operand stack: what the first left must not answer for the second.
    private const string SamePlace =
        """
        var has = Object.prototype.hasOwnProperty, long = 'l'; while (long.length < 5000) long += long;
        function two(a, b, f) { var s = ''; for (var k in a) { s += k + has.call(a, k) + a[k]; } for (k in b) { s += k + has.call(b, k) + b[k]; } for (k in f) s += k + has.call(f, k) + has.call(a, k) + f[k] + a[k]; return s; }
        function same(a, b) { var s = '', o = a, k; for (var r = 0; r < 2; r++) { for (k in o) s += k + has.call(o, k) + o[k]; o = b; } return s; }
        function of(n) { var s = ''; for (var k in n.style) if (has.call(n.style, k)) { s += k + n.style[k]; if (k === 'b') n.style = { b: 'swapped', c: 'other' }; } return s; }
        function inner(o) { var s = ''; for (var k in o) for (var j in o[k]) { s += k + j + o[k][j]; if (j === 'y') o[k].z = 1; if (has.call(o, k) && has.call(o[k], j)) s += '+'; } return s; }
        function scoped(o) { var fs = [], s = ''; for (const k in o) { let v = o[k]; { let w = 1; fs.push(function () { return k + v + w + o[k]; }); s += o[k]; } } o = { a: 'late' }; return s + fs.map(function (f) { return f(); }).join(); }
        function gone(o) { var s = '', k; for (k in o) { delete o[k]; s += has.call(o, k) + '' + o[k]; o[k] = 2; s += has.call(o, k) + '' + o[k]; k = undefined; s += o[k]; k = 1; s += o[k]; } return s; }
        function caught(o) { var s = ''; for (var k in o) { try { s += o[k]; if (has.call(o, k)) o[k](); } catch (e) { s += k + e.name; } finally { s += o[k]; } } return s; }
        function args(o) { var n = arguments.length, s = ''; for (var k in o) if (has.call(o, k)) s += k + o[k]; return s + n; }
        var out = [], up = Object.create({ x: 'up', y: 'too' }), big = {}; big[long] = 1; big.b = 2;
        for (var r = 0; r < 30; r++) {
          out.push(two({ x: 1 }, up, Object.create({ x: 'f' })), two({ x: 1, y: 2 }, Object.create({ y: 3 }), { y: 4, x: 5 }), two({}, up, null), same({ x: 1 }, up), same({ x: 1, y: 2 }, 5), of({ style: { a: 1, b: 2, c: 3 } }),
            inner({ p: { x: 1, y: 2 }, q: { y: 3, z: 4 } }), scoped({ a: 1, b: 2 }), gone({ a: 1, b: 1 }), caught({ a: 1, b: function () { this.late = 1; }, c: 3 }), args({ a: 1, b: 2 }, 1), two(big, big, up).length);
        }
        out.join('\n')
        """;

    // Very many keys, whose list is charged, and a long walk that is compiled while it runs.
    private const string Many =
        """
        function count(o) { var n = 0, l = 0; for (var k in o) { n++; l += o[k]; } return n + ':' + l; }
        var big = {}, ord = {}; for (var i = 0; i < 5000; i++) big['k' + i] = i; for (var i = 0; i < 120; i++) ord['k' + i] = i;
        var s = ''; for (var r = 0; r < 20; r++) s += count(ord) + ' ' + (r % 9 ? '' : count(big)) + ' ';
        var n = 0; for (var k in big) for (var j in ord) { n += ord[j]; if (n > 3e5) { ord.late = 1; break; } }
        s + n
        """;

    // Recursion from inside loops, deeper than the thread's stack: each level's walk is handed to the interpreter in the middle. The
    // innermost call changes the object that all the levels are walking, or gives its prototype a key. No built-in is called far down: where
    // the stack ends such a call may be refused, and that depends on the tier.
    private const string Deep =
        """
        var calls = 0;
        function walk(o, n, change) { var s = 0; if (n === 0) change(o); for (var k in o) { s = (s * 3 + o[k] + (k === 'b' && n > 0 ? walk(o, n - 1, change) : 0)) % 1000003; } return s; }
        function pair(o, p, n) { var s = ''; for (var k in o) for (var j in p) { if (k === 'b' && j === 'y' && n > 0) s = pair(o, p, n - 1).length + s; s += k + j; } for (var z in null) s += z; return s; }
        function framed(o, n) { var a = arguments, s = a.length; for (var k in o) { s = (s * 3 + o[k] + (k === 'b' && n > 0 ? framed(o, n - 1) : 0)) % 1000003; } return s; }
        function guarded(o, n) { var s = 0; for (var k in o) { try { if (k === 'b' && n > 0) s = (s * 3 + guarded(o, n - 1)) % 1000003; if (n === 0 && k === 'c') throw k; s += o[k]; } catch (e) { s += 7; o.d = 4; } } return s; }
        var above, none = function () { }, changes = [none, function (o) { o.late = 5; }, function (o) { delete o.c; }, function (o) { o.a = 9; }, function (o) { above.up = 11; }];
        for (var i = 0; i < 100; i++) { walk({ a: 1, b: 2, c: 3 }, i % 5, changes[i % 4]); pair({ a: 1, b: 2 }, { x: 1, y: 2 }, i % 3); framed({ a: 1, b: 2, c: 3 }, i % 4); guarded({ a: 1, b: 2, c: 3 }, i % 4); }
        var out = [];
        for (var c = 0; c < changes.length; c++) { above = {}; var o = Object.create(above); o.a = 1; o.b = 2; o.c = 3; out.push(walk(o, 4000, changes[c])); }
        out.push(pair({ a: 1, b: 2 }, { x: 1, y: 2 }, 1500).length, framed({ a: 1, b: 2, c: 3 }, 3000), guarded({ a: 1, b: 2, c: 3 }, 3000)); out.join()
        """;

    [Theory]
    [InlineData(Objects)]
    [InlineData(Changing)]
    [InlineData(Callees)]
    [InlineData(Leaving)]
    [InlineData(Elements)]
    [InlineData(SamePlace)]
    [InlineData(Many)]
    public void ARunIsTheSameInterpretedAndCompiled(string source) => FramelessCallTests.AssertSameAtEveryLimit(source, 8);

    [Theory]
    [InlineData(256)]
    [InlineData(1024)]
    [InlineData(4096)]
    public void TheInterpreterGoesOnWithTheLoopWhenTheStackRunsOut(int kilobytes) => FramelessCallTests.AssertSameAtEveryLimit(Deep, 4, kilobytes << 10);

    // A function compiled as several methods: a loop that lies in one of them is walked there, one that goes over several is the engine's.
    [Fact]
    public void LoopsInAFunctionCutIntoSeveralMethods()
    {
        string reads = string.Concat(Enumerable.Repeat("s += o.x; ", 300));
        string source = "function f(o, p) { var s = 0; for (var k in p) { s += p[k]; if (k === 'b') p.late = 1; } " + reads + "for (var k in p) { " + reads + "if (k === 'a') { " + reads + "p.later = 2; } " + reads
            + "s += k.length; } " + reads + "for (var k in p) for (var j in p) s += k.length * j.length; return s; } var r = ''; for (var i = 0; i < 12; i++) r += f({ x: i }, { a: 1, b: 2, c: 3 }) + ' '; r";
        FramelessCallTests.AssertSameAtEveryLimit(source, 8);

        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = true, CompileThreshold = 1 });
        engine.Evaluate(source, cancellationToken: TestContext.Current.CancellationToken);
        var function = (ScriptFunction)engine.Evaluate("f", cancellationToken: TestContext.Current.CancellationToken).Ref!;
        SplitCode methods = Assert.IsType<SplitCode>(function.Code.Compiled?.Target);
        List<Analysis.Walk> walks = Analysis.Of(function.Code)!.Walks;
        Assert.Equal(4, walks.Count);
        Assert.True(walks.Count(w => !methods.Plan.Starts.Any(start => start > w.First && start <= w.Last)) is > 0 and < 4);
    }
}
