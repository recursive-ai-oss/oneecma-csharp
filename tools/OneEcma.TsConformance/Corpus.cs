using TsModuleHost = RecursiveAI.OneEcma.TypeScript.Checking.InMemoryModuleSources;
using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Syntax;

namespace RecursiveAI.OneEcma.TsConformance;

/// <summary>
/// Parses and checks one file of a published package with the rest of the package in reach. The packages compile cleanly with the
/// reference compiler, so every error here is a false one.
/// </summary>
internal static class Corpus
{
    private static string? _root;
    private static Dictionary<string, string> _files = [];

    public static void Measure(Job job, TestResult result, Action<string> stage)
    {
        int slash = job.Path.IndexOf('/', StringComparison.Ordinal);
        string package = System.IO.Path.Combine(job.Root, job.Path[..slash]);
        string file = job.Path[(slash + 1)..];
        if (_root != package)
        {
            _files = CorpusList.SourceFiles(package).ToDictionary(f => f, f => File.ReadAllText(System.IO.Path.Combine(package, f)), StringComparer.Ordinal);
            _root = package;
        }

        string text = _files[file];
        stage("parse");
        var parseErrors = Parser.Parse(file, text).Diagnostics.Where(d => d.Severity == Severity.Error).ToList();
        result.BaselineClean = true;
        result.Parse = parseErrors.Count == 0 ? "accept" : "false-reject";
        result.ParseFindings = parseErrors.Take(5).Select(d => Worker.ToFinding(file, text, d)).ToList();

        if (parseErrors.Count > 0)
        {
            result.CheckSkip = "the parser rejects the file";
            return;
        }

        stage("check");
        var program = ProgramChecker.Check(new TypeUniverse(WithDom.Instance), new TsModuleHost(_files), [file]);
        result.Checked = true;
        foreach (var d in program.Diagnostics.Where(d => d.Diagnostic.Severity == Severity.Error && d.Path == file))
        {
            if (d.Diagnostic.Code == RecursiveAI.OneEcma.TypeScript.TypeScriptDiagnosticCodes.InternalCheckerError)
            {
                Worker.Fail(result, "internal", "check", Worker.Clip(d.Diagnostic.Message, 200));
            }

            if (++result.FalseCount <= 40)
            {
                result.FalseErrors.Add(Worker.ToFinding(d.Path, text, d.Diagnostic));
            }
        }
    }
}
