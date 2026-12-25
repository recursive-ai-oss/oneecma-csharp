using RecursiveAI.OneEcma.TypeScript.Checking;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>A dotted name of many parts is read in time that grows with its length.</summary>
public class QualifiedNameTests
{
    [Theory]
    [InlineData("declare const v: { x: typeof v }; const w: typeof v")]
    [InlineData("const w: import('./b').a")]
    [InlineData("const w: typeof import('./b').a")]
    public void A_very_long_one_ends_soon(string start)
    {
        var source = start + string.Concat(Enumerable.Repeat(".x", 100_000)) + " = null!;";
        var repl = C.Repl(host: new InMemoryModuleSources(new Dictionary<string, string> { ["b.ts"] = "export const a: { x: any } = null!;" }));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        repl.CheckCell(source, "a.ts", deadline.Token);
    }
}
