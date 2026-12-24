using TsModuleHost = RecursiveAI.OneEcma.TypeScript.Checking.InMemoryModuleSources;
using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Syntax;

namespace RecursiveAI.OneEcma.TsConformance;

/// <summary>Measures one file of the suite against its baselines.</summary>
internal static class Conformance
{
    private static ILookup<string, string>? _baselines;

    public static void Measure(Job job, TestResult result, Action<string> stage)
    {
        string fileName = System.IO.Path.GetFileName(job.Path);
        string test = fileName[..fileName.LastIndexOf('.')];
        var testCase = TestCase.Parse(fileName, File.ReadAllText(System.IO.Path.Combine(job.Root, job.Path)));
        string directory = System.IO.Path.Combine(job.Root, "tests", "baselines", "reference");
        _baselines ??= Directory.EnumerateFiles(directory).Select(f => System.IO.Path.GetFileName(f))
            .ToLookup(TestName, StringComparer.Ordinal);
        var baseline = Baseline.Load(directory, _baselines, test, testCase);

        var sources = testCase.Files.Where(f => f.IsTypeScript).ToList();
        if (sources.Count == 0)
        {
            result.ParseSkip = result.CheckSkip = result.RunSkip = "no TypeScript input";
            return;
        }

        result.BaselineClean = baseline.Errors.Count == 0;
        result.CheckSkip = UnsupportedSetting(testCase);

        stage("parse");
        var parseErrors = new List<Finding>();
        foreach (var file in sources)
        {
            var tree = Parser.Parse(file.Path, file.Text);
            parseErrors.AddRange(tree.Diagnostics.Where(d => d.Severity == Severity.Error).Select(d => Worker.ToFinding(file.Path, file.Text, d)));
        }

        // The baselines do not say which stage reported an error. Grammar errors are the TS1000 range.
        bool baselineSyntax = baseline.Errors.Any(e => e.File is not null && e.Code.Length == 6 && e.Code.StartsWith("TS1", StringComparison.Ordinal));
        result.ParseFindings = parseErrors.Take(5).ToList();
        // Some errors the parser reports are not in the TS1000 range there: rejecting a line the baseline rejects is agreement,
        // unless it is only because the construct is unsupported.
        bool sameLines = parseErrors.All(p => !p.Code.StartsWith("TS9", StringComparison.Ordinal) && baseline.Errors.Any(e => e.Line == p.Line && e.File is not null && SameFile(e.File, p.File)));
        result.Parse = (parseErrors.Count > 0, baselineSyntax) switch
        {
            (true, true) => "reject",
            (true, false) when sameLines => "reject",
            (true, false) => "false-reject",
            (false, false) => "accept",
            _ => "deferred",
        };

        stage("check");
        var files = FileMap(testCase);
        var universe = new TypeUniverse(WithDom.Instance);
        var program = ProgramChecker.Check(universe, new TsModuleHost(files), sources.Select(f => f.Path));
        var ours = program.Diagnostics.Where(d => d.Diagnostic.Severity == Severity.Error).ToList();
        foreach (var d in ours)
        {
            if (d.Diagnostic.Code == RecursiveAI.OneEcma.TypeScript.TypeScriptDiagnosticCodes.InternalCheckerError)
            {
                Worker.Fail(result, "internal", "check", Worker.Clip(d.Diagnostic.Message, 200));
            }
        }

        if (result.Parse == "deferred" && ours.Count == 0)
        {
            result.Parse = "false-accept";
        }

        if (result.Parse == "false-reject")
        {
            // Whatever the checker says about a file the parser misread is a consequence, not a separate finding.
            result.CheckSkip ??= "the parser rejects the file";
        }

        if (result.CheckSkip is null)
        {
            result.Checked = true;
            Compare(result, baseline, files, ours);
        }

        result.RunSkip = Execution.Skip(testCase, baseline);
        if (result.RunSkip is null && ours.Count == 0)
        {
            stage("run");
            Execution.Compare(testCase, baseline, result);
        }
        else
        {
            result.RunSkip ??= "the check reports errors";
        }
    }

    // A test may name the same file twice; the last one wins.
    public static Dictionary<string, string> FileMap(TestCase test)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in test.Files)
        {
            files[file.Path] = file.Text;
        }

        return files;
    }

    private static string TestName(string baselineFile)
    {
        int paren = baselineFile.IndexOf('(', StringComparison.Ordinal);
        if (paren >= 0)
        {
            return baselineFile[..paren];
        }

        foreach (var suffix in (string[])[".errors.txt", ".js"])
        {
            if (baselineFile.EndsWith(suffix, StringComparison.Ordinal))
            {
                return baselineFile[..^suffix.Length];
            }
        }

        return baselineFile;
    }

    // Settings that change which errors are expected and that the checker has no counterpart for.
    private static string? UnsupportedSetting(TestCase test)
    {
        if (test.Is("strict", false) && !test.Is("strictnullchecks", true))
        {
            return "strict: false";
        }

        if (test.Is("strictnullchecks", false))
        {
            return "strictNullChecks: false";
        }

        if (test.Is("noimplicitany", false))
        {
            return "noImplicitAny: false";
        }

        if (test.Is("nolib", true))
        {
            return "noLib";
        }

        return test.Files.Any(f => f.IsScript) ? "JavaScript input files (allowJs/checkJs)" : null;
    }

    private static void Compare(TestResult result, Baseline baseline, Dictionary<string, string> files, List<FileDiagnostic> ours)
    {
        var expected = baseline.Errors.Where(e => e.File is not null).ToList();
        var used = new bool[expected.Count];
        var unmatched = new List<FileDiagnostic>();
        foreach (var d in ours)
        {
            int i = Find(d, true);
            if (i >= 0)
            {
                used[i] = true;
                result.Matched++;
            }
            else
            {
                unmatched.Add(d);
            }
        }

        foreach (var d in unmatched)
        {
            int i = Find(d, false);
            if (i >= 0)
            {
                used[i] = true;
                result.OtherCode++;
            }
            else if (++result.FalseCount <= 12)
            {
                result.FalseErrors.Add(Worker.ToFinding(d.Path, files.GetValueOrDefault(d.Path, ""), d.Diagnostic));
            }
        }

        for (int i = 0; i < expected.Count; i++)
        {
            if (!used[i])
            {
                result.Missed.Add(expected[i].Code);
            }
        }

        int Find(FileDiagnostic d, bool sameCode)
        {
            for (int i = 0; i < expected.Count; i++)
            {
                if (!used[i] && expected[i].Line == d.Diagnostic.Line && SameFile(expected[i].File!, d.Path) && (!sameCode || expected[i].Code == d.Diagnostic.Code))
                {
                    return i;
                }
            }

            return -1;
        }
    }

    private static bool SameFile(string expected, string actual) =>
        expected.Equals(actual, StringComparison.Ordinal) || System.IO.Path.GetFileName(expected).Equals(System.IO.Path.GetFileName(actual), StringComparison.Ordinal);
}
