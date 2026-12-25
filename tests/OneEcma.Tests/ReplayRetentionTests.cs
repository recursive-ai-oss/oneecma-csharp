using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>A replay holds an object only while a later entry of the log can still name it.</summary>
public sealed class ReplayRetentionTests
{
    private const int Made = 200;

    private sealed class Host
    {
        internal readonly List<WeakReference> Crossed = [];
        internal readonly List<JsValue> Kept = [];
        internal int Alive = -1;

        // Both functions run again in a replay, so what they see there is the replay's own objects.
        internal void Configure(ScriptEngine engine)
        {
            JsRealm realm = engine.MainRealm;
            Define(realm, "seen", (_, a) =>
            {
                Note(a[0]);
                return JsValue.Undefined;
            });
            Define(realm, "make", (_, _) =>
            {
                JsObject made = realm.NewFunction("made", 0, (_, _) => JsValue.Undefined, runAgainInReplay: true);
                Note(JsValue.FromObject(made));
                return JsValue.FromObject(made);
            });
            Define(realm, "keep", (_, a) =>
            {
                Kept.Add(a[0]);
                return JsValue.Undefined;
            });
            Define(realm, "count", (_, _) =>
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                Alive = Crossed.Count(w => w.IsAlive);
                return JsValue.Undefined;
            });
        }

        // Not inline, so that no slot of a caller's frame holds the object when it is counted.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void Note(JsValue v) => Crossed.Add(new WeakReference(v.Ref));

