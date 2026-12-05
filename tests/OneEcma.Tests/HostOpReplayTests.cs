namespace RecursiveAI.OneEcma.Tests;

/// <summary>What .NET code does with script objects after they have crossed: every operation is part of the record log, and a replay repeats it.</summary>
public sealed class HostOpReplayTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void Define(ScriptEngine e, Action<JsValue[]> keep)
        => e.DefineGlobalFunction("keep", 4, (_, a) =>
        {
            keep(a.ToArray());
            return JsValue.Undefined;
        });

    private static string Show(ScriptEngine e, JsValue v) => e.ToDisplayString(v);

    [Fact]
    public void ConstructSetDefineDeleteHasAndKeysOnObjectsScriptHandedOverReplay()
    {
        JsValue[] kept = [];
        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = e => Define(e, a => kept = a) });
        engine.Evaluate("""
            globalThis.log = [];
            globalThis.state = { n: 0 };
            Object.defineProperty(state, 'trap', { set(v) { log.push('set' + v); }, get() { log.push('get'); return 9; }, configurable: true });
            class Box { constructor(x) { this.x = x; log.push('new' + x); } }
            const proxy = new Proxy({ a: 1, b: 2 }, { ownKeys(t) { log.push('ownKeys'); return Reflect.ownKeys(t); } });
            keep(state, Box, () => { log.push('getter'); return 7; }, proxy);
            """, "page.js", Ct);
        JsRealm realm = engine.MainRealm;
        JsObject state = kept[0].AsObject!;

        // Set runs a setter, Construct runs a constructor, OwnKeys runs a proxy trap, a defined accessor runs on the next read.
        Assert.True(realm.Set(state, "trap", JsValue.FromNumber(3)));
        Assert.Equal(9, realm.Get(state, "trap").AsNumber);
        JsValue made = realm.Construct(kept[1], JsValue.FromNumber(5));
        Assert.Equal(5, realm.Get(made.AsObject!, "x").AsNumber);
        Assert.Equal(2, realm.OwnKeys(kept[3].AsObject!).Count);
        realm.DefineAccessor(state, "late", kept[2].AsObject, null);
        Assert.Equal(7, realm.Get(state, "late").AsNumber);
        realm.DefineData(state, "fixed", JsValue.FromString("f"), JsAttributes.Enumerable);
        Assert.True(realm.Has(state, "fixed"));
        Assert.False(realm.Delete(state, "fixed"));
        Assert.True(realm.Delete(state, "n"));
        Assert.NotNull(realm.GetPrototypeOf(state));
        engine.SetProperty(state, "viaEngine", JsValue.FromNumber(1));
        Assert.Equal(1, engine.GetProperty(state, "viaEngine").AsNumber);
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);

        string recorded = Show(engine, engine.Evaluate("JSON.stringify([log, Object.keys(state), state.fixed])", "end.js", Ct));
        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Trace = false, Configure = e => Define(e, _ => { }) }, Ct);
        Assert.Null(r.Divergence);
        Assert.Equal(recorded, Show(r.Engine, r.Value));
        Assert.Contains("set3", recorded, StringComparison.Ordinal);
        Assert.Contains("new5", recorded, StringComparison.Ordinal);
        Assert.Contains("ownKeys", recorded, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnObjectAPromiseResultHandsOverCanBeUsedLater()
    {
        var engine = new ScriptEngine();
        JsValue promise = engine.EvaluateAsyncBody("globalThis.seen = []; return { inner: { get v() { seen.push('v'); return 4; } } };", "body.js", Ct);
        JsValue result = await engine.AwaitAsync(promise, Ct);
        JsValue inner = engine.GetProperty(result.AsObject!, "inner");
        Assert.Equal(4, engine.GetProperty(inner.AsObject!, "v").AsNumber);
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);
        string recorded = Show(engine, engine.Evaluate("seen.join()", "end.js", Ct));
        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Trace = false }, Ct);
        Assert.Null(r.Divergence);
        Assert.Equal("v", recorded);
        Assert.Equal(recorded, Show(r.Engine, r.Value));
    }

    [Fact]
    public void AHostFunctionThatCallsBackWithHostObjectsRunsAgainAndStaysInStep()
    {
        // The host function returns a wrapper (not data), so a replay runs it again; its own callbacks are matched with the log.
        int runs = 0;
        void Configure(ScriptEngine engine)
        {
            JsRealm realm = engine.MainRealm;
            JsObject proto = realm.NewObject();
            engine.DefineGlobalFunction("make", 1, (_, a) =>
            {
                runs++;
                JsHostObject w = realm.NewHostObject(new object(), proto);
                realm.Call(a[0], default, JsValue.FromObject(w), JsValue.FromObject(realm.NewObject()));
                realm.DefineData(w, "tag", JsValue.FromString("w"));
                return JsValue.FromObject(w);
            });
        }

        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = Configure });
        string recorded = Show(engine, engine.Evaluate("globalThis.seen = []; const w = make((x, y) => { seen.push(typeof x, typeof y); }); seen.push(w.tag); seen.join()", "page.js", Ct));
        Assert.Equal("object,object,w", recorded);
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);
        int before = runs;
        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Trace = false, Configure = Configure }, Ct);
        Assert.Null(r.Divergence);
        Assert.Equal(recorded, Show(r.Engine, r.Value));
        Assert.Equal(before + 1, runs);
    }
}
