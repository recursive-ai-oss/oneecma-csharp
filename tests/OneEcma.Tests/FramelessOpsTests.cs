using RecursiveAI.OneEcma.Jit;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Instructions the interpreter runs on a frame, in functions compiled without one (Jit/FramelessOps.cs): iterators and how they are
/// closed, rest and spread, regular expression and template literals, <c>instanceof</c>, <c>typeof</c> of a global, keys and literals.
/// Each script runs interpreted and compiled, under every kind of limit, and must give the same outcome, stack, bill and record.
/// </summary>
public sealed class FramelessOpsTests
{
    // An iterable that says what is done with it, and fails where it is told to.
    private const string Logged = "var log = []; function it(n, at, how) { return { [Symbol.iterator]() { var i = 0; return { next() { if (++i === at && how === 'next') throw new Error('next'); return { done: i > n, value: i }; }, return() { log.push('return ' + i); if (how === 'return') throw new Error('return'); return how === 'bad' ? 1 : {}; } }; } }; }\n";

    [Theory]
    [InlineData(Logged + "function sum(x) { var s = 0; for (const v of x) s += v; return s; } var r = []; for (var k = 0; k < 20; k++) r.push(sum([k, 2, 3]) + sum(it(k % 4)) + sum(new Set([k]))); r.join() + log.join()")]
    [InlineData(Logged + "function leave(x, how) { for (const v of x) { if (v === 2) { if (how === 0) break; if (how === 1) return 'r'; if (how === 2) throw new Error('body'); } } return 'end'; } var r = []; for (var k = 0; k < 30; k++) { try { r.push(leave(it(3, 0, k % 2 ? 'return' : ''), k % 3)); } catch (e) { r.push(e.message); } } r.join() + log.join()")]
    [InlineData(Logged + "function leave(x) { outer: for (const a of x) { for (const b of it(3)) { if (b === 2) continue outer; } } try { for (const v of it(3)) return v; } finally { log.push('finally'); } } for (var k = 0; k < 20; k++) leave(it(2)); log.join()")]
    [InlineData(Logged + "function leave(x) { for (const v of x) return v; } var r = []; for (var k = 0; k < 20; k++) { try { r.push(leave(it(3, 0, k > 15 ? 'bad' : ''))); } catch (e) { r.push(e.message); } } r.join() + log.join()")]
    [InlineData(Logged + "function walk(x) { var s = 0; for (const v of x) s += v; return s; } var r = []; for (var k = 0; k < 20; k++) { try { r.push(walk(it(3, k > 14 ? 2 : 0, 'next'))); } catch (e) { r.push(e.message, e.stack); } } r.join() + log.join()")]
    [InlineData("function walk(x) { var s = []; for (let v of x) s.push(() => v); return s.map(f => f()).join(); } var r; for (var k = 0; k < 20; k++) r = walk([1, 2, k]); r")]
    [InlineData(Logged + "function two(x) { const [a, , b = 5] = x; return [a, b]; } function rest(x) { const [a, ...r] = x; return a + ':' + r; } var o = []; for (var k = 0; k < 20; k++) o.push(two(it(k % 5)), rest(it(k % 4)), two([k]), rest('ab')); o.join() + log.join()")]
    [InlineData(Logged + "function two(x) { var o = {}; [o.a, o.b.c] = x; return o; } var r = []; for (var k = 0; k < 20; k++) { try { two(it(3, k % 3, ['next', 'return', ''][k % 3 ? 0 : 1])); } catch (e) { r.push(e.message); } } r.join() + log.join()")]
    [InlineData("function all(a, ...r) { return a + '|' + r.join() + r.length; } var o = ''; for (var k = 0; k < 20; k++) o += all(1, 2, k); o")]
    [InlineData("function all(a, ...r) { return a + '|' + r.join() + r.length; } var o = ''; for (var k = 0; k < 20; k++) o += all.call(null, 5, 6); o")]
    [InlineData("function all(...r) { return arguments.length + r.length + r[0]; } var o = 0; for (var k = 0; k < 20; k++) o += all(k, 2); o")]
    [InlineData("function deep(n, ...r) { return n === 0 ? r.length : deep(n - 1, ...r, n) ; } var o; for (var k = 0; k < 20; k++) o = deep(8); o")]
    [InlineData("function id(n) { return n; } function late(a = id(1), ...r) { return id(a) + r.join(); } var o = ''; for (var k = 0; k < 20; k++) o += late(undefined, k, 2); o")]
    [InlineData("function f(...a) { return Math.max(...a); } function P(x, y) { this.s = x + y; } function g(a, o) { var x = [0, ...a, , ...'xy']; var c = { ...o, k: 1 }; var { k, ...others } = c; return f(...a) + new P(...a).s + x.join() + JSON.stringify(others) + k; } var r; for (var i = 0; i < 20; i++) r = g([i, 2], { p: i }); r")]
    [InlineData("function re() { return /a(b)/g; } var p = re(), o = p !== re(); for (var i = 0; i < 20; i++) { var q = re(); o = o && q.lastIndex === 0 && q.test('ab') && q.lastIndex === 2; } o")]
    [InlineData("function tag(s) { return s; } function site() { return tag`a${1}b`; } var first = site(), o = true; for (var i = 0; i < 20; i++) o = o && site() === first && site() !== tag`a${1}b`; o + first.raw.join()")]
    [InlineData("function s(a, b) { return `x${a}-${b}y`; } var r; for (var i = 0; i < 20; i++) r = s(i, { toString() { return 't'; } }); r")]
    [InlineData("class A {} var B = { [Symbol.hasInstance](v) { return v === 7; } }; function is(v, c) { return v instanceof c; } var o = []; for (var i = 0; i < 20; i++) o.push(is(new A(), A), is(i, B), is({}, A), is([], Array.bind(null))); o.join()")]
    [InlineData("var known = 1; let lex = 's'; function t() { return typeof nowhere + typeof known + typeof lex + typeof Math; } var r; for (var i = 0; i < 20; i++) r = t(); r")]
    [InlineData("function k(o, key, i) { o[key] += 1; o[key]++; var m = { [key]: i, [key + 'f']() { return 1; }, get [key + 'g']() { return 2; }, __proto__: null, f: function () {}, [key + 'h']: () => 0 }; return Object.keys(m).join() + m[key + 'h'].name + o[key] ** 2; } var r; for (var i = 0; i < 20; i++) r = k({ a: 1 }, 'a', i); r")]
    public void ARunIsTheSameInterpretedAndCompiled(string source) => FramelessCallTests.AssertSameAtEveryLimit(source, 8);

