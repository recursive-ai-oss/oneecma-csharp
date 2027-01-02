using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace RecursiveAI.OneEcma.Fuzz;

/// <summary>
/// JSON.parse and JSON.stringify on documents whose objects mostly repeat one another's member names, which is where shared
/// layouts matter: names that repeat, move, grow past the expected one, carry escapes or were given to an object by script
/// first; revivers, replacers, toJSON, getters and proxies that change objects while they are walked; holes in arrays. A case
/// is a whole script made from its seed, and its outcome is a string: values and their property order, error messages with
/// their positions, or the limit that ended it. Only JsException and the limits may end a case. The outcome lines of two
/// builds of the engine, for the same seeds, must be the same, so a change of the implementation is checked by comparing them.
/// usage: json-digest &lt;seconds&gt; &lt;cases&gt; &lt;out&gt; [first seed]; json-case &lt;seed&gt; prints one case and its outcome.
/// </summary>
internal static class JsonShapeFuzz
{
    private static readonly string[] Names =
    [
        "a", "b", "c", "id", "name", "ab", "abc", "1", "2", "10", "01", "-1", "4294967295", "__proto__", "constructor", "toJSON", "length", "",
        "a\"b", "a\"", "a\\b", "a\\", "a\nb", "a\tb", "\u0001", "\u00e9", "\ud800", "\ud83d\udca9", "a b", "a:1", "a\":1",
        new string('n', 63), new string('n', 64), new string('n', 65), new string('n', 200),
    ];

    // Dumps without JSON, which is under test: own keys in order with their descriptors.
    private const string Prologue = """
        const log = [];
        function dump(v, d) {
          if (d > 12) return '~';
          if (typeof v === 'string') return "'" + v + "'";
          if (Object.is(v, -0)) return '-0';
          if (v === null || typeof v !== 'object') return String(v);
          let s = (Array.isArray(v) ? '[' : '{') + (Object.getPrototypeOf(v) === (Array.isArray(v) ? Array.prototype : Object.prototype) ? '' : '^');
          for (const k of Reflect.ownKeys(v)) {
            const p = Object.getOwnPropertyDescriptor(v, k);
            s += String(k) + (p.enumerable ? '' : '!e') + (p.writable === false ? '!w' : '') + (p.configurable ? '' : '!c') + '=' + ('value' in p ? dump(p.value, d + 1) : 'get') + ',';
          }
          return s + ';';
        }
        function attempt(label, f) {
          try { log.push(label + ' ' + f()); } catch (e) { log.push(label + ' !' + e.name + ': ' + e.message); }
        }
        let state;
        function rnd(n) { state = (Math.imul(state, 1103515245) + 12345) >>> 0; return (state >>> 16) % n; }
        function tamper(o, key) {
          if (o === null || typeof o !== 'object') return;
          const other = names[rnd(names.length)];
          switch (rnd(12)) {
            case 0: delete o[other]; break;
            case 1: o[other] = 'set'; break;
            case 2: Reflect.defineProperty(o, other, { get() { log.push('got ' + other); return 'g'; }, enumerable: rnd(2) === 0, configurable: true }); break;
            case 3: Reflect.defineProperty(o, other, { enumerable: false }); break;
            case 4: Object.freeze(o); break;
            case 5: Object.setPrototypeOf(o, rnd(2) ? null : { [other]: 'inherited' }); break;
            case 6: if (Array.isArray(o)) o.length = rnd(4); else o[rnd(3)] = 'i'; break;
            case 7: if (Array.isArray(o)) delete o[rnd(4)]; else Reflect.deleteProperty(o, key); break;
            case 8: if (Array.isArray(o)) o.push('p'); else { o[other] = 1; delete o[other]; } break;
          }
        }
        """;

    private static void Quote(StringBuilder sb, string s, Random rng)
    {
        sb.Append('"');
        foreach (char c in s)
        {
            if (c < ' ' || c >= 0x7f || rng.Next(20) == 0)
            {
                sb.Append("\\u").Append(((int)c).ToString(rng.Next(2) == 0 ? "x4" : "X4", CultureInfo.InvariantCulture));
            }
            else
            {
                if (c is '"' or '\\')
                {
                    sb.Append('\\');
                }

                sb.Append(c);
            }
        }

        sb.Append('"');
    }

    // A literal of the script that holds exactly these code units.
    private static string Literal(string s)
    {
        var sb = new StringBuilder("'");
        foreach (char c in s)
        {
            if (c is >= ' ' and < (char)0x7f and not '\'' and not '\\')
            {
                sb.Append(c);
            }
            else
            {
                sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
            }
        }

        return sb.Append('\'').ToString();
    }

    private static string[] Layout(Random rng, string[] pool)
    {
        var keys = new string[rng.Next(0, 6)];
        for (int i = 0; i < keys.Length; i++)
        {
            keys[i] = pool[rng.Next(pool.Length)];
        }

        // Now and then enough members to leave the ordinary layouts.
        return rng.Next(60) == 0 ? [.. Enumerable.Range(0, rng.Next(30, 140)).Select(i => "k" + i.ToString(CultureInfo.InvariantCulture)), .. keys] : keys;
    }

