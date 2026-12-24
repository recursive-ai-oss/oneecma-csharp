using System.Diagnostics;
using System.Text;
using RecursiveAI.OneEcma.Syntax;
using RecursiveAI.OneEcma.TypeScript.BrowserBundle;
using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Lowering;
using RecursiveAI.OneEcma.TypeScript.Schema;
using RecursiveAI.OneEcma.TypeScript.Syntax;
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

            // hosts read source that is still arriving, so unfinished text is as common as whole files
            if (rng.Next(3) == 0)
            {
                text = text[..rng.Next(text.Length + 1)];
            }

            // nesting around and past the limit, on a thread with the little stack a host may have
            bool deep = rng.Next(200) == 0;
            if (deep)
            {
                text = Nested(rng, text);
            }

            _current = text;
            Interlocked.Exchange(ref started, Stopwatch.GetTimestamp());
            // a universe keeps every type it has made, so a long run starts a fresh one now and then
            if (++executions % 2000 == 0)
            {
                universe = new TypeUniverse();
            }

            if ((deep ? OnSmallStack(universe, text) : RunOne(universe, text)) is { } failure)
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

    // what comes first, then the opening, innermost and closing text of everything that nests or chains
    private static readonly (string Head, string Open, string Middle, string Close)[] Nestings =
    [
        ("v = ", "(", "1", ")"), ("v = ", "!", "1", ""), ("v = ", "typeof ", "1", ""), ("v = ", "1 ** ", "1", ""), ("v = ", "1 + ", "1", ""),
        ("", "x = ", "1", ""), ("v = ", "a ? b : ", "1", ""), ("v = ", "a ? (", "1", ") : 1"), ("", "f(", "1", ")"), ("f", "", "", "()"),
        ("o", "", "", ".o"), ("o", "", "", "[0]"), ("o", "", "", "!"), ("o", "", "", " as any"), ("v = ", "new ", "A", ""), ("v = ", "<any>", "1", ""),
        ("v = ", "[", "1", "]"), ("v = ", "{a: ", "1", "}"), ("", "function f() { ", "", "} "), ("v = ", "(function () { return ", "1", "; })()"),
        ("v = ", "(a) => ", "1", ""), ("", "f(x => ", "1", ")"), ("", "class A { m() { ", "", "} } "), ("v = ", "class extends ", "Object", " {}"),
        ("v = ", "`${", "1", "}`"), ("", "{ ", "1;", " }"), ("", "if (a) {} else ", "{}", ""), ("", "if (a) ", "a;", ""), ("", "for (;;) ", ";", ""),
        ("", "while (a) ", ";", ""), ("v = ", "([a = ", "1", "]) => 1"), ("v = ", "({a: b = ", "1", "}) => 1"), ("", "namespace N { ", "", " }"),
        ("let x: ", "(", "number", ")"), ("let x: number", "", "", "[]"), ("let x: ", "string | (", "number", ")"), ("let x: ", "1 extends 1 ? ", "number", " : 0"),
        ("let x: ", "() => ", "number", ""), ("let x: ", "(a: ", "number", ") => void"), ("let x: ", "{a: ", "number", "}"), ("let x: ", "Array<", "number", ">"),
        ("let x: ", "[", "number", "]"), ("let x: ", "`a${", "string", "}`"), ("let x: ", "keyof ", "string", ""), ("let x: A", "", "", ".a"),
    ];

    // one construct repeated, sometimes with a mutant in the middle or the end cut off
    private static string Nested(Random rng, string mutant)
    {
        var (head, open, middle, close) = Nestings[rng.Next(Nestings.Length)];
        int depth = rng.Next(4) == 0 ? rng.Next(20_000) : rng.Next(1, 1_500);
        var text = new StringBuilder(head);
        text.Insert(text.Length, open, depth).Append(rng.Next(8) == 0 ? mutant : middle);
        text.Insert(text.Length, close, depth);
        string result = text.ToString();
        return rng.Next(4) == 0 ? result[..rng.Next(result.Length + 1)] : result;
    }

    private static string? OnSmallStack(TypeUniverse universe, string text)
    {
        string? failure = null;
        var thread = new Thread(() => failure = RunOne(universe, text), 1 << 20);
        thread.Start();
        thread.Join();
        return failure;
    }

    internal static string? RunOne(TypeUniverse universe, string text)
    {
        long t0 = Stopwatch.GetTimestamp();
        try
        {
            if (CheckRegions(text) is { } disagreement)
            {
                return disagreement;
            }

            var file = TsParser.Parse("fuzz.ts", text);
            if (!file.HasErrors)
            {
                Allow<InvalidOperationException>(() => BrowserJsPrinter.Print(file));
            }

            var cell = new ReplEnvironment(universe).CheckCell(text);
            if (cell.Diagnostics.FirstOrDefault(d => d.Code == RecursiveAI.OneEcma.TypeScript.TypeScriptDiagnosticCodes.InternalCheckerError) is { } internalError)
            {
                return internalError.Message;
            }

            if (cell.Success)
            {
                foreach (var declaration in cell.Declarations)
                {
                    Allow<NotSupportedException>(() => JsonSchema.From(declaration.Type));
                }

                try
                {
                    TsLowering.LowerCell(cell, new LoweringOptions { EnforceAccess = false });
                }
                catch (LoweringException e) when (e.Code == RecursiveAI.OneEcma.TypeScript.TypeScriptDiagnosticCodes.TooDeepToLower)
                {
                    // the documented answer for source that nests further than the engine follows
                }
            }
            else if (!file.HasErrors)
            {
                // code with type errors is run too: lowering may refuse it, and the engine judges the tree
                Allow<LoweringException>(() => Allow<ArgumentException>(() =>
                {
                    var lowered = TsLowering.LowerCell(cell, new LoweringOptions { AllowTypeErrors = true, EnforceAccess = false });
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

    // the region scanner must say the same whether the text comes whole or in pieces
    private static string? CheckRegions(string text)
    {
        var whole = new TextRegionScanner();
        whole.Append(text);
        var pieces = new TextRegionScanner();
        for (int at = 0, size = 1; at < text.Length; at += size, size = (size % 7) + 1)
        {
            pieces.Append(text.AsSpan(at, Math.Min(size, text.Length - at)));

            // a character settled once stays as it is
            int settled = pieces.Length - 2;
            if (settled >= 0 && pieces.RegionAt(settled) != whole.RegionAt(settled))
            {
                return $"region at {settled} changed as text arrived";
            }
        }

        for (int i = 0; i <= text.Length; i += 1 + (text.Length / 500))
        {
            if (pieces.RegionAt(i) != whole.RegionAt(i))
            {
                return $"region at {i} differs between pieces and whole";
            }
        }

        return null;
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
