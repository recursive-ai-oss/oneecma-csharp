using RecursiveAI.OneEcma.Tests.MiniDom;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Runs that use host constructors, legacy platform object handlers, legacy factory functions and host-defined globals (also in a second realm)
/// stay replayable: the replay re-creates the host, follows the log and produces the same values and the same report bytes.
/// </summary>
public sealed class PlatformReplayTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A rejection is explained after the replay has finished, by reading the replay's objects: the platform objects read then must be
    // the ones the script saw, also where the host gave one .NET object a second wrapper.
    [Fact]
    public void ARejectionOverAPlatformObjectIsExplainedAsAReplayOfItsLogExplainsIt()
    {
        const string Source = "var d = document.createElement(''); document.body.appendChild(d); d.dataset.fooBar = 'x'; var l = document.body.childNodes; l[0].dataset.missing.length";
        JsGlobalFactory dom = r => MiniDomRuntime.Create(r).WindowObject;
        var engine = new ScriptEngine(new ScriptEngineOptions { CreateGlobal = dom });
        var e = Assert.Throws<JsException>(() => engine.Await(engine.EvaluateAsyncBody(Source, "d.js", Ct), Ct));
        Assert.Contains("`l[0].dataset` is undefined", e.Report!.ToString(), StringComparison.Ordinal);
    }

    private static ScriptEngine NewEngine() => new(new ScriptEngineOptions
    {
        Limits = new EngineLimits { Fuel = 50_000_000, MaxAllocatedBytes = 256L << 20 },
        CreateGlobal = r => MiniDomRuntime.Create(r).WindowObject,
    });

    private static string Show(ScriptEngine e, JsValue v) => e.ToDisplayString(v);

    private static ReplayResult Replay(ScriptEngine engine, bool trace = false)
        => ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions
        {
            Trace = trace,
            Limits = new EngineLimits { Fuel = 50_000_000, MaxAllocatedBytes = 256L << 20 },
            CreateGlobal = r => MiniDomRuntime.Create(r).WindowObject,
        }, Ct);

    private static void AssertReplays(ScriptEngine engine, string source, string? expected = null)
    {
        string recorded = Show(engine, engine.Evaluate(source, "t.js", Ct));
        if (expected is not null)
        {
            Assert.Equal(expected, recorded);
        }

        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);
        ReplayResult r = Replay(engine);
        Assert.Null(r.Divergence);
        Assert.Null(r.Exception);
        Assert.Equal(recorded, Show(r.Engine, r.Value));
    }

    [Fact]
    public void HostConstructorsReplay()
    {
        AssertReplays(NewEngine(), """
            var out = [];
            var h = new Headers(); h.append('a', '1'); out.push(h instanceof Headers);
            class H2 extends Headers { x() { return 5; } }
            out.push(new H2().x());
            var t = new EventTarget(); var n = 0; t.addEventListener('e', () => { n++; }); t.dispatchEvent('e'); out.push(n);
            class XFoo extends HTMLElement { constructor() { super(); this.made = true; } }
            customElements.define('x-foo', XFoo);
            var a = new XFoo(); out.push(a.made, a.tagName, document.createElement('x-foo') instanceof XFoo);
            try { new HTMLElement(); } catch (e) { out.push(e.message); }
            out.join();
            """);
    }

    [Fact]
    public void LegacyPlatformObjectHandlersReplay()
    {
        AssertReplays(NewEngine(), """
            var out = [];
            var d = document.createElement('div'); d.id = 'main'; document.body.appendChild(d);
            document.body.appendChild(document.createElement('p'));
            var ds = d.dataset;
            ds.fooBar = 'x'; out.push(ds.fooBar, 'fooBar' in ds, Object.keys(ds).join());
            out.push(delete ds.fooBar, ds.fooBar);
            Object.defineProperty(ds, 'viaDefine', { value: 3 });
            out.push(d.getAttribute('data-via-define'));
            var list = document.body.childNodes;
            out.push(list.length, list[0] === d, list[5], Object.keys(list).join(), 1 in list);
            var tags = document.getElementsByTagName('div');
            out.push(tags.length, tags[0] === d, Object.getOwnPropertyNames(tags).join());
            out.push(window.main === d, 'main' in window, typeof window.nothing);
            out.join();
            """);
    }

    [Fact]
    public void LegacyFactoryFunctionsReplay()
    {
        AssertReplays(NewEngine(), """
            var img = new Image(3); document.body.appendChild(img);
            var other = new Image(4); document.body.appendChild(other);
            [img.getAttribute('width'), img instanceof HTMLElement, other.getAttribute('width'), document.body.childNodes.length].join();
            """);
    }

    private static void MakeFrame(ScriptEngine e)
        => e.DefineGlobalFunction("makeFrame", 0, (_, _) => JsValue.FromObject(e.CreateRealm(rr => MiniDomRuntime.Create(rr).WindowObject).Global));

    [Fact]
    public void AHostDefinedGlobalMadeInsideAHostFunctionReplays()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CreateGlobal = r => MiniDomRuntime.Create(r).WindowObject, Configure = MakeFrame });
        string recorded = Show(engine, engine.Evaluate("""
            var f = makeFrame();
            var e = f.document.createElement('div'); f.document.body.appendChild(e);
            e.dataset.a = '1';
            [f.document.body.childNodes.length, e.dataset.a, f !== globalThis, new f.Headers() instanceof f.Headers].join();
            """, "t.js", Ct));
        Assert.Equal("1,1,true,true", recorded);
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);
        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions
        {
            Trace = false,
            CreateGlobal = rr => MiniDomRuntime.Create(rr).WindowObject,
            Configure = MakeFrame,
        }, Ct);
        Assert.Null(r.Divergence);
        Assert.Equal(recorded, Show(r.Engine, r.Value));
    }

    [Fact]
    public void AHostDefinedGlobalMadeByTheHostBetweenEntryCallsReplays()
    {
        var engine = NewEngine();
        JsRealm frame = engine.CreateRealm(r => MiniDomRuntime.Create(r).WindowObject);
        string recorded = Show(engine, frame.Evaluate("var e = document.createElement('p'); document.body.appendChild(e); e.tagName + document.body.childNodes.length", "frame.js", Ct));
        Assert.Equal("P1", recorded);
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);
        ReplayResult r = Replay(engine);
        Assert.Null(r.Divergence);
        Assert.Equal(recorded, Show(r.Engine, r.Value));
    }

    [Fact]
    public void AFailureAfterThemReportsTheSameBytesFromTheReplay()
    {
        var engine = NewEngine();
        JsException failure = Assert.Throws<JsException>(() => engine.Evaluate("""
            var d = document.createElement('div'); document.body.appendChild(d);
            d.dataset.k = 'v';
            var h = new Headers(); var img = new Image(2);
            var list = document.body.childNodes;
            list[0].dataset.missing.length
            """, "t.js", Ct));
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);
        string original = failure.Report!.ToString();
        Assert.True(!original.Contains("explanation unavailable", StringComparison.Ordinal), original);
        ReplayResult r = Replay(engine, trace: true);
        Assert.Null(r.Divergence);
        Assert.Equal(original, r.Exception!.Report!.ToString());
    }

    [Fact]
    public void ALogThatOutgrewItsLimitStopsGrowingAndTheHostCallsStillRun()
    {
        var log = new RecordLog(maxBytes: 4096);
        var engine = new ScriptEngine(new ScriptEngineOptions { Log = log, CreateGlobal = r => MiniDomRuntime.Create(r).WindowObject });
        JsValue v = engine.Evaluate("let n = 0; for (let i = 0; i < 20000; i++) { n += document.body.nodeType; } n", "t.js", Ct);
        Assert.Equal(20000 * 1, v.AsNumber);
        Assert.False(log.IsReplayable);
        Assert.Contains("limit", log.NotReplayableReason, StringComparison.Ordinal);
        Assert.True(log.Length < 4096 + 256, "the log kept growing: " + log.Length);
    }

    [Fact]
    public void ALegacyHandlerThatFindsNothingReplaysAsAbsentNotAsUndefined()
    {
        // A named getter that finds nothing and one that finds the value undefined are different answers.
        AssertReplays(NewEngine(), """
            var d = document.createElement('div'); document.body.appendChild(d);
            var ds = d.dataset; ds.a = 'x';
            [ds.a, ds.b, 'a' in ds, 'b' in ds, Object.keys(ds).join()].join('|');
            """, "x||true|false|a");
    }
}
