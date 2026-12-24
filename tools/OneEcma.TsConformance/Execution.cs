using TsModuleHost = RecursiveAI.OneEcma.TypeScript.Checking.InMemoryModuleSources;
using System.Text;
using System.Text.RegularExpressions;
using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Lowering;
using EngineHost = RecursiveAI.OneEcma.InMemoryModuleHost;

namespace RecursiveAI.OneEcma.TsConformance;

/// <summary>
/// Runs the lowered tree and the emitted JavaScript of the baseline in two engines and compares what can be observed: console output,
/// how the run ended and the values left in top-level bindings (or a module's exports).
/// </summary>
internal static partial class Execution
{
    private const string Prelude = """
        var __out = [];
        var __show = function show(v, depth, seen) {
          if (v === null) return 'null';
          switch (typeof v) {
            case 'undefined': return 'undefined';
            case 'string': return JSON.stringify(v);
            case 'number': return Object.is(v, -0) ? '-0' : String(v);
            case 'bigint': return v + 'n';
            case 'boolean': case 'symbol': return String(v);
          }
          if (seen.indexOf(v) >= 0) return '(cycle)';
          if (depth > 3) return '(deep)';
          seen = seen.concat([v]);
          var fn = typeof v === 'function';
          var kind = fn ? 'function/' + v.length : Object.prototype.toString.call(v).slice(8, -1);
          if (Array.isArray(v)) return '[' + v.slice(0, 50).map(function (x) { return show(x, depth + 1, seen); }).join(',') + ']';
          if (v instanceof Error) return kind + '(' + v.name + ': ' + v.message + ')';
          if (v instanceof Map || v instanceof Set) return kind + show(Array.from(v), depth + 1, seen);
          var parts = Reflect.ownKeys(v).filter(function (k) {
            return typeof v !== 'function' || ['length', 'name', 'prototype', 'caller', 'arguments'].indexOf(k) < 0;
          }).slice(0, 50).map(function (k) {
            var d = Object.getOwnPropertyDescriptor(v, k);
            return String(k) + (d.enumerable ? '' : '~') + ':' + ('value' in d ? show(d.value, depth + 1, seen) : 'accessor');
          });
          var proto = Object.getPrototypeOf(v);
          var ctor = proto && Object.getOwnPropertyDescriptor(proto, 'constructor');
          return kind + ' ' + (!fn && ctor && typeof ctor.value === 'function' ? ctor.value.name : '') + '{' + parts.join(',') + '}';
        };
        var console = {};
        ['log', 'info', 'warn', 'error', 'debug'].forEach(function (name) {
          console[name] = function () { __out.push(name + ' ' + Array.from(arguments, function (a) { return __show(a, 0, []); }).join(' ')); };
        });
        """;

    [GeneratedRegex(@"^(?:export\s+(?:default\s+)?)?(?:var|let|const|class|(?:async\s+)?function\s*\*?)\s+([A-Za-z_$][\w$]*)", RegexOptions.Multiline)]
    private static partial Regex TopLevelName();

    // Helpers and temporaries the emitter introduces ("__awaiter", "_a", "_A_x").
    [GeneratedRegex(@"^(?:__.*|_[a-z]|_[A-Za-z0-9]+_\w+)$")]
    private static partial Regex EmitName();

    [GeneratedRegex(@"^(?:import\b|export\b)", RegexOptions.Multiline)]
    private static partial Regex ModuleSyntax();

    [GeneratedRegex(@"\brequire\(|\bexports\b|\bSystem\.register\(|\bdefine\(\[")]
    private static partial Regex OtherModuleFormat();

    public static string? Skip(TestCase test, Baseline baseline)
    {
        if (baseline.Outputs.Count == 0)
        {
            return "no emitted JavaScript in the baseline";
        }

        if (test.Files.Any(f => f.IsScript || f.Path.EndsWith(".tsx", StringComparison.Ordinal)))
        {
            return "JavaScript or JSX input";
        }

        if (test.Is("experimentaldecorators", true))
        {
            return "experimentalDecorators semantics";
        }

        if (test.Setting("target") is "es3" or "es5")
        {
            return "baseline is down-levelled to ES5";
        }

        if (test.Setting("outfile") is not null)
        {
            return "outFile bundle";
        }

        var sources = test.Files.Where(IsImplementation).ToList();
        if (sources.Count == 0 || sources.Count != baseline.Outputs.Count)
        {
            return "emitted files do not correspond to the inputs";
        }

        if (baseline.Outputs.Any(o => OtherModuleFormat().IsMatch(o.Text)))
        {
            return "baseline emits CommonJS, AMD or System modules";
        }

        return null;
    }

