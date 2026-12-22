using RecursiveAI.OneEcma;
using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.SourceMaps;
using RecursiveAI.OneEcma.Syntax;
using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma.Cli;

internal static class Program
{
    private const string UsageText =
        "usage: oneecma run [--module] [--check] [--locals] [--compact] [--mode fast|friendly] <file>\n" +
        "       oneecma check [--module] [--compact] [--format text|json] [--source-map <map>] [--repair [--out <path>]] <file>\n" +
        "       oneecma repl [--ts] [--mode fast|friendly]     (multi-line input, top-level await, .exit)\n" +
        ".ts and .mts files are TypeScript. run erases the types and runs the file as a module, without type checking; check erases\n" +
        "them and checks the syntax of that one file (--source-map and --repair are for JavaScript only).\n" +
        "--check (preview) makes run type check the program first; type errors are reported and it still runs.\n" +
        "--ts (preview) makes repl take TypeScript, type checking each entry.\n" +
        "--mode picks how script runs (default fast); reports are the same in both. check only parses, so it accepts and ignores it.\n";

    private static int Check(ScriptEngine engine, string[] args)
    {
        bool module = false;
        bool repair = false;
        bool compact = false;
        bool json = false;
        string? outPath = null;
        string? mapPath = null;
        string? path = null;
        for (int i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--module":
                    module = true;
                    break;
                case "--compact":
                    compact = true;
                    break;
                case "--repair":
                    repair = true;
                    break;
                case "--out" when i + 1 < args.Length:
                    outPath = args[++i];
                    break;
                case "--source-map" when i + 1 < args.Length:
                    mapPath = args[++i];
                    break;
                case "--format" when i + 1 < args.Length:
                    string format = args[++i];
                    if (format is not ("text" or "json"))
                    {
                        return Usage();
                    }

                    json = format == "json";
                    break;
                default:
                    if (path is not null || args[i].StartsWith("--", StringComparison.Ordinal))
                    {
                        return Usage();
                    }

                    path = args[i];
                    break;
            }
        }

        if (path is null || (outPath is not null && !repair))
        {
            return Usage();
        }

        if (FileHost.IsTypeScript(path))
        {
            return repair || mapPath is not null ? Usage() : CheckTypeScript(path, compact, json);
        }

        string source = File.ReadAllText(path);
        var options = new ParseOptions { Goal = module ? ParseGoal.Module : ParseGoal.Script, FileName = path };
        bool ansi = !Console.IsErrorRedirected && Environment.GetEnvironmentVariable("NO_COLOR") is null;
        var render = new RenderOptions { Ansi = ansi, Compact = compact };

        IReadOnlyList<Diagnostic> diagnostics;
        IReadOnlyList<AppliedRepair> repairs = [];
        RepairResult? result = null;
        if (repair)
        {
            result = ScriptEngine.CheckAndRepair(source, options);
            diagnostics = result.Diagnostics;
            repairs = result.Repairs;
        }
        else
        {
            diagnostics = ScriptEngine.Check(source, options);
        }

        // Only a file that has something to report needs its source map.
        if (diagnostics.Count > 0)
        {
            diagnostics = ApplySourceMap(new SourceText(source, path), mapPath, diagnostics);
        }

        bool failed = diagnostics.Any(d => d.Severity == Severity.Error);
        string? repaired = result is { Changed: true } ? result.RepairedSource : null;
        if (json)
        {
            Console.Out.WriteLine(DiagnosticJson.Render(diagnostics, repairs, repaired));
        }
        else if (result is null)
        {
            if (diagnostics.Count > 0)
            {
                Console.Error.Write(DiagnosticRenderer.RenderAll(diagnostics, render));
            }
        }
        else
        {
            Console.Error.Write(DiagnosticRenderer.RenderRepairs(repairs, diagnostics, render));
        }

        if (failed || (repair && result is not null && !result.Parses))
        {
            return 1;
        }

        // The repaired source goes to the file or to stdout, so `oneecma check --repair a.js > fixed.js` works.
        if (repair)
        {
            if (outPath is not null)
            {
                File.WriteAllText(outPath, result!.RepairedSource);
            }
            else if (!json)
            {
                Console.Out.Write(result!.RepairedSource);
            }
        }

