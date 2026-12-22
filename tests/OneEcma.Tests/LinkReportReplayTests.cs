using RecursiveAI.OneEcma.Diagnostics;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>A module that cannot be found has its report made where the import fails; a traced replay must give that same report.</summary>
public sealed class LinkReportReplayTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Show(Diagnostic d) => d.ToString() + DiagnosticJson.Render([d]);

    [Theory]
    [InlineData("var ns = await import('./missing.js');")]
    [InlineData("let n = 1;\nasync function load() { const inner = n + 1; return await import('./missing.js'); }\nawait load();")]
    public void AFailedImportInABodyReportsTheSameWhenReplayed(string body)
    {
        var engine = new ScriptEngine();
        // Nothing handles the rejection, so it is thrown once the jobs have run.
        JsException recorded = Assert.Throws<JsException>(() => engine.EvaluateAsyncBody(body, "body.js", Ct));
        Assert.Equal("link", recorded.Report!.Code);

        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Trace = true }, Ct);
        Assert.Null(r.Divergence);
        Assert.NotNull(r.Exception);
        Assert.Equal(Show(recorded.Report), Show(r.Exception.Report!));
    }
}
