namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A function that only reads the length and the elements of <c>arguments</c> runs without a frame and reads them from the span it was
/// called with (Jit/Frameless.cs). Nothing may tell: what a read gives, when the object is there and who has changed it, what is billed,
/// where a limit stops the run, and what the frame has that such a call gets when the host stack runs out under it.
/// </summary>
public sealed class ArgumentsWithoutFrameTests
{
    // Numbers of arguments and every kind of key, strict and sloppy, called in every way.
    private const string Kinds =
        """
        function heat(f) { var r; for (var i = 0; i < 80; i++) r = f(i); return r; }
        function all(a, b) { 'use strict'; var s = arguments.length + ':' + a + ',' + b; for (var i = 0; i < arguments.length; i++) s += '|' + arguments[i]; return s; }
        function loose(a, b) { var s = arguments.length + ':' + a + ',' + b; for (var i = 0; i < arguments.length; i++) s += '|' + arguments[i]; return s; }
        function key(k) { 'use strict'; return String(arguments[k]); }
        function key2(k) { return String(arguments[k]); }
        function none() { return arguments.length + String(arguments[0]); }
        heat(function (i) {
          var o = { all: all, loose: loose };
          return [all(), all(1), all(1, 2), all(1, 2, 3), all(1, 2, 3, 4), all(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12), all(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, i),
            loose(), loose(1), loose(1, 2, 3), loose(1, 2, 3, 4, 5), o.all(1, 2, 3), o.loose(1, 2, 3, 4), all.call(o, 1, 2, i), all.apply(o, [1, 2, 3, i]), loose.apply(null, [i]), all.bind(o, 7)(8, i),
            [5, 6].map(all).join(';'), [5, 6].map(loose).join(';'), key(0), key(1), key(-1), key(-0), key(0.5), key(NaN), key('0'), key('length'), key('x'), key(null), key(Symbol.iterator), key(4294967296), key({ toString: function () { return '0'; } }),
            key2(0), key2(1), key2(-1), key2(-0), key2(0.5), key2('0'), key2('length'), key2('callee') === String(key2), none(), none(1), none(1, 2, 3, 4)].join(' ');
        })
        """;

    // A read that needs the object, a getter that gets hold of it and changes it, and the reads after that.
    private const string Held =
        """
        function heat(f) { var r; for (var i = 0; i < 80; i++) r = f(i); return r; }
        var held = [];
        Object.defineProperty(Object.prototype, 'peek', { configurable: true, get: function () { held.push(this); this[0] = 'changed'; this[1] = 'too'; this.length = 1; return 'peeked'; } });
        Object.prototype[9] = 'nine';
        function strict(a, k) { 'use strict'; var s = [arguments[0], arguments.length, arguments[9], arguments.length, arguments[k]]; s.push(arguments[0], arguments[1], arguments.length, a, arguments[k]); return s.join(); }
        function sloppy(a, k) { var s = [arguments[0], arguments.length, arguments[9], arguments[k]]; s.push(arguments[0], arguments[1], arguments.length, a, k); return s.join(); }
        var out = heat(function (i) { held.length = 0; return [strict('a', 'peek', i), strict('b', 0), strict('c', 'peek'), sloppy('a', 'peek', 3), sloppy('b', 1), held.length, held[0] === held[1], held[0] === held[2], held[2] && held[2].length].join(' / '); });
        delete Object.prototype.peek; delete Object.prototype[9]; out
        """;

    // Parameters written by the function, by a closure, two of one name; the name taken by a function in a block.
    private const string Written =
        """
        function heat(f) { var r; for (var i = 0; i < 80; i++) r = f(i); return r; }
        function own(a, b) { a = 'w'; return a + arguments[0] + arguments[1] + arguments.length; }
        function ownStrict(a, b) { 'use strict'; a = 'w'; return a + arguments[0] + arguments[1] + arguments.length; }
        function closure(a, b) { [1].forEach(function () { a = 'c'; b++; }); return a + arguments[0] + arguments[1] + arguments[2]; }
        function late(a) { var set = function (v) { a = v; }; var s = arguments[0]; set('l1'); s += arguments[0]; set('l2'); return s + arguments[0] + arguments['0'] + a; }
        function twice(a, a) { return a + arguments[0] + arguments[1]; }
        function hoist(a) { var a; return a + arguments[0]; }
        function block(a) { var s = typeof arguments + arguments.length; { function arguments() { return a; } } return s + typeof arguments + arguments.length + arguments[0] + a; }
        function loop(a) { var fs = []; for (let i = 0; i < arguments.length; i++) fs.push(function () { return i + a; }); a; return fs.map(function (f) { return f(); }).join('') + arguments[1]; }
        heat(function (i) { return [own(i, 2), own(), ownStrict(i, 2, 3), closure(i, 2), closure(i), closure(1, 2, 3), late(i), late(), twice(1, 2), twice(1), hoist(i), block(i), loop(1, 2, 3), loop()].join(' '); })
        """;