    // Runs that end in an error: its message, position, stack, report and both replays.
    [Theory]
    [InlineData("function walk(x) { for (const v of x) v.p.q; } for (var k = 0; k < 20; k++) walk(k < 19 ? [] : [{}]);")]
    [InlineData("function walk(x) { for (const v of x) {} } for (var k = 0; k < 20; k++) walk(k < 19 ? [] : 5);")]
    [InlineData("function walk(o) { for (const v of o.list) {} } for (var k = 0; k < 20; k++) walk({ list: k < 19 ? [] : null });")]
    [InlineData("function two(x) { const [a] = x; return a; } for (var k = 0; k < 20; k++) two(k < 19 ? [k] : {});")]
    [InlineData("function f(a) { return Math.max(...a); } for (var i = 0; i < 20; i++) f(i < 19 ? [1] : undefined);")]
    [InlineData("function f(a, g) { return g(...a); } for (var i = 0; i < 20; i++) f([1], i < 19 ? Math.abs : 3);")]
    [InlineData("function f(C) { return new C(...[1]); } for (var i = 0; i < 20; i++) f(i < 19 ? Array : Math.abs);")]
    [InlineData("function t(x) { throw new Error('in spread call ' + x); } function f(a) { return t(...a); } for (var i = 0; i < 20; i++) { try { f([i]); } catch (e) { if (i === 19) throw e; } }")]
    [InlineData("function s(a) { return `x${a}`; } for (var i = 0; i < 20; i++) s(i < 19 ? 1 : Symbol());")]
    [InlineData("function is(v, c) { return v instanceof c; } for (var i = 0; i < 20; i++) is({}, i < 19 ? Object : 4);")]
    [InlineData("function t(i) { return typeof later; } var r; for (var i = 0; i < 20; i++) r = i < 19 ? 1 : t(); let later = 1;")]
    [InlineData("function k(o, key) { o[key] += 1; } for (var i = 0; i < 20; i++) k(i < 19 ? {} : null, { toString() { throw new Error('key'); } });")]
    public void AnErrorIsTheSameInterpretedAndCompiled(string source)
    {
        var limits = new EngineLimits { Fuel = 1_000_000 };
        string interpreted = FramelessCallTests.Run(source, limits, 0, counted: true);
        Assert.StartsWith("error ", interpreted, StringComparison.Ordinal);
        foreach ((int compile, int hot) in ((int, int)[])[(1, 0), (1, 1), (1, 2), (5, 7)])
        {
            Assert.Equal(interpreted, FramelessCallTests.Run(source, limits, compile, hotAfter: hot, counted: true));
        }
    }

