using System.Diagnostics;
using System.Globalization;
using System.Text;
using RecursiveAI.OneEcma.Tests.MiniDom;
using RecursiveAI.OneEcma.Test262;

namespace RecursiveAI.OneEcma.Fuzz;

/// <summary>
/// Fuzzer of the assumptions optimized code makes. A generated program calls a few small functions often enough for them to be
/// compiled with guesses about shapes, types and callees, then breaks an assumption (a shape or type changes, a prototype is
/// mutated, a getter appears, a property is deleted, a proxy or a platform object takes a plain object's place), either between
/// two loops or in the middle of one, while the frames that rely on it are live. Every tier must show what the interpreter
/// shows, down to stacks, fuel, bytes billed and the record log. A program holds one statement per line, so that a failing one
/// shrinks by leaving lines out.
/// usage: opt &lt;seconds&gt; &lt;outdir&gt; [seed]; opt-file &lt;path...&gt; checks inputs; opt-print &lt;seed&gt; shows one program.
/// </summary>
internal static class OptFuzz
{
    private static readonly string[] Keys = ["x", "y", "z"];

    internal static string? Check(string source, long fuel, long bytes)
    {
        var limits = new EngineLimits { Fuel = fuel, MaxAllocatedBytes = bytes, MaxCallDepth = 600, MaxStringLength = 1 << 22 };
        Action<ScriptEngineOptions>? setUp = source.Contains("document", StringComparison.Ordinal)
            ? o => o.CreateGlobal = r => MiniDomRuntime.Create(r).WindowObject
            : null;
        Tier.Interpreter.Select();
        string expected = TierRun.Script(source, Tier.Interpreter, limits, setUp: setUp);
        foreach (Tier tier in Tier.All.Skip(1))
        {
            tier.Select();
            string seen = TierRun.Script(source, tier, limits, setUp: setUp);
            if (seen != expected || !Jit.CutCheck.Faults.IsEmpty || expected.StartsWith("INTERNAL", StringComparison.Ordinal))
            {
                string fault = Jit.CutCheck.Faults.TryDequeue(out string? f) ? f : "";
                return $"{tier.Name} (fuel {fuel}, bytes {bytes}): {TierRun.FirstDifference(expected, seen)}\n{fault}\n--- interp\n{expected}\n--- {tier.Name}\n{seen}";
            }
        }

        return null;
    }

    internal static int Run(int seconds, string outDir, int seed)
    {
        Directory.CreateDirectory(outDir);
        long executions = 0, limited = 0, threw = 0;
        int findings = 0;
        long before = Jit.CutCheck.Checked;
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < seconds && findings < 20)
        {
            int programSeed = unchecked(seed + (int)executions);
            var rng = new Random(programSeed);
            string source = new Generator(rng).Program();
            bool tight = rng.Next(4) == 0;
            long fuel = tight ? 1 + rng.NextInt64(1L << rng.Next(4, 16)) : 2_000_000;
            long bytes = tight && rng.Next(2) == 0 ? 500 + rng.NextInt64(1L << rng.Next(10, 20)) : 64L << 20;
            string? failure = OnThread(source, fuel, bytes);
            executions++;
            limited += tight ? 1 : 0;
            if (failure is null)
            {
                continue;
            }

            findings++;
            string path = Path.Combine(outDir, "opt-" + programSeed.ToString(CultureInfo.InvariantCulture));
            File.WriteAllText(path + ".js", source);
            File.WriteAllText(path + ".txt", failure);
            Console.Error.WriteLine("finding " + findings + " (seed " + programSeed + "): " + failure.Split('\n')[0]);
            if (failure.StartsWith("hang", StringComparison.Ordinal))
            {
                break;
            }

            string small = Shrink(source, fuel, bytes);
            File.WriteAllText(path + ".min.js", small);
            File.WriteAllText(path + ".min.txt", OnThread(small, fuel, bytes) ?? "(no longer fails)");
        }

        // How often a program ends in an uncaught error shows whether the generator still writes programs that run.
        for (int i = 0; i < 100; i++)
        {
            string observation = TierRun.Script(new Generator(new Random(seed + i)).Program(), Tier.Interpreter, setUp: o => o.CreateGlobal = r => MiniDomRuntime.Create(r).WindowObject);
            threw += observation.StartsWith("error", StringComparison.Ordinal) || observation.StartsWith("limit", StringComparison.Ordinal) ? 1 : 0;
        }

