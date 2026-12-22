namespace RecursiveAI.OneEcma.TsConformance;

internal static class CorpusList
{
    private static readonly string[] Excluded = ["/test/", "/tests/", "/__tests__/", "/__test__/", "/_test/", "/node_modules/", "/fixtures/"];

    /// <summary>The TypeScript sources of a fetched package, without its tests, as paths relative to it in ordinal order.</summary>
    public static List<string> SourceFiles(string package) =>
        Directory.EnumerateFiles(package, "*.ts*", SearchOption.AllDirectories)
            .Select(f => System.IO.Path.GetRelativePath(package, f).Replace('\\', '/'))
            .Where(f => (f.EndsWith(".ts", StringComparison.Ordinal) || f.EndsWith(".tsx", StringComparison.Ordinal))
                && !Excluded.Any(x => ("/" + f).Contains(x, StringComparison.Ordinal))
                && System.IO.Path.GetFileName(f) != "test.ts" && !f.Contains(".test.", StringComparison.Ordinal) && !f.Contains(".test-d.", StringComparison.Ordinal) && !f.Contains(".spec.", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToList();
}
