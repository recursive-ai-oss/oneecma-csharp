using RecursiveAI.OneEcma.Diagnostics;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>Module hosts that load asynchronously: HostLoadImportedModule, attributes, synthetic modules, import.meta, import() and the reports for graph errors.</summary>
public sealed class WebModuleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class WebHost : DefaultHost
    {
        internal readonly Dictionary<string, string> Files = new(StringComparer.Ordinal);
        internal readonly List<ModuleLoadRequest> Requests = [];
        internal bool Async = true;
        internal int DelayMs = 3;
        internal IReadOnlyList<string>? Supported = ["type"];
        internal Func<string, int>? DelayFor;

        public override IReadOnlyList<string>? SupportedImportAttributes => Supported;

        public override IReadOnlyList<KeyValuePair<string, JsValue>> GetImportMetaProperties(string moduleId)
            => [new("url", JsValue.FromString("https://example.test/" + moduleId))];

        public override void HostLoadImportedModule(ModuleLoadRequest request)
        {
            lock (Requests)
            {
                Requests.Add(request);
            }

            string id = Resolve(request.Specifier, request.ReferrerId);
            if (!Async)
            {
                Fill(request, id);
                return;
            }

            int delay = DelayFor?.Invoke(id) ?? DelayMs;
            _ = Task.Run(async () =>
            {
                await Task.Delay(delay);
                Fill(request, id);
            });
        }

        private static string Resolve(string specifier, string? referrer)
        {
            if (referrer is null || !specifier.StartsWith("./", StringComparison.Ordinal))
            {
                return specifier.TrimStart('.', '/');
            }

            int slash = referrer.LastIndexOf('/');
            return (slash >= 0 ? referrer[..(slash + 1)] : string.Empty) + specifier[2..];
        }

        private void Fill(ModuleLoadRequest request, string id)
        {
            if (!Files.TryGetValue(id, out string? text))
            {
                request.NotFound();
                return;
            }

            request.Attributes.TryGetValue("type", out string? type);
            if (id.EndsWith(".json", StringComparison.Ordinal))
            {
                if (type != "json")
                {
                    request.Fail("Module \"" + id + "\" needs an import attribute of \"type: json\"");
                }
                else
                {
                    request.CompleteJson(id, text);
                }
            }
            else if (id.EndsWith(".css", StringComparison.Ordinal))
            {
                if (type != "css")
                {
                    request.Fail("Module \"" + id + "\" needs an import attribute of \"type: css\"");
                }
                else
                {
                    request.CompleteSynthetic(id, realm =>
                    {
                        JsObject sheet = realm.NewObject();
                        realm.DefineData(sheet, "cssText", JsValue.FromString(text));
                        return JsValue.FromObject(sheet);
                    });
                }
            }
            else if (type is not null)
            {
                request.Fail("Module \"" + id + "\" is not of type \"" + type + "\"");
            }
            else
            {
                request.Complete(new HostModule(id, text));
            }
        }
    }

    private static (ScriptEngine Engine, WebHost Host) Make(Action<WebHost> files)
    {
        var host = new WebHost();
        files(host);
        return (new ScriptEngine(new ScriptEngineOptions { Host = host }), host);
    }

    private static string Text(ScriptEngine e, JsValue v) => e.ToDisplayString(v);

    [Fact]
    public async Task AGraphLoadsAsynchronouslyAndEvaluatesInDependencyOrder()
    {
        var (engine, host) = Make(h =>
        {
            h.Files["main.js"] = "import { b } from './b.js'; import { c } from './c.js'; globalThis.log.push('main'); export const out = b + c;";
            h.Files["b.js"] = "import { c } from './c.js'; globalThis.log.push('b'); export const b = 'b' + c;";
            h.Files["c.js"] = "globalThis.log.push('c'); export const c = 'c';";
            h.DelayFor = id => id == "c.js" ? 30 : 2;
        });
        engine.Evaluate("globalThis.log = []", "setup.js", Ct);
        JsValue ns = await engine.EvaluateModuleAsync("main.js", Ct);
        Assert.Equal("bcc", Text(engine, engine.GetProperty(ns.AsObject!, "out")));
        Assert.Equal("c,b,main", Text(engine, engine.Evaluate("log.join()", "check.js", Ct)));
        Assert.All(host.Requests.Where(r => r.Specifier != "main.js"), r => Assert.False(r.IsDynamic));
        Assert.Contains(host.Requests, r => r.Specifier == "./b.js" && r.ReferrerId == "main.js" && r.ReferrerKind == ModuleReferrerKind.Module);
        // The span names the specifier in the importer: the text there is the specifier literal.
        ModuleLoadRequest first = host.Requests.First(r => r.Specifier == "./b.js" && r.ReferrerId == "main.js");
        Assert.Equal("'./b.js'", host.Files["main.js"].Substring(first.ReferrerSpan.Start, first.ReferrerSpan.Length));
    }

    [Fact]
    public void ASynchronousHostStillWorksThroughResolveModule()
    {
        var host = new InMemoryModuleHost().Add("a.js", "export const a = 1;").Add("main.js", "import { a } from './a.js'; export const v = a + 1;");
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host });
        JsValue ns = engine.EvaluateModule("main.js", Ct);
        Assert.Equal("2", Text(engine, engine.GetProperty(ns.AsObject!, "v")));
    }

    [Fact]
    public void EvaluateModuleSaysSoWhenTheHostIsStillLoading()
    {
        var (engine, _) = Make(h => h.Files["main.js"] = "export const v = 1;");
        JsException e = Assert.Throws<JsException>(() => engine.EvaluateModule("main.js", Ct));
        Assert.Contains("ImportModule or EvaluateModuleAsync", e.Message);
    }

    [Fact]
    public async Task TopLevelAwaitRunsAcrossTheAsyncGraph()
    {
        var (engine, _) = Make(h =>
        {
            h.Files["main.js"] = "import { slow } from './slow.js'; export const total = slow + 1;";
            h.Files["slow.js"] = "export const slow = await sleep(5, 41);";
        });
        engine.DefineGlobalFunction("sleep", 2, (_, a) =>
        {
            double v = a[1].AsNumber;
            return JsMarshal.FromTask(engine.MainRealm, "sleep", async () =>
            {
                await Task.Delay(5);
                return v;
            }, (_, n) => JsValue.FromNumber(n));
        });
        JsValue ns = await engine.EvaluateModuleAsync("main.js", Ct);
        Assert.Equal("42", Text(engine, engine.GetProperty(ns.AsObject!, "total")));
    }

    [Fact]
    public async Task JsonAndCssModulesAreSyntheticModules()
    {
        var (engine, _) = Make(h =>
        {
            h.Files["data.json"] = "{\"a\":[1,2,3],\"name\":\"x\"}";
            h.Files["sheet.css"] = "p { color: red }";
            h.Files["main.js"] = "import data from './data.json' with { type: 'json' }; import sheet from './sheet.css' with { type: 'css' };\nexport const r = data.a.length + ':' + data.name + ':' + sheet.cssText;";
        });
        JsValue ns = await engine.EvaluateModuleAsync("main.js", Ct);
        Assert.Equal("3:x:p { color: red }", Text(engine, engine.GetProperty(ns.AsObject!, "r")));
    }

    [Fact]
    public async Task AJsonModuleThatDoesNotParseIsReportedAtItsOwnText()
    {
        var (engine, _) = Make(h =>
        {
            h.Files["data.json"] = "{\n  \"a\": nope\n}";
            h.Files["main.js"] = "import data from './data.json' with { type: 'json' };";
        });
        JsException e = await Assert.ThrowsAsync<JsException>(() => engine.EvaluateModuleAsync("main.js", Ct));
        Assert.Equal("data.json", e.Report!.Source.Name);
        Assert.Equal(2, e.Report.Position.Line);
        // A host that only has the rejection value reads the same place from it.
        Assert.True(JsRealm.TryGetErrorPosition(e.Value, out StackFrameInfo at));
        Assert.Equal(("data.json", 2), (at.Source.Name, at.Position.Line));
    }

    [Fact]
    public async Task ImportAttributesReachTheHostAndAreChecked()
    {
        var (engine, host) = Make(h =>
        {
            h.Files["data.json"] = "[1]";
            h.Files["m.js"] = "export default 1";
            h.Files["bad.js"] = "import 'm.js' with { flavor: 'x' }";
            h.Files["wrongtype.js"] = "import v from './data.json'; export { v }";
            h.Files["json-as-js.js"] = "import v from './m.js' with { type: 'json' }; export { v }";
        });
        // The attribute arrives at the host, in a static import and in import().
        JsValue ok = await engine.EvaluateModuleAsync("m.js", Ct);
        Assert.True(ok.IsObject);
        Assert.Equal("1", Text(engine, await engine.AwaitAsync(engine.EvaluateAsyncBody("const d = await import('data.json', { with: { type: 'json' } }); return d.default.length", "a.js", Ct), Ct)));
        Assert.Contains(host.Requests, r => r.Specifier == "data.json" && r.Attributes["type"] == "json" && r.IsDynamic);

        // An attribute the host does not list never reaches it.
        int before = host.Requests.Count;
        JsException unsupported = await Assert.ThrowsAsync<JsException>(() => engine.EvaluateModuleAsync("bad.js", Ct));
        Assert.Equal("Import attribute \"flavor\" with value \"x\" is not supported in 'm.js'", unsupported.Message.Replace("SyntaxError: ", string.Empty));
        Assert.Equal(before + 1, host.Requests.Count);

        // The host decides what a missing or wrong type means.
        JsException missing = await Assert.ThrowsAsync<JsException>(() => engine.EvaluateModuleAsync("wrongtype.js", Ct));
        Assert.Contains("needs an import attribute of \"type: json\"", missing.Message);
        JsException wrong = await Assert.ThrowsAsync<JsException>(() => engine.EvaluateModuleAsync("json-as-js.js", Ct));
        Assert.Contains("is not of type \"json\"", wrong.Message);
    }

    [Fact]
    public async Task ImportMetaGetsTheHostPropertiesThenTheFinalizer()
    {
        var (engine, _) = Make(h => h.Files["lib/m.js"] = "export const url = import.meta.url; export const keys = Object.keys(import.meta).join();");
        JsValue ns = await engine.EvaluateModuleAsync("lib/m.js", Ct);
        Assert.Equal("https://example.test/lib/m.js", Text(engine, engine.GetProperty(ns.AsObject!, "url")));
        Assert.Equal("url", Text(engine, engine.GetProperty(ns.AsObject!, "keys")));
    }

    [Fact]
    public async Task ImportMetaResolveCanBeInstalledByTheFinalizer()
    {
        var host = new FinalizingHost();
        host.Modules["m.js"] = "export const r = import.meta.resolve('./x.js');";
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host });
        host.Engine = engine;
        JsValue ns = await engine.EvaluateModuleAsync("m.js", Ct);
        Assert.Equal("https://example.test/./x.js", Text(engine, engine.GetProperty(ns.AsObject!, "r")));
    }

    private sealed class FinalizingHost : DefaultHost
    {
        internal readonly Dictionary<string, string> Modules = [];
        internal ScriptEngine? Engine;

        public override HostModule? ResolveModule(string specifier, string? referrerId, IReadOnlyDictionary<string, string> attributes)
            => Modules.TryGetValue(specifier, out string? s) ? new HostModule(specifier, s) : null;

        public override void InitializeImportMeta(string moduleId, JsObject meta)
        {
            JsRealm realm = Engine!.MainRealm;
            realm.DefineData(meta, "resolve", JsValue.FromObject(realm.NewFunction("resolve", 1, (_, a) => JsValue.FromString("https://example.test/" + realm.ToDisplayString(a[0])))));
        }
    }

    [Fact]
    public async Task DynamicImportHandsTheReferrerToTheHost()
    {
        var (engine, host) = Make(h =>
        {
            h.Files["a.js"] = "export const a = 'A';";
            h.Files["b.js"] = "export const go = () => import('./a.js').then(m => m.a);";
        });
        // From a classic script.
        engine.Evaluate("globalThis.p = import('a.js').then(m => m.a)", "script.js", Ct);
        Assert.Equal("A", Text(engine, await engine.AwaitAsync(engine.Evaluate("p", "x.js", Ct), Ct)));
        ModuleLoadRequest fromScript = host.Requests.First(r => r.IsDynamic && r.Specifier == "a.js");
        Assert.Equal(ModuleReferrerKind.Script, fromScript.ReferrerKind);
        Assert.Null(fromScript.ReferrerId);
        Assert.Equal("script.js", fromScript.ReferrerName);
        Assert.True(fromScript.ReferrerSpan.Length > 0);

        // From an async body.
        JsValue viaBody = await engine.AwaitAsync(engine.EvaluateAsyncBody("return (await import('a.js')).a", "body.js", Ct), Ct);
        Assert.Equal("A", Text(engine, viaBody));
        Assert.Contains(host.Requests, r => r.IsDynamic && r.ReferrerName == "body.js" && r.ReferrerKind == ModuleReferrerKind.Script);

        // From a module: the referrer is the module and relative specifiers resolve against it.
        JsValue ns = await engine.EvaluateModuleAsync("b.js", Ct);
        JsValue promise = engine.Call(engine.GetProperty(ns.AsObject!, "go"), JsValue.Undefined, [], Ct);
        Assert.Equal("A", Text(engine, await engine.AwaitAsync(promise, Ct)));
        Assert.Contains(host.Requests, r => r.IsDynamic && r.ReferrerKind == ModuleReferrerKind.Module && r.ReferrerId == "b.js" && r.Specifier == "./a.js");
    }

    [Fact]
    public async Task AMissingModuleReportNamesTheSpecifierTheImporterAndTheImport()
    {
        var (engine, _) = Make(h =>
        {
            h.Files["main.js"] = "import { x } from './util.js';\nexport const y = x;";
            h.Files["utl.js"] = "export const x = 1;";
        });
        JsException e = await Assert.ThrowsAsync<JsException>(() => engine.EvaluateModuleAsync("main.js", Ct));
        Assert.Equal("Cannot find module './util.js' imported from main.js", e.Message.Replace("Error: ", string.Empty));
        Diagnostic d = e.Report!;
        string text = d.ToString();
        Assert.Equal("main.js", d.Source.Name);
        Assert.Equal("'./util.js'", d.Source.Text.Substring(d.PrimarySpan.Start, d.PrimarySpan.Length));
        Assert.Contains("imported by module main.js", text);
        Assert.Contains("`./util.js`", text);
    }

    [Fact]
    public async Task AMissingExportReportListsTheExportsAndSuggestsTheNearestName()
    {
        var (engine, _) = Make(h =>
        {
            h.Files["main.js"] = "import { totl, other } from './lib.js';\nexport default totl;";
            h.Files["lib.js"] = "export const total = 1; export const other = 2; export default 3;";
        });
        JsException e = await Assert.ThrowsAsync<JsException>(() => engine.EvaluateModuleAsync("main.js", Ct));
        Assert.Equal("SyntaxError: The requested module './lib.js' does not provide an export named 'totl'", e.Message);
        Diagnostic d = e.Report!;
        Assert.Equal("totl", d.Source.Text.Substring(d.PrimarySpan.Start, d.PrimarySpan.Length));
        string text = d.ToString();
        Assert.Contains("this module exports: default, other, total", text);
        Assert.Contains("did you mean `total`?", text);
    }

    [Fact]
    public async Task ASyntaxErrorInADependencyPointsIntoTheDependency()
    {
        var (engine, _) = Make(h =>
        {
            h.Files["main.js"] = "import './broken.js';";
            h.Files["broken.js"] = "export const = 1;";
        });
        JsException e = await Assert.ThrowsAsync<JsException>(() => engine.EvaluateModuleAsync("main.js", Ct));
        Assert.Equal("broken.js", e.Report!.Source.Name);
        Assert.Contains("imported by module main.js", e.Report.ToString());
    }

    [Fact]
    public async Task AVeryLongChainOfModulesLoadsWithoutDeepRecursion()
    {
        const int n = 4000;
        var (engine, host) = Make(h =>
        {
            for (int i = 0; i < n; i++)
            {
                h.Files["m" + i + ".js"] = i == n - 1 ? "export const v = 1;" : "import './m" + (i + 1) + ".js';";
            }

            h.Async = false;
        });
        JsValue ns = await engine.EvaluateModuleAsync("m0.js", Ct);
        Assert.True(ns.IsObject);
        Assert.Equal(n, host.Requests.Count);
    }

    [Fact]
    public async Task AFailedLoadCanBeRetriedAndALaterLoadSucceeds()
    {
        var (engine, host) = Make(h => h.Files["main.js"] = "import './dep.js'; export const ok = true;");
        await Assert.ThrowsAsync<JsException>(() => engine.EvaluateModuleAsync("main.js", Ct));
        host.Files["dep.js"] = "export const d = 1;";
        JsValue ns = await engine.EvaluateModuleAsync("main.js", Ct);
        Assert.Equal("true", Text(engine, engine.GetProperty(ns.AsObject!, "ok")));
    }

    [Fact]
    public async Task ARunWithAsynchronousLoadsReplaysWithoutTheHost()
    {
        var (engine, _) = Make(h =>
        {
            h.Files["main.js"] = "import d from './d.json' with { type: 'json' }; import { x } from './x.js';\nexport const v = d.k + x + import.meta.url;\nconst late = await import('./late.js'); export const l = late.z; globalThis.out = v + '|' + l;";
            h.Files["d.json"] = "{\"k\": 40}";
            h.Files["x.js"] = "export const x = 2;";
            h.Files["late.js"] = "export const z = Math.random() < 2 ? 'late' : '?';";
            h.DelayFor = id => id.Length * 2;
        });
        JsValue ns = await engine.EvaluateModuleAsync("main.js", Ct);
        string original = Text(engine, engine.GetProperty(ns.AsObject!, "v")) + "|" + Text(engine, engine.GetProperty(ns.AsObject!, "l"));
        Assert.Equal("42https://example.test/main.js|late", original);
        Assert.True(engine.RecordLog.IsReplayable);

        ReplayResult r = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Trace = false }, Ct);
        Assert.Null(r.Divergence);
        Assert.Null(r.Exception);
        Assert.Equal(original, Text(r.Engine, r.Engine.GetProperty(r.Engine.Global, "out")));
    }

    [Fact]
    public async Task ARefusedLoadIsExplainedByReplayToo()
    {
        var (engine, _) = Make(h => h.Files["main.js"] = "import { x } from './nope.js';");
        JsException e = await Assert.ThrowsAsync<JsException>(() => engine.EvaluateModuleAsync("main.js", Ct));
        Assert.Equal("Cannot find module './nope.js' imported from main.js", e.Message.Replace("Error: ", string.Empty));
        ReplayResult r = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Trace = false }, Ct);
        Assert.Null(r.Divergence);
    }
}
