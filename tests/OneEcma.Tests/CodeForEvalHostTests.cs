using Xunit;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>HostGetCodeForEval and the realm HostEnsureCanCompileStrings is asked about.</summary>
public sealed class CodeForEvalHostTests
{
    private sealed class Host : DefaultHost
    {
        public JsRealm? Asked;
        public bool ObjectSeen;

        public override string? GetCodeForEval(JsValue argument) =>
            argument.AsObject is { } o && Asked is { } realm && realm.Get(o, "code") is { IsString: true } code ? code.AsString : null;

        public override string? EnsureCanCompileStrings(CompileStringsRequest request)
        {
            Asked = request.Realm;
            ObjectSeen = request.Arguments[0].IsObject;
            return null;
        }
    }

    [Theory]
    [InlineData("eval('0'); eval({ code: '1 + 1' })")]
    [InlineData("eval('0'); (0, eval)({ code: '1 + 1' })")]
    [InlineData("(function () { eval('0'); var x = 1; return eval({ code: 'x + 1' }); })()")]
    public void CodeLikeObjectIsEvaluated(string source)
    {
        var host = new Host();
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host });
        Assert.Equal(2, engine.Evaluate(source, cancellationToken: TestContext.Current.CancellationToken).AsNumber);
        Assert.True(host.ObjectSeen);
    }

    // Claims objects that have a code property, and writes what it is asked into the script's log.
    private sealed class TracingHost : DefaultHost
    {
        public CompileStringsRequest? Asked;
        public ScriptEngine? Engine;

        private JsRealm Realm => Engine!.MainRealm;

        private void Note(string text) => Realm.Call(Realm.Get(Realm.Global, "note"), JsValue.Undefined, JsValue.FromString(text));

        public override string? GetCodeForEval(JsValue argument)
        {
            Note("host:" + Realm.Get(argument.AsObject!, "id").AsString);
            return Realm.Get(argument.AsObject!, "code") is { IsString: true } code ? code.AsString : null;
        }

        public override string? EnsureCanCompileStrings(CompileStringsRequest request)
        {
            Asked = request;
            Note("ensure");
            return null;
        }
    }

    private const string Spies = """
        var log = [];
        function note(s) { log.push(s); }
        function claimed(id, code) { return { id, code, toString() { log.push('toString:' + id); return 'wrong('; } }; }
        function plain(id, text) { return { id, toString() { log.push('toString:' + id); return text; } }; }

        """;

    private static string Run(TracingHost host, string source)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host });
        host.Engine = engine;
        return engine.Evaluate(Spies + source, cancellationToken: TestContext.Current.CancellationToken).AsString;
    }

    [Theory]
    [InlineData("Function")]
    [InlineData("(function* () {}).constructor")]
    [InlineData("(async function () {}).constructor")]
    [InlineData("(async function* () {}).constructor")]
    public void AFunctionConstructorOffersEachObjectToTheHostBeforeToString(string constructor)
    {
        var host = new TracingHost();
        string log = Run(host, $$"""
            var a = claimed('a', 'x'), b = plain('b', 'y'), body = claimed('body', 'return x + y');
            var f = new ({{constructor}})(a, b, 'z', body);
            log.join()
            """);
        Assert.Equal("host:a,host:b,toString:b,host:body,ensure", log);
        Assert.Equal(["x", "y", "z"], host.Asked!.Parameters);
        Assert.Equal("return x + y", host.Asked.Body);
        Assert.Contains("anonymous(x,y,z\n) {\nreturn x + y\n}", host.Asked.Code, StringComparison.Ordinal);
        Assert.Equal(4, host.Asked.Arguments.Count);
        Assert.True(host.Asked.Arguments[0].IsObject && host.Asked.Arguments[1].IsObject && host.Asked.Arguments[3].IsObject);
        Assert.True(host.Asked.Arguments[2].IsString);
    }

    [Fact]
    public void AClaimedBodyIsCompiledFromTheHostsString()
    {
        Assert.Equal("3|host:body,ensure", Run(new TracingHost(), "var r = Function('x', claimed('body', 'return x + 1'))(2); r + '|' + log.join()"));
    }

    [Theory]
    [InlineData("eval(claimed('s', '1'))")]
    [InlineData("(0, eval)(claimed('s', '1'))")]
    public void EvalDoesNotCallToStringOfAClaimedObject(string call) =>
        Assert.Equal("host:s,ensure", Run(new TracingHost(), call + "; log.join()"));

    [Fact]
    public void AThrowingToStringStopsBeforeTheHostSeesLaterArguments()
    {
        var host = new TracingHost();
        string log = Run(host, """
            var bad = { id: 'bad', toString() { log.push('toString:bad'); throw 1; } };
            try { Function(bad, claimed('body', '')); } catch (e) { log.push('threw ' + e); }
            log.join()
            """);
        Assert.Equal("host:bad,toString:bad,threw 1", log);
        Assert.Null(host.Asked);
    }

    [Fact]
    public void WithoutTheHookArgumentsAreConvertedInOrder()
    {
        var engine = new ScriptEngine();
        Assert.Equal("3|a,b,body", engine.Evaluate("""
            var log = [];
            const s = (id, text) => ({ toString() { log.push(id); return text; } });
            const f = Function(s('a', 'x'), s('b', 'y'), s('body', 'return x + y'));
            f(1, 2) + '|' + log.join()
            """, cancellationToken: TestContext.Current.CancellationToken).AsString);
    }

    [Fact]
    public void OtherObjectsComeBackFromEval()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = new Host() });
        Assert.True(engine.Evaluate("const o = {}; eval(o) === o && (0, eval)(o) === o", cancellationToken: TestContext.Current.CancellationToken).AsBoolean);
    }

    [Fact]
    public void RealmAskedIsTheCalledEvals()
    {
        var host = new Host();
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host });
        JsRealm other = engine.CreateRealm();
        engine.MainRealm.Set(engine.MainRealm.Global, "other", JsValue.FromObject(other.Global));
        engine.Evaluate("other.eval('1')", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Same(other, host.Asked);
        engine.Evaluate("new other.Function('return 1')", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Same(other, host.Asked);
        engine.Evaluate("eval('1')", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Same(engine.MainRealm, host.Asked);
    }
}
