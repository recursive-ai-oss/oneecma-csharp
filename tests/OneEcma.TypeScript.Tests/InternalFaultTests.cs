using RecursiveAI.OneEcma.TypeScript.Checking;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

public sealed class InternalFaultTests
{
    // Stands in for a bug in the package: the module sources fail with what only a mistake in code raises.
    private sealed class BrokenSources : IModuleSources
    {
        public bool TryResolve(string fromPath, string specifier, out string resolvedPath)
        {
            resolvedPath = specifier;
            return true;
        }

        public bool TryGetSource(string path, out string text)
        {
            if (path == "m.ts")
            {
                text = "import './n.ts';";
                return true;
            }

            int[] none = [];
            text = none[none.Length].ToString(System.Globalization.CultureInfo.InvariantCulture);
            return true;
        }
    }

    [Fact]
    public void TheRunnerThrowsTheEnginesType()
    {
        var runner = new TypeScriptRunner(new TypeScriptRunnerOptions { Modules = new BrokenSources() });
        CancellationToken ct = TestContext.Current.CancellationToken;

        Assert.IsType<IndexOutOfRangeException>(Assert.Throws<JsInternalException>(() => runner.RunModule("m.ts", ct)).InnerException);
        Assert.Throws<JsInternalException>(() => runner.RunScript("let seen = 'no'; import('m.ts').catch(() => { seen = 'caught'; });", cancellationToken: ct));
    }
}
