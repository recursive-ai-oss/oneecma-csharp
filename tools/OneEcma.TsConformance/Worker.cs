using System.Text.Json;
using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Syntax;

namespace RecursiveAI.OneEcma.TsConformance;

/// <summary>
/// Runs jobs read from standard input, one JSON line each. It is a separate process so that a stack overflow, a hang or runaway
/// memory costs one test and not the run.
/// </summary>
internal static class Worker
{
    private static TextWriter _out = TextWriter.Null;

    public static int Run()
    {
        _out = Console.Out;
        Console.SetOut(TextWriter.Null);
        while (Console.In.ReadLine() is { } line)
        {
            var job = JsonSerializer.Deserialize(line, Json.Default.Job)!;
            var result = new TestResult { Id = job.Id };
            string stage = "load";

            void Stage(string name)
            {
                stage = name;
                _out.WriteLine("@" + name);
                _out.Flush();
            }

            try
            {
                if (job.Corpus)
                {
                    Corpus.Measure(job, result, Stage);
                }
                else
                {
                    Conformance.Measure(job, result, Stage);
                }
            }
            catch (OutOfMemoryException)
            {
                Fail(result, "memory", stage, "out of memory");
            }
#pragma warning disable CA1031 // Any exception from the package under test is a result, not a reason to stop.
            catch (Exception e)
#pragma warning restore CA1031
            {
                Fail(result, "crash", stage, Describe(e));
            }

            _out.WriteLine(JsonSerializer.Serialize(result, Json.Default.TestResult));
            _out.Flush();
        }

        return 0;
    }

    public static void Fail(TestResult result, string kind, string stage, string detail)
    {
        result.Failure = kind;
        result.FailureStage = stage;
        result.FailureDetail = detail;
    }

    // The exception and the first frame inside the library: enough to group crashes by cause.
    public static string Describe(Exception e)
    {
        string frame = (e.StackTrace ?? "").Split('\n').Select(f => f.Trim()).FirstOrDefault(f => f.Contains("OneEcma.", StringComparison.Ordinal) && !f.Contains("TsConformance", StringComparison.Ordinal)) ?? "";
        int file = frame.IndexOf(" in ", StringComparison.Ordinal);
        if (file > 0)
        {
            frame = frame[..file];
        }

        return $"{e.GetType().Name}: {Clip(e.Message, 160)} {frame}";
    }

    // One line, cut off: findings are listed and grouped by these.
    public static string Clip(string text, int length)
    {
        text = text.ReplaceLineEndings(" ");
        return text.Length <= length ? text : text[..length] + "...";
    }

    /// <summary>Marks a finding whose line is under a "ts-ignore" or "ts-expect-error" comment.</summary>
    public const string Suppressed = "[suppressed] ";

    public static Finding ToFinding(string path, string text, TypeScriptDiagnostic d)
    {
        var lines = text.Split('\n');
        string source = d.Line >= 1 && d.Line <= lines.Length ? lines[d.Line - 1].Trim() : "";
        if (d.Line >= 2 && d.Line - 2 < lines.Length && (lines[d.Line - 2].Contains("@ts-ignore", StringComparison.Ordinal) || lines[d.Line - 2].Contains("@ts-expect-error", StringComparison.Ordinal)))
        {
            source = Suppressed + source;
        }

        return new Finding(path, d.Line, d.Code, Clip(d.Message, 300), Clip(source, 160));
    }
}
