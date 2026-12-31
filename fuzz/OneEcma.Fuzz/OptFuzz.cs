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
        string expected = TierRun.Script(source, Tier.Interpreter, limits, setUp: setUp, started: Host);
        foreach (Tier tier in Tier.All.Skip(1))
        {
            tier.Select();
            string seen = TierRun.Script(source, tier, limits, setUp: setUp, started: Host);
            if (seen != expected || !Jit.CutCheck.Faults.IsEmpty || expected.StartsWith("INTERNAL", StringComparison.Ordinal))
            {
                string fault = Jit.CutCheck.Faults.TryDequeue(out string? f) ? f : "";
                return $"{tier.Name} (fuel {fuel}, bytes {bytes}): {TierRun.FirstDifference(expected, seen)}\n{fault}\n--- interp\n{expected}\n--- {tier.Name}\n{seen}";
            }
        }

        return null;
    }

    /// <summary>
    /// <c>guard(o)</c> gives an object a host's guard, so that writes to it take the slow way; every third change is refused.
    /// </summary>
    private static void Host(ScriptEngine engine)
    {
        int changes = 0;
        // Another realm of the same engine: its global object, whose eval makes objects and functions that belong there.
        engine.DefineGlobalFunction("otherRealm", 0, (_, _) => JsValue.FromObject(engine.CreateRealm().Global));
        engine.DefineGlobalFunction("guard", 1, (_, a) =>
        {
            if (a.Length > 0 && a[0].AsObject is { } target)
            {
                engine.MainRealm.GuardObject(target, _ =>
                {
                    if (++changes % 3 == 0)
                    {
                        throw new InvalidOperationException("refused");
                    }
                });
            }

            return JsValue.Undefined;
        });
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
            string observation = TierRun.Script(new Generator(new Random(seed + i)).Program(), Tier.Interpreter, setUp: o => o.CreateGlobal = r => MiniDomRuntime.Create(r).WindowObject, started: Host);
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

            // Closures and handlers put the code on other paths of an optimizing tier, so half the programs have them.
            _fancy = rng.Next(2) == 0;
            _leaves = 2 + rng.Next(3);
            var s = new StringBuilder();
            void Line(string text) => s.Append(text).Append('\n');

            Line("var log = [], tick = 0, breakAt = " + rng.Next(5, 60) + ";");
            Line("function show(v) { try { return typeof v + ':' + (v !== null && typeof v === 'object' ? JSON.stringify(v) : String(v)); } catch (e) { return 'unshowable ' + e.message; } }");
            Line("function P(i) { this.x = i; this.y = i + 1; this.z = 's' + i; this.a = [i, i + 1, i + 2]; this.o = { x: i }; }");
            Line("P.prototype.kind = 'p';");
            Line("P.prototype.m = function (k) { return this.x + k; };");
            Line("class C { #n = 1; constructor(i) { this.y = i; this.x = i * 2; this.z = i + 0.5; this.a = [i]; this.o = { x: 1 }; } m(k) { return this.#n++ + this.x - k; } get kind() { return 'c'; } }");
            // A method with an arrow function that reads the method's this.
            Line("P.prototype.n = C.prototype.n = function (k) { var f = (v) => this.x + v + this.y; return f(k) + f(1); };");
            Line("function lit(i) { return { x: i, y: i * 3, z: true, a: [1.5, i], o: { x: 'o' }, kind: 'l', m(k) { return k; }, n: P.prototype.n }; }");

            // Ways to run script in the middle of an expression. They act on "cur", the object the running call works on.
            Line("var cur = null;");
            Line("function maybe() { if (++tick >= breakAt && tick < breakAt + " + rng.Next(1, 4) + ") brk(); }");
            Line("var hook = { valueOf() { maybe(); return 1; }, toString() { maybe(); return 'h'; } };");
            Line("var trap = { get g() { maybe(); return 2; }, set s(v) { maybe(); } };");
            Line("var px = new Proxy({ p: 1 }, { get(t, p) { maybe(); return t[p]; }, set(t, p, v) { maybe(); t[p] = v; return true; }, has(t, p) { maybe(); return p in t; } });");

            // Receivers from another realm, and receivers in dictionary mode (many properties, one of them deleted).
            Line("var other = null;");
            Line("function realm() { if (!other) { other = otherRealm(); other.eval(String(P) + '; P.prototype.kind = \"far\"; P.prototype.m = function (k) { return this.y + k; }; function far(o, k) { return o.x + o.y + o.m(k) + o.a.length; }'); } return other; }");
            Line("function dict(o) { for (var n = 0; n < 70; n++) o['d' + n] = n; delete o.d0; return o; }");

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
            Line("cur = o;");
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
            if (rng.Next(3) == 0)
            {
                Line("objs = objs.map(dict);");
            }

            // A function of this realm sees the other's objects (through brk), and the other's function sees this realm's.
            bool far = rng.Next(5) == 0;
            if (far)
            {
                Line("for (var f = 0; f < 12; f++) { try { log.push(realm().far(objs[f % objs.length], f)); } catch (e) { log.push('!' + e.message + e.stack); } }");
            }

            int warm = rng.Next(3, 30);
            Line("function drive(n) { for (var i = 0; i < n; i++) { try { log.push(show(top(objs[i % objs.length], i))); } catch (e) { log.push('!' + (e && e.message) + (e && e.stack)); } } }");
            Line("drive(" + warm + ");");

            // Arrows with handlers that read `this` where a derived constructor may not have set it yet.
            if (_fancy && rng.Next(3) == 0)
            {
                Line("class D extends C { constructor(i, early) { var f = (o) => { try { return typeof this + o.x + this.y; } catch (e) { return '!' + e.stack; } finally { tick++; } }; var g = (k) => { try { switch (k) { case this: return 's'; default: return 'o'; } } catch (e) { return '!' + e.message; } }; var first = ''; if (early) first = f(objs[i % objs.length]) + g(i); super(i); this.r = first + f(this) + g(this); } }");
                Line("for (var i = 0; i < " + rng.Next(10, 60) + "; i++) { try { log.push(new D(i, i % " + rng.Next(2, 40) + " === 0).r); } catch (e) { log.push('!' + e.message + e.stack); } }");
            }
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

            if (far)
            {
                Line("for (var f = 0; f < 12; f++) { try { log.push(realm().far(f % 2 ? objs[f % objs.length] : new other.P(f), f)); } catch (e) { log.push('!' + e.message + e.stack); } }");
            }

            Line("print(log.join(';'));");
            Line("print(tick + ' ' + objs.map(show).join(';'));");
            return s.ToString();
        }

        private string One(params string[] choices) => choices[rng.Next(choices.Length)];

        private string Key() => Keys[rng.Next(Keys.Length)];

        private string Atom(int leaf)
        {
            switch (rng.Next(18))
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
                // Calls through call and apply, string code units and elements, in range or not.
                case 11: return "o.n(k)";
                case 12: return One("o.m.call(o, k)", "o.m.call(o.o, k)", "o.m.apply(o, [k])", "Math.max.apply(null, o.a)", "P.prototype.m.call(o, k, 1)");
                case 13: return "o.z.charCodeAt(" + One("0", "1", "k", "k - 2", "0.5", "-0", "o.x") + ")";
                case 14: return "('ab' + o.z + 'c').charCodeAt(k % 5)";
                case 15: return "o.a[" + One("k", "k - 1", "o.x", "'1'", "0.5", "-0") + "]";
                default: return "o." + Key();
            }
        }

        private string Expr(int depth, int leaf)
        {
            if (depth == 0 || rng.Next(3) == 0)
            {
                return Atom(leaf);
            }

            if (rng.Next(6) == 0)
            {
                // The same property read before and after script runs.
                string p = "o." + One("x", "y", "m(k)", "o.x", "a.length", "kind");
                return "(" + p + " + " + One("+hook", "('' + hook)", "trap.g", "px.p", "(trap.s = k)", "(px.q = k)", "('q' in px)", "(o.a[0] < hook)", "(o.x == hook)") + " + " + p + ")";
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

        private string Statement(int leaf) => rng.Next(19) switch
        {
            // Throws through inlined frames, and handlers that go on with what the guarded part left behind.
            12 => "if (tick > breakAt && (k & 3) === " + rng.Next(4) + ") throw new TypeError('t' + k + o." + Key() + ");",
            13 when _fancy => "try { t += " + Expr(1, leaf) + "; o." + Key() + " = t; " + Atom(leaf) + ".p.q; } catch (e) { t = 'c' + e.message; o." + Key() + " = t; " + One("", "log.push(e.stack);", "trap.g;", "throw e;") + " } finally { t += o." + Key() + "; }",
            14 when _fancy => "for (var q = 0; q < 3; q++) { try { if (q === 1) { o." + Key() + "++; continue; } if (q === 2) break; t += " + Atom(leaf) + "; } finally { t += q + o." + Key() + "; } }",
            // Walks of the keys, with the object changing under them.
            16 => "for (var key in o) { t += key + typeof o[key]; " + One("", "trap.g;", "o.added = 1;", "delete o." + Key() + ";", "+hook;", "if (key === 'y') break;", "o[key] = o[key];") + " }",
            17 => "for (var i = 0; i < " + rng.Next(2, 8) + "; i++) t += " + One("o.a[i]", "o.z.charCodeAt(i)", "o.a[i] + o.a.length") + " + " + One("0", "+hook", "trap.g") + ";",
            // A write after script ran, to a slot found before it ran.
            9 => "{ let h = o." + Key() + "; " + One("trap.g", "+hook", "px.p", "trap.s = h", "px.q = h", "log.push(px.p)") + "; o." + Key() + " = h; }",
            10 => "o." + Key() + " = " + One("+hook", "trap.g", "px.p", "'' + hook") + ";",
            11 => "o." + Key() + " += hook;",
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
            string o = rng.Next(3) == 0 ? "objs[" + rng.Next(4) + "]" : "cur";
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

            return rng.Next(42) switch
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
                // Writes that the shape alone does not show to need care.
                21 => "guard(" + o + ");",
                22 => "guard(" + One("P.prototype", "C.prototype", "Object.prototype", o + ".o", o + ".a") + ");",
                23 => "Object.defineProperty(" + o + ", '" + Key() + "', { set(v) { log.push('set ' + v); }, get() { return 3; }, configurable: true });",
                24 => One("P.prototype", "C.prototype") + ".m = function (k) { return 'swapped' + k; };",
                // Dictionary mode: the shape changes in place, so it says less than elsewhere.
                25 => "dict(" + o + ");",
                26 => "dict(" + o + "); delete " + o + "." + Key() + ";",
                27 => "dict(" + o + "); Object.defineProperty(" + o + ", '" + Key() + "', " + One("{ get() { log.push('dget'); return " + value + "; }, configurable: true }", "{ writable: false }", "{ value: " + value + " }") + ");",
                28 => "Object.setPrototypeOf(dict(" + o + "), " + One("{ m(k) { return 'd' + k; }, kind: 'd', x: 9 }", "null", "P.prototype") + ");",
                29 => o + " = new (realm().P)(" + rng.Next(9) + ");",
                30 => o + " = realm().eval(" + One("'({ x: 1, y: 2, z: 3, a: [4], o: { x: 5 }, m: function (k) { return k; } })'", "'[1, 2]'", "'new Proxy({ x: 1, o: {}, a: [] }, {})'", "'(function () {})'") + ");",
                31 => One("leaf0 = realm().far;", "P.prototype.m = realm().far;", o + ".m = realm().eval('(function (k) { return this.x + k; })');"),
                // What code that reads elements, code units, keys or calls in place assumes.
                32 => "delete " + o + ".a[1];",
                33 => o + ".a" + One("[100000] = 1;", "[-1] = 1;", ".push(9);", ".pop();", ".length = 0;", "[0] = 'first';"),
                34 => "Object.defineProperty(" + One("Array.prototype", "Object.prototype") + ", '" + rng.Next(5) + "', { get() { log.push('index'); return " + value + "; }, configurable: true });",
                35 => "String.prototype.charCodeAt = " + One("function () { return -1; };", "null;", "Math.abs;", "String.prototype.codePointAt;"),
                36 => o + ".z = " + One("'\\uD800' + " + o + ".z;", "'';", "'long'.repeat(40) + " + o + ".z;", "new String('boxed');", "{ charCodeAt() { log.push('own'); return 5; } };"),
                37 => One("P.prototype.m", "Math.max", o + ".m") + "." + One("call", "apply") + " = function () { log.push('own call'); return 'own'; };",
                38 => "Function.prototype." + One("call", "apply") + " = function () { log.push('patched call'); return 'patched'; };",
                39 => "Object.prototype.inherited = 1;",
                40 => "Object.defineProperty(" + o + ", 'hidden', { value: 1, enumerable: false, configurable: true }); " + o + ".later = 2;",
                41 => "P.prototype.n = C.prototype.n = " + One("function (k) { return () => this.x; };", "(k) => k;"),
                _ => "objs.push(" + One("Object.create(" + o + ")", "{ z: 1, y: 2, x: 3, a: [], o: {}, m: P.prototype.m }") + "); " + o + " = objs[objs.length - 1];",
            };
        }
    }
}
