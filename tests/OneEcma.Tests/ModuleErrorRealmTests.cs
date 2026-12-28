namespace RecursiveAI.OneEcma.Tests;

/// <summary>An error of loading, parsing or linking a module is of the realm that asked for the module, whenever the host answers.</summary>
public sealed class ModuleErrorRealmTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class LaterHost : DefaultHost
    {
        public List<ModuleLoadRequest> Loads { get; } = [];

        public override void HostLoadImportedModule(ModuleLoadRequest request) => Loads.Add(request);
    }

    [Theory]
    [InlineData("(", null)]
    [InlineData("import { nope } from 'dep';", "export const d = 1;")]
    [InlineData("import 'dep';", "(")]
    public void TheErrorIsOfTheImportingRealm(string source, string? dependency)
    {
        var host = new LaterHost();
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host });
        JsRealm frame = engine.CreateRealm();
        frame.Evaluate("var seen = 'nothing'; import('top.js').catch(e => { seen = e.constructor === SyntaxError; });", "frame.js", Ct);

        host.Loads[0].Complete(new HostModule("top.js", source));
        engine.RunHostCompletions(Ct);
        if (dependency is not null)
        {
            host.Loads[1].Complete(new HostModule("dep", dependency));
            engine.RunHostCompletions(Ct);
        }

        Assert.Equal("true", frame.Evaluate("String(seen)", "frame.js", Ct).ToString());
    }

    [Fact]
    public void AModuleThatDidNotParseFailsEveryImportWithTheSameError()
    {
        var host = new LaterHost();
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host });
        engine.Evaluate("var seen = []; for (const s of ['a.js', 'b.js', 'broken.js']) import(s).catch(e => seen.push(e));", "main.js", Ct);

        host.Loads[0].Complete(new HostModule("a.js", "import 'broken.js';"));
        host.Loads[1].Complete(new HostModule("b.js", "import 'broken.js';"));
        host.Loads[2].Complete(new HostModule("broken.js", "("));
        engine.RunHostCompletions(Ct);
        for (int i = 3; i < host.Loads.Count; i++)
        {
            host.Loads[i].Complete(new HostModule("broken.js", "("));
            engine.RunHostCompletions(Ct);
        }

        Assert.Equal("3 true", engine.Evaluate("seen.length + ' ' + seen.every(e => e === seen[0] && e instanceof SyntaxError)", "main.js", Ct).ToString());
    }
}
