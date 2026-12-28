using System.Collections.Generic;
using System.Linq;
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

    // Two roots in one cycle, each with a broken module of its own: each is told of the one its graph comes to first, whichever answer is in first.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AGraphReportsItsFirstErrorInGraphOrder(bool lastAskedFirst)
    {
        var sources = new Dictionary<string, string>
        {
            ["a.js"] = "import 'b.js'; import 'c.js';",
            ["b.js"] = "import 'a.js'; import 'd.js';",
            ["c.js"] = "(",
            ["d.js"] = "{",
        };
        var host = new LaterHost();
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host });
        var answered = new HashSet<int>();
        void AnswerAll()
        {
            while (answered.Count < host.Loads.Count)
            {
                int[] open = [.. Enumerable.Range(0, host.Loads.Count).Where(i => !answered.Contains(i))];
                int next = lastAskedFirst ? open[^1] : open[0];
                answered.Add(next);
                host.Loads[next].Complete(new HostModule(host.Loads[next].Specifier, sources[host.Loads[next].Specifier]));
                engine.RunHostCompletions(Ct);
            }
        }

        engine.Evaluate("var seen = {}; for (const s of ['a', 'b']) import(s + '.js').catch(e => seen[s] = e);", "main.js", Ct);
        AnswerAll();
        engine.Evaluate("for (const s of ['c', 'd']) import(s + '.js').catch(e => seen[s] = e);", "main.js", Ct);
        AnswerAll();

        Assert.Equal("true true false", engine.Evaluate("[seen.a === seen.d, seen.b === seen.c, seen.a === seen.b].join(' ')", "main.js", Ct).ToString());
    }

    // What comes after a failed request in the order of the graph cannot change the error, so it is not asked for.
    [Fact]
    public void AfterAFailureNothingLaterInTheGraphIsAskedFor()
    {
        var host = new LaterHost();
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host });
        engine.Evaluate("var seen = 'nothing'; import('a.js').catch(e => seen = e.constructor.name);", "main.js", Ct);
        host.Loads[0].Complete(new HostModule("a.js", "import 'b.js'; import 'c.js';"));
        engine.RunHostCompletions(Ct);

        host.Loads[1].Fail("TypeError", "gone");
        engine.RunHostCompletions(Ct);
        host.Loads[2].Complete(new HostModule("c.js", "import 'never.js';"));
        engine.RunHostCompletions(Ct);

        Assert.Equal(3, host.Loads.Count);
        Assert.Equal("TypeError", engine.Evaluate("seen", "main.js", Ct).ToString());
    }

    // As HTML has it: a module that could not be had outweighs one that did not parse, wherever each is in the graph.
    [Fact]
    public void AModuleTheHostCannotGiveIsReportedBeforeOneThatDoesNotParse()
    {
        var host = new LaterHost();
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host });
        engine.Evaluate("var seen = 'nothing'; import('a.js').catch(e => seen = e.constructor.name);", "main.js", Ct);
        host.Loads[0].Complete(new HostModule("a.js", "import 'broken.js'; import 'gone.js';"));
        engine.RunHostCompletions(Ct);

        host.Loads[1].Complete(new HostModule("broken.js", "("));
        engine.RunHostCompletions(Ct);
        host.Loads[2].Fail("TypeError", "gone");
        engine.RunHostCompletions(Ct);

        Assert.Equal("TypeError", engine.Evaluate("seen", "main.js", Ct).ToString());
    }
}
