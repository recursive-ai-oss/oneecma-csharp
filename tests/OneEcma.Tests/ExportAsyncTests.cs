using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Syntax;

namespace RecursiveAI.OneEcma.Tests;

public sealed class ExportAsyncTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("export async\nfunction f() {}")]
    [InlineData("export async () => {}")]
    [InlineData("export async;")]
    public void ExportAsyncNeedsFunctionOnTheSameLine(string source)
    {
        Diagnostic first = ScriptEngine.Check(source, new ParseOptions { Goal = ParseGoal.Module }, Ct)[0];
        Assert.Equal("Unexpected token 'async'", first.Headline);
    }
}
