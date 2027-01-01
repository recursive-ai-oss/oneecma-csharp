using System.Text;

namespace RecursiveAI.OneEcma.Test262;

internal static class Program
{
    private const string Usage = """
        oneecma-test262: run the test262 suite against a backend.

        Usage: oneecma-test262 [options] [filter ...]

          filter                  directory or file under test/ (e.g. language/expressions); default: all in scope
          --backend engine|node   engine (default) = the library; node = Node as a black-box reference
          --node <path>           node executable for the node backend (default: node on PATH)
          --suite <dir>           test262 checkout (default: $ONEECMA_TEST262, else $HOME/oneecma/test262/<pinned sha>)
          --mode fast|friendly    execution mode of the engine backend (default fast)
          --compile-after <n>     engine backend: compile a function after n calls and loop turns (1 = everything at once)
          --tiers <a,b,...>       run everything in each tier and compare all a run shows with the first: interp, jit1, jit, jit-wrong, default; with -plain: no fused forms
          --programs              with --tiers: the filters are script files or directories (one with __run() is also run --iterations times)
          --iterations <n>        default 5
          --deopt-every <n>       with --compile-after: compiled code leaves for the interpreter about every n instructions
          --parse-only            only parse: negative parse-phase tests and positive parses
          --via-factory           engine backend: parse each script and module, rebuild its tree through SyntaxFactory, and run the built tree
          --prepared              engine backend: prepare each script and module once and run each test twice, in two engines, reporting the second
          --oracle                with --via-factory: also check every rebuilt tree against the reference route (write as text, parse) and report agreement
          --scope <file>          scope file (default: tools/test262/scope.txt)
          --documented <file>     documented failures (default: none)
          --jobs <n>              parallel tests (default: all cores)
          --timeout <seconds>     per-test limit (default 30)
          --json <file>           write the machine-readable summary
          --failures <file>       write one line per failing test with the reason
          --depth <n>             directory depth in the text summary (default 2)
          --quiet                 no progress output
        """;

    private static async Task<int> Main(string[] args)
    {
        var filters = new List<string>();
        string backendName = "engine";
        string? nodePath = null, suite = null, scopePath = null, docPath = null, jsonPath = null, failPath = null;
        bool parseOnly = false, quiet = false, viaFactory = false, prepared = false, programs = false;
        var tiers = new List<Tier>();
        int iterations = 5;
        var mode = ExecutionMode.Fast;
        int jobs = Environment.ProcessorCount, depth = 2;
        double timeout = 30;

        try
        {
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{a} needs a value");
                switch (a)
                {
                    case "--backend": backendName = Next(); break;
                    case "--node": nodePath = Next(); break;
                    case "--suite": suite = Next(); break;
                    case "--scope": scopePath = Next(); break;
                    case "--documented": docPath = Next(); break;
                    case "--json": jsonPath = Next(); break;
                    case "--failures": failPath = Next(); break;
                    case "--jobs": jobs = int.Parse(Next(), System.Globalization.CultureInfo.InvariantCulture); break;
                    case "--depth": depth = int.Parse(Next(), System.Globalization.CultureInfo.InvariantCulture); break;
                    case "--timeout": timeout = double.Parse(Next(), System.Globalization.CultureInfo.InvariantCulture); break;
                    case "--mode":
                        mode = Next() switch { "fast" => ExecutionMode.Fast, "friendly" => ExecutionMode.Friendly, _ => throw new ArgumentException("--mode is fast or friendly") };
                        break;
                    case "--compile-after":
                        ScriptEngine.DefaultCompileThreshold = int.Parse(Next(), System.Globalization.CultureInfo.InvariantCulture);
                        ScriptEngine.DefaultCompileInBackground = false;

                        // Every compiled method is checked for what it carries in and out (Jit/CutCheck.cs).
                        Jit.CutCheck.Enabled = true;
                        break;
                    case "--tiers": tiers.AddRange(Next().Split(',').Select(Tier.Named)); break;
                    case "--programs": programs = true; break;
                    case "--iterations": iterations = int.Parse(Next(), System.Globalization.CultureInfo.InvariantCulture); break;
                    case "--deopt-every": ScriptEngine.DefaultDeoptEvery = int.Parse(Next(), System.Globalization.CultureInfo.InvariantCulture); break;
                    case "--parse-only": parseOnly = true; break;
                    case "--via-factory": viaFactory = true; break;
                    case "--prepared": prepared = true; break;
                    case "--oracle": FactoryRoute.Oracle = true; viaFactory = true; break;
                    case "--quiet": quiet = true; break;
                    case "-h" or "--help": Console.WriteLine(Usage); return 0;
                    default:
                        if (a.StartsWith("--", StringComparison.Ordinal))
                        {
                            throw new ArgumentException("unknown option " + a);
                        }

                        filters.Add(a);
                        break;
                }
            }
        }
        catch (Exception e) when (e is ArgumentException or FormatException)
        {
            Console.Error.WriteLine(e.Message);
            Console.Error.WriteLine(Usage);
            return 2;
        }

