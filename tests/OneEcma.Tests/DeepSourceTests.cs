using System.Collections.Concurrent;
using System.Diagnostics;
using RecursiveAI.OneEcma.Syntax;
using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Deeply nested source, from threads with little stack, through every entry point. The table runs in a second process of this
/// test executable, so that a case that exhausted a stack would fail one test instead of ending the whole run.
/// </summary>
public sealed class DeepSourceTests
{
    private const string LogVariable = "ONEECMA_TEST_DEEP_SOURCE_LOG";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task DeepSourceEndsInAValueOrAnError()
    {
        if (Environment.GetEnvironmentVariable(LogVariable) is { } childLog)
        {
            RunTable(childLog);
            return;
        }

        string log = Path.GetTempFileName();
        try
        {
            string host = Environment.ProcessPath!;
            var start = new ProcessStartInfo(host) { RedirectStandardOutput = true, RedirectStandardError = true };
            if (Path.GetFileNameWithoutExtension(host) == "dotnet")
            {
                start.ArgumentList.Add(typeof(DeepSourceTests).Assembly.Location);
            }

            start.ArgumentList.Add("-method");
            start.ArgumentList.Add(typeof(DeepSourceTests).FullName + "." + nameof(DeepSourceEndsInAValueOrAnError));
            start.Environment[LogVariable] = log;

            // A case that dies here should not leave a memory dump of hundreds of megabytes behind.
            start.Environment["DOTNET_DbgEnableMiniDump"] = "0";
            using Process child = Process.Start(start)!;
            Task<string> output = child.StandardOutput.ReadToEndAsync(Ct);
            Task<string> errors = child.StandardError.ReadToEndAsync(Ct);
            await child.WaitForExitAsync(Ct);
            string[] lines = await File.ReadAllLinesAsync(log, Ct);
            var open = new List<string>();
            foreach (string line in lines)
            {
                if (line.StartsWith("start ", StringComparison.Ordinal))
                {
                    open.Add(line[6..]);
                }
                else if (line.StartsWith("end ", StringComparison.Ordinal))
                {
                    open.Remove(line[4..]);
                }
            }

            string[] wrong = [.. lines.Where(l => l.StartsWith("wrong ", StringComparison.Ordinal))];
            Assert.True(wrong.Length == 0, string.Join('\n', wrong));
            Assert.True(
                child.ExitCode == 0 && lines.LastOrDefault() == "done",
                $"The child process ended with {child.ExitCode} while running: {string.Join(", ", open)}\n{await output}\n{await errors}");
        }
        finally
        {
            File.Delete(log);
        }
    }

    [Fact]
    public void ABuiltTreeMayNestAsDeeplyAsItsText()
    {
        var narrower = new List<string>();
        foreach ((string name, Func<int, string> source) in DeepSourceCases.Scripts)
        {
            // The most levels the parser takes, by bisection.
            int accepted = 1;
            int refused = 6000;
            while (refused - accepted > 1)
            {
                int middle = (accepted + refused) / 2;
                if (JsParser.Parse(source(middle), cancellationToken: Ct).Diagnostics.Count == 0)
                {
                    accepted = middle;
                }
                else
                {
                    refused = middle;
                }
            }

            // A tree may run out a few levels before its text does: the two walks do not count every construct alike at the
            // limit. A construct that costs a tree more per level would still be refused far earlier.
            var text = new SourceText(source(Math.Max(1, accepted - 8)), "deep.js");
            ParseResult parsed = JsParser.Parse(text, cancellationToken: Ct);
            if (parsed.Diagnostics.Count == 0 && ScriptEngine.Check(parsed.Program, text, cancellationToken: Ct) is [var first, ..])
            {
                narrower.Add($"{name}, {accepted} levels as text: {first.Headline}");
            }
        }

        Assert.Empty(narrower);
    }

    private static void RunTable(string log)
    {
        var cases = new List<(string Name, Func<int, string> Source, string Entry, int Levels, int StackKb)>();
        foreach ((string name, Func<int, string> source) in DeepSourceCases.Scripts)
        {
            foreach (int levels in (int[])[500, 2000, 4000, 5000, 50_000])
            {
                cases.Add((name, source, "evaluate", levels, 256));
                if (levels is 2000 or 50_000)
                {
                    cases.Add((name, source, "evaluate", levels, 1024));
                }
            }
        }

        // The other entry points share the parser and the compiler, so a few shapes are enough for them.
        string[] shapes = ["array-var", "object-assign", "pattern-defaults", "functions", "class-methods", "member", "conditional-else", "for-in"];
        foreach ((string name, Func<int, string> source) in DeepSourceCases.Scripts.Where(c => shapes.Contains(c.Name)))
        {
            foreach (string entry in DeepSourceCases.Entries.Where(e => e != "evaluate"))
            {
                cases.Add((name, source, entry, 2000, 256));
                cases.Add((name, source, entry, 4000, 1024));
            }
        }

        foreach ((string name, Func<int, string> source) in DeepSourceCases.Typed)
        {
            foreach (int levels in (int[])[500, 5000, 50_000])
            {
                cases.Add((name, source, "strip", levels, 256));
            }
        }

        var lines = new ConcurrentQueue<string>();
        var gate = new Lock();
        void Write(string line)
        {
            lock (gate)
            {
                File.AppendAllText(log, line + "\n");
            }
        }

        Parallel.ForEach(
            cases,
            new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 1, 8), CancellationToken = Ct },
            c =>
            {
                string id = $"{c.Name} {c.Entry} {c.Levels} {c.StackKb}KB";
                Write("start " + id);
                string outcome = DeepSourceCases.Run(c.Source(c.Levels), c.Entry, c.StackKb, Ct);

                // What is this shallow loads: a nesting limit that refused it would be a defect too. Some constructs also use
                // the call stack when they run, and regular expressions have a lower limit of their own.
                bool refused = c.Levels == 500 && c.Entry != "strip" && !c.Name.StartsWith("regexp-", StringComparison.Ordinal)
                    && !c.Name.StartsWith("value-", StringComparison.Ordinal) && !c.Name.StartsWith("class-static-", StringComparison.Ordinal)
                    && (outcome.Contains("Maximum", StringComparison.Ordinal) || outcome == "limit");
                if (refused || outcome.StartsWith("UNEXPECTED", StringComparison.Ordinal))
                {
                    Write($"wrong {id}: {outcome}");
                }

                Write("end " + id);
            });
        Write("done");
    }
}