        private static void Define(JsRealm realm, string name, Func<JsValue, JsValue[], JsValue> body) => realm.DefineData(
            realm.Global, name, JsValue.FromObject(realm.NewFunction(name, 0, (t, a) => body(t, a.ToArray()), runAgainInReplay: true)));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("seen({ i })", false)]
    [InlineData("seen([i, { i }])", false)]
    [InlineData("make()", false)]
    [InlineData("seen({ i })", true)]
    [InlineData("make()", true)]
    public void WhatScriptAndHostDroppedIsCollectedInTheReplay(string cross, bool trace)
    {
        var recording = new Host();
        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = recording.Configure });
        engine.Evaluate("for (let i = 0; i < " + Made + "; i++) { " + cross + "; } count()", cancellationToken: Ct);

        var replaying = new Host();
        ReplayResult r = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Trace = trace, Configure = replaying.Configure }, Ct);

        Assert.Null(r.Divergence);
        Assert.Equal(Made, replaying.Crossed.Count);
        Assert.InRange(recording.Alive, 0, 3);
        Assert.InRange(replaying.Alive, 0, 3);
        GC.KeepAlive(r);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WhatTheHostKeptIsStillThereWhenItHandsItBack(bool trace)
    {
        var host = new Host();
        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = host.Configure });
        JsRealm realm = engine.MainRealm;
        engine.Evaluate(
            "globalThis.log = []; keep(x => log.push('fn ' + x.tag)); keep({ tag: 'plain' }); keep([{ tag: 'child' }]); globalThis.p = Promise.resolve({ tag: 'later' }); for (let i = 0; i < 50; i++) seen({ i }); count()",
            cancellationToken: Ct);
        engine.Evaluate("for (let i = 0; i < 50; i++) seen({ i }); count()", cancellationToken: Ct);
        JsValue fn = host.Kept[0];
        realm.Call(fn, default, host.Kept[1]);
        realm.Call(fn, default, engine.GetProperty((JsObject)host.Kept[2].Ref!, "0"));
        engine.Evaluate("count()", cancellationToken: Ct);
        realm.Call(fn, default, engine.Await(engine.Evaluate("p", cancellationToken: Ct), Ct));
        realm.Call(fn, default, host.Kept[1]);
        string expected = engine.Evaluate("log.join()", cancellationToken: Ct).AsString;
        Assert.Equal("fn plain,fn child,fn later,fn plain", expected);
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);

        ReplayResult r = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Trace = trace, Configure = new Host().Configure }, Ct);

        Assert.Null(r.Divergence);
        Assert.Null(r.Exception);
        Assert.Equal(expected, r.Value.AsString);
    }

    // The other places of the log that name an object. Each is the last name of its object, long after the script has let go.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheLastNameCanBeARefusalABufferResultOrPartOfAnArgument(bool trace)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = Configure });
        JsRealm realm = engine.MainRealm;
        engine.Evaluate(
            "globalThis.log = []; globalThis.target = {}; { const p = Object.create(Error.prototype); p.name = 'Refusal'; guard(p, target) } "
            + "try { target.x = 1 } catch (e) { log.push(e.name + ' ' + e.message) } "
            + "{ let b = new Uint8Array(4); collect(); b = same(b); log.push(b.length) } "
            + "keep(() => 'kept', o => log.push(o.f())); collect()",
            cancellationToken: Ct);
        JsObject box = realm.NewObject();
        realm.DefineData(box, "f", _kept[0]);
        realm.Call(_kept[1], default, JsValue.FromObject(box));
        string expected = engine.Evaluate("log.join()", cancellationToken: Ct).AsString;
        Assert.Equal("Refusal no,4,kept", expected);
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);

        ReplayResult r = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Trace = trace, Configure = Configure }, Ct);

        Assert.Null(r.Divergence);
        Assert.Null(r.Exception);
        Assert.Equal(expected, r.Value.AsString);
    }

    private readonly List<JsValue> _kept = [];

    private void Configure(ScriptEngine engine)
    {
        JsRealm realm = engine.MainRealm;
        engine.DefineGlobalFunction("guard", 2, (_, a) =>
        {
            JsObject prototype = a[0].AsObject!;
            realm.GuardObject(a[1].AsObject!, _ => throw new JsException(JsValue.FromObject(realm.NewErrorObject(prototype, null, "no"))));
            return JsValue.Undefined;
        });
        engine.DefineGlobalFunction("same", 1, (_, a) => a[0]);
        engine.DefineGlobalFunction("keep", 2, (_, a) =>
        {
            _kept.AddRange(a.ToArray());
            return JsValue.Undefined;
        });
        realm.DefineData(realm.Global, "collect", JsValue.FromObject(realm.NewFunction("collect", 0, (_, _) =>
        {
            GC.Collect();
            return JsValue.Undefined;
        }, runAgainInReplay: true)));
    }

    private sealed class Collecting : DefaultHost
    {
        public override bool WantsWeakCollection() => true;
    }

    // The registry is never named by the log; the host keeps it, or something that leads to it, and the script does not.
    [Theory]
    [InlineData("keep(reg)", false)]
    [InlineData("keep(reg)", true)]
    [InlineData("keep({ a: { b: reg } })", false)]
    [InlineData("keep(() => reg)", false)]
    public void ARegistryOnlyTheHostReachesStillCleansUp(string keeping, bool trace)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = new Collecting(), Configure = Configure });
        engine.Evaluate("var cleaned = 'no'; (() => { const reg = new FinalizationRegistry(v => { cleaned = v }); reg.register({}, 'yes'); " + keeping + " })();", cancellationToken: Ct);
        for (int i = 0; i < 2; i++)
        {
            engine.Evaluate("collect()", cancellationToken: Ct);
        }

        engine.Evaluate("1", cancellationToken: Ct);
        Assert.Equal("yes", engine.Evaluate("cleaned", cancellationToken: Ct).AsString);

        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Trace = trace, Configure = Configure }, Ct);

        Assert.Null(r.Divergence);
        Assert.Equal("yes", r.Value.AsString);
    }

    [Fact]
    public void AfterTheLastDeathWhatIsDroppedIsCollectedAgain()
    {
        var recording = new Host();
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = new Collecting(), Configure = recording.Configure });
        engine.Evaluate("var cleaned = 0; var reg = new FinalizationRegistry(() => cleaned++); reg.register({}, 1);", cancellationToken: Ct);
        engine.Evaluate("count()", cancellationToken: Ct);
        engine.Evaluate("count()", cancellationToken: Ct);
        engine.Evaluate("for (let i = 0; i < " + Made + "; i++) { seen({ i }) } count()", cancellationToken: Ct);
        Assert.Equal(1, engine.Evaluate("cleaned", cancellationToken: Ct).AsNumber);

        var replaying = new Host();
        ReplayResult r = ScriptEngine.Replay(engine.RecordLog, new ReplayOptions { Trace = false, Configure = replaying.Configure }, Ct);

        Assert.Null(r.Divergence);
        Assert.InRange(replaying.Alive, 0, 3);
        GC.KeepAlive(r);
    }
}