    private static bool IsImplementation(SourceUnit f) => f.IsTypeScript && !f.Path.EndsWith(".d.ts", StringComparison.Ordinal);

    private static string Id(string path)
    {
        int dot = path.LastIndexOf('.');
        return dot > path.LastIndexOf('/') ? path[..dot] : path;
    }

    public static void Compare(TestCase test, Baseline baseline, TestResult result)
    {
        var sources = test.Files.Where(IsImplementation).DistinctBy(f => f.Path).ToList();
        bool modules = sources.Count > 1 || baseline.Outputs.Any(o => ModuleSyntax().IsMatch(o.Text));
        var names = baseline.Outputs.SelectMany(o => TopLevelName().Matches(o.Text).Select(m => m.Groups[1].Value)).Where(n => !EmitName().IsMatch(n)).Distinct().ToList();

        Action<ScriptEngine, EngineHost> lowered;
        try
        {
            var universe = new TypeUniverse(WithDom.Instance);
            var files = Conformance.FileMap(test);
            var checker = new TsModuleHost(files);
            if (!modules)
            {
                var environment = new ReplEnvironment(universe);
                var cell = environment.CheckCell(sources[0].Text, sources[0].Path);
                if (!cell.Success)
                {
                    NotLowered(result, "rejected as a cell: " + Worker.Clip(cell.Diagnostics[0].Code + " " + cell.Diagnostics[0].Message, 200));
                    return;
                }

                var program = TsLowering.LowerCell(cell, new LoweringOptions { EnforceAccess = false });
                lowered = (engine, _) => engine.EvaluateCell(program.Program, program.Source);
            }
            else
            {
                // declaration files are checked too: a global one declares names for the others
                var checkedProgram = ProgramChecker.Check(universe, checker, test.Files.Where(f => f.IsTypeScript).Select(f => f.Path).Distinct());
                var programs = sources.Select(f => (Id: Id(f.Path), Lowered: TsLowering.LowerModule(checkedProgram.Modules[f.Path], new LoweringOptions { EnforceAccess = false, Modules = checker }))).ToList();
                lowered = (engine, host) =>
                {
                    foreach (var p in programs)
                    {
                        host.Add(p.Id, p.Lowered.Program, p.Lowered.Source);
                    }

                    Import(engine, host, programs.Select(p => p.Id).ToList());
                };
            }
        }
        catch (LoweringException e)
        {
            NotLowered(result, "lowering: " + Worker.Clip(e.Message, 200));
            return;
        }

        Action<ScriptEngine, EngineHost> emitted = (engine, host) =>
        {
            if (!modules)
            {
                engine.Evaluate(baseline.Outputs[0].Text, "emitted.js");
                return;
            }

            foreach (var o in baseline.Outputs)
            {
                host.Add(Id(o.Path), o.Text);
            }

            Import(engine, host, baseline.Outputs.Select(o => Id(o.Path)).ToList());
        };

        string expected = Observe(emitted, names, lowering: false, out bool inconclusive);
        if (inconclusive)
        {
            result.RunSkip = "the emitted JavaScript does not run: " + Worker.Clip(expected, 120);
            return;
        }

        var left = expected.Split('\n');
        if (left[0].StartsWith("threw SyntaxError", StringComparison.Ordinal))
        {
            result.RunSkip = "the emitted JavaScript does not run: " + Worker.Clip(left[0], 120);
            return;
        }

        if (MissingHelper().IsMatch(left[0]))
        {
            result.RunSkip = "the emitted JavaScript needs helpers from another package";
            return;
        }

        var right = Observe(lowered, names, lowering: true, out _).Split('\n');
        bool threw = left[0].StartsWith("threw ", StringComparison.Ordinal);
        int at = 0;
        while (at < left.Length && at < right.Length && Same(left[at], right[at], at == 0, threw))
        {
            at++;
        }

        if (at < left.Length || at < right.Length)
        {
            string a = at < left.Length ? left[at] : "(nothing)";
            string b = at < right.Length ? right[at] : "(nothing)";
            int common = 0;
            while (common < a.Length && common < b.Length && a[common] == b[common])
            {
                common++;
            }

            int from = Math.Max(0, common - 60);
            result.RunDetail = $"emitted: {Worker.Clip(a[from..], 200)} | lowered: {Worker.Clip(b[from..], 200)}";
            result.Run = "different";
        }
        else
        {
            result.Run = "same";
        }
    }

