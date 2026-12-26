namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A run of string cases in a switch is one jump in compiled code (Jit/StringCases.cs). Which case is taken, what is charged and where
/// a limit stops the script must be as when each case is compared in turn, and functions of one bytecode that differ only in the texts
/// of their cases must each keep their own.
/// </summary>
public sealed class StringSwitchTests
{
    [Theory]
    [InlineData(1, 0)]
    [InlineData(1, 2)]
    [InlineData(5, 7)]
    public void EveryKindOfCaseAndValue(int compileAfter, int hotAfter)
    {
        var limits = new EngineLimits { Fuel = 50_000_000 };
        string interpreted = FramelessCallTests.Run(Switches, limits, 0, counted: true);
        Assert.StartsWith("value ", interpreted, StringComparison.Ordinal);
        Assert.DoesNotContain("THEN@", interpreted, StringComparison.Ordinal);
        Assert.Contains("300 twins: right", interpreted, StringComparison.Ordinal);
        Assert.Equal(interpreted, FramelessCallTests.Run(Switches, limits, compileAfter, hotAfter: hotAfter, counted: true));
    }

    // The bodies are large enough for the function to be compiled as several methods, so that every case leaves the one with the jump,
    // also the case that is never taken because its label was there before.
    [Fact]
    public void CasesWithTheirBodiesInOtherMethods()
    {
        string body = string.Concat(Enumerable.Repeat("s += o.x; ", 300));
        string source = "function f(x, o) { var s = 0; switch (x) { case 'a': " + body + "break; case 'bb': " + body + "return s + 1; case 'a': " + body + "return s + 2; "
            + "case 'cc': " + body + "} return s; } var r = ''; for (var i = 0; i < 20; i++) r += f(['a', 'bb', 'cc', 'b' + 'b', 'd', i][i % 6], { x: i }) + ' '; r";
        var limits = new EngineLimits { Fuel = 50_000_000 };
        Assert.Equal(FramelessCallTests.Run(source, limits, 0, counted: true), FramelessCallTests.Run(source, limits, 1, counted: true));

        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = true, CompileThreshold = 1 });
        engine.Evaluate(source, cancellationToken: TestContext.Current.CancellationToken);
        var function = (ScriptFunction)engine.Evaluate("f", cancellationToken: TestContext.Current.CancellationToken).Ref!;
        Assert.IsType<Jit.SplitCode>(function.Code.Compiled?.Target);
    }

    // The first string case that looks at a concatenated string makes it flat and is billed for it, where a limit can stop the script.
    [Fact]
    public void LimitsStopAConcatenatedStringAtTheSameCase()
    {
        const long Fuel = 1_000_000;
        string whole = FramelessCallTests.Run(Concatenated, new EngineLimits { Fuel = Fuel }, 0, counted: true);
        long billed = Number(whole, "billed ");
        long steps = Number(whole, "steps ");
        for (int i = 0; i <= 24; i++)
        {
            foreach (EngineLimits limits in (EngineLimits[])[new() { Fuel = Fuel, MaxAllocatedBytes = Math.Max(1, billed * i / 24) }, new() { Fuel = Math.Max(1, steps * i / 24) }])
            {
                string interpreted = FramelessCallTests.Run(Concatenated, limits, 0, counted: true);
                Assert.Equal(interpreted, FramelessCallTests.Run(Concatenated, limits, 1, counted: true));
                Assert.Equal(interpreted, FramelessCallTests.Run(Concatenated, limits, 3, hotAfter: 4, counted: true));
            }
        }

        static long Number(string outcome, string after) =>
            long.Parse(outcome.Split('\n').Single(l => l.StartsWith(after, StringComparison.Ordinal))[after.Length..], System.Globalization.CultureInfo.InvariantCulture);
    }

    private const string Concatenated =
        """
        var part = 'x'.repeat(500), other = 'y';
        function rope(n) { var r = 0; for (var i = 0; i < n; i++) { switch (part + i) { case 1: r++; case 'a': r++; case 'b': r++; } } return r; }
        function ropeFound(n) { var r = 0; for (var i = 0; i < n; i++) { switch (part + 'z') { case other: r++; case 'a': r++; case 'b': r++; } switch (part + i) { case 'c': r++; } } return r; }
        function noString(n) { var r = 0; for (var i = 0; i < n; i++) { switch (part + i) { case 1: r++; case 2: r++; } } return r; }
        var r = 0; for (var i = 0; i < 12; i++) r += rope(10) + ropeFound(10) + noString(10); r
        """;

    private const string Switches =
        """
        var out = [];
        // Every value goes through f often enough for f to be compiled at every tier; an answer that changes on the way is reported.
        function each(n, f, values, times) {
          var first = values.map(function (v) { return String(f(v)); }), bad = '';
          for (var i = 0; i < (times || 30) && !bad; i++)
            for (var j = 0; j < values.length; j++) { var s = String(f(values[j])); if (s !== first[j]) bad += ' THEN@' + i + ' [' + j + '] ' + s; }
          out.push(n + ': ' + first.join(',') + bad);
        }
        function rope(a, b) { var r = a; for (var i = 0; i < b.length; i++) r += b[i]; return r; }   // a text that is not a constant, not flat at first
        var odd = [undefined, null, true, false, 0, 1, NaN, {}, [], ['a'], function () { }, Symbol('a'), 10n, new String('a'), { toString: function () { throw 1; } }];

        // The code cache: the same bytecode with other texts must not share a method. Each is hot before the next is made.
        function twinA(x) { switch (x) { case 'red': return 1; case 'green': return 2; case 'blue': return 3; default: return 0; } }
        each('twin a', twinA, ['red', 'green', 'blue', 'one', 'two', 'three', 'eno']);
        function twinB(x) { switch (x) { case 'one': return 1; case 'two': return 2; case 'three': return 3; default: return 0; } }
        each('twin b', twinB, ['red', 'green', 'blue', 'one', 'two', 'three', 'eno']);
        function twinC(x) { switch (x) { case 'two': return 1; case 'one': return 2; case 'three': return 3; default: return 0; } }
        each('twin c, order', twinC, ['red', 'green', 'blue', 'one', 'two', 'three', 'eno']);
        function twinD(x) { switch (x) { case 'eno': return 1; case 'two': return 2; case 'three': return 3; default: return 0; } }
        each('twin d, one letter', twinD, ['red', 'green', 'blue', 'one', 'two', 'three', 'eno']);
        // Texts whose characters, put one after the other, are the same
        function cutA(x) { switch (x) { case 'ab': return 1; case 'c': return 2; } return 0; }
        each('cut a', cutA, ['ab', 'c', 'a', 'bc', 'abc', '']);
        function cutB(x) { switch (x) { case 'a': return 1; case 'bc': return 2; } return 0; }
        each('cut b', cutB, ['ab', 'c', 'a', 'bc', 'abc', '']);
        function cutC(x) { switch (x) { case 'a': return 1; case 'a\0': return 2; } return 0; }
        each('cut c', cutC, ['a', 'a\0', 'a\0\0', '\0a', '']);
        function cutD(x) { switch (x) { case 'a\0': return 1; case 'a': return 2; } return 0; }
        each('cut d', cutD, ['a', 'a\0', 'a\0\0', '\0a', '']);
        // 300 functions of one bytecode, each with its own texts
        var many = [];
        for (var k = 0; k < 300; k++) many.push(new Function('x', "switch (x) { case 'k" + k + "': return 'first'; case 'q" + k + "': return 'second'; default: return 'none'; }"));
        var sum = '';
        for (var r = 0; r < 6; r++) for (var k = 0; k < 300; k++) {
          var a = many[k]('k' + k) + many[k]('q' + k) + many[k]('k' + (k + 1)) + many[k](k);
          if (a !== 'firstsecondnonenone') sum += ' ' + k + a;
        }
        out.push('300 twins: ' + (sum || 'right'));

        // Values that are no string, and text built by the script
        each('odd values', twinA, odd);
        each('odd values, empty label', function (x) { switch (x) { case '': return 'e'; case 'null': return 'n'; case 'undefined': return 'u'; case '0': return 'z'; case 'a': return 'a'; } return 'd'; }, odd.concat(['', '0', 'null', 'undefined', 'a']));
        each('ropes', function (n) { return twinA(rope('gr', n)) + ':' + twinA(rope('', n)) + ':' + twinA(rope('b', 'lue') + (n === 'x' ? '' : n)); }, ['een', 'red', '', 'x', 'eens']);

        // Order, repeats, default, falling through
        each('repeated label', function (x) { switch (x) { case 'a': return 1; case 'b': return 2; case 'a': return 3; case 'c': return 4; case 'b': return 5; } }, ['a', 'b', 'c', 'd']);
        each('default first', function (x) { var r = ''; switch (x) { default: r += 'd'; case 'a': r += 'a'; case 'b': r += 'b'; break; case 'c': r += 'c'; } return r; }, ['a', 'b', 'c', 'd', 5]);
        each('default in the middle', function (x) { var r = ''; switch (x) { case 'a': r += 'a'; default: r += 'd'; case 'b': r += 'b'; } return r; }, ['a', 'b', 'c', 5]);
        each('shared bodies', function (x) { switch (x) { case 'a': case 'bb': case 'ccc': return 1; case 'b': case 'cc': case 'aaa': return 2; } return 3; }, ['a', 'bb', 'ccc', 'b', 'cc', 'aaa', 'aa', 'c', 'bbb']);
        each('one case', function (x) { switch (x) { case 'only': return 1; } return 0; }, ['only', 'onlx', 'on', 3]);
        each('one empty case', function (x) { switch (x) { case '': return 1; } return 0; }, ['', 'a', 0, false]);
        each('no bodies', function (x) { switch (x) { case 'a': case 'b': } return x; }, ['a', 'b', 'c']);

        // Runs of strings between other labels
        var log = '';
        function seen(v) { log += '!'; return v; }
        var B = 'b';
        each('mixed labels', function (x) {
          log = '';
          var r = (function () {
            switch (x) { case 'a': return 1; case 1: return 2; case 'c': return 3; case 'd': return 4; case B: return 5; case seen('e'): return 6; case 'f': return 7; case null: return 8; case 'a': return 9; case undefined: return 10; case 'g': return 11; case true: return 12; }
            return 0;
          })();
          return r + log;
        }, ['a', 1, 'c', 'd', 'b', 'e', 'f', null, undefined, 'g', true, 'h', false, 2]);
        each('label computed', function (x) { switch (x) { case 'a' + 'b': return 1; case `cd`: return 2; case 'ab': return 3; case ('ef'): return 4; } return 0; }, ['ab', 'cd', 'ef', 'gh']);
        each('typeof', function (x) { switch (typeof x) { case 'string': return 1; case 'number': return 2; case 'object': return 3; case 'undefined': return 4; case 'function': return 5; case 'boolean': return 6; case 'symbol': return 7; } return 0; }, odd.concat(['s']));
        each('a number, always', function (x) { var r = 0; for (var i = 0; i < 3; i++) switch (i * 2) { case '0': r += 100; case '2': r += 10; break; default: r += 1; } return r; }, [1]);

        // Telling many labels apart: lengths far apart, one length, characters far apart
        each('many lengths', function (x) { switch (x) { case 'a': return 1; case 'abcdefghijklmnopqrstuvwxyzabcdefghijklmnopqrstuvwxyz': return 2; case 'abcdefghijklmnopqrstuvwxyz0123456789012345678901234567890123456789012345678901234567890123456789': return 3; case 'abc': return 4; case 'abcdefghi': return 5; case 'abcdefghijklmno': return 6; } return 0; },
          ['a', 'abcdefghijklmnopqrstuvwxyzabcdefghijklmnopqrstuvwxyz', 'abcdefghijklmnopqrstuvwxyzabcdefghijklmnopqrstuvwxyZ', 'abcdefghijklmnopqrstuvwxyz0123456789012345678901234567890123456789012345678901234567890123456789', 'abc', 'abd', 'abcdefghi', 'abcdefghijklmno', 'ab', 'abcd']);
        each('one length', function (x) { switch (x) { case 'img': return 1; case 'pre': return 2; case 'col': return 3; case 'nav': return 4; case 'div': return 5; case 'sub': return 6; case 'sup': return 7; case 'var': return 8; case 'dfn': return 9; case 'svg': return 10; case 'map': return 11; } return 0; },
          ['img', 'pre', 'col', 'nav', 'div', 'sub', 'sup', 'var', 'dfn', 'svg', 'map', 'sum', 'mag', 'dav', '\uffffmg', '\0\0\0']);
        each('odd characters', function (x) { switch (x) { case '\ud800': return 1; case '\udc00': return 2; case '\0': return 3; case '\uffff': return 4; case 'ü': return 5; case 'u\u0308': return 6; case '😀': return 7; case '😁': return 8; case 'e': return 9; case 'E': return 10; } return 0; },
          ['\ud800', '\udc00', '\0', '\uffff', 'ü', 'u\u0308', '😀', '😁', '\ud83d\ude02', 'e', 'E', '\ud801']);
        var tags = 'div span p a ul li ol table tr td th thead tbody tfoot h1 h2 h3 h4 h5 h6 img input button select option textarea form label br hr base col colgroup embed source track wbr area keygen link meta param pre listing title style script head html body noscript iframe svg math picture'.split(' ');
        var big = new Function('x', 'switch (x) {' + tags.map(function (t, i) { return "case '" + t + "': return " + i + ';'; }).join('') + '} return -1;');
        each('all tags', big, tags.concat(['', 'x', 'di', 'divs', 'tabel', 'h7', 'h0', 'Img']), 12);
        var words = [], more = [];
        for (var k = 0; k < 700; k++) { words.push('w' + (k * 7919 % 1000)); more.push("case '" + words[k] + "': return " + k + ';'); }
        each('700 cases', new Function('x', 'switch (x) {' + more.join('') + '} return -1;'), words.filter(function (w, i) { return i % 41 === 0; }).concat(['w', 'w1000', 'w999', 5]), 12);
        // Labels the engine charges for comparing (4,096 characters and more) stay out
        var long1 = 'x'.repeat(4095), long2 = 'x'.repeat(4096), long3 = 'x'.repeat(4095) + 'y';
        var longs = new Function('x', "switch (x) { case 'a': return 1; case '" + long1 + "': return 2; case '" + long2 + "': return 3; case 'b': return 4; case '" + long3 + "': return 5; } return 0;");
        each('long labels', longs, ['a', long1, long2, 'b', long3, 'x'.repeat(4094) + 'y', 'x'.repeat(4097), 'c'], 12);

        // Inside other statements
        each('in a loop', function (x) { var r = ''; outer: for (var i = 0; i < x.length; i++) { switch (x[i]) { case 'a': r += 1; continue; case 'b': break; case 'c': break outer; case 'd': r += 4; default: r += 5; } r += '.'; } return r; }, ['abcd', 'aab', 'ddxc', '', 'bbbb']);
        each('for-in keys', function (o) { var r = ''; for (var k in o) { switch (k) { case 'children': r += 'C'; break; case 'style': r += 'S'; break; case 'className': r += 'N'; break; default: r += k; } } return r; }, [{ children: 1, id: 2, className: 3 }, { style: 1 }, { a: 1, styel: 2 }, null]);
        each('in a try', function (x) {
          var r = '';
          try { switch (x) { case 'throw': throw x; case 'return': return 'R'; case 'nothing': break; default: r += seen(x); } r += 't'; } catch (e) { switch (e) { case 'throw': r += 'caught'; break; default: r += 'other'; } } finally { switch (x) { case 'finally': return 'F'; case 'nothing': r += 'n'; } }
          return r;
        }, ['throw', 'return', 'nothing', 'finally', 'else', 3]);
        each('nested', function (x) { switch (x[0]) { case 'a': switch (x[1]) { case 'a': return 'aa'; case 'b': return 'ab'; } return 'a?'; case 'b': switch (x[1]) { case 'a': return 'ba'; } } return '??'; }, ['aa', 'ab', 'ac', 'ba', 'bb', 'ca', '']);
        each('block scope', function (x) { switch (x) { case 'a': let q = 1; return (function () { return q; })(); case 'b': q = 2; return q; case 'c': return typeof q; } return 0; }.bind(null), ['a', 'd']);
        each('dead zone', function (x) { try { switch (x) { case 'a': let q = 1; return q; case 'b': return q; case 'c': q = 3; return q; } } catch (e) { return e.name; } return 0; }, ['a', 'b', 'c', 'd']);
        each('with arguments', function () { switch (arguments[0]) { case 'a': return arguments.length; case 'b': return 'b'; } return 0; }, ['a', 'b', 'c']);
        function throwing(x) { switch (x) { case 'a': return 1; case 'b': null.f; case 'c': return x.y.z; } return 0; }
        each('error position', function (x) { try { return throwing(x); } catch (e) { return e.message + e.stack.split('\n').slice(0, 2).join('|').replace(/\(.*?(\d+:\d+)\)/g, '$1'); } }, ['a', 'b', 'c', 'd']);
        // Compiled and interpreted in turns: a call that needs a frame, in a case
        each('leaving in a case', function (x) { var r = 'r'; switch (x) { case 'gen': r += [...gen(3)]; break; case 'eval': r += (0, eval)('1+1'); break; case 'both': r += [...gen(1)]; } switch (x) { case 'both': r += '2'; } return r; }, ['gen', 'eval', 'both', 'no']);
        function* gen(n) { for (var i = 0; i < n; i++) switch (String(i)) { case '0': yield 'z'; break; case '1': yield 'o'; break; default: yield i; } }

        out.join('\n')
        """;
}
