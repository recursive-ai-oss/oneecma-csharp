using System.Globalization;
using System.Text;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// The interpreter runs a frequent sequence of instructions in one step (<see cref="Instr.Fast"/>, Compiler.Mark). Compiled code and a
/// traced replay read the plain instructions, so a run must be the same in all three: values, <c>err.stack</c>, steps, billed bytes, the
/// recording, and where a limit stops it.
/// </summary>
public sealed class InterpreterStepsTests
{
    // Each function is made of some of the forms, on operands that take them and on ones that don't: getters, proxies, missing and inherited
    // properties, variables read too early, texts, BigInts.
    internal const string Forms =
        """
        var log = [];
        let early = function () { return tooSoon; }, count = 0;
        function P(a, b) { this.a = a; this.b = b; this.n = null; this.f = 5; }
        P.prototype.up = 7; P.prototype.m = function (x) { return x; };
        function gets(o, k) { var v = o.a; if (o.b) v = o.up; var w = o.n && o.a; var t = o.a || o.b; return [v, w, t, o[k], o.m(k), o.m(1), o.length].join(); }
        function own(x) { var a = this.a, b; b = this.b; this.a = x; this.n = null; this.b = 3; return a + b + (this.up || 0); }
        function sets(o, v) { o.a = v; o.b = 1; o.n = null; o.a = 'text'; return { a: v, b: 2, c: 'x', d: null, e: o }; }
        function tests(o, x, y) {
          var s = '';
          if (x === y) s += 1; if (x !== y) s += 2; if (x == y) s += 3; if (x != y) s += 4; if (!x) s += 5; if (x) s += 6;
          if (null === x) s += 7; if (0 !== x) s += 8; if ('a' === x) s += 9; if (null !== o.n) s += 'a'; if (5 === o.f) s += 'b'; if (typeof x === 'number') s += 'c'; if ('string' !== typeof x) s += 'd';
          if (o.f & 4) s += 'e'; if (4 & o.f) s += 'f'; s += (o.f & 1) + (3 & o.f); if (x === null) s += 'g'; if (x === 1) s += 'h'; if (typeof x == 10n) s += 'i';
          var z = 0 === x || null === y, u = x === y && y, w; if (w = x) s += 'j'; w = y; s += (x === y) + (x !== null); return s + z + typeof u + (void 0) + !0 + -1;
        }
        function pick(x) { switch (x) { case 0: return 'zero'; case 1: return 'one'; case 'a': return 'A'; case 'bb': count++; case 1.5: return 'more'; case 10n: return 'big'; default: return typeof x; } }
        function loops(a) { var s = 0; for (var i = 0; i < a.length; i++) { s += a[i]; } for (var j = 0; j < 3; j++) { count++; } return s; }
        function held(a, b, c) { var f = function () { return a; }; return f() + b; }
        function scopes(o, v) {
          function inner(x) { n++; var { a, b } = q; return [q.a, g(x), g(1), g(v), n === m, a, b, g(q, m)].join(); }
          if (v === 5) inner(v);
          let n = 0, m = v, q = o; const g = function (x) { return x; };
          return inner(1) + inner(o) + n;
        }
        function late(x) { return pick(x) + early(); }
        var arr = [1, 2, 3], proxy = new Proxy(new P(1, 2), { get: function (t, k) { log.push(String(k)); return t[k]; }, set: function (t, k, v) { log.push('set ' + String(k)); t[k] = v; return true; } });
        var things = [new P(1, 2), new P(null, 'b'), Object.create(new P(3, 4)), proxy, { get a() { log.push('get'); return 1; }, set a(v) { log.push('set'); }, b: 0, n: 1, f: 4, m: String }, { a: 1 }, arr, 'text', 5, null, undefined, Object.freeze(new P(1, 2))];
        var values = [0, 1, 5, 1.5, NaN, -0, 'a', 'bb', 'b' + 'b', '', null, undefined, true, 10n, 'y'.repeat(3000), arr, proxy];
        var out = [];
        function run(name, call) { try { out.push(name + call()); } catch (e) { out.push(name + e.stack); } }
        for (var r = 0; r < 3; r++) {
          things.forEach(function (o, i) {
            var x = values[(i * 5 + r) % values.length], y = values[(i * 3 + r * 7) % values.length];
            run('gets ', function () { return gets(o, 'a'); }); run('own ', function () { return own.call(o, x); }); run('sets ', function () { return Object.keys(sets(o, x)).join(); });
            run('tests ', function () { return tests(o, x, y); }); run('loops ', function () { return loops(o); }); run('scopes ', function () { return scopes(o, x); });
          });
          values.forEach(function (x, i) { run('pick ', function () { return pick(x); }); run('held ', function () { return held(x, 1); }); run('same ', function () { return tests(things[0], x, values[(i + r) % values.length]); }); });
          run('late ', function () { return late(1); });
        }
        let tooSoon = 1;
        run('late ', function () { return late(1); });
        [out.join('\n'), log.join(), count].join('\n')
        """;