    // Errors inside a read, after one and in callees, caught in the function and outside, with the stack.
    private const string Errors =
        """
        function heat(f) { var r; for (var i = 0; i < 80; i++) r = f(i); return r; }
        function boom() { throw new Error('boom ' + this.length); }
        Object.defineProperty(Object.prototype, 'bad', { configurable: true, get: function () { throw new Error('bad ' + this.length); } });
        function read(k) {
          'use strict'; var n = arguments.length;
          return n + arguments[k];
        }
        function guarded(k) { 'use strict'; try { return arguments[k] + arguments[1](); } catch (e) { return e.message + arguments.length + arguments[0] + arguments[2]; } finally { if (arguments[3]) return 'f' + arguments[3]; } }
        function trace(k) { try { return read(k, 2); } catch (e) { return e.stack; } }
        var out = heat(function (i) { return [guarded('bad', boom, i), guarded(0, boom, i), guarded(0, null, i), guarded(0, boom, i, 9), trace('bad'), trace({ toString: function () { throw new Error('key'); } }), trace(0)].join('\n'); });
        delete Object.prototype.bad; out
        """;

    // Called by built-ins, as accessors, through proxies, by new, recursively, with calls for arguments.
    private const string Callers =
        """
        function heat(f) { var r; for (var i = 0; i < 80; i++) r = f(i); return r; }
        function n() { 'use strict'; return arguments.length + '' + arguments[0]; }
        function sum() { 'use strict'; var s = 0; for (var i = 0; i < arguments.length; i++) s += typeof arguments[i] === 'number' ? arguments[i] : 0; return s; }
        function rec(k) { 'use strict'; return k > 0 ? rec(k - 1, sum(k, arguments.length), arguments[1]) + arguments.length + (arguments[1] | 0) : arguments[2]; }
        function Made(a) { this.n = arguments.length; this.x = arguments[1]; if (a) this.m = new Made(0, arguments[0]); }
        var o = { get g() { return n.apply(this, arguments) + arguments.length; }, set s(v) { this.t = v + arguments.length + arguments[0]; }, valueOf: function () { return arguments.length + 4; } };
        var p = new Proxy(n, {}), q = new Proxy({}, { get: function (t, k) { return arguments.length + k + (arguments[2] === q); } });
        var deep = { m: function () { var self = this, t = arguments[0]; return (() => self.k + this.k + t)() + arguments[1]; }, k: 3 };
        heat(function (i) { o.s = i; return [o.g, o.t, o + 1, p(1, 2), p(), q.z, [3, 1, 2].sort(function () { return arguments[0] - arguments[1]; }).join(''), [1, 2, 3].reduce(sum), 'abc'.replace(/b/, function () { return arguments.length + arguments[0] + arguments[1]; }), rec(6, 1, 2), rec(0), new Made(5, i).m.x, new Made(5, i).m.n, deep.m(1, 2), Reflect.apply(sum, null, [1, 2, i]), sum(...[1, 2, 3], i), JSON.stringify({ a: 1 }, function () { return arguments.length === 2 ? arguments[1] : 0; })].join(' '); })
        """;

    // Loops of calls, so that a limit stops somewhere in them.
    private const string Counts =
        """
        function count() { 'use strict'; var c = 0; for (var i = 0; i < arguments.length; i++) c += arguments[i]; return c; }
        function mapped(a, b) { return arguments.length + arguments[0] + arguments[1] + b; }
        function pass(a) { 'use strict'; return count(a, arguments[1], mapped(a, arguments.length)); }
        var t = 0; for (var i = 0; i < 700; i++) t += pass(i, 2) + count(1, 2, 3, 4) + count(); t
        """;

    // Recursion deeper than the thread's stack: each level's frame is made on the way out, from the span.
    private const string Deep =
        """
        function heat(f) { for (var i = 0; i < 200; i++) f(i % 9); }
        function down(n) { 'use strict'; if (n === 0) return arguments.length; var r = down(n - 1, n, arguments.length); return (r + arguments.length + arguments[0] + (arguments[1] | 0)) % 1000003; }
        function sloppy(n, x) { if (n === 0) return 1; var add = function () { x = (x | 0) + 1; }; add(); var r = sloppy(n - 1, n, 'z', n); add(); return (r + arguments.length + arguments[1] + arguments[0] + (arguments[3] | 0)) % 1000003; }
        heat(function (i) { down(i); down(i, 1, 2, 3); sloppy(i, 1); sloppy(i); }); [down(6000), down(6000, 1, 2, 3), sloppy(6000, 5), sloppy(6000)].join()
        """;

