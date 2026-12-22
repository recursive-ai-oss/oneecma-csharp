using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>A source parsed once and run by several engines behaves in each of them as its text does.</summary>
public sealed class PreparedSourceTests
{
    // Bodies are only left out of large sources; a long comment makes a small one large.
    private static readonly string Large = "\n//" + new string('.', 600_000);

    private const string Padding = "/* ............................................................................................................................ */";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A clock that stands still, so that two runs of one script write the same record log.
    private sealed class StillHost : DefaultHost
    {
        public StillHost()
            : base(1)
        {
        }

        public override double CurrentTimeMs() => 0;

        public override double MonotonicMs() => 0;
    }

    // Everything an engine keeps per script is exercised: property caches, shapes, template objects, regular expression objects,
    // closures, classes, generators, nested scopes and enough calls to be compiled.
    private static readonly string Workload = $$"""
        const seen = new Set();
        const tag = s => s;
        function site() { return tag`a${1}b`; }
        function outer(a) {
          {{Padding}}
          let seen2 = a;
          function inner(b) { {{Padding}} return { x: seen2, y: b }; }
          { function hoisted() { {{Padding}} return seen2; } }
          return inner(1).x + inner(2).y + hoisted();
        }
        class Box { #v = 0; add(n) { {{Padding}} this.#v += n; return this; } get v() { return this.#v; } trace() { {{Padding}} return new Error('t').stack; } }
        function* gen(n) { {{Padding}} for (let i = 0; i < n; i++) yield i; }
        const re = /a(b+)/g;
        let total = 0;
        for (let i = 0; i < 3000; i++) { total += outer(i) + [...gen(3)].length; }
        const box = new Box().add(2).add(3);
        re.exec('xabbb');
        [total, box.v, site() === site(), re.lastIndex, Math.random() < 1, eval('outer(1) + total'), box.trace()].join()
        """;

    private static ScriptEngine Make(ExecutionMode mode, int compileAfter = 0, EngineLimits? limits = null, IJsHost? host = null)
        => new(new ScriptEngineOptions { Mode = mode, Host = host ?? new StillHost(), Limits = limits ?? new EngineLimits(), CompileThreshold = compileAfter });

    private static string Show(ScriptEngine engine, JsValue value) => engine.ToDisplayString(value);

    [Theory]
    [InlineData(ExecutionMode.Fast, 0, false)]
    [InlineData(ExecutionMode.Fast, 1, false)]
    [InlineData(ExecutionMode.Fast, 0, true)]
    [InlineData(ExecutionMode.Fast, 1, true)]
    [InlineData(ExecutionMode.Friendly, 0, true)]
    public void RunsAsItsTextDoesInEveryEngine(ExecutionMode mode, int compileAfter, bool large)
    {
        string source = large ? Workload + Large : Workload;
        ScriptEngine text = Make(mode, compileAfter);
        string expected = Show(text, text.Evaluate(source, "w.js", Ct));
        byte[] log = text.RecordLog.ToArray();
        PreparedSource prepared = PreparedSource.Script(source, "w.js", Ct);
        Assert.False(prepared.HasErrors);

        for (int i = 0; i < 3; i++)
        {
            ScriptEngine engine = Make(mode, compileAfter);
            Assert.Equal(expected, Show(engine, engine.Evaluate(prepared, Ct)));
            Assert.Equal(log, engine.RecordLog.ToArray());
        }
    }

    [Theory]
    [InlineData(ExecutionMode.Fast)]
    [InlineData(ExecutionMode.Friendly)]
    public async Task RunsInManyEnginesAtOnce(ExecutionMode mode)
    {
        string source = Workload + Large;
        ScriptEngine text = Make(mode);
        string expected = Show(text, text.Evaluate(source, "w.js", Ct));
        for (int round = 0; round < 3; round++)
        {
            PreparedSource prepared = await Task.Run(() => PreparedSource.Script(source, "w.js", Ct), Ct);
            using var start = new Barrier(4);
            var runs = new Task<string>[4];
            for (int i = 0; i < runs.Length; i++)
            {
                runs[i] = Task.Factory.StartNew(
                    () =>
                    {
                        ScriptEngine engine = Make(mode, compileAfter: 1);
                        start.SignalAndWait(Ct);
                        return Show(engine, engine.Evaluate(prepared, Ct));
                    },
                    Ct,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default);
            }

            foreach (string got in await Task.WhenAll(runs))
            {
                Assert.Equal(expected, got);
            }
        }
    }

