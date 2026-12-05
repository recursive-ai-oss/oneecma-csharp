using RecursiveAI.OneEcma.Diagnostics;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A host shaped like a browser runtime: wrapper objects with event listeners and <c>onclick</c> properties the host reads and fires
/// later, a mutation observer, a timer queue, an iframe in a second realm and an async host method that settles with an object. The
/// whole run, including an uncaught error in a handler, records and replays.
/// </summary>
public sealed class WebRuntimeReplayTests
{
    private sealed class Element(string tag)
    {
        internal readonly string Tag = tag;
        internal readonly List<(string Type, JsValue Fn)> Listeners = [];
        internal JsHostObject Wrapper = null!;
    }

    private sealed class Response(string body)
    {
        internal readonly string Body = body;
    }

    /// <summary>The host. A replay builds a fresh one in <c>Configure</c>.</summary>
    private sealed class MiniDom
    {
        private readonly ScriptEngine _engine;
        private JsObject _elementProto = null!;
        private JsObject _responseProto = null!;
        private readonly List<(JsValue Fn, double Ms)> _timers = [];
        private JsValue _observer;
        private readonly List<(Element Target, string Name)> _mutations = [];
        internal readonly List<Element> Elements = [];
        internal JsRealm? Frame;
        internal int HostCalls;

        internal MiniDom(ScriptEngine engine) => _engine = engine;

        private JsRealm Realm => _engine.MainRealm;

        internal static MiniDom Install(ScriptEngine engine)
        {
            var dom = new MiniDom(engine);
            dom.Setup();
            return dom;
        }

        private static Element ElementOf(JsValue v) => (Element)((JsHostObject)v.Ref!).Target;

        private void Setup()
        {
            JsRealm realm = Realm;
            _elementProto = realm.NewObject();
            realm.DefineData(_elementProto, "addEventListener", JsValue.FromObject(realm.NewFunction("addEventListener", 2, (t, a) =>
            {
                ElementOf(t).Listeners.Add((realm.ToDisplayString(a[0]), a[1]));
                return JsValue.Undefined;
            })), JsAttributes.Method);
            realm.DefineData(_elementProto, "setAttribute", JsValue.FromObject(realm.NewFunction("setAttribute", 2, (t, a) =>
            {
                _mutations.Add((ElementOf(t), realm.ToDisplayString(a[0])));
                return JsValue.Undefined;
            })), JsAttributes.Method);
            _responseProto = realm.NewObject();
            realm.DefineData(_responseProto, "text", JsValue.FromObject(realm.NewFunction("text", 0, (t, _) => JsValue.FromString(((Response)((JsHostObject)t.Ref!).Target).Body))), JsAttributes.Method);

            _engine.DefineGlobalFunction("createElement", 1, (_, a) =>
            {
                HostCalls++;
                var el = new Element(realm.ToDisplayString(a[0]));
                el.Wrapper = realm.NewHostObject(el, _elementProto);
                Elements.Add(el);
                return JsValue.FromObject(el.Wrapper);
            });
            _engine.DefineGlobalFunction("observe", 2, (_, a) =>
            {
                _observer = a[1];
                return JsValue.Undefined;
            });
            _engine.DefineGlobalFunction("setTimeout", 2, (_, a) =>
            {
                _timers.Add((a[0], a.Length > 1 ? a[1].AsNumber : 0));
                return JsValue.FromNumber(_timers.Count);
            });
            _engine.DefineGlobalFunction("createIframe", 1, (_, a) =>
            {
                // A second realm: its own global and built-ins, set up through the engine's calls.
                Frame = _engine.CreateRealm();
                Frame.DefineData(Frame.Global, "frameName", a[0]);
                Frame.Evaluate("globalThis.frameVar = 41; globalThis.twice = (cb) => cb(frameVar) * 2;", "frame-init.js");
                return JsValue.FromObject(Frame.Global);
            });
            _engine.DefineGlobalFunction("fetchThing", 1, (_, a) =>
            {
                string url = realm.ToDisplayString(a[0]);
                return JsMarshal.FromTask(realm, "fetchThing", async () =>
                {
                    await Task.Delay(5);
                    return new Response("body of " + url);
                }, (r, v) => JsValue.FromObject(r.NewHostObject(v, _responseProto)));
            });
        }

