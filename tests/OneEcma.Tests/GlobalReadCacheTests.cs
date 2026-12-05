namespace RecursiveAI.OneEcma.Tests;

/// <summary>A cached read of a global property must notice every change that alters what the name means.</summary>
public sealed class GlobalReadCacheTests
{
    [Theory]
    [InlineData(ExecutionMode.Fast)]
    [InlineData(ExecutionMode.Friendly)]
    public void ReadsFollowAssignmentDeletionRedefinitionAndLexicalShadowing(ExecutionMode mode)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var engine = new ScriptEngine(new ScriptEngineOptions { Mode = mode });
        engine.Evaluate("""
            globalThis.x = 1;
            function f() { return x; }
            globalThis.q = 1;
            function h() { return q; }
            var seen = [];
            function look() { try { seen.push(String(f())); } catch (e) { seen.push(e.message); } }
            look(); x = 2; look();
            delete globalThis.x; look();
            globalThis.x = 5; look();
            Object.defineProperty(globalThis, 'x', { get() { return 'getter'; }, configurable: true }); look();
            Object.defineProperty(globalThis, 'x', { value: 9, writable: true, configurable: true }); look();
            h(); h();
            """, cancellationToken: ct);
        engine.Evaluate("let q = 7;", cancellationToken: ct);
        string result = engine.ToDisplayString(engine.Evaluate("seen.join() + '|' + h()", cancellationToken: ct));
        Assert.Equal("1,2,x is not defined,5,getter,9|7", result);
    }
}