    private static void Value(StringBuilder sb, Random rng, string[] pool, string[][] layouts, int depth)
    {
        if (depth > 3 || rng.Next(3) == 0)
        {
            switch (rng.Next(7))
            {
                case 0: sb.Append("null"); break;
                case 1: sb.Append("true"); break;
                case 2: sb.Append(rng.Next(-100, 100)); break;
                case 3: sb.Append("-0"); break;
                case 4: sb.Append("1.5e21"); break;
                default: Quote(sb, pool[rng.Next(pool.Length)], rng); break;
            }

            return;
        }

        if (rng.Next(3) == 0)
        {
            sb.Append('[');
            int n = rng.Next(0, 5);
            for (int i = 0; i < n; i++)
            {
                sb.Append(i > 0 ? "," : "");
                Value(sb, rng, pool, layouts, depth + 1);
            }

            sb.Append(']');
            return;
        }

        var keys = new List<string>(layouts[rng.Next(layouts.Length)]);
        if (keys.Count > 0 && rng.Next(3) == 0)
        {
            int at = rng.Next(keys.Count);
            switch (rng.Next(6))
            {
                case 0: keys.Insert(rng.Next(keys.Count + 1), keys[at]); break;
                case 1: keys.RemoveAt(at); break;
                case 2: keys[at] = pool[rng.Next(pool.Length)]; break;
                case 3: keys[at] += pool[rng.Next(pool.Length)]; break;
                case 4: keys[at] = keys[at].Length > 0 ? keys[at][..^1] : "a"; break;
                default: (keys[at], keys[0]) = (keys[0], keys[at]); break;
            }
        }

        sb.Append('{');
        for (int i = 0; i < keys.Count; i++)
        {
            sb.Append(i > 0 ? "," : "").Append(rng.Next(15) == 0 ? " \n" : "");

            // Rarely the name goes in as it is, so that a quote or a backslash in it ends it early or escapes the quote.
            if (rng.Next(50) == 0)
            {
                sb.Append('"').Append(keys[i]).Append('"');
            }
            else
            {
                Quote(sb, keys[i], rng);
            }

            sb.Append(rng.Next(15) == 0 ? " : " : ":");
            Value(sb, rng, pool, layouts, depth + 1);
        }

        sb.Append('}');
    }

