namespace RecursiveAI.OneEcma.Tests;

/// <summary>Web IDL 3.7.6 and 3.7.7: what a promise-returning member throws is a rejected promise.</summary>
public sealed class PlatformPromiseMemberTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly JsBrand Brand = new("Blob");

    private static void Configure(ScriptEngine engine)
    {
        JsRealm realm = engine.MainRealm;
        JsValue Fail(ReadOnlySpan<JsValue> a) => a.Length == 0 ? JsValue.FromString("ok")
            : a[0].AsString == "dotnet" ? throw new IOException("disk gone")
            : throw realm.NewException("RangeError", "bad argument");
        JsInterface blob = realm.DefineInterface(new JsInterfaceDefinition("Blob", Brand));
        blob.Operation("text", 0, (_, a) => Fail(a), JsExtendedAttributes.ReturnsPromise);
        blob.Operation("slice", 0, (_, a) => Fail(a));
        blob.Attribute("ready", _ => JsValue.FromString("ok"), (_, _) => { }, JsExtendedAttributes.ReturnsPromise);
        blob.StaticOperation("from", 0, (_, a) => Fail(a), JsExtendedAttributes.ReturnsPromise);
        blob.StaticAttribute("shared", (_, _) => Fail([JsValue.FromString("range")]), null, JsExtendedAttributes.ReturnsPromise);
        JsNamespace files = realm.DefineNamespace("files");
        files.Operation("open", 0, (_, a) => Fail(a), JsExtendedAttributes.ReturnsPromise);
        files.Attribute("root", (_, _) => Fail([JsValue.FromString("range")]), JsExtendedAttributes.ReturnsPromise);
        realm.DefineData(realm.Global, "b", JsValue.FromObject(blob.NewObject(new object())));
    }

    private const string Script = """
        var log = [];
        const see = (name, f) => {
            try {
                const p = f();
                if (!(p instanceof Promise)) { log.push(name + ' value ' + p); return; }
                p.then(v => log.push(name + ' resolved ' + v), e => log.push(name + ' rejected ' + e.name + ': ' + e.message));
            } catch (e) { log.push(name + ' threw ' + e.name + ': ' + e.message); }
        };
        const get = (o, n) => Object.getOwnPropertyDescriptor(o, n).get;
        see('this', () => Blob.prototype.text.call({}));
        see('range', () => b.text('range'));
        see('dotnet', () => b.text('dotnet'));
        see('getter', () => get(Blob.prototype, 'ready').call(1));
        see('static', () => Blob.from('range'));
        see('staticGet', () => Blob.shared);
        see('namespace', () => files.open('range'));
        see('namespaceGet', () => files.root);
        see('plain', () => Blob.prototype.slice.call({}));
        see('setter', () => Object.getOwnPropertyDescriptor(Blob.prototype, 'ready').set.call({}, 1));
        see('ok', () => b.text());
        """;

    private const string Expected =
        "plain threw TypeError: Illegal invocation|setter threw TypeError: Illegal invocation|ok value ok|this rejected TypeError: Illegal invocation|"
        + "range rejected RangeError: bad argument|dotnet rejected Error: IOException: disk gone|getter rejected TypeError: Illegal invocation|"
        + "static rejected RangeError: bad argument|staticGet rejected RangeError: bad argument|namespace rejected RangeError: bad argument|"
        + "namespaceGet rejected RangeError: bad argument";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ThrowsBecomeRejectionsAndReplayTheSame(bool trace)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = Configure });
        engine.Evaluate(Script, "page.js", Ct);
        Assert.Equal(Expected, engine.Evaluate("log.join('|')", "end.js", Ct).ToString());
        Assert.True(engine.RecordLog.IsReplayable, engine.RecordLog.NotReplayableReason);

        ReplayResult r = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions { Trace = trace, Configure = Configure }, Ct);
        Assert.Null(r.Divergence);
        Assert.Equal(Expected, r.Value.ToString());
    }

    [Fact]
    public void AnUnhandledRejectionKeepsTheReportOfTheThrow()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = Configure });
        var e = Assert.Throws<JsException>(() => engine.Evaluate("const f = Blob.prototype.text;\nf();", "page.js", Ct));
        Assert.Equal("Illegal invocation", e.Report!.Headline);
        Assert.Contains("interface member: Blob.text", e.Report.ToString(), StringComparison.Ordinal);
        Assert.Contains("page.js:2", e.Report.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void TheRejectedPromiseIsOfTheFunctionsRealm()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Configure = Configure });
        JsRealm frame = engine.CreateRealm();
        frame.DefineInterface(new JsInterfaceDefinition("Blob", Brand)).Operation("text", 0, (_, _) => default, JsExtendedAttributes.ReturnsPromise);
        engine.SetProperty(engine.Global, "frame", JsValue.FromObject(frame.Global));
        JsValue mine = engine.Evaluate("const p = frame.Blob.prototype.text.call({}); p.catch(() => {}); p instanceof frame.Promise && !(p instanceof Promise)", "page.js", Ct);
        Assert.True(mine.IsTrue);
    }

    [Fact]
    public void TheStaticOverloadsTakeNoOtherFlag()
    {
        var engine = new ScriptEngine();
        JsNamespace n = engine.MainRealm.DefineNamespace("n");
        Assert.Throws<ArgumentException>(() => n.Operation("a", 0, (_, _) => default, JsExtendedAttributes.Unforgeable));
    }
}