        return 0;
    }

    /// <summary>Erases the types of one file and reports what cannot be erased or does not parse; imported files are not read.</summary>
    private static int CheckTypeScript(string path, bool compact, bool json)
    {
        string source = File.ReadAllText(path);
        TypeStripResult result = ScriptEngine.StripTypes(source, new TypeStripOptions { FileName = path });
        var render = Rendering(locals: false, compact);
        if (json)
        {
            Console.Out.WriteLine(DiagnosticJson.Render(result.Diagnostics, [], null));
        }
        else if (result.Diagnostics.Count > 0)
        {
            Console.Error.Write(DiagnosticRenderer.RenderAll(result.Diagnostics, render));
            SuggestCheck(result.Diagnostics, path, module: false);
        }

        return result.Success ? 0 : 1;
    }

    // Type checked code is lowered from its syntax tree, so it can run what erasing alone cannot.
    private static void SuggestCheck(IReadOnlyList<Diagnostic> refusals, string path, bool module)
    {
        if (refusals.All(d => d.Code is "ts-enum" or "ts-namespace" or "ts-parameter-property" or "ts-angle-cast" or "ts-export-assignment"))
        {
            Console.Error.WriteLine($"oneecma: `oneecma run --check {(module ? "--module " : "")}{path}` can run it (type checking is a preview)");
        }
    }

    private static RenderOptions Rendering(bool locals, bool compact)
    {
        bool ansi = !Console.IsErrorRedirected && Environment.GetEnvironmentVariable("NO_COLOR") is null;
        return new RenderOptions { Ansi = ansi, ShowLocals = locals, Compact = compact };
    }

    private static void DefineConsole(ScriptEngine engine)
    {
        engine.DefineGlobalFunction("print", 1, (_, a) =>
        {
            var parts = new string[a.Length];
            for (int i = 0; i < a.Length; i++)
            {
                parts[i] = engine.ToDisplayString(a[i]);
            }

            Console.Out.WriteLine(string.Join(' ', parts));
            return JsValue.Undefined;
        });
        engine.Evaluate("globalThis.console = { log: print, error: print, warn: print, info: print, debug: print };");
    }

    /// <summary>
    /// Moves diagnostics about generated code to the original source when a source map is given with --source-map or the file
    /// ends with a sourceMappingURL comment (a data: URL, or a file next to it). A map that cannot be used adds warnings, never errors.
    /// </summary>
    private static IReadOnlyList<Diagnostic> ApplySourceMap(SourceText generated, string? mapPath, IReadOnlyList<Diagnostic> diagnostics)
    {
        SourceMapParseResult? loaded;
        if (mapPath is not null)
        {
            loaded = SourceMap.Parse(SourceMapLoader.StripXssiPrefix(File.ReadAllText(mapPath)), mapPath, null, mapPath);
        }
        else
        {
            loaded = SourceMapLoader.Load(generated, ReadFile);
        }

        if (loaded is null)
        {
            return diagnostics;
        }

        var all = new List<Diagnostic>(diagnostics.Count);
        all.AddRange(loaded.Map is null ? diagnostics : SourceMapReports.RemapAll(diagnostics, loaded.Map, ReadFile));
        all.AddRange(loaded.ToDiagnostics());
        return all;
    }

    private static string? ReadFile(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    private static int Run(ScriptEngine engine, FileHost host, ExecutionMode mode, string[] args)
    {
        bool module = false;
        bool locals = false;
        bool compact = false;
        bool check = false;
        string? path = null;
        for (int i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--module":
                    module = true;
                    break;
                case "--check":
                    check = true;
                    break;
                case "--locals":
                    locals = true;
                    break;
                case "--compact":
                    compact = true;
                    break;
                default:
                    if (path is not null || args[i].StartsWith("--", StringComparison.Ordinal))
                    {
                        return Usage();
                    }

                    path = args[i];
                    break;
            }
        }

        if (path is null)
        {
            return Usage();
        }

        bool typeScript = FileHost.IsTypeScript(path);
        if (check && !typeScript && !module)
        {
            // A classic script imports nothing statically, so there would be nothing to check; saying nothing would look like a pass.
            Console.Error.WriteLine("oneecma: --check type checks TypeScript: give it a .ts or .mts file, or --module with a JavaScript file that imports one");
            return 2;
        }

        var render = Rendering(locals, compact);
        if (!check)
        {
            DefineConsole(engine);
        }

        try
        {
            string? full = typeScript || check ? Path.GetFullPath(path) : null;
            if (full is not null && !File.Exists(full))
            {
                throw new FileNotFoundException($"Could not find file '{full}'.");
            }

            if (check)
            {
                return TypeScriptCli.Run(full!, mode, render, DefineConsole) ? 0 : 1;
            }

            if (module || typeScript)
            {
                engine.EvaluateModule(Path.GetFullPath(path));
            }
            else
            {
                engine.Evaluate(File.ReadAllText(path), Path.GetFileName(path));
            }

            return 0;
        }
        catch (JsException e) when (host.Refusal(e.Message) is { } refusals)
        {
            Console.Error.Write(DiagnosticRenderer.RenderAll(refusals, render));
            SuggestCheck(refusals, path, module && !typeScript);
            return 1;
        }
        catch (JsException e)
        {
            Console.Error.Write(e.Report is { } r ? DiagnosticRenderer.Render(r, render) : e.Message);
            // A type imported without `import type` survives erasing and is then missing from the module it names.
            if (!check && e.Message.Contains("does not provide an export named", StringComparison.Ordinal) && host.ErasedTypes)
            {
                Console.Error.WriteLine("oneecma: erasing keeps a plain import; import a type with `import type`, or run with --check");
            }

            return 1;
        }
        catch (JsLimitException e)
        {
            Console.Error.Write(e.Report is { } r ? DiagnosticRenderer.Render(r, render) : e.Message);
            return 1;
        }
        catch (InvalidOperationException e)
        {
            Console.Error.WriteLine("error[InternalError]: " + e.Message);
            return 70;
        }
    }

    private static int RunRepl(ScriptEngine engine, ExecutionMode mode, bool typeScript)
    {
        var render = Rendering(locals: false, compact: false);
        IReplLanguage? language = null;
        if (typeScript)
        {
            (engine, language) = TypeScriptCli.NewRepl(mode, render);
        }

        DefineConsole(engine);
        return new Repl(engine, Console.In, Console.Out, Console.Error, render.Ansi, !Console.IsInputRedirected, language).Run();
    }

    /// <summary>Removes <c>--mode fast|friendly</c> from the arguments wherever it stands; false when its value is missing or unknown.</summary>
    private static bool TakeMode(ref string[] args, out ExecutionMode mode)
    {
        mode = ExecutionMode.Fast;
        int at = Array.IndexOf(args, "--mode");
        if (at < 0)
        {
            return true;
        }

        if (at + 1 >= args.Length || args[at + 1] is not ("fast" or "friendly"))
        {
            return false;
        }

        mode = args[at + 1] == "fast" ? ExecutionMode.Fast : ExecutionMode.Friendly;
        args = [.. args.Take(at), .. args.Skip(at + 2)];
        return true;
    }

    private static int Usage()
    {
        Console.Error.Write(UsageText);
        return 2;
    }

    internal static int Main(string[] args)
    {
        // Output is the same bytes on every platform: JSON reports and the repaired source are data, so no CRLF on Windows.
        Console.Out.NewLine = "\n";
        Console.Error.NewLine = "\n";
        if (args.Length == 0 || args[0] is "-h" or "--help")
        {
            Console.Out.Write(UsageText);
            return args.Length == 0 ? 2 : 0;
        }

        if (args[0] is "--version")
        {
            Console.Out.WriteLine(ScriptEngine.Version);
            return 0;
        }

        if (!TakeMode(ref args, out ExecutionMode mode))
        {
            return Usage();
        }

        var host = new FileHost();
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host, Mode = mode });
        try
        {
            switch (args[0])
            {
                case "run" when args.Length >= 2:
                    return Run(engine, host, mode, args);
                case "check" when args.Length >= 2:
                    return Check(engine, args);
                case "repl" when args.Length == 1 || (args.Length == 2 && args[1] == "--ts"):
                    return RunRepl(engine, mode, args.Length == 2);
                default:
                    return Usage();
            }
        }
        catch (NotSupportedException e)
        {
            Console.Error.WriteLine("oneecma: " + e.Message);
            return 1;
        }
        catch (IOException e)
        {
            Console.Error.WriteLine("oneecma: " + e.Message);
            return 1;
        }
    }
}
