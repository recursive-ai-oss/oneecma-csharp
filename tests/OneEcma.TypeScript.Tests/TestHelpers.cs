using RecursiveAI.OneEcma.TypeScript.Syntax;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

internal static class T
{
    public static SourceFileNode Parse(string src, string path = "test.ts") => Parser.Parse(path, src);

    public static SourceFileNode Ok(string src, string path = "test.ts")
    {
        var f = Parse(src, path);
        Assert.True(f.Diagnostics.Count == 0, "unexpected diagnostics:\n" + string.Join("\n", f.Diagnostics) + "\nsource:\n" + src);
        return f;
    }

    public static TNode First<TNode>(this SourceFileNode f) where TNode : Node => f.Statements.OfType<TNode>().First();

    public static string CorpusPath(params string[] parts) => Path.Combine([AppContext.BaseDirectory, "corpus", .. parts]);
}
