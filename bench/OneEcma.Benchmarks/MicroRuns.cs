using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using RecursiveAI.OneEcma.RegExp;

namespace RecursiveAI.OneEcma.Benchmarks;

/// <summary>Quick timings of single scripts and patterns: the fastest of a few runs, for choosing between designs.</summary>
internal static class MicroRuns
{
    /// <summary>Runs every <c>*.js</c> file of a directory on both engines and checks the result against the <c>.expected</c> file beside it.</summary>
    internal static int Scripts(string directory, int reps, string filter)
    {
        int failures = 0;
        Console.WriteLine($"{"script",-16} {"ms",9} {"jint ms",9} {"ratio",6} {"alloc MB",9} {"jint MB",9}");
        foreach (string path in Directory.GetFiles(directory, "*.js").Order(StringComparer.Ordinal))
        {
            string name = Path.GetFileNameWithoutExtension(path);
            if (!name.Contains(filter, StringComparison.Ordinal))
            {
                continue;
            }

            string source = File.ReadAllText(path);
            string expected = File.ReadAllText(Path.ChangeExtension(path, ".expected"));
            (double ms, double mb, string result) = Best(reps, () => new ScriptEngine().Evaluate(source).AsString);
            (double jms, double jmb, string jresult) = Best(reps, () => new global::Jint.Engine().Evaluate(source).ToString());
            if (result != expected || jresult != expected)
            {
                failures++;
                Console.WriteLine($"{name}: WRONG RESULT ours={result == expected} jint={jresult == expected}");
            }

            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{name,-16} {ms,9:F2} {jms,9:F2} {ms / jms,6:F2} {mb,9:F2} {jmb,9:F2}"));
        }

        return failures;
    }

    /// <summary>Counts every match of a pattern with our matcher and with the interpreted .NET one.</summary>
    internal static void Patterns(int reps)
    {
        string prose = string.Concat(Enumerable.Repeat("the quick brown fox jumps over the lazy dog and keeps running through the forest ", 1200)) + "ERROR 42: at http://example.com/x WARNING #ff00aa ann@example ";
        string code = string.Concat(Enumerable.Repeat("const total = items.reduce((a, b) => a + b.price * 1.5e1, 0); // sum\n", 400));
        (string Name, string Pattern, string Flags, string Input)[] rows =
        [
            ("literal", "forest", "g", prose),
            ("rare-literal", "ERROR (\\d+)", "g", prose),
            ("alternation", "WARNING|FATAL|PANIC", "g", prose),
            ("url", "https?://[^\\s]+", "g", prose),
            ("digits", "\\d+", "g", code),
            ("identifiers", "[A-Za-z_$][\\w$]*", "g", code),
            ("word-boundary", "\\bforest\\b", "g", prose),
            ("email-like", "(\\w+)@(\\w+)", "g", prose),
            ("ignore-case", "error|warning", "gi", prose),
            ("class-suffix", "[a-z]+ing\\b", "g", prose),
            ("lazy", "\\(.*?\\)", "g", code),
            ("tokens", "\\s*(?:(\\d+)|([A-Za-z_]\\w*)|(=>|==|[-+*/=<>(),;.{}\\[\\]]))", "g", code),
            ("lodash-words", "[A-Z]?[a-z]+(?=[^a-zA-Z0-9]|[A-Z]|$)|[A-Z]+(?=[^a-zA-Z0-9]|[A-Z][a-z]|$)|[A-Z]?[a-z]+|[A-Z]+|\\d+", "g", code),
            ("lines", "^.*$", "gm", code),
        ];
        Console.WriteLine($"{"pattern",-16} {"ms",9} {".NET ms",9} {"ratio",6} {"matches",8}");
        foreach ((string name, string pattern, string flags, string input) in rows)
        {
            RegExpProgram ours = RegExpProgram.Compile(pattern, flags).Program!;
            RegexOptions options = RegexOptions.ECMAScript | (flags.Contains('i') ? RegexOptions.IgnoreCase : 0) | (flags.Contains('m') ? RegexOptions.Multiline : 0);
            var theirs = new Regex(pattern, options);
            (double ms, _, string n) = Best(reps, () =>
            {
                int count = 0;
                int at = 0;
                while (at <= input.Length)
                {
                    RegExpExecResult r = ours.Exec(input, at, false);
                    if (r.Match is not { } m)
                    {
                        break;
                    }

                    count++;
                    at = m.End == m.Start ? m.End + 1 : m.End;
                }

                return count.ToString(CultureInfo.InvariantCulture);
            });
            (double dms, _, string dn) = Best(reps, () => theirs.Count(input).ToString(CultureInfo.InvariantCulture));
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{name,-16} {ms,9:F3} {dms,9:F3} {ms / dms,6:F2} {n,8}{(n == dn ? "" : " .NET counts " + dn)}"));
        }
    }

    private static (double Ms, double Mb, string Result) Best(int reps, Func<string> run)
    {
        double best = double.MaxValue;
        double mb = 0;
        string result = run();
        for (int i = 0; i < reps; i++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            result = run();
            best = Math.Min(best, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            mb = (GC.GetAllocatedBytesForCurrentThread() - before) / 1048576.0;
        }

        return (best, mb, result);
    }
}
