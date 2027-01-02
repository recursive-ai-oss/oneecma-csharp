using System.Diagnostics;
using System.Globalization;

namespace RecursiveAI.OneEcma.Fuzz;

/// <summary>
/// Differential fuzzer of the compiled tier. Each mutant runs once interpreted and once compiled, under the same random fuel and
/// allocation budgets; the value or error report, the fuel left and the bytes billed must be identical. Most seeds are small
/// programs with loops and calls, because a script that runs once through hardly leaves the interpreter's ground.
/// usage: tier &lt;seconds&gt; &lt;outdir&gt; [seed] [seeddir...]; tier-file &lt;path&gt; &lt;fuel&gt; &lt;bytes&gt; &lt;threshold&gt; checks one input.
/// </summary>
internal static class TierFuzz
{
    internal static readonly string[] Programs =
    [
        "function fib(n) { return n < 2 ? n : fib(n - 1) + fib(n - 2); } fib(12)",
        "function f() { var s = 0; for (var i = 0; i < 60; i++) { for (var j = 0; j < 9; j++) { s = (s + i * j) % 1009; } } return s; } f()",
        "var s = ''; for (var i = 0; i < 80; i++) { s += i % 7 === 0 ? 'x' : i; } s",
        "function f(a) { var t = 0; for (var i = 0; i < a.length; i++) { t += a[i]; } return t; } f([1, 2, 3]) + f(['a', 'b']) + String(f([1n, 2n]))",
        "function V(x) { this.x = x; } V.prototype.add = function (o) { return new V(this.x + o.x); }; var v = new V(0); for (var i = 0; i < 50; i++) v = v.add(new V(i)); v.x",
        "function inner(o) { return o.a.b; } function outer(n) { for (var i = 0; i < n; i++) { inner(i < 30 ? { a: {} } : {}); } } outer(60)",
        "function f(n) { return f(n + 1) + 1; } f(0)",
        "function thrower(i) { if (i === 25) { throw new Error('at ' + i); } return i; } function f() { var n = 0; for (var i = 0; i < 40; i++) { try { n += thrower(i); } catch (e) { n += e.stack.length; } finally { n++; } } return n; } f()",
        "function f() { var fs = []; for (let i = 0; i < 30; i++) { fs.push(() => i * 2 + this.x); } return fs.reduce((a, g) => a + g(), 0); } f.call({ x: 1 })",
        "function f(n) { var s = 'a'; for (var i = 0; i < n; i++) s = s + s; return s.length; } f(18)",
        "function f(o) { var out = ''; for (var k in o) { out += k; } for (const v of Object.values(o)) { out += typeof v; } return out; } var r; for (var i = 0; i < 20; i++) r = f({ a: 1, b: 's', c: i }); r",
        "function f(x) { switch (typeof x) { case 'number': return 1; case 'string': return 2; default: return 3; } } var s = 0; for (var i = 0; i < 40; i++) s += f([i, 'a', null][i % 3]); s",
        "function f() { var [a, b = a + 1, ...c] = arguments; return a + b + c.length + arguments.length; } var t = 0; for (var i = 0; i < 30; i++) t += f(i, undefined, 1, 2); t",
        "class A { #n = 0; static m() { return 1; } get v() { return ++this.#n; } } var a = new A(); var t = 0; for (var i = 0; i < 40; i++) t += a.v + A.m(); t",
        "var q = [3, 1, 2]; function g(k) { q.sort(function (x, y) { return k % 2 ? x - y : y - x; }); return q.join(); } var r; for (var k = 0; k < 20; k++) r = g(k); r",
        "function g() { return arguments.length; } function f(a) { var t = 0; for (var i = 0; i < arguments.length; i++) { arguments[i] += 1; t += a + arguments[i]; } return t + g.apply(this, arguments); } var s = 0; for (var i = 0; i < 30; i++) s += f(i, 2); s",
        "function P(x, y) { this.x = x; this.y = y; } var a = []; for (var i = 0; i < 30; i++) { var o = i % 2 ? new P(i, 1) : { y: i, x: 2 }; o.z = o.x + o.y; a.push(o.z, [o.x, o.y, i]); } a.join()",

        // Built-ins that compiled code calls directly, and callees that change after the guess.
        "var has = Object.prototype.hasOwnProperty, isArray = Array.isArray; function f(x, k) { return (isArray(x) ? 1 : 0) + (has.call(x, k) ? 2 : 0) + String(k).length; } var t = 0; for (var i = 0; i < 60; i++) t += f(i % 3 ? { a: i } : [i], i % 2 ? 'a' : 0); t",
        "function f(m, k, v) { if (!m.has(k)) m.set(k, v); return m.get(k); } var t = 0; for (var j = 0; j < 4; j++) for (var i = 0, m = j % 2 ? new Map() : new WeakMap(); i < 20; i++) { try { t += f(m, j % 2 ? i : { i }, i); } catch (e) { t += e.stack.length; } } t",
        "function f(s, a, i) { a.push(s.charCodeAt(i)); return a.indexOf(98) + s.indexOf('c') + (s.startsWith('ab') ? 1 : 0) + s.trim().length; } var a = [], s = 'ab', t = 0; for (var i = 0; i < 60; i++) { t += f(s, a, i % 5); if (i % 9 === 8) s = s + 'cd' + i; } t + a.join()",
        "function one(g, x) { return g(x); } function via(g, o, k) { return g.call(o, k); } var gs = [Array.isArray, Object.keys, Math.clz32, String, function (x) { return x; }, Array.isArray.bind(null)], t = ''; for (var i = 0; i < 60; i++) { var g = gs[i < 40 ? 0 : i % 6]; try { t += one(g, i) + via(g, null, i); } catch (e) { t += e.message; } } t",
    ];