    internal static string Program(int seed)
    {
        var rng = new Random(seed);

        // Few names in one case, so that layouts recur.
        var pool = new string[rng.Next(2, 7)];
        for (int i = 0; i < pool.Length; i++)
        {
            pool[i] = Names[rng.Next(rng.Next(2) == 0 ? 7 : Names.Length)];
        }

        var layouts = new string[rng.Next(1, 4)][];
        for (int i = 0; i < layouts.Length; i++)
        {
            layouts[i] = Layout(rng, pool);
        }

        var doc = new StringBuilder("[");
        int items = rng.Next(1, 8);
        for (int i = 0; i < items; i++)
        {
            doc.Append(i > 0 ? "," : "");
            Value(doc, rng, pool, layouts, 1);
        }

        doc.Append(']');
        if (rng.Next(6) == 0)
        {
            int at = rng.Next(doc.Length);
            switch (rng.Next(3))
            {
                case 0: doc.Length = at; break;
                case 1: doc.Remove(at, 1); break;
                default: doc.Insert(at, "\"\\,:{}[]x \n"[rng.Next(11)]); break;
            }
        }

        if (rng.Next(80) == 0)
        {
            int nest = rng.Next(500, 6000);
            doc.Insert(0, new string('[', nest)).Append(']', nest);
        }

        var js = new StringBuilder(Prologue);
        js.Append("\nstate = ").Append(seed).Append(" >>> 0;\nconst names = [").AppendJoin(',', pool.Select(Literal)).Append("];\n");
        js.Append("const text = ").Append(Literal(doc.ToString())).Append(";\n");

        // Objects script gave these names first, some with other attributes than parsing gives.
        foreach (string[] layout in layouts)
        {
            if (rng.Next(3) == 0)
            {
                js.Append("{ const o = {};\n");
                foreach (string key in layout)
                {
                    string name = rng.Next(4) == 0 ? pool[rng.Next(pool.Length)] : key;
                    js.Append(rng.Next(8) == 0
                        ? $"Reflect.defineProperty(o, {Literal(name)}, {{ value: 1, writable: {(rng.Next(2) == 0 ? "true" : "false")}, enumerable: {(rng.Next(2) == 0 ? "true" : "false")}, configurable: true }});\n"
                        : $"Reflect.defineProperty(o, {Literal(name)}, {{ value: 1, writable: true, enumerable: true, configurable: true }});\n");
                }

                js.Append("}\n");
            }
        }

        js.Append("""
            if (rnd(8) === 0) Array.prototype[rnd(4)] = 'up';
            if (rnd(16) === 0) Object.prototype.toJSON = function (k) { if (rnd(6) === 0) tamper(this, k); return this; };
            attempt('parse', () => dump(JSON.parse(text), 0));
            attempt('again', () => dump(JSON.parse(text), 0));
            attempt('round', () => JSON.stringify(JSON.parse(text)));
            attempt('gap', () => JSON.stringify(JSON.parse(text), null, rnd(3)));
            attempt('reviver', () => dump(JSON.parse(text, function (k, v, c) {
              if (c && 'source' in c) log.push('src ' + k + ' ' + c.source);
              if (rnd(5) === 0) tamper(this, k);
              if (rnd(20) === 0) return;
              if (rnd(20) === 0) return { [names[rnd(names.length)]]: v };
              return v;
            }), 0));
            attempt('replacer', () => JSON.stringify(JSON.parse(text), function (k, v) { if (rnd(4) === 0) tamper(this, k); if (rnd(8) === 0) tamper(v, k); return v; }, rnd(2)));
            attempt('list', () => JSON.stringify(JSON.parse(text), [names[0], names[rnd(names.length)], 0, names[rnd(names.length)], 'k1']));
            attempt('hooks', () => {
              const root = JSON.parse(text), seen = [];
              (function walk(o, d) { if (o !== null && typeof o === 'object' && d < 8) { seen.push([o, d]); for (const k in o) walk(o[k], d + 1); } })(root, 0);
              for (let i = 0; i < 6 && seen.length; i++) {
                const [o] = seen[rnd(seen.length)], [target] = seen[rnd(seen.length)], key = names[rnd(names.length)];
                switch (rnd(5)) {
                  case 0: Reflect.defineProperty(o, 'toJSON', { value(k) { tamper(target, k); return rnd(2) ? this : 'J'; }, enumerable: rnd(2) === 0, configurable: true }); break;
                  case 1: Reflect.defineProperty(o, key, { get() { tamper(target, key); return 'G'; }, enumerable: true, configurable: true }); break;
                  case 2: Reflect.set(o, key, new Proxy(target, {
                    get(t, k, r) { log.push('get ' + String(k)); return Reflect.get(t, k, r); },
                    ownKeys(t) { log.push('keys'); return Reflect.ownKeys(t); },
                    getOwnPropertyDescriptor(t, k) { log.push('desc ' + String(k)); return Reflect.getOwnPropertyDescriptor(t, k); } })); break;
                  case 3: tamper(o, key); break;
                  case 4: Reflect.set(o, key, { __proto__: null, [names[0]]: o === target ? 1 : target }); break;
                }
              }
              return JSON.stringify(root) + JSON.stringify(root, null, '\t');
            });
            log.join('\n');
            """);
        return js.ToString();
    }

    internal static string Outcome(int seed)
    {
        var rng = new Random(~seed);
        var limits = new EngineLimits { Fuel = 2_000_000, MaxAllocatedBytes = 64L << 20, WallClockMs = 20000, MaxStringLength = 1 << 22 };

        // A share of the cases under a budget that ends them part way: both builds must stop at the same place.
        switch (rng.Next(10))
        {
            case 0: limits.Fuel = rng.Next(20, 3000); break;
            case 1: limits.MaxAllocatedBytes = rng.Next(20_000, 400_000); break;
        }

        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = limits, ExplainErrors = false });
        try
        {
            return engine.Evaluate(Program(seed), "case.js").AsString;
        }
        catch (JsException e)
        {
            return "threw " + e.Message;
        }
        catch (JsLimitException e)
        {
            return "limit " + e.Message;
        }
        catch (Exception e)
        {
            return "ENGINE " + e.GetType().Name + ": " + e.Message + "\n" + e.StackTrace;
        }
    }

    internal static int Run(int seconds, int cases, string outPath, int firstSeed)
    {
        var clock = Stopwatch.StartNew();
        int findings = 0;
        int done = 0;
        int threw = 0;
        int limited = 0;
        using var writer = new StreamWriter(outPath);
        for (; done < cases && clock.Elapsed.TotalSeconds < seconds; done++)
        {
            int seed = firstSeed + done;
            string outcome = Outcome(seed);
            if (outcome.StartsWith("ENGINE ", StringComparison.Ordinal))
            {
                findings++;
                Console.Error.WriteLine($"finding at seed {seed}: {outcome.Split('\n')[0]}");
            }

            threw += outcome.StartsWith("threw ", StringComparison.Ordinal) ? 1 : 0;
            limited += outcome.StartsWith("limit ", StringComparison.Ordinal) ? 1 : 0;
            writer.WriteLine($"{seed} {Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.Unicode.GetBytes(outcome)), 0, 8)}");
        }

        Console.WriteLine($"json-digest: cases={done} threw={threw} limit={limited} findings={findings} seconds={clock.Elapsed.TotalSeconds:F0}");
        return findings == 0 ? 0 : 1;
    }
}
