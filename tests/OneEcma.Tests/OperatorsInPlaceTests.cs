using System.Globalization;
using RecursiveAI.OneEcma.Diagnostics;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Compiled code tests ===, !==, == and != in place where one side is a constant or a number, typeof x === "..." as one test, and
/// passes a string through "" + x (Jit/Translator.cs). For every kind of value and every place a comparison can stand, the answer, the
/// conversions a script can see, the stack of an error, the steps, the bytes billed and the recording must be the interpreter's.
/// Set <c>ONEECMA_OPERATOR_SWEEP=full</c> for every case; otherwise a part of them runs.
/// </summary>
public sealed class OperatorsInPlaceTests
{
    private static readonly bool Full = Environment.GetEnvironmentVariable("ONEECMA_OPERATOR_SWEEP") == "full";

    public static TheoryData<int> Parts() => [.. Enumerable.Range(0, Full ? 48 : 4)];

    [Theory]
    [MemberData(nameof(Parts))]
    public void EveryOperatorOnEveryKindOfValue(int part)
    {
        string source = Operators + "\nvar all_ = []; for (var i_ = " + (Full ? part : part * 11) + "; i_ < __cases; i_ += 48) all_.push(i_ + ' ' + __case(i_)); all_.join('\\n')";
        string interpreted = Run(source, 0, 0);
        Assert.StartsWith("value ", interpreted, StringComparison.Ordinal);
        foreach ((int compileAfter, int hotAfter) in (ReadOnlySpan<(int, int)>)[(1, 0), (1, 2), (20, 9)])
        {
            Assert.Equal(interpreted, Run(source, compileAfter, hotAfter));
        }
    }

    // A literal that only the operator reads is not loaded: its slot still holds what was there before, here the method that was called.
    [Theory]
    [InlineData("\"\" + \"z\"", "z")]
    [InlineData("\"z\" + \"\"", "z")]
    [InlineData("\"\" + \"\"", "")]
    [InlineData("\"\" + \"\" + \"z\"", "z")]
    [InlineData("\"y\" + \"z\"", "yz")]
    [InlineData("(s + \"\") + (\"\" + \"z\")", "{0}z")]
    [InlineData("\"\" + \"z\" === \"z\"", "true")]
    [InlineData("\"a\" === \"a\"", "true")]
    [InlineData("\"a\" == \"b\"", "false")]
    [InlineData("typeof \"a\" === \"string\"", "true")]
    public void AnOperatorOnTwoLiterals(string expression, string expected)
    {
        string source = "function f(s) { s.slice(1); return " + expression + "; } [f('ab'), f('cd'), f('ef'), f('gh')].join()";
        string interpreted = Run(source, 0, 0);
        Assert.StartsWith("value " + string.Join(',', "ab cd ef gh".Split(' ').Select(s => expected.Replace("{0}", s, StringComparison.Ordinal))) + "\n", interpreted, StringComparison.Ordinal);
        Assert.Equal(interpreted, Run(source, 1, 0));
        Assert.Equal(interpreted, Run(source, 1, 2));
    }