        if (programs)
        {
            return TierDiff.Programs(filters, tiers.Count > 0 ? tiers : [.. Tier.All], iterations);
        }

        // A test run looks over every recycled frame for a value left behind (Runtime/Bytecode.cs).
        Frame.CheckWipes = true;

        string? dataDir = FindDataDir();
        string pinned = dataDir is null ? "" : File.ReadAllText(Path.Combine(dataDir, "pin.txt")).Split('\n')[0].Trim();
        suite ??= Environment.GetEnvironmentVariable("ONEECMA_TEST262")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "oneecma", "test262", pinned);
        scopePath ??= dataDir is null ? null : Path.Combine(dataDir, "scope.txt");
        if (scopePath is null || !File.Exists(scopePath) || !Directory.Exists(suite))
        {
            Console.Error.WriteLine($"need a scope file ({scopePath}) and a test262 checkout ({suite}); run tools/test262/fetch.sh");
            return 2;
        }

        ITestBackend backend;
        switch (backendName)
        {
            case "engine": backend = new EngineBackend(mode, viaFactory, prepared); break;
            case "node": backend = new NodeBackend(nodePath ?? "node"); break;
            default:
                Console.Error.WriteLine("unknown backend " + backendName);
                return 2;
        }

        using var disposable = backend as IDisposable;
        var options = new RunOptions
        {
            SuiteRoot = suite,
            Scope = Scope.Load(scopePath),
            Documented = docPath is null ? DocumentedFailures.Empty : DocumentedFailures.Load(docPath),
            Filters = filters,
            ParseOnly = parseOnly,
            Timeout = TimeSpan.FromSeconds(timeout),
            Jobs = jobs,
            Progress = quiet ? null : (done, total) =>
            {
                if (done % 2000 == 0 || done == total)
                {
                    Console.Error.WriteLine($"  {done}/{total}");
                }
            },
        };

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
        if (tiers.Count > 0)
        {
            return await TierDiff.Test262Async(options, tiers, failPath, cts.Token).ConfigureAwait(false);
        }

        IReadOnlyList<TestResult> results = await new Runner(options, backend).RunAsync(cts.Token).ConfigureAwait(false);

        var report = new Report(results);
        Console.Write(report.ToText(backend.Name + (parseOnly ? " (parse only)" : "") + (viaFactory ? " (via factory)" : ""), depth));
        if (viaFactory)
        {
            Console.WriteLine($"via factory: {FactoryRoute.Built} programs ran as built trees; {FactoryRoute.Lossy.Values.Sum()} tests with a syntax error took the text route because the recovered tree is a valid program:");
            foreach (KeyValuePair<string, int> kv in FactoryRoute.Lossy.OrderByDescending(k => k.Value))
            {
                Console.WriteLine($"  {kv.Key}: {kv.Value}  e.g. {string.Join(", ", FactoryRoute.Samples[kv.Key])}");
            }
        }

        if (FactoryRoute.Oracle)
        {
            Console.WriteLine($"oracle: {FactoryRoute.OracleAgreed} trees agree with the reference route ({FactoryRoute.OracleSpanDiffs} with an error span that differs), {FactoryRoute.OracleDisagreements.Count} disagree");
            foreach (string line in FactoryRoute.OracleDisagreements.Take(40))
            {
                Console.WriteLine("  " + line);
            }
        }

        if (jsonPath is not null)
        {
            using FileStream f = File.Create(jsonPath);
            report.WriteJson(f, backend.Name, pinned, parseOnly);
        }

        if (failPath is not null)
        {
            var sb = new StringBuilder();
            foreach (TestResult r in results.Where(r => r.Status == TestStatus.Fail))
            {
                sb.Append(r.RelativePath).Append('\t').AppendLine(r.Detail.ReplaceLineEndings(" "));
            }

            // Messages can carry lone surrogates from script strings; write them as replacement characters.
            File.WriteAllBytes(failPath, new UTF8Encoding(false, false).GetBytes(sb.ToString()));
        }

        // A test can pass although a method compiled for it failed its check: a script may catch what the check throws.
        if (!Jit.CutCheck.Faults.IsEmpty)
        {
            Console.WriteLine($"compiled methods that failed their check: {Jit.CutCheck.Faults.Count}");
            foreach (string fault in Jit.CutCheck.Faults.Distinct().Take(40))
            {
                Console.WriteLine("  " + fault);
            }

            return 1;
        }

        return 0;
    }

    /// <summary>Finds tools/test262 by walking up from the working directory or the executable.</summary>
    private static string? FindDataDir()
    {
        foreach (string start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            for (DirectoryInfo? d = new(start); d is not null; d = d.Parent)
            {
                string candidate = Path.Combine(d.FullName, "tools", "test262");
                if (File.Exists(Path.Combine(candidate, "pin.txt")))
                {
                    return candidate;
                }
            }
        }

        return null;
    }
}