    // The same with the object made before the way out, by a read that needs one, and changed near the top by a getter that got hold of it;
    // a loop in progress; a handler in place.
    private const string DeepHeld =
        """
        function heat(f) { for (var i = 0; i < 200; i++) f(i % 9); }
        var held = [], from = 0;
        Object.defineProperty(Object.prototype, 'peek', { configurable: true, get: function () { this[0] = 'c' + this[0]; held.push(this); return 0; } });
        function made(n, k) { 'use strict'; if (n === 0) return 0; var z = arguments[n > from - 4 ? k : 'none']; var r = made(n - 1, k, 1); return (r + ('' + arguments[0]).length + arguments.length + (arguments[2] | 0)) % 1000003; }
        function madeSloppy(n, k) { if (n === 0) return 0; var m = n, z = arguments[n > from - 4 ? k : 'none']; var r = madeSloppy(m - 1, k, 1); return (r + ('' + arguments[0]).length + ('' + n).length + arguments.length) % 1000003; }
        function looped(n) { 'use strict'; var s = 0; for (var i = 0; i < arguments.length; i++) s += i === 1 && n > 0 ? looped(n - 1, 2, arguments[1]) + arguments[i] : arguments[i] | 0; return s % 1000003; }
        function caught(n) { 'use strict'; try { if (n === 0) throw 'end'; return caught(n - 1, 1) + arguments.length; } catch (e) { return arguments.length + e.length; } }
        heat(function (i) { from = i; made(i, 'peek'); madeSloppy(i, 'peek'); looped(i, 2, 3); caught(i); });
        held.length = 0; from = 5000; [made(5000, 'peek'), madeSloppy(5000, 'peek'), held.length, held[0][0], held[4][0], held[held.length - 1].length, looped(5000, 2, 3), caught(5000)].join()
        """;

    // Through built-ins, whose calls stay on the stack.
    private const string ThroughBuiltIns =
        """
        function via(n) { 'use strict'; if (n === 0) return arguments.length; var r = via.call(null, n - 1, 5); r += [7].map(function () { return arguments.length + arguments[0]; })[0]; return (r + arguments.length) % 1000003; }
        for (var i = 0; i < 200; i++) { via(i % 9); via(i % 9, 2, 3); } via(40, 1)
        """;

    [Theory]
    [InlineData(Kinds, 6)]
    [InlineData(Held, 6)]
    [InlineData(Written, 6)]
    [InlineData(Errors, 6)]
    [InlineData(Callers, 6)]
    [InlineData(Counts, 40)]
    [InlineData(ThroughBuiltIns, 6)]
    public void ARunIsTheSameWithAndWithoutFrames(string source, int parts) => FramelessCallTests.AssertSameAtEveryLimit(source, parts);

    [Theory]
    [InlineData(Deep, 256)]
    [InlineData(Deep, 1024)]
    [InlineData(Deep, 4096)]
    [InlineData(DeepHeld, 256)]
    [InlineData(DeepHeld, 1024)]
    [InlineData(DeepHeld, 4096)]
    public void AFrameMadeOnTheWayOutHasTheArguments(string source, int kilobytes) => FramelessCallTests.AssertSameAtEveryLimit(source, 4, kilobytes << 10);

    [Theory]
    [InlineData("function f() { 'use strict'; return arguments.length + 7340033; }", true)]
    [InlineData("function f(a, b) { return arguments[0] + b + 7340034; }", true)]
    [InlineData("function f(a) { var g = function () { a = 7340035; }; g(); return arguments[0]; }", true)]
    [InlineData("function f(a) { a = 7340036; return arguments[0]; }", false)]
    [InlineData("function f(a) { return a > 7340037 ? null : [].slice.call(arguments); }", false)]
    public void WhichFunctionsRunWithoutAFrame(string source, bool frameless)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = true, CompileThreshold = 1, HotThreshold = 1 });
        engine.Evaluate(source + " for (var i = 0; i < 9; i++) f(1, 2);", cancellationToken: ct);
        FunctionCode code = ((ScriptFunction)engine.Evaluate("f", cancellationToken: ct).Ref!).Code;
        Assert.NotNull(code.Compiled);
        Assert.Equal(frameless, code.Free is not null);
    }
}
