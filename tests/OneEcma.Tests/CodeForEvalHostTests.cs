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