        /// <summary>The host fires a click: reads <c>onclick</c> with a property read, then calls it and the listeners with an event object it made.</summary>
        internal void Click(Element el, string type = "click", bool withDetail = true)
        {
            JsRealm realm = Realm;
            JsObject ev = realm.NewObject();
            realm.DefineData(ev, "type", JsValue.FromString(type));
            realm.DefineData(ev, "target", JsValue.FromObject(el.Wrapper));
            if (withDetail)
            {
                JsObject detail = realm.NewObject();
                realm.DefineData(detail, "items", JsValue.FromObject(realm.NewArray([JsValue.FromNumber(1), JsValue.FromNumber(2)])));
                realm.DefineData(ev, "detail", JsValue.FromObject(detail));
            }

            JsValue onclick = realm.Get(el.Wrapper, "onclick");
            if (JsRealm.IsCallable(onclick))
            {
                realm.Call(onclick, JsValue.FromObject(el.Wrapper), JsValue.FromObject(ev));
            }

            foreach ((string t, JsValue fn) in el.Listeners.ToArray())
            {
                if (t == type)
                {
                    realm.Call(fn, JsValue.FromObject(el.Wrapper), JsValue.FromObject(ev));
                }
            }
        }

        /// <summary>The host delivers mutation records: objects it made, holding the wrappers script already has.</summary>
        internal void FlushMutations()
        {
            JsRealm realm = Realm;
            var records = new List<JsValue>();
            foreach ((Element target, string name) in _mutations)
            {
                JsObject rec = realm.NewObject();
                realm.DefineData(rec, "type", JsValue.FromString("attributes"));
                realm.DefineData(rec, "attributeName", JsValue.FromString(name));
                realm.DefineData(rec, "target", JsValue.FromObject(target.Wrapper));
                records.Add(JsValue.FromObject(rec));
            }

            _mutations.Clear();
            realm.Call(_observer, default, JsValue.FromObject(realm.NewArray(records)));
        }

        internal void RunTimers()
        {
            foreach ((JsValue fn, double _) in _timers.OrderBy(t => t.Ms).ToArray())
            {
                Realm.Call(fn, default);
            }

            _timers.Clear();
        }
    }

    private const string Page = """
        globalThis.log = [];
        const btn = createElement('button');
        const box = createElement('div');
        btn.onclick = (e) => { log.push('onclick:' + e.type + ':' + e.detail.items.length); };
        btn.addEventListener('click', (e) => { log.push('listener:' + (e.target === btn)); });
        observe(box, (records) => { for (const r of records) log.push('mut:' + r.attributeName + ':' + (r.target === box)); });
        box.setAttribute('class', 'a');
        box.setAttribute('id', 'b');
        setTimeout(() => log.push('timer2'), 20);
        setTimeout(() => log.push('timer1'), 10);
        globalThis.frame = createIframe('inner');
        globalThis.btn = btn;
        fetchThing('/data').then((r) => { log.push('fetched:' + r.text()); });
        """;

