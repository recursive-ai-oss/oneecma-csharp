using System.Diagnostics;
using RecursiveAI.OneEcma.Syntax;
using RecursiveAI.OneEcma.TypeScript.BrowserBundle;
using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Lowering;
using RecursiveAI.OneEcma.TypeScript.Schema;
using TsParser = RecursiveAI.OneEcma.TypeScript.Syntax.Parser;

namespace RecursiveAI.OneEcma.Fuzz;

/// <summary>
/// TypeScript front-end fuzzing. Seeds are the stripper snippets plus any .ts files under the given directories; every mutant is
/// parsed, printed, checked and lowered (with type errors too); a clean one also has its declarations turned into JSON Schema. A finding is any undocumented
/// exception, an internal checker error (TS9000), or an input that takes longer than ten seconds.
/// usage: ts &lt;seconds&gt; &lt;outdir&gt; [seed] [seeddir...]; ts-file &lt;path&gt; checks one input.
/// </summary>
internal static class TypeScriptFuzz
{
    private static string _current = "";

    internal static int RunRandom(int seconds, string outDir, int seed, IEnumerable<string> seedDirs)
    {
        Directory.CreateDirectory(outDir);
        var rng = new Random(seed);
        var corpus = new List<string>(StripFuzz.Snippets);
        foreach (string dir in seedDirs.Where(Directory.Exists))
        {
            corpus.AddRange(Directory.EnumerateFiles(dir, "*.ts", SearchOption.AllDirectories).Where(f => new FileInfo(f).Length < 20_000).Take(4000).Select(File.ReadAllText));
        }

        long executions = 0;
        int findings = 0;
        var universe = new TypeUniverse();
        var clock = Stopwatch.StartNew();
        long started = Stopwatch.GetTimestamp();
        using var watchdog = new Timer(
            _ =>
            {
                if (Stopwatch.GetElapsedTime(Interlocked.Read(ref started)).TotalSeconds > 60)
                {
                    File.WriteAllText(Path.Combine(outDir, "hang.ts"), _current);
                    Environment.Exit(2);
                }
            },
            null,
            5000,
            5000);
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            string text = StripFuzz.Mutate(corpus[rng.Next(corpus.Count)], rng);
            if (rng.Next(4) == 0)
            {
                text += "\n" + StripFuzz.Mutate(corpus[rng.Next(corpus.Count)], rng);
            }

            _current = text;
            Interlocked.Exchange(ref started, Stopwatch.GetTimestamp());
            // a universe keeps every type it has made, so a long run starts a fresh one now and then
            if (++executions % 2000 == 0)
            {
                universe = new TypeUniverse();
            }

            if (RunOne(universe, text) is { } failure)
            {
                findings++;
                File.WriteAllText(Path.Combine(outDir, $"finding-{seed}-{findings}.ts"), text);
                Console.WriteLine(failure.Length > 600 ? failure[..600] : failure);
                universe = new TypeUniverse();
                if (findings >= 20)
                {
                    break;
                }
            }
        }

        Console.WriteLine($"ts: {executions} executions, {findings} findings, {clock.Elapsed.TotalSeconds:F0}s");
        return findings == 0 ? 0 : 1;
    }

    internal static string? RunOne(TypeUniverse universe, string text)
    {
        long t0 = Stopwatch.GetTimestamp();
        try
        {
            var file = TsParser.Parse("fuzz.ts", text);
            if (!file.HasErrors)
            {
                Allow<InvalidOperationException>(() => BrowserJsPrinter.Print(file));
            }

            var cell = new ReplEnvironment(universe).CheckCell(text);
            if (cell.Diagnostics.FirstOrDefault(d => d.Code == "TS9000") is { } internalError)
            {
                return internalError.Message;
            }

            if (cell.Success)
            {
                foreach (var declaration in cell.Declarations)
                {
                    Allow<NotSupportedException>(() => JsonSchema.From(declaration.Type));
                }

                TsLowering.LowerCell(cell);
            }
            else if (!file.HasErrors)
            {
                // code with type errors is run too: lowering may refuse it, and the engine judges the tree
                Allow<LoweringException>(() => Allow<ArgumentException>(() =>
                {
                    var lowered = TsLowering.LowerCell(cell, null, null, new LoweringOptions { AllowTypeErrors = true, AccessGuards = false });
                    ScriptEngine.Check(lowered.Program, lowered.Source, ParseGoal.AsyncFunctionBody);
                }));
            }
        }
        catch (Exception e)
        {
            return e.ToString();
        }

        return Stopwatch.GetElapsedTime(t0).TotalSeconds > 10 ? "slow input" : null;
    }

    private static void Allow<TException>(Action action)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
        }
    }
}