    // Random programs of the same forms: __case(n) answers with the length and a hash of everything program n returned, logged and threw.
    internal const string Programs =
        """
        var log = [];
        var LONG = 'y'.repeat(5000), LONG2 = 'z' + 'y'.repeat(4999);
        function Point() { this.a = 1; this.b = null; this.n = 2; }
        function Other() { this.n = 3; this.a = 'a'; }
        Other.prototype.b = 7; Other.prototype.m = function (x) { return x; };
        var cat = function (a, b) { return a + b; };
        var makers = [
          () => undefined, () => null, () => true, () => false, () => 0, () => -0, () => 1, () => 2, () => 5, () => NaN, () => 1.5, () => -1, () => 4294967298,
          () => '', () => 'a', () => 'b', () => 'ab', () => cat('a', 'b'), () => 'number', () => cat('num', 'ber'), () => cat(LONG, ''), () => LONG, () => LONG2, () => 10n, () => Symbol.iterator,
          () => ({ a: 1, b: 2, n: 3 }), () => ({ a: null, b: 'a', n: 9 }), () => ({ n: 1.5, a: undefined, b: false }), () => ({ a: 1 }), () => new Point(), () => new Other(), () => Object.create(new Other()),
          () => ({ get a() { log.push('get a'); return 1; }, set a(v) { log.push('set a ' + show(v)); }, b: 1, n: 2 }), () => ({ get a() { throw new Error('no a'); }, set b(v) { throw new Error('no b'); }, n: 1 }),
          () => Object.freeze({ a: 1, b: null, n: 4 }), () => new Proxy({ a: 1, b: 2, n: 3 }, { get(t, k) { log.push('trap ' + String(k)); return t[k]; }, set(t, k, v) { log.push('trap set ' + String(k)); t[k] = v; return true; } }),
          () => [1, 2, 3], () => ['a', null, 0], () => [], () => [, 1], () => Object.assign([1, 2], { a: 5, b: 0 }), () => new Uint8Array(3), () => function f(x) { return x; }, () => Math.max, () => ({ length: 2, a: 0 }), () => new String('abc'),
          () => ({ valueOf() { log.push('valueOf'); return 1; } }), () => ({ m(x) { return x; }, a: { a: 1, b: null, n: 8 }, b: [1, 2], n: 0 }),
          () => typeof $262 === 'undefined' ? undefined : $262.IsHTMLDDA,
        ];
        function show(v) { return typeof v === 'symbol' ? 'sym' : typeof v === 'bigint' ? v + 'n' : typeof v === 'string' ? (v.length > 12 ? 's' + v.length : '"' + v + '"') : v === null ? 'null' : typeof v === 'function' ? 'f' : typeof v === 'object' ? keys(v) : Object.is(v, -0) ? '-0' : String(v); }
        function keys(o) { var t = '{'; try { Object.keys(o).slice(0, 6).forEach(function (k) { var d = Object.getOwnPropertyDescriptor(o, k); t += k + ':' + (d && 'value' in d ? (typeof d.value === 'object' && d.value !== null ? 'o' : typeof d.value === 'string' ? 's' + d.value.length : show(d.value)) : '?') + ' '; }); } catch (e) { t += e; } return t + '}'; }

        var seed = 1;
        function rnd(n) { seed = (seed * 1103515245 + 12345) & 0x7fffffff; return (seed >> 8) % n; }
        function pick(a) { return a[rnd(a.length)]; }
        var locals = ['x', 'y', 'z', 'u', 'v'], outer = ['s0', 's1', 's2'], props = ['a', 'b', 'n', 'length', 'm'];
        function constant() { return pick(['0', '1', '2', '-1', '5', '1.5', 'null', 'void 0', 'undefined', 'true', 'false', '!0', '!1', '"a"', '"ab"', '""', '-0', '10n', 'LONG']); }
        function value() { return rnd(3) ? pick(locals) : constant(); }
        function holder() { return pick([pick(locals), pick(locals), 'this', pick(outer), 'x.a']); }
        function place() { return pick([pick(locals), pick(locals), pick(outer), holder() + '.' + pick(props), holder() + '[' + pick(locals) + ']']); }
        function expr(d) {
          switch (rnd(d > 2 ? 6 : 18)) {
            case 0: case 1: return value();
            case 2: case 3: return pick(locals) + '.' + pick(props);
            case 4: return holder() + '.' + pick(props);
            case 5: return pick(outer);
            case 6: return pick(locals) + '[' + value() + ']';
            case 7: return 'typeof ' + pick(locals) + pick([' === ', ' !== ', ' == ', ' != ']) + pick(['"number"', '"string"', '"undefined"', '"object"', '"function"', '10n', '1.5', '1', 'null', 'LONG']);
            case 8: return '(' + pick(locals) + '.' + pick(props) + ' & ' + pick(['1', '2', '8', pick(locals)]) + ')';
            case 9: return '(' + pick(['1', '3', '8']) + ' & ' + pick(locals) + '.' + pick(props) + ')';
            case 10: return pick(['id', 'id', 'last', 'late', pick(locals)]) + '(' + args() + ')';
            case 11: return holder() + '.m(' + args() + ')';
            case 12: return '{a: ' + value() + ', b: ' + value() + ', n: ' + expr(d + 1) + '}';
            case 13: return '(' + pick(locals) + ' = ' + expr(d + 1) + ')';
            case 14: return '(' + expr(d + 1) + pick([' + ', ' - ', ' * ', ' | ']) + value() + ')';
            case 15: return '[' + value() + ', ' + value() + ']';
            case 16: return '(' + test(d + 1) + ')';
            default: return 'late';
          }
        }
        function args() { return pick(['', value(), value(), value() + ', ' + value(), value() + ', ' + value() + ', ' + value()]); }
        function test(d) {
          switch (rnd(d > 3 ? 5 : 9)) {
            case 0: return value() + pick([' === ', ' !== ', ' === ', ' !== ', ' == ', ' != ']) + pick(locals);
            case 1: return constant() + pick([' === ', ' !== ']) + pick(locals) + '.' + pick(props);
            case 2: return pick(locals) + pick([' === ', ' !== ', ' == ', ' < ', ' >= ']) + value();
            case 3: return pick(locals) + pick(['', '.' + pick(props)]);
            case 4: return pick(locals) + '.' + pick(props) + pick([' === ', ' !== ', ' > ']) + value();
            case 5: return '!(' + test(d + 1) + ')';
            case 6: return '(' + test(d + 1) + ' && ' + test(d + 1) + ')';
            case 7: return '(' + test(d + 1) + ' || ' + test(d + 1) + ')';
            default: return expr(d + 1);
          }
        }
        function block(d, n) { var t = ''; for (var i = 0; i < n; i++) t += stmt(d); return t; }
        function stmt(d) {
          switch (rnd(d > 2 ? 7 : 15)) {
            case 0: case 1: return pick(locals) + ' = ' + expr(1) + '; ';
            case 2: return holder() + '.' + pick(props) + ' = ' + value() + '; ';
            case 3: return holder() + '.' + pick(props) + ' = ' + expr(1) + '; ';
            case 4: return pick(outer) + pick([' = ', ' = ', ' += ']) + value() + '; ';
            case 5: return test(1) + pick([' && ', ' || ']) + '(' + pick(locals) + ' = ' + expr(2) + '); ';
            case 6: return place() + pick(['++; ', '--; ', ' = ' + value() + '; ']);
            case 7: case 8: return 'if (' + test(0) + ') { ' + block(d + 1, 1 + rnd(2)) + '} ' + (rnd(2) ? 'else { ' + block(d + 1, 1) + '} ' : '');
            case 9: { var l = pick(locals), t = 'switch (' + l + ') { '; for (var i = 0, n = 1 + rnd(6); i < n; i++) t += 'case ' + pick(['0', '1', '2', '5', '1.5', '"a"', '"ab"', '"b"', '"number"', '10n', 'null', 'LONG', pick(locals)]) + ': ' + (rnd(3) ? block(d + 1, 1) + (rnd(3) ? 'break; ' : '') : ''); return t + (rnd(2) ? 'default: ' + block(d + 1, 1) : '') + '} '; }
            case 10: { var k = 'i' + d; return 'for (var ' + k + ' = 0; ' + k + ' < ' + pick(['x', 'y', 'u', 's0']) + '.length && steps++ < 40; ' + k + '++) { ' + block(d + 1, 1) + pick(['', 'z = u[' + k + ']; ', 'if (z = x[' + k + ']) v = z; ']) + '} '; }
            case 11: { var j = 'j' + d; return 'for (var ' + j + ' = 0, e' + d + ' = ' + pick(['x', 'u', 'y']) + '; ' + j + ' < e' + d + '.length; ' + j + '++) { if (steps++ > 40) break; ' + block(d + 1, 1) + '} '; }
            case 12: return 'try { ' + block(d + 1, 2) + '} catch (e) { note(e); ' + block(d + 1, 1) + '} ';
            case 13: return 'var { a: ' + pick(locals) + ', b: ' + pick(locals) + ' } = ' + pick(locals) + '; ';
            default: return 'return ' + expr(0) + '; ';
          }
        }
        function note(e) { log.push(e && e.stack ? String(e.stack).split('\n').slice(0, 4).join(' / ') : show(e)); }
        function make(n) {
          seed = n * 7919 + 17;
          var strict = rnd(2) ? '"use strict"; ' : '';
          var params = pick([['x', 'y', 'z'], ['x', 'y'], ['x'], ['x', 'y', 'z', 'u', 'v']]);
          // Parameters in the frame, or in a scope that a closure holds.
          var held = rnd(4) === 0 ? 'keep = function () { return [' + params.join(', ') + ']; }; ' : '';
          var rest = locals.filter(function (l) { return params.indexOf(l) < 0; });
          var f = 'function f(' + params.join(', ') + ') { ' + strict + (rest.length ? 'var ' + rest.map(function (l, i) { return rnd(2) ? l : l + ' = ' + pick(params) + pick(['', '.a', '.n']); }).join(', ') + '; ' : '') + held + block(0, 3 + rnd(6)) + 'return ' + expr(1) + '; }';
          var text = 'var steps = 0, keep = null; let s0 = ' + pick(['[1, 2]', '{a: 1, n: 2}', '1', '"ab"']) + ', s1 = ' + constant() + '; const s2 = ' + pick(['{a: null, b: 1, n: 8, m(x) { return x; }}', 'null', '3']) + '; '
            + 'function id(x) { return x; } const last = function (x, y, z) { return z || y || x; }; ' + f + ' return { f: f, reset: function () { steps = 0; }, state: function () { return show(s0) + show(s1) + (keep ? keep().map(show).join() : ""); } }; let late = 1;';
          return new Function(text)();
        }
        function __case(n) {
          var out = [];
          try {
            var p = make(n);
            for (var i = 0; i < 90; i++) {
              log.length = 0;
              var r;
              var a = makers[(i * 7 + n) % makers.length](), b = makers[(i * 11 + n * 3) % makers.length](), self = makers[(i * 5 + n) % makers.length]();
              try { p.reset(); r = show(i % 6 === 5 ? new p.f(a, b, i, a, b) : p.f.call(self, a, b, i & 1 ? b : i, a, b)); } catch (e) { r = '!'; note(e); }
              out.push(r + show(a) + show(self) + log.join('|') + p.state());
            }
          } catch (e) { out.push(String(e)); }
          var h = 0, t = out.join('\n');
          for (var k = 0; k < t.length; k++) h = (h * 31 + t.charCodeAt(k)) | 0;
          return n + ' ' + t.length + ' ' + h;
        }
        """;

