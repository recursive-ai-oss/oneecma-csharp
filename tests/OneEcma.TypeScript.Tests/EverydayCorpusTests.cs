using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>
/// Small programs written the way application code is, each of which the reference compiler (tsc 6.0.3, strict) accepts: the checker must accept them too.
/// A file holds several, each starting with a <c>//// name</c> line; names of the form <c>program/file.ts</c> make up one program of several modules.
/// </summary>
public class EverydayCorpusTests
{
    private static readonly Lazy<TypeUniverse> Universe = new(() => new TypeUniverse(new AllHostApis()));

    public static TheoryData<string> Files => [.. Directory.GetFiles(Root, "*.txt").Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal)];

    private static string Root => Path.Combine(AppContext.BaseDirectory, "corpus", "everyday");

    [Theory]
    [MemberData(nameof(Files))]
    public void Every_program_checks_clean(string file)
    {
        var programs = new SortedDictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var chunk in ("\n" + File.ReadAllText(Path.Combine(Root, file)).ReplaceLineEndings("\n")).Split("\n//// ", StringSplitOptions.RemoveEmptyEntries))
        {
            int end = chunk.IndexOf('\n', StringComparison.Ordinal);
            var (name, body) = (chunk[..end].Trim(), chunk[(end + 1)..]);
            int slash = name.IndexOf('/', StringComparison.Ordinal);
            var program = slash < 0 ? name : name[..slash];
            if (!programs.TryGetValue(program, out var files))
            {
                programs[program] = files = [];
            }

            // a program of one file is a module of its own
            files[slash < 0 ? "main.ts" : name[(slash + 1)..]] = slash < 0 ? body + "\nexport {};\n" : body;
        }

        var failures = new List<string>();
        foreach (var (name, files) in programs)
        {
            var result = ProgramChecker.Check(Universe.Value, new Checking.InMemoryModuleSources(files, ".ts"), ["main.ts"], cancellationToken: TestContext.Current.CancellationToken);
            failures.AddRange(result.Diagnostics.Select(d => $"{name}: {d}"));
        }

        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    private sealed class AllHostApis : TypeScriptExtension
    {
        public override HostApiSet HostApis => Enum.GetValues<HostApiSet>().Aggregate(HostApiSet.None, (a, b) => a | b);
    }
}
