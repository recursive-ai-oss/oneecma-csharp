using RecursiveAI.OneEcma.TypeScript.Checking;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

public sealed class InternalFaultTests
{
    // What host code throws keeps its type, also when it is what a mistake in code raises.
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

    private sealed class BrokenExtension : TypeScriptExtension
    {
        public override ClassInstrumentation? Instrument(RecursiveAI.OneEcma.TypeScript.Types.TypeSymbol cls) => ((string)null!).Length > 0 ? null : null;
    }

    [Fact]
    public void WhatModuleSourcesThrowKeepsItsType()
    {
        var runner = new TypeScriptRunner(new TypeScriptRunnerOptions { Modules = new BrokenSources() });

        Assert.Throws<IndexOutOfRangeException>(() => runner.RunModule("m.ts", TestContext.Current.CancellationToken));
    }

    [Fact]
    public void WhatAnExtensionThrowsKeepsItsType()
    {
        var runner = new TypeScriptRunner(new TypeScriptRunnerOptions { Extension = new BrokenExtension() });

        Assert.Throws<NullReferenceException>(() => runner.RunScript("class C {}", cancellationToken: TestContext.Current.CancellationToken));
    }
}