        Console.WriteLine($"opt: programs={executions} tightLimits={limited} findings={findings} compiled={Jit.CutCheck.Checked - before} optimized={Tier.Optimized} endedInError={threw}/100 seed={seed} seconds={clock.Elapsed.TotalSeconds:F0}");
        return findings == 0 ? 0 : 1;
    }

    private static string? OnThread(string source, long fuel, long bytes)
    {
        string? failure = null;
        var worker = new Thread(() => failure = Check(source, fuel, bytes), 16 * 1024 * 1024) { IsBackground = true };
        worker.Start();
        return worker.Join(TimeSpan.FromSeconds(60)) ? failure : "hang (fuel " + fuel + ", bytes " + bytes + ")";
    }

    /// <summary>Leaves out lines, in shrinking blocks, for as long as the program still fails.</summary>
    private static string Shrink(string source, long fuel, long bytes)
    {
        var lines = source.Split('\n').ToList();
        var clock = Stopwatch.StartNew();
        for (int block = lines.Count / 2; block >= 1; block /= 2)
        {
            for (int at = 0; at < lines.Count && clock.Elapsed.TotalSeconds < 120;)
            {
                List<string> fewer = [.. lines.Take(at), .. lines.Skip(at + block)];
                string? failure = OnThread(string.Join('\n', fewer), fuel, bytes);
                if (failure is not null && !failure.StartsWith("hang", StringComparison.Ordinal))
                {
                    lines = fewer;
                }
                else
                {
                    at += block;
                }
            }
        }

        return string.Join('\n', lines);
    }

    internal sealed class Generator(Random rng)
    {
        private bool _dom;
        private bool _fancy;
        private int _leaves;

        internal string Program()
        {
            _dom = rng.Next(5) == 0;

            // Closures and handlers keep a function out of an optimizing tier, so most programs do without them.
            _fancy = rng.Next(4) == 0;
            _leaves = 2 + rng.Next(3);
            var s = new StringBuilder();
            void Line(string text) => s.Append(text).Append('\n');

            Line("var log = [], tick = 0, breakAt = " + rng.Next(5, 60) + ";");
            Line("function show(v) { try { return typeof v + ':' + (v !== null && typeof v === 'object' ? JSON.stringify(v) : String(v)); } catch (e) { return 'unshowable ' + e.message; } }");
            Line("function P(i) { this.x = i; this.y = i + 1; this.z = 's' + i; this.a = [i, i + 1, i + 2]; this.o = { x: i }; }");
            Line("P.prototype.kind = 'p';");
            Line("P.prototype.m = function (k) { return this.x + k; };");
            Line("class C { #n = 1; constructor(i) { this.y = i; this.x = i * 2; this.z = i + 0.5; this.a = [i]; this.o = { x: 1 }; } m(k) { return this.#n++ + this.x - k; } get kind() { return 'c'; } }");
            Line("function lit(i) { return { x: i, y: i * 3, z: true, a: [1.5, i], o: { x: 'o' }, kind: 'l', m(k) { return k; } }; }");

            // The receivers: one shape, or a few, so that sites see one, several or too many.
            int shapes = rng.Next(3) == 0 ? 3 : 1;
            string first = One("new P(i)", "new C(i)", "lit(i)");
            Line("var objs = [];");
            Line("for (let i = 0; i < 4; i++) objs.push(" + (shapes == 1 ? first : "i % 3 === 0 ? new P(i) : i % 3 === 1 ? new C(i) : lit(i)") + ");");

            // Leaves are what an optimizer would inline; each may call the ones before it.
            for (int i = 0; i < _leaves; i++)
            {
                Line("var leaf" + i + " = function (o, k) {");
                if (rng.Next(3) == 0)
                {
                    Line("if (++tick === breakAt) brk();");
                }

                Line("var t = " + Expr(2, i) + ";");
                for (int n = rng.Next(3); n > 0; n--)
                {
                    Line(Statement(i));
                }

                Line("return " + (rng.Next(2) == 0 ? "t" : Expr(2, i)) + ";");
                Line("};");
            }

            Line("function top(o, k) {");
            Line("var t = 0, acc = [];");
            Line("for (var j = 0; j < " + rng.Next(1, 9) + "; j++) {");
            if (rng.Next(2) == 0)
            {
                Line("if (++tick === breakAt) brk();");
            }

            for (int n = 1 + rng.Next(3); n > 0; n--)
            {
                Line(_fancy && rng.Next(2) == 0
                    ? "try { acc.push(leaf" + rng.Next(_leaves) + "(o, j + k)); } catch (e) { acc.push('!' + e.message + e.stack); }"
                    : "acc.push(leaf" + rng.Next(_leaves) + "(" + One("o", "o", "objs[j % objs.length]", "o.o") + ", " + One("j", "k", "t", "o.x", "1.5") + "));");
            }

            if (rng.Next(3) == 0)
            {
                Line(Statement(_leaves));
            }

            Line("}");
            Line("return acc.join() + t;");
            Line("}");

            Line("function brk() {");
            for (int n = 1 + (rng.Next(3) == 0 ? rng.Next(3) : 0); n > 0; n--)
            {
                Line(Break());
            }

            Line("}");
            int warm = rng.Next(3, 30);
            Line("function drive(n) { for (var i = 0; i < n; i++) { try { log.push(show(top(objs[i % objs.length], i))); } catch (e) { log.push('!' + (e && e.message) + (e && e.stack)); } } }");
            Line("drive(" + warm + ");");
            if (rng.Next(2) == 0)
            {
                Line("try { brk(); } catch (e) { log.push('brk ' + e.message); }");
            }

            Line("drive(" + rng.Next(1, 12) + ");");
            if (rng.Next(4) == 0)
            {
                Line("async function later() { for (var i = 0; i < 8; i++) { await i; try { log.push(show(top(objs[i % objs.length], i))); } catch (e) { log.push('!' + e.stack); } } }");
                Line("function* gen() { for (var i = 0; i < 8; i++) { try { yield show(leaf0(objs[i % objs.length], i)); } catch (e) { yield '!' + e.stack; } } }");
                Line("for (var v of gen()) log.push(v);");
                Line("later().then(() => print(log.slice(-12).join(';')));");
            }

            Line("print(log.join(';'));");
            Line("print(tick + ' ' + objs.map(show).join(';'));");
            return s.ToString();
        }

        private string One(params string[] choices) => choices[rng.Next(choices.Length)];

        private string Key() => Keys[rng.Next(Keys.Length)];

        private string Atom(int leaf)
        {
            switch (rng.Next(12))
            {
                case 0: return "k";
                case 1: return One("0", "1", "2", "-1", "0.5", "2147483647", "4294967295", "9007199254740991", "-0", "'q'", "true", "null", "undefined");
                case 2: return "o.o.x";
                case 3: return "o.a[k % 4]";
                case 4: return "o.a.length";
                case 5: return "o.kind";
                case 6: return "o['" + Key() + "']";
                case 7: return "typeof o." + Key();
                case 8: return "o?.o?." + Key();
                case 9 when leaf > 0: return "leaf" + rng.Next(leaf) + "(" + One("o", "o.o", "objs[0]") + ", " + One("k", "1", "o.x") + ")";
                case 10: return "o.m(k)";
                default: return "o." + Key();
            }
        }

        private string Expr(int depth, int leaf)
        {
            if (depth == 0 || rng.Next(3) == 0)
            {
                return Atom(leaf);
            }

            return rng.Next(8) switch
            {
                0 => "(" + Expr(depth - 1, leaf) + " ? " + Expr(depth - 1, leaf) + " : " + Expr(depth - 1, leaf) + ")",
                1 => One("-", "+", "!", "~", "typeof ") + "(" + Expr(depth - 1, leaf) + ")",
                2 => "Math." + One("floor", "abs", "sqrt", "imul", "max", "min") + "(" + Expr(depth - 1, leaf) + ", " + Atom(leaf) + ")",
                3 => "({ p: " + Expr(depth - 1, leaf) + ", q: " + Atom(leaf) + " })." + One("p", "q"),
                4 => "[" + Atom(leaf) + ", " + Expr(depth - 1, leaf) + "][" + One("0", "1", "k % 3") + "]",
                5 when _fancy => "((v) => v + " + Atom(leaf) + ")(" + Expr(depth - 1, leaf) + ")",
                _ => "(" + Expr(depth - 1, leaf) + " " + One("+", "+", "-", "*", "/", "%", "<", "<=", ">", "===", "!==", "==", "&", "|", "^", "<<", ">>", ">>>", "&&", "||", "??", "**") + " " + Expr(depth - 1, leaf) + ")",
            };
        }

        private string Statement(int leaf) => rng.Next(10) switch
        {
            0 => "o." + Key() + " " + One("=", "+=", "-=", "*=", "|=", "??=") + " " + Expr(1, leaf) + ";",
            1 => "o." + Key() + One("++", "--") + ";",
            2 => "for (var i = 0; i < " + rng.Next(2, 20) + "; i++) t += " + Atom(leaf) + ";",
            3 when _fancy => "try { t += o.o.missing.deeper; } catch (e) { t = e.message + e.stack; }",
            4 => "t = " + One("o instanceof P", "'" + Key() + "' in o", "Object.keys(o).join()", "Array.isArray(o.a)", "Object.getPrototypeOf(o) === P.prototype") + ";",
            5 => "{ let u = [" + Atom(leaf) + ", t]; for (var w of u) t = w; }",
            6 => "{ let p = { x: t }; p.y = " + Atom(leaf) + "; t = p.x + p.y; " + One("", "delete p.x; t += p.x;", "log.push(show(p));", "objs.push(p); objs.pop();") + " }",
            7 => "o.a[" + One("0", "1", "3", "k % 5") + "] = " + Expr(1, leaf) + ";",
            8 => "switch (typeof t) { case 'number': t += 1; break; case 'string': t = t.length; break; default: t = String(t); }",
            _ => "if (" + Expr(1, leaf) + ") t = " + Expr(1, leaf) + ";",
        };

        private string Break()
        {
            string o = "objs[" + rng.Next(4) + "]";
            string value = One("'str'", "1n", "2147483648", "-0", "NaN", "0.1", "null", "undefined", "{}", "[1]", "Symbol('s')", "function () { return 1; }",
                "{ valueOf() { log.push('valueOf'); return 7; } }", "{ valueOf() { delete " + o + ".y; " + o + ".y = 'moved'; return 1; } }", "{ toString() { throw new Error('toString'); } }");
            if (_dom && rng.Next(3) == 0)
            {
                return One(
                    "{ let d = document.createElement('div'); d.x = 1; d.o = { x: d }; d.a = [d]; d.m = P.prototype.m; " + o + " = d; }",
                    o + " = document;",
                    o + " = window;",
                    "Object.defineProperty(document.createElement('div').__proto__, '" + Key() + "', { get() { return " + value + "; }, configurable: true });");
            }

            return rng.Next(22) switch
            {
                0 => o + "." + Key() + " = " + value + ";",
                1 => "delete " + o + "." + Key() + ";",
                2 => o + ".extra = 1;",
                3 => "{ let v = " + o + ".x; delete " + o + ".x; " + o + ".x = v; }",
                4 => "Object.defineProperty(" + o + ", '" + Key() + "', { get() { log.push('get'); return " + value + "; }, configurable: true });",
                5 => "Object.defineProperty(" + o + ", '" + Key() + "', { writable: false });",
                6 => One("Object.freeze(", "Object.seal(", "Object.preventExtensions(") + o + ");",
                7 => "P.prototype.m = " + One("function (k) { return 'new' + k; }", "null", "Math.abs", "(k) => k", "class {}", "leaf0.bind(null, objs[0])") + ";",
                8 => "delete " + One("P.prototype.m", "P.prototype.kind") + ";",
                9 => "Object.setPrototypeOf(" + o + ", " + One("{ m(k) { return 'other'; }, kind: 'other' }", "null", "Array.prototype", "new C(1)") + ");",
                10 => o + ".m = " + One("function (k) { return this.x; }", "5", "Math.max") + ";",
                11 => "Object.defineProperty(" + One("Object.prototype", "P.prototype", "C.prototype", "Array.prototype") + ", '" + One("x", "y", "kind", "3", "missing") + "', { " + One("get() { return " + value + "; }", "set(v) { log.push('set'); }", "value: " + value + ", writable: false") + ", configurable: true });",
                12 => o + ".a[10] = 1;",
                13 => o + ".a" + One(".length = 1;", " = 'abc';", " = { length: 2, 0: 'z' };", " = new Int32Array([5, 6]);", " = new Proxy([1], {});"),
                14 => o + " = new Proxy(" + o + ", { get(t, p) { log.push('trap ' + String(p)); return Reflect.get(t, p); } });",
                15 => o + " = " + One("null", "undefined", "7", "'text'", "[]", "function () {}") + ";",
                16 => "leaf" + rng.Next(_leaves) + " = " + One("function (o, k) { return 'replaced'; }", "null", "Math.imul", "(o) => { throw new TypeError('gone'); }") + ";",
                17 => "Math." + One("floor", "abs", "max", "imul") + " = function () { return 'patched'; };",
                18 => "leaf0 = function (o, k) { return new Error('from ' + k).stack; };",
                19 => "throw new RangeError('thrown from brk');",
                20 => "for (var n = 0; n < " + o + ".x; n++) { if (n > 50) break; } " + o + ".o = " + One("{ x: 1, y: 2 }", "{ y: 1, x: " + value + " }", value) + ";",
                _ => "objs.push(" + One("Object.create(" + o + ")", "{ z: 1, y: 2, x: 3, a: [], o: {}, m: P.prototype.m }") + "); " + o + " = objs[objs.length - 1];",
            };
        }
    }
}