    [Fact]
    public void AFailureIsExplainedAsForTheText()
    {
        string source = $$"""
            function total(order) {
              {{Padding}}
              return order.items.reduce((s, i) => s + i.price, 0);
            }
            const order = { id: 1, lineItems: [] };
            total(order);
            """ + Large;
        ScriptEngine text = Make(ExecutionMode.Fast);
        JsException expected = Assert.Throws<JsException>(() => text.Evaluate(source, "checkout.js", Ct));
        PreparedSource prepared = PreparedSource.Script(source, "checkout.js", Ct);
        for (int i = 0; i < 2; i++)
        {
            ScriptEngine engine = Make(ExecutionMode.Fast);
            JsException got = Assert.Throws<JsException>(() => engine.Evaluate(prepared, Ct));
            Assert.Equal(DiagnosticRenderer.Render(expected.Report!), DiagnosticRenderer.Render(got.Report!));
            Assert.Contains("did you mean", DiagnosticRenderer.Render(got.Report!), StringComparison.Ordinal);
            Assert.Equal(text.RecordLog.ToArray(), engine.RecordLog.ToArray());
            ReplayResult replay = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions(), Ct);
            Assert.Null(replay.Divergence);
            Assert.Equal(expected.Message, replay.Exception!.Message);
        }
    }

    [Fact]
    public void ASyntaxErrorIsReportedWhenItRuns()
    {
        const string Source = "let a = 1;\nlet b = (a + ;";
        ScriptEngine text = Make(ExecutionMode.Fast);
        JsException expected = Assert.Throws<JsException>(() => text.Evaluate(Source, "bad.js", Ct));
        PreparedSource prepared = PreparedSource.Script(Source, "bad.js", Ct);
        Assert.True(prepared.HasErrors);
        Assert.Equal(expected.Report!.Headline, prepared.Diagnostics[0].Headline);
        for (int i = 0; i < 2; i++)
        {
            ScriptEngine engine = Make(ExecutionMode.Fast);
            JsException got = Assert.Throws<JsException>(() => engine.Evaluate(prepared, Ct));
            Assert.Equal(DiagnosticRenderer.Render(expected.Report!), DiagnosticRenderer.Render(got.Report!));
            Assert.Equal(text.RecordLog.ToArray(), engine.RecordLog.ToArray());
        }
    }

    // A small source keeps every body as text and none as a prepared source, so this also compares the two ways of compiling.
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    public void LimitsStopItAtTheSamePlace(int compileAfter, bool large)
    {
        string source = $$"""
            var steps = 0, kept = [];
            function step(i) {
              {{Padding}}
              steps++;
              let a = i;
              { let b = a; if (i % 3 === 0) kept.push(() => a + b); }
              for (let j = 0; j < 2; j++) { const inner = () => { {{Padding}} return j; }; inner(); }
              try { kept.push({ i, s: 'x' + i }); } catch (e) { kept.push(function () { return e; }); }
            }
            for (let i = 0; i < 100000; i++) step(i);
            """ + (large ? Large : string.Empty);
        PreparedSource prepared = PreparedSource.Script(source, "spin.js", Ct);

        // Another engine has run all of it first, so whatever is kept between engines is there.
        Make(ExecutionMode.Fast, compileAfter).Evaluate(prepared, Ct);
        foreach (EngineLimits limits in new[]
        {
            new EngineLimits { Fuel = 1 },
            new EngineLimits { Fuel = 777 },
            new EngineLimits { Fuel = 54_321 },
            new EngineLimits { MaxAllocatedBytes = 2 << 20 },
        })
        {
            ScriptEngine text = Make(ExecutionMode.Fast, compileAfter, limits);
            JsLimitException expected = Assert.Throws<JsLimitException>(() => text.Evaluate(source, "spin.js", Ct));
            ScriptEngine engine = Make(ExecutionMode.Fast, compileAfter, limits);
            JsLimitException got = Assert.Throws<JsLimitException>(() => engine.Evaluate(prepared, Ct));
            Assert.Equal(expected.Kind, got.Kind);
            Assert.Equal(DiagnosticRenderer.Render(expected.Report!), DiagnosticRenderer.Render(got.Report!));
            Assert.Equal(text.RecordLog.ToArray(), engine.RecordLog.ToArray());
        }
    }

    [Fact]
    public void ModulesAreSharedBetweenEngines()
    {
        string lib = $$"""
            export let count = 0;
            export function bump(o) { {{Padding}} count++; return o.value.deeper; }
            """ + Large;
        const string Main = "import { bump, count } from './lib.js';\nglobalThis.first = bump({ value: { deeper: 'd' } });\nglobalThis.seen = count;\nbump({});";
        JsException Run(InMemoryModuleHost host, out ScriptEngine engine)
        {
            ScriptEngine e = new(new ScriptEngineOptions { Host = host });
            engine = e;
            return Assert.Throws<JsException>(() => e.EvaluateModule("main.js", Ct));
        }

        JsException expected = Run(new InMemoryModuleHost(1).Add("lib.js", lib).Add("main.js", Main), out _);
        PreparedSource preparedLib = PreparedSource.Module(lib, "lib.js", Ct);
        PreparedSource preparedMain = PreparedSource.Module(Main, "main.js", Ct);
        var shared = new InMemoryModuleHost(1).Add(preparedLib).Add(preparedMain);
        for (int i = 0; i < 2; i++)
        {
            JsException got = Run(shared, out ScriptEngine engine);
            Assert.Equal(DiagnosticRenderer.Render(expected.Report!), DiagnosticRenderer.Render(got.Report!));
            Assert.Equal("d 1", Show(engine, engine.Evaluate("first + ' ' + seen", cancellationToken: Ct)));
        }
    }

    [Fact]
    public void ABrokenModuleDependencyIsReportedAfreshInEachEngine()
    {
        const string Lib = "export const a = ;";
        const string Main = "import { a } from './lib.js';";
        string Run(InMemoryModuleHost host)
        {
            var engine = new ScriptEngine(new ScriptEngineOptions { Host = host });
            return DiagnosticRenderer.Render(Assert.Throws<JsException>(() => engine.EvaluateModule("main.js", Ct)).Report!);
        }

        string expected = Run(new InMemoryModuleHost(1).Add("lib.js", Lib).Add("main.js", Main));
        var shared = new InMemoryModuleHost(1).Add(PreparedSource.Module(Lib, "lib.js", Ct)).Add(PreparedSource.Module(Main, "main.js", Ct));
        Assert.Equal(expected, Run(shared));
        Assert.Equal(expected, Run(shared));
    }

    [Fact]
    public void RunsInASecondRealmAndFromAHostFunction()
    {
        PreparedSource prepared = PreparedSource.Script("globalThis.n = (globalThis.n || 0) + 1; n", "n.js", Ct);
        var engine = new ScriptEngine();
        JsRealm realm = engine.MainRealm;
        realm.DefineData(realm.Global, "again", JsValue.FromObject(realm.NewFunction("again", 0, (_, _) => engine.Evaluate(prepared, Ct))));
        Assert.Equal("1,2", Show(engine, engine.Evaluate("[again(), again()].join()", cancellationToken: Ct)));
        Assert.Equal("3", Show(engine, realm.Evaluate(prepared, Ct)));
        Assert.Equal("1", Show(engine, engine.CreateRealm().Evaluate(prepared, Ct)));
    }

    [Fact]
    public void ScriptsAndModulesAreNotMistakenForEachOther()
    {
        PreparedSource script = PreparedSource.Script("1", "a.js", Ct);
        PreparedSource module = PreparedSource.Module("export default 1", "a.js", Ct);
        Assert.Throws<ArgumentException>(() => new ScriptEngine().Evaluate(module, Ct));
        Assert.Throws<ArgumentException>(() => new HostModule(script));
        Assert.Throws<ArgumentNullException>(() => new ScriptEngine().Evaluate((PreparedSource)null!, Ct));
        Assert.Same(module, new HostModule(module).Prepared);
    }

    // A record copy with another name or text is loaded from what it now says.
    [Fact]
    public void AChangedCopyOfAPreparedModuleIsParsedAgain()
    {
        HostModule original = new(PreparedSource.Module("export default import.meta; throw new Error('old')", "a.js", Ct));
        var host = new OneModule(original with { Id = "b.js" });
        JsException renamed = Assert.Throws<JsException>(() => new ScriptEngine(new ScriptEngineOptions { Host = host }).EvaluateModule("x", Ct));
        Assert.Equal("b.js", renamed.Report!.Source.Name);
        host = new OneModule(original with { Source = "throw new Error('new')" });
        JsException changed = Assert.Throws<JsException>(() => new ScriptEngine(new ScriptEngineOptions { Host = host }).EvaluateModule("x", Ct));
        Assert.Equal("Error: new", changed.Message);
    }

    private sealed class OneModule(HostModule module) : DefaultHost
    {
        public override HostModule? ResolveModule(string specifier, string? referrerId, IReadOnlyDictionary<string, string> attributes) => module;
    }
}