    // Compared: how the run ended by error name (the emitted helpers word their errors differently), and every line after it.
    private static bool Same(string emitted, string lowered, bool first, bool threw)
    {
        if (emitted == lowered)
        {
            return true;
        }

        if (first)
        {
            return threw && emitted.Split(':')[0] == lowered.Split(':')[0];
        }

        // After a throw, a lexical declaration never reached is in its dead zone in a script and undefined in a cell, by design.
        return threw && emitted.EndsWith("!ReferenceError", StringComparison.Ordinal) && lowered == emitted[..^"!ReferenceError".Length] + "=undefined";
    }

    [GeneratedRegex(@"Cannot find module 'tslib'|\b__\w+ is not defined")]
    private static partial Regex MissingHelper();

    private static void NotLowered(TestResult result, string why)
    {
        result.Run = "not-lowered";
        result.RunDetail = why;
    }

    private static void Import(ScriptEngine engine, EngineHost host, List<string> ids)
    {
        var entry = new StringBuilder();
        for (int i = 0; i < ids.Count; i++)
        {
            entry.Append("import * as m").Append(i).Append(" from \"").Append(ids[i]).Append("\";\n");
        }

        entry.Append("globalThis.__modules = [").AppendJoin(", ", ids.Select((_, i) => "m" + i)).Append("];");
        host.Add("__entry", entry.ToString());
        engine.EvaluateModule("__entry");
    }

    // Relative specifiers may name the emitted file ("./a.js"); modules are registered without an extension.
    private sealed class ExtensionlessHost() : EngineHost(1)
    {
        public override HostModule? ResolveModule(string specifier, string? referrerId, IReadOnlyDictionary<string, string> attributes)
        {
            foreach (var extension in (string[])[".js", ".ts", ".mjs"])
            {
                if (specifier.EndsWith(extension, StringComparison.Ordinal))
                {
                    specifier = specifier[..^extension.Length];
                    break;
                }
            }

            return base.ResolveModule(specifier, referrerId, attributes);
        }
    }

    private static string Observe(Action<ScriptEngine, EngineHost> run, List<string> names, bool lowering, out bool limited)
    {
        var host = new ExtensionlessHost();
        var engine = new ScriptEngine(new ScriptEngineOptions
        {
            Host = host,
            ExplainErrors = false,
            Limits = new EngineLimits { Fuel = 3_000_000, MaxAllocatedBytes = 64L << 20 },
            Configure = lowering ? e => LoweringRuntime.Install(e.MainRealm) : null,
        });
        limited = false;
        string end = "completed";
        engine.Evaluate(Prelude, "prelude.js");
        try
        {
            run(engine, host);
        }
        catch (JsException e)
        {
            end = "threw " + Worker.Clip(e.Message, 200);
        }
        catch (JsLimitException e)
        {
            limited = true;
            return "limit " + e.Kind;
        }

        var dump = new StringBuilder("var __seen = [];\n");
        foreach (var name in names)
        {
            dump.Append("try { __seen.push('").Append(name).Append("=' + __show(").Append(name).Append(", 0, [])); } catch (e) { __seen.push('").Append(name).Append("!' + e.name); }\n");
        }

        dump.Append("var __m = globalThis.__modules || []; for (var __i = 0; __i < __m.length; __i++) { try { __seen.push('module ' + __show(Object.assign({}, __m[__i]), 0, [])); } catch (e) { __seen.push('module!' + e.name); } }\n");
        dump.Append("__out.concat(__seen).join('\\n')");
        try
        {
            return end + "\n" + engine.Evaluate(dump.ToString(), "dump.js").AsString;
        }
        catch (JsException e)
        {
            // A rejection left unhandled by the run surfaces on the next entry.
            return end + "\nlater threw " + Worker.Clip(e.Message, 200) + "\n" + engine.Evaluate(dump.ToString(), "dump.js").AsString;
        }
        catch (JsLimitException e)
        {
            limited = true;
            return "limit " + e.Kind;
        }
    }
}
