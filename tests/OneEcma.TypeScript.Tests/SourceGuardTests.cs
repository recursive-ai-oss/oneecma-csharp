using System.Reflection;
using System.Text.RegularExpressions;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>Rules about the library's own source that a test of behavior would not reliably catch.</summary>
public partial class SourceGuardTests
{
    // Each `throw;` here is on a path that does not recurse, or behind a filter that never lets it run.
    private static readonly Dictionary<string, int> Allowed = new()
    {
        ["Checking/ModuleChecker.Stmts.cs"] = 1,
        ["Checking/ModuleChecker.Types.cs"] = 2,
        ["TypeScriptFaults.cs"] = 17,
        ["TypeScriptRunner.cs"] = 4,
    };

    [GeneratedRegex(@"^(?!\s*//).*\bthrow\s*;", RegexOptions.Multiline)]
    private static partial Regex Rethrow();

    [Fact]
    public void Nothing_on_a_recursive_path_catches_an_exception_to_throw_it_again()
    {
        // Each such frame is dispatched on top of the stack below it: a few hundred of them overflow the stack that the
        // checks had just saved, and the process ends. Undo in a `finally`, or note the exception in a filter.
        var root = typeof(SourceGuardTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoRoot").Value!;
        var source = Path.Combine(root, "src", "RecursiveAI.OneEcma.TypeScript");
        var found = Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Select(f => (Name: Path.GetRelativePath(source, f).Replace('\\', '/'), Count: Rethrow().Count(File.ReadAllText(f))))
            .Where(f => f.Count > 0 && !f.Name.StartsWith("obj/", StringComparison.Ordinal))
            .ToDictionary(f => f.Name, f => f.Count);
        Assert.Equal(Allowed.OrderBy(a => a.Key), found.OrderBy(a => a.Key));
    }
}
