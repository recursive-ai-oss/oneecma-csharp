using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Lowering;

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

    [Fact]
    public void WhatACallSiteResolverThrowsKeepsItsType()
    {
        CellResult cell = new ReplEnvironment(new TypeUniverse()).CheckCell("function f() {} f();", cancellationToken: TestContext.Current.CancellationToken);
        var options = new LoweringOptions { EnforceAccess = false, CallSites = (_, _) => throw new KeyNotFoundException() };

        Assert.Throws<KeyNotFoundException>(() => TsLowering.LowerCell(cell, options));
    }

    private sealed class MissingKey : IModuleSources
    {
        public bool TryResolve(string fromPath, string specifier, out string resolvedPath) => throw new KeyNotFoundException();

        public bool TryGetSource(string path, out string text) => throw new KeyNotFoundException();
    }

    [Fact]
    public void WhatTheSourcesGivenToLoweringThrowKeepsItsType()
    {
        var sources = new InMemoryModuleSources(new Dictionary<string, string> { ["m.ts"] = "import './n';", ["n.ts"] = "export {};" });
        CheckedModule module = ProgramChecker.Check(new TypeUniverse(), sources, ["m.ts"], cancellationToken: TestContext.Current.CancellationToken).Modules["m.ts"];

        Assert.Throws<KeyNotFoundException>(() => TsLowering.LowerModule(module, new LoweringOptions { EnforceAccess = false, Modules = new MissingKey() }));
    }
}