    private static (ScriptEngine Engine, MiniDom Dom) Boot()
    {
        MiniDom? dom = null;
        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = e => dom = MiniDom.Install(e) });
        return (engine, dom!);
    }

    private static string Show(ScriptEngine e, JsValue v) => e.ToDisplayString(v);

    [Fact]
    public async Task ADomShapedHostRecordsAndReplays()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (ScriptEngine engine, MiniDom dom) = Boot();
        engine.Evaluate(Page + "\nglobalThis.frameCallback = (n) => n + 0.5 + 6.5;", "page.js", ct);
        await engine.RunUntilIdleAsync(ct);
        dom.Click(dom.Elements[0]);
        dom.FlushMutations();
        dom.RunTimers();
        JsRealm frame = dom.Frame!;
        Assert.Equal(42, frame.Evaluate("frameVar + 1", "frame.js", ct).AsNumber);
        JsValue twice = frame.Get(frame.Global, "twice");
        JsValue viaFrame = frame.Call(twice, default, engine.MainRealm.Get(engine.MainRealm.Global, "frameCallback"));
        Assert.Equal(96, viaFrame.AsNumber);
        string recorded = Show(engine, engine.Evaluate("JSON.stringify(log)", "end.js", ct));
        Assert.Equal("[\"fetched:body of /data\",\"onclick:click:2\",\"listener:true\",\"mut:class:true\",\"mut:id:true\",\"timer1\",\"timer2\"]", recorded);
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);

        // A fresh replay of the saved log, with a fresh host, reaches the same state without the host driving it.
        byte[] saved = engine.RecordLog.ToArray();
        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(saved), new ReplayOptions { Trace = false, Configure = e => MiniDom.Install(e) }, ct);
        Assert.Null(r.Divergence);
        Assert.Equal(recorded, Show(r.Engine, r.Value));
    }

    [Fact]
    public async Task ATaskThatSettlesWithAFunctionOrAPromiseReplays()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        void Configure(ScriptEngine engine)
        {
            JsRealm realm = engine.MainRealm;
            engine.DefineGlobalFunction("makeFn", 0, (_, _) => JsMarshal.FromTask(realm, "makeFn", async () =>
            {
                await Task.Delay(2);
                return 1;
            }, (r, _) => JsValue.FromObject(r.NewFunction("answer", 0, (_, _) => JsValue.FromNumber(42)))));
            engine.DefineGlobalFunction("makePromise", 0, (_, _) => JsMarshal.FromTask(realm, "makePromise", async () =>
            {
                await Task.Delay(2);
                return 1;
            }, (r, _) =>
            {
                JsPromise inner = r.NewPromise();
                inner.Resolve(JsValue.FromString("inner done"));
                return inner.Value;
            }));
        }

        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = Configure });
        engine.Evaluate("globalThis.log = []; makeFn().then((f) => log.push('fn:' + f())); makePromise().then((v) => log.push('promise:' + v));", "t.js", ct);
        await engine.RunUntilIdleAsync(ct);
        string recorded = Show(engine, engine.Evaluate("log.join()", "end.js", ct));
        Assert.Contains("fn:42", recorded, StringComparison.Ordinal);
        Assert.Contains("promise:inner done", recorded, StringComparison.Ordinal);
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);
        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Trace = false, Configure = Configure }, ct);
        Assert.Null(r.Divergence);
        Assert.Equal(recorded, Show(r.Engine, r.Value));
    }

    [Fact]
    public async Task AnUncaughtErrorInAHandlerFiredByTheHostIsExplainedIdenticallyByAFreshReplay()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (ScriptEngine engine, MiniDom dom) = Boot();
        engine.Evaluate(Page, "page.js", ct);
        await engine.RunUntilIdleAsync(ct);
        dom.FlushMutations();

        // The host fires the click without the detail the handler reads: the handler fails with a TypeError.
        JsException live = Assert.Throws<JsException>(() => dom.Click(dom.Elements[0], withDetail: false));
        string liveText = DiagnosticRenderer.Render(live.Report!);
        Assert.DoesNotContain("explanation unavailable", liveText, StringComparison.Ordinal);
        Assert.Contains("items", liveText, StringComparison.Ordinal);
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);

        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Trace = true, Configure = e => MiniDom.Install(e) }, ct);
        Assert.Null(r.Divergence);
        Assert.NotNull(r.Exception);
        Assert.Equal(liveText, DiagnosticRenderer.Render(r.Report!));
    }
}