    private static string Run(string source, int compileAfter, int hotAfter)
    {
        const long Fuel = 2_000_000_000;
        var engine = new ScriptEngine(new ScriptEngineOptions
        {
            Limits = new EngineLimits { Fuel = Fuel, MaxAllocatedBytes = long.MaxValue },
            CompileHotCode = compileAfter > 0,
            CompileThreshold = compileAfter,
            HotThreshold = hotAfter,
            Configure = e =>
            {
                JsInterface all = e.MainRealm.DefineInterface(new JsInterfaceDefinition("HTMLAllCollection", new JsBrand("HTMLAllCollection")) { IsHtmlDda = true });
                e.MainRealm.DefineData(e.MainRealm.Global, "all", JsValue.FromObject(all.NewObject("all")));
            },
        });
        string outcome;
        try
        {
            outcome = "value " + engine.ToDisplayString(engine.Evaluate(source, "case.js", TestContext.Current.CancellationToken));
        }
        catch (JsException e)
        {
            outcome = "error " + (e.Report is null ? e.Message : DiagnosticRenderer.Render(e.Report));
        }

        return outcome + string.Create(CultureInfo.InvariantCulture, $"\nbilled {engine.AgentInternal.Allocated}\nsteps {Fuel - engine.AgentInternal.FuelRemaining}")
            + "\nlog " + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(engine.RecordLog.ToArray()));
    }

    private const string Operators =
        """
        var log = [];
        function Point() { this.p = 1; }
        class Cls { }
        var LONG = 'y'.repeat(5000), LONG2 = 'z' + 'y'.repeat(4999), LONG3 = 'y'.repeat(4999) + 'z';
        var sym = Symbol('s'), obj = { p: 'a' }, arr = [1], fn = function () { }, big = 10n;
        var dda = all;
        var cat = function (a, b) { return a + b; };
        // Made anew for each call: comparing a rope makes it flat, and bills it.
        var makers = [
          () => undefined, () => null, () => true, () => false, () => 0, () => -0, () => 1, () => -1, () => 5, () => NaN, () => 1.5, () => 1e21, () => 4294967298, () => Infinity,
          () => '', () => 'a', () => 'b', () => 'ab', () => cat('a', 'b'), () => 'string', () => cat('str', 'ing'), () => 'object', () => 'undefined', () => 'function', () => 'null',
          () => '1', () => ' 1 ', () => 'true', () => '10', () => 'constant text of 30 characters', () => cat('constant text of 30 ', 'characters'), () => cat('constant text of 30 ', 'charakters'),
          () => cat(LONG, ''), () => LONG, () => cat('yy', LONG.slice(2)), () => cat(LONG.slice(1), 'z'), () => LONG2, () => cat('some longer text', ' that is a rope'),
          () => sym, () => Symbol('s'), () => 10n, () => big, () => 0n, () => 1n, () => obj, () => ({}), () => arr, () => [], () => ['a'], () => fn, () => Math.max, () => fn.bind(null), () => Cls,
          () => new Proxy({}, {}), () => new Proxy(fn, {}), () => new Point(), () => /a/, () => new Date(0), () => new String('a'), () => new Number(1), () => new Map(),
          () => ({ valueOf() { log.push('valueOf'); return 1; }, toString() { log.push('toString'); return 'a'; } }),
          () => ({ [Symbol.toPrimitive](h) { log.push(h); return 'ab'; } }),
          () => ({ valueOf() { throw new Error('no value'); } }), () => ({ toString: null, valueOf: null }), () => dda, () => (function () { return arguments; })(1, 2),
        ];
        function show(v) { return typeof v === 'symbol' ? 'sym' : typeof v === 'bigint' ? v + 'n' : typeof v === 'string' ? (v.length > 12 ? 's' + v.length : '"' + v + '"') : v === null ? 'null' : typeof v === 'object' || typeof v === 'function' ? 'o' : Object.is(v, -0) ? '-0' : String(v); }
        function ask(f, v, w) { log.length = 0; var r; try { r = show(f(v, w)); } catch (e) { r = e + ' ' + (e.stack || '').split('\n').slice(0, 3).join(' / ').replace(/f\d+/g, 'f'); } return log.length ? r + '[' + log.join() + ']' : r; }

        var constants = ['undefined', 'void 0', 'null', 'true', 'false', '0', '-0', '1', '-1', '1.5', '1e21', '4294967298', '(0 / 0)', '""', '"a"', '"b"', '"ab"', '"1"', '"10"', '10n',
          '"string"', '"strong"', '"number"', '"boolean"', '"undefined"', '"function"', '"object"', '"symbol"', '"bigint"', '"constant text of 30 characters"', JSON.stringify(LONG)];
        var operators = ['===', '!==', '==', '!='];
        var places = [
          t => 'return ' + t + ';', t => 'if (' + t + ') return 1; return 2;', t => 'if (' + t + ' && y) return 1; return 2;', t => 'if (' + t + ' || y) return 1; return 2;',
          t => 'return ' + t + ' && y;', t => 'return ' + t + ' || y;', t => 'return !(' + t + ');', t => 'return 1 + (' + t + ' ? 2 : 3);', t => 'return cat(7, ' + t + ');',
          t => 'var n = 0; while (' + t + ') { if (n++ > 2) break; } return n;', t => 'if (y !== 7 && ' + t + ' && y !== 8 && ' + t + ') return 1; return 2;', t => 'if (y === 7 || ' + t + ' || y === 8) return 1; return 2;',
          t => 'var r = 0; try { if (' + t + ') throw 1; r = 2; } catch (e) { r = 3; } finally { r = r + 1; } return r;', t => 'try { return ' + t + '; } catch (e) { return "" + e; }',
          t => 'for (var i = 0, r = 0; i < 3; i++) { r = r + (' + t + ' ? i : 10); } return r;',
        ];
        var pad = ' if (y === 987654) { var q = 0, u = {}; ' + 'q = q + 1; u.a = q; u.b = u.a; if (u.a == null) q = 3;'.repeat(12) + ' return q; } ';
        // A frameless function, one with a frame (it uses arguments), one long enough to have its small operations in place, and that with a frame.
        var forms = [b => b, b => 'if (arguments.length > 5) return arguments; ' + b, b => pad + b, b => 'if (arguments.length > 5) return arguments; ' + pad + b];
        var count = 0;
        function make(body, form) { return new Function('x', 'y', '/*' + form + '*/' + forms[form](body).replace(/^/, '') + ' //# ' + (count++)); }
        function run(test, form, few) {
          var text = [];
          places.forEach(function (place, at) {
            if (few && at !== 1 && at !== 4 && at !== 12 && at !== form) return;
            var f = make(place(test), form);
            for (var i = 0; i < 40; i++) f(i & 1 ? 'a' : i, i);
            makers.forEach(function (m) { text.push(ask(f, m(), 9)); });
          });
          return test.slice(0, 60) + ' form ' + form + ': ' + text.join(' ');
        }

        var tests = [];
        constants.forEach(function (c) { operators.forEach(function (o) {
          forms.forEach(function (_, form) {
            tests.push([[ 'x ' + o + ' ' + c, form, form > 0], ['typeof x ' + o + ' ' + c, form, form > 0]], [[c + ' ' + o + ' x', form, true], [c + ' ' + o + ' typeof x', form, true]]);
          });
        }); });
        ['"" + x', 'x + ""', '"" + (x + "")', '"b" + x', 'x + "b"', '"" + typeof x', '(typeof x) + ""', 'typeof typeof x === "string"', '"" === "" + x', '"" + x == x'].forEach(function (t) { forms.forEach(function (_, form) { tests.push([[t, form, false]]); }); });
        operators.forEach(function (o) {
          tests.push([['Object(x).p ' + o + ' "a"', 0, false], ['"a" ' + o + ' Object(x).p', 0, false], ['"number" ' + o + ' typeof Object(x).p', 0, false], ['typeof Object(x).p ' + o + ' "number"', 2, false]]);
          // A number that is no constant.
          tests.push([['(y * 1) ' + o + ' x', 0, false], ['x ' + o + ' (y - 8)', 0, false], ['x ' + o + ' (y - 8)', 2, false], ['x ' + o + ' (y - 9)', 0, true], ['(y - 9) ' + o + ' -0', 0, true], ['x ' + o + ' (y / 0 * 0)', 0, true], ['(typeof (y * 1)) ' + o + ' "number"', 0, true]]);
        });
        var pairs = makers.length * operators.length * 2;
        var pair = {};
        [0, 2].forEach(function (form) { operators.forEach(function (o) { var f = pair[o + form] = make('if (x ' + o + ' y) return true; return false;', form); }); });
        var warmed = false;
        // Both operands from outside the function: a captured variable, and the switch on a type and on numbers.
        var outer = (function () { var kept = 'string', none = null; return { a: x => typeof x === kept, b: x => none === x, c: x => "string" === kept && x === kept, set(k, n) { kept = k; none = n; } }; })();
        function sw(x) { switch (x) { case 1: return 'one'; case -1: return 'minus'; case 0: return 'zero'; case 'a': return 'a'; case null: return 'null'; case undefined: return 'undef'; case true: return 'true'; case 'ab': return 'ab'; case sym: return 'sym'; } return 'other'; }
        function swt(x) { switch (typeof x) { case 'string': return 1; case 'object': return x === null ? 2 : 3; case 'undefined': return 4; case 'number': return 5; case 'function': return 6; } return 7; }

        var __cases = tests.length + pairs + 1;
        function __case(i) {
          if (i < tests.length) return tests[i].map(t => run(t[0], t[1], t[2])).join('\n');
          i -= tests.length;
          if (i < pairs) {
            var form = i % 2 * 2, o = operators[(i >> 1) % 4], m = makers[i >> 3], f = pair[o + form];
            for (var k = 0; k < 40; k++) f(k, k & 1);
            return 'pair ' + o + ' ' + (i >> 3) + ': ' + makers.map(n => ask(f, m(), n())).join(' ') + ' self ' + (function (v) { return ask(f, v, v); })(m());
          }
          var text = [];
          for (var g of [outer.a, outer.b, outer.c, sw, swt]) { for (k = 0; k < 60; k++) g(k); text.push(makers.map(n => ask(g, n())).join(' ')); outer.set('ob' + 'ject', undefined); text.push(makers.map(n => ask(g, n())).join(' ')); }
          return text.join('\n');
        }
        """;
}
