using System.Diagnostics;
using System.Globalization;
using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Syntax;
using RecursiveAI.OneEcma.Test262;
using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma.Fuzz;

/// <summary>
/// Syntax-tree fuzzing: a mutated text is parsed and rebuilt through <see cref="SyntaxFactory"/>, then validated and run as a built tree, also with
/// every span moved (out of range, backwards, or scrambled inside the text). Checked: only cancellation may escape; valid text is never refused as a tree;
/// an out-of-range span is always refused; scrambled but in-range spans change nothing about validity and never crash a run.
/// usage: tree &lt;seconds&gt; &lt;outdir&gt; [seed] [seeddir...]; tree-file &lt;path&gt; checks one input.
/// </summary>
internal static class TreeFuzz
{
    internal static int RunRandom(int seconds, string outDir, int seed, IEnumerable<string> seedDirs)
    {
        var rng = new Random(seed);
        var corpus = new List<string>(Program.Tokens.Select(t => "x = " + t + ";"));
        corpus.AddRange(["class A { #p = 1; static s = 2; get v() { return this.#p; } static { } }", "async function* g(a = 1, ...r) { for await (const x of a) yield* r; }", "label: for (let i = 0; i < 3; i++) { continue label; }", "export default class {}; import x, * as y from 'm'; export { x as z };", "a?.b[c]?.(d) ?? `t${e}`", "({ a, b: [c = 1, ...d], ...e } = f);"]);
        foreach (string dir in seedDirs)
        {
            if (Directory.Exists(dir))
            {
                corpus.AddRange(Directory.EnumerateFiles(dir, "*.js", SearchOption.AllDirectories).Take(2000).Select(File.ReadAllText).Where(t => t.Length < 20_000));
            }
        }

        var clock = Stopwatch.StartNew();
        long executions = 0;
        int findings = 0;
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            string text = StripFuzz.Mutate(corpus[rng.Next(corpus.Count)], rng);
            string? failure = Check(text, rng.Next());
            executions++;
            if (failure is not null)
            {
                findings++;
                Console.Error.WriteLine("finding " + findings + ": " + failure.Split('\n')[0]);
                Directory.CreateDirectory(outDir);
                File.WriteAllText(Path.Combine(outDir, "tree-" + findings.ToString(CultureInfo.InvariantCulture) + ".js"), text);
            }
        }

        Console.WriteLine($"tree: executions={executions} findings={findings} corpus={corpus.Count} seconds={clock.Elapsed.TotalSeconds:F0}");
        return findings == 0 ? 0 : 1;
    }

    internal static string? Check(string text, int seed)
    {
        try
        {
            foreach (ParseGoal goal in new[] { ParseGoal.Script, ParseGoal.Module })
            {
                ParseResult parsed = JsParser.Parse(text, new ParseOptions { Goal = goal, FileName = "f.ts" });
                Syntax.Program tree;
                try
                {
                    tree = (Syntax.Program)TreeCopier.Copy(parsed.Program);
                }
                catch (NotSupportedException)
                {
                    continue;
                }

                var source = new SourceText(text, "f.ts");
                IReadOnlyList<Diagnostic> plain = ScriptEngine.Check(tree, source, goal);
                if (!parsed.HasErrors && plain.Count > 0)
                {
                    return "valid text refused as a tree (" + goal + "): " + plain[0].Headline;
                }

                // Spans moved out of range: always refused, never a crash.
                var rng = new Random(seed);
                bool corrupted = false;
                TreeCopier.SpanFor = n =>
                {
                    switch (rng.Next(12))
                    {
                        case 0:
                            corrupted = true;
                            return new Span(-1 - rng.Next(5), n.End);
                        case 1:
                            corrupted = true;
                            return new Span(n.Start, text.Length + 1 + rng.Next(5));
                        case 2:
                            corrupted = true;
                            return new Span(n.End + 1, n.Start);
                        default:
                            return n.Span;
                    }
                };
                IReadOnlyList<Diagnostic> bad;
                try
                {
                    bad = ScriptEngine.Check((Syntax.Program)TreeCopier.Copy(parsed.Program), source, goal);
                }
                finally
                {
                    TreeCopier.SpanFor = null;
                }

                if (corrupted && bad.Count == 0)
                {
                    return "a tree with an out-of-range span was accepted (" + goal + ")";
                }

                // Spans scrambled inside the text: validity does not depend on them, and running such a tree must end in a value, an error or a limit.
                TreeCopier.SpanFor = n =>
                {
                    int a = rng.Next(text.Length + 1);
                    int b = rng.Next(text.Length + 1);
                    return new Span(Math.Min(a, b), Math.Max(a, b));
                };
                Syntax.Program scrambled;
                try
                {
                    scrambled = (Syntax.Program)TreeCopier.Copy(parsed.Program);
                }
                finally
                {
                    TreeCopier.SpanFor = null;
                }

                IReadOnlyList<Diagnostic> after = ScriptEngine.Check(scrambled, source, goal);
                if (!parsed.HasErrors && after.Count != plain.Count)
                {
                    return "scrambled spans changed validity (" + goal + "): " + plain.Count + " -> " + after.Count;
                }

                if (goal == ParseGoal.Script && !parsed.HasErrors)
                {
                    var engine = new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { Fuel = 200_000, WallClockMs = 300, MaxAllocatedBytes = 32L << 20 } });
                    try
                    {
                        engine.Evaluate(scrambled, source);
                    }
                    catch (Exception e) when (e is JsException or JsLimitException or OperationCanceledException)
                    {
                    }
                }
            }

            return null;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return "exception " + e.GetType().Name + ": " + e.Message + "\n" + e.StackTrace;
        }
    }
}
