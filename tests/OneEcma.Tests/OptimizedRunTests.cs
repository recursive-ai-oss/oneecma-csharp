using RecursiveAI.OneEcma.Jit.Opt;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>Scripts run with every function optimized as early as it can be: they must do what the interpreter does.</summary>
public class OptimizedRunTests
{
    public static TheoryData<string> Scripts =>
    [
        "function f(a, b) { return a + b * 2 - a / b % 3 } var t = []; for (var i = 1; i < 60; i++) t.push(f(i, i + 1)); t.push(f('a', 2)); t.join()",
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
    ];

    [Theory]
    [MemberData(nameof(Scripts))]
    public void OptimizedCodeDoesWhatTheInterpreterDoes(string script)
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string expected = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = false }).Evaluate(script, cancellationToken: cancel).ToString();
        foreach (int stress in new[] { 0, 3 })
        {
            var backend = new Counting();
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

    private sealed class Counting : IBackend
    {
        internal int Made;
        internal int Refused;

        [System.Diagnostics.CodeAnalysis.RequiresDynamicCode("Emits IL.")]
        public Delegate? Compile(Graph graph, OptData data)
        {
            Delegate? method = new Backend().Compile(graph, data);
            _ = method is null ? Refused++ : Made++;
            return method;
        }
    }
}