    // Recursion through for-of, deeper than a small thread holds in compiled frames: the frames are made on the way out, with the
    // iterator and the flags of the loop in them.
    [Theory]
    [InlineData(1024)]
    [InlineData(600)]
    public void TheInterpreterGoesOnWithTheLoopWhenTheStackRunsOut(int kilobytes) => FramelessCallTests.AssertSameAtEveryLimit(
        "var log = []; function walk(n, ...r) { var s = 0; for (const v of [n]) { const [a, b = n > 0 ? walk(n - 1, n) : 0] = [v]; s += b + a; } return s; } var o; for (var i = 0; i < 6; i++) o = walk(40); o + walk(900)",
        4,
        kilobytes << 10);

    // A function long enough to be cut into several methods, with the steps of an array pattern far from one another: a method can
    // hold a step and nothing else that names its done flag. The frameless form, where there is one, is never cut.
    [Theory]
    [InlineData(280, true)]
    [InlineData(1_200, false)]
    public void APatternWhoseStepsFallInDifferentMethodsRunsAsInterpreted(int reads, bool frameless)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = true, CompileThreshold = 1, HotThreshold = 2 });
        engine.Evaluate(Far(reads, 1), "case.js", ct);
        FunctionCode code = ((ScriptFunction)engine.Evaluate("take", cancellationToken: ct).Ref!).Code;
        SplitCode methods = Assert.IsType<SplitCode>(code.Compiled?.Target);
        int[] starts = methods.Plan.Starts;
        Assert.True(starts.Length > 1);
        Assert.Equal(frameless, code.Free is not null);
        Assert.Contains(Enumerable.Range(0, starts.Length), range =>
        {
            Instr[] ops = code.Ops[starts[range]..(range + 1 < starts.Length ? starts[range + 1] : code.Ops.Length)];
            return ops.Any(step => step.Op == Op.IterStep
                && !ops.Any(i => i.Op is Op.LoadLocal or Op.LoadLocalChecked or Op.StoreLocal or Op.StoreLocalChecked or Op.SetLocal && i.A == step.A));
        });

        // Code is shared by engines that run the same text, so each run gets its own.
        int own = 2;
        foreach ((int compile, int hot) in ((int, int)[])[(1, 100_000), (1, 1), (1, 7), (3, 5)])
        {
            var limits = new EngineLimits { Fuel = 5_000_000 };
            string interpreted = FramelessCallTests.Run(Far(reads, own), limits, 0, counted: true);
            Assert.Contains("return", interpreted, StringComparison.Ordinal);
            Assert.Equal(interpreted, FramelessCallTests.Run(Far(reads, own++), limits, compile, hotAfter: hot, counted: true));
        }
    }

    // Iterables that end, fail or go on at each step of the pattern, so that it is closed or left alone in turn.
    private static string Far(int reads, int own)
    {
        string filler = string.Concat(Enumerable.Repeat("s += o.x, ", reads / 4));
        return Logged + "function take(x, o) { if (o.x > " + (1_000_000 + own) + ") return; var s = 0; "
            + "var [a = (" + filler + "-1), b = (" + filler + "-2), , c = (" + filler + "o.no.p), ...d] = x; "
            + filler + "0; var [e, f = (" + filler + "-3)] = x; return [a, b, c, d, e, f, s].join(); } "
            + "var out = []; for (var k = 0; k < 24; k++) { try { out.push(take(it(k % 7, k % 11 === 10 ? 2 : 0, ['', 'return', 'next'][k % 3]), { x: k })); } "
            + "catch (error) { out.push(error.message, error.stack); } } out.join() + log.join()";
    }
}