    internal static string? Check(string source, long fuel, long bytes, int threshold, bool guessWrong = false)
    {
        var limits = new EngineLimits { Fuel = fuel, MaxAllocatedBytes = bytes, MaxCallDepth = 600, MaxStringLength = 1 << 22 };
        string interpreted = Run(source, limits, 0);
        Jit.GuessPlan.GuessWrong = guessWrong;
        string compiled = Run(source, limits, threshold);
        return interpreted == compiled ? null : "tiers differ (fuel " + fuel + ", bytes " + bytes + ", threshold " + threshold + (guessWrong ? ", guesses wrong" : "") + ")\n--- interpreted\n" + interpreted + "\n--- compiled\n" + compiled;
    }

    private sealed class ClockHost : DefaultHost
    {
        private double _now = 1_700_000_000_000;

        public ClockHost()
            : base(5)
        {
        }

        public override double CurrentTimeMs() => _now += 13;
    }

    private static string Run(string source, EngineLimits limits, int threshold)
    {
        ScriptEngine? engine = null;
        string outcome;
        try
        {
            engine = new ScriptEngine(new ScriptEngineOptions { Host = new ClockHost(), Limits = limits, ThrowOnUnhandledRejection = false, CompileHotCode = threshold > 0, CompileThreshold = threshold });
            JsValue value = engine.Evaluate(source, "fuzz.js");
            try
            {
                outcome = "value " + engine.ToDisplayString(value);
            }
            catch (JsLimitException e)
            {
                outcome = "value, display hit " + e.Kind;
            }
        }
        catch (JsException e)
        {
            outcome = "error " + e.Report;
        }
        catch (JsLimitException e)
        {
            outcome = "limit " + e.Kind + " " + e.Report;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            outcome = "INTERNAL " + e.GetType().Name + ": " + e.Message;
        }

        return outcome + "\nfuel left " + engine?.AgentInternal.FuelRemaining + ", billed " + engine?.AgentInternal.Allocated;
    }

    internal static int RunRandom(int seconds, string outDir, int seed, IEnumerable<string> seedDirs)
    {
        Directory.CreateDirectory(outDir);
        var seeds = new List<string>();
        foreach (string d in seedDirs)
        {
            foreach (string f in Directory.EnumerateFiles(d, "*.js", SearchOption.AllDirectories))
            {
                if (new FileInfo(f).Length < 32 * 1024 && !f.Contains("_FIXTURE", StringComparison.Ordinal))
                {
                    seeds.Add(File.ReadAllText(f));
                }
            }
        }

        var rng = new Random(seed);
        long executions = 0;
        long limited = 0;
        int findings = 0;
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            string s = seeds.Count == 0 || rng.Next(2) == 0 ? Programs[rng.Next(Programs.Length)] : seeds[rng.Next(seeds.Count)];
            string source = rng.Next(4) == 0 ? s : InterpFuzz.Mutate(s, rng);

            // Budgets spread over several orders of magnitude, so that limits land everywhere in a run.
            long fuel = rng.Next(3) == 0 ? 200_000 : 1 + rng.NextInt64(1L << rng.Next(3, 18));
            long bytes = rng.Next(3) == 0 ? 16L << 20 : 500 + rng.NextInt64(1L << rng.Next(9, 21));
            int threshold = rng.Next(3) != 0 ? 1 + rng.Next(40) : 1;
            bool guessWrong = threshold > 1 && rng.Next(3) == 0;
            string? failure = null;
            var worker = new Thread(() => failure = Check(source, fuel, bytes, threshold, guessWrong), 16 * 1024 * 1024) { IsBackground = true };
            worker.Start();
            if (!worker.Join(TimeSpan.FromSeconds(60)))
            {
                failure = "hang (fuel " + fuel + ", bytes " + bytes + ", threshold " + threshold + ")";
            }

            executions++;
            limited += fuel != 200_000 || bytes != 16L << 20 ? 1 : 0;
            if (failure is not null)
            {
                findings++;
                string path = Path.Combine(outDir, "tier-" + findings.ToString(CultureInfo.InvariantCulture) + ".js");
                File.WriteAllText(path, source);
                File.WriteAllText(path + ".txt", failure);
                Console.Error.WriteLine("finding " + findings + ": " + failure.Split('\n')[0]);
                if (failure.StartsWith("hang", StringComparison.Ordinal) || findings >= 20)
                {
                    break;
                }
            }
        }

        Console.WriteLine($"tier: executions={executions} limited={limited} findings={findings} seeds={seeds.Count + Programs.Length} seconds={clock.Elapsed.TotalSeconds:F0}");
        return findings == 0 ? 0 : 1;
    }
}