    [Fact]
    public void AStepOfSeveralInstructionsIsStoppedWhereItsInstructionsAre() => FramelessCallTests.AssertSameAtEveryLimit(Forms, 12);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void RandomProgramsAreTheSameInEveryTier(int part)
    {
        // ONEECMA_STEP_PROGRAMS: how many programs each part runs.
        int each = int.TryParse(Environment.GetEnvironmentVariable("ONEECMA_STEP_PROGRAMS"), out int n) ? n : 4;
        for (int i = part * each; i < (part + 1) * each; i++)
        {
            FramelessCallTests.AssertSameAtEveryLimit(Programs + "\n__case(" + i.ToString(CultureInfo.InvariantCulture) + ")", 1);
        }
    }

    // More locals than an operand of two values in one step has room for, in a function of a few instructions.
    [Theory]
    [InlineData(32_766)]
    [InlineData(32_768)]
    [InlineData(40_000)]
    [InlineData(70_000)]
    public void AFunctionWithManyLocals(int locals)
    {
        var source = new StringBuilder("function f(o) { var ");
        for (int i = 0; i < locals; i++)
        {
            source.Append(i == 0 ? "v" : ", v").Append(i);
        }

        string last = "v" + (locals - 1).ToString(CultureInfo.InvariantCulture), before = "v" + (locals - 2).ToString(CultureInfo.InvariantCulture);
        source.Append($"; {last} = 5; {before} = {last}; o.a = {last}; if ({before} === {last}) o.b = {before}; return [{before}, {last}, o.a, {last} + {before}, o[{last}], {{ x: {last}, y: {before} }}.y, sum({last}, {before}, {last}, {before}, 1)].join(); }} function sum(a, b, c, d, e) {{ return a + b + c + d + e; }} f({{}})");
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = false });
        Assert.Equal("5,5,5,10,,5,21", engine.Evaluate(source.ToString(), cancellationToken: TestContext.Current.CancellationToken).AsString);
    }

    // How deep script recurses through an operation depends on the .NET frames under it. Subtraction is the measure: it has been called straight
    // from the loop all along. An operation run in RunCold, whose frame is large, reached less than a third as deep before .NET optimized it.
    [Theory]
    [InlineData("n => new A(n)")]
    [InlineData("n => +v(f, n)")]
    [InlineData("n => 4 / v(f, n)")]
    [InlineData("n => 4 % v(f, n)")]
    [InlineData("n => 4 ^ v(f, n)")]
    [InlineData("n => v(f, n) << 1")]
    [InlineData("n => v(f, n) >> 1")]
    [InlineData("n => v(f, n) >>> 1")]
    [InlineData("n => 4 + v(f, n)")]
    [InlineData("n => { var o = {}, k = v(f, n); return o[k]; }")]
    [InlineData("n => { var o = { get m() { if (n > 0) f(n - 1); return String; } }, k = 'm'; return o[k](1); }")]
    public void ScriptRecursesAsDeepThroughOperationsOfTheLoop(string function)
    {
        string source = "class B { constructor(n) { if (n > 0) new A(n - 1); } } class A extends B { constructor(n) { super(n); } }\n"
            + "const v = (f, n) => ({ valueOf() { return n > 0 ? f(n - 1) : 1; }, toString() { if (n > 0) f(n - 1); return 'a'; } });\n"
            + "function max(f) { let lo = 0, hi = 20000; while (lo < hi) { const m = (lo + hi + 1) >> 1; try { f(m); lo = m; } catch (e) { hi = m - 1; } } return lo; }\n"
            + "const minus = n => 4 - v(minus, n), f = " + function + "; [max(minus), max(f), max(minus)].join()";
        string result = "";
        var thread = new Thread(
            () =>
            {
                var limits = new EngineLimits { Fuel = long.MaxValue / 2, MaxAllocatedBytes = long.MaxValue / 2, MaxCallDepth = 1_000_000, MaxNativeDepth = 1_000_000 };
                result = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = false, Limits = limits }).Evaluate(source, cancellationToken: CancellationToken.None).AsString;
            },
            4 << 20);
        thread.Start();
        thread.Join();
        int[] depths = [.. result.Split(',').Select(d => int.Parse(d, CultureInfo.InvariantCulture))];
        Assert.True(depths[1] >= Math.Min(depths[0], depths[2]) * 0.65, result);
    }

    private sealed class StackAtRejection : DefaultHost
    {
        internal JsValue Stack;
        internal readonly List<string> Seen = [];
        private bool _asking;

        public override void PromiseRejectionTracker(JsObject promise, bool handled)
        {
            if (_asking || handled)
            {
                return;
            }

            _asking = true;
            Seen.Add(((JsObject)Stack.Ref!).Call(default, default).AsString);
            _asking = false;
        }
    }

    // The host is told while the function that threw is still the running one.
    [Theory]
    [InlineData("throw 1;", "5:3")]
    [InlineData("throw y + 1;", "5:3")]
    [InlineData("try { throw 1; } finally { x.a; y = 2; }", "5:3")]
    [InlineData("try { x.a; throw 1; } catch (e) { y = 2; throw e; }", "5:44")]
    [InlineData("y = x; for (const z of [1]) { y = z; throw 1; }", "5:10")]
    [InlineData("y = x.b.c;", "5:11")]
    [InlineData("y = 1; return Promise.reject(y);", "5:25")]
    public void AHostSeesWhereARejectionWasThrown(string statement, string place)
    {
        string source = "async function g(x) {\n  await 0;\n  x.a;\n  var y = 1;\n  " + statement + "\n}\nfor (var i = 0; i < 4; i++) g({});";
        foreach (int compileAfter in (int[])[0, 1])
        {
            var host = new StackAtRejection();
            var engine = new ScriptEngine(new ScriptEngineOptions { Host = host, CompileHotCode = compileAfter > 0, CompileThreshold = compileAfter });
            host.Stack = engine.Evaluate("(function probe() { return new Error().stack })", "probe.js", TestContext.Current.CancellationToken);
            try
            {
                engine.Evaluate(source, "case.js", TestContext.Current.CancellationToken);
            }
            catch (JsException)
            {
                // The rejections are not handled.
            }

            // Only what was rejected while g ran; the call of the built-in rejects its own promise first.
            string[] places = [.. host.Seen.Select(s => s.Split('\n')).Where(s => s.Length > 2).Select(s => s[2].Trim()).Distinct()];
            Assert.Equal(["at g (case.js:" + place + ")"], places);
        }
    }

    [Fact]
    public void EveryFormIsMade()
    {
        Assert.SkipUnless(Compiler.Forms, "the run writes no forms");

        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = false });
        engine.Evaluate(Forms + "; function more(x, y) { x = y; early(x, y); early(1); if ((x = y) !== null) x = y; count++; var q = things[0], p = q[x], t = q.a; return id.call(p, t, early, count); } var id = more;", cancellationToken: TestContext.Current.CancellationToken);
        var made = new HashSet<Op>();
        foreach (string name in "gets own sets tests pick loops held scopes late more run".Split(' '))
        {
            engine.Evaluate("try { " + name + "(); } catch (e) { }", cancellationToken: TestContext.Current.CancellationToken);
            Add(((ScriptFunction)engine.Evaluate(name, cancellationToken: TestContext.Current.CancellationToken).Ref!).Code);
        }

        Assert.Equal("", string.Join(' ', Enum.GetValues<Op>().Where(op => op >= Op.FGetLocal && !made.Contains(op))));

        void Add(FunctionCode code)
        {
            foreach (Instr i in code.Ops)
            {
                made.Add(i.Fast);
                Assert.True(i.Op < Op.FGetLocal);
            }

            foreach (FunctionCode inner in code.Functions)
            {
                Add(inner);
            }
        }
    }
}
