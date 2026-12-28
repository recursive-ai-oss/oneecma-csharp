namespace RecursiveAI.OneEcma.Tests;

/// <summary>A host that surrounds the evaluation of an imported graph.</summary>
public sealed class ImportModuleSurroundTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("export default 1;", JsPromiseState.Fulfilled)]
    [InlineData("await new Promise(() => {});", JsPromiseState.Pending)]
    [InlineData("throw new Error('no');", JsPromiseState.Rejected)]
    [InlineData("import { gone } from 'dep';", JsPromiseState.Rejected)]
    public void HostSurroundsTheEvaluationOfTheGraph(string body, JsPromiseState state)
    {
        var host = new InMemoryModuleHost().Add("m", "import 'dep';\n" + body).Add("dep", "seen.push(inside);");
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host, ThrowOnUnhandledRejection = false });
        engine.Evaluate("var inside = false, seen = [];", "setup.js", Ct);
        JsPromiseState? evaluation = null;

        engine.MainRealm.ImportModule("m", evaluate =>
        {
            engine.Evaluate("inside = true", "in.js", Ct);
            evaluation = engine.MainRealm.AsPromise(evaluate())!.State;
            engine.Evaluate("inside = false", "out.js", Ct);
        }, Ct);

        Assert.Equal(state, evaluation);
        // A graph that does not link evaluates nothing.
        Assert.Equal(body.Contains("gone") ? "" : "true", engine.ToDisplayString(engine.Evaluate("seen.join()", "q.js", Ct)));
    }

    [Fact]
    public void AGraphThatDoesNotLoadIsNotSurrounded()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = new InMemoryModuleHost(), ThrowOnUnhandledRejection = false });
        bool called = false;

        JsValue promise = engine.MainRealm.ImportModule("missing", _ => called = true, Ct);

        Assert.False(called);
        Assert.Equal(JsPromiseState.Rejected, engine.MainRealm.AsPromise(promise)!.State);
    }

    [Fact]
    public void ImportsIntoTheRealmAsked()
    {
        var host = new InMemoryModuleHost().Add("m", "globalThis.ran = true;");
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host });
        JsRealm other = engine.CreateRealm();

        other.ImportModule("m", evaluate => evaluate(), Ct);

        Assert.True(other.Evaluate("globalThis.ran === true", "q.js", Ct).AsBoolean);
        Assert.False(engine.Evaluate("globalThis.ran === true", "q.js", Ct).AsBoolean);
    }

    [Fact]
    public void TheEvaluationRunsOnceAndOnlyInsideTheCallback()
    {
        var host = new InMemoryModuleHost().Add("m", "globalThis.ran = (globalThis.ran ?? 0) + 1;").Add("n", "globalThis.late = true;");
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host });
        Exception? second = null;
        Func<JsValue>? kept = null;

        engine.MainRealm.ImportModule("m", evaluate =>
        {
            evaluate();
            second = Record.Exception(() => evaluate());
        }, Ct);
        JsValue never = engine.MainRealm.ImportModule("n", evaluate => kept = evaluate, Ct);

        Assert.IsType<InvalidOperationException>(second);
        Assert.Throws<InvalidOperationException>(() => kept!());
        Assert.Equal(JsPromiseState.Pending, engine.MainRealm.AsPromise(never)!.State);
        Assert.True(engine.Evaluate("ran === 1 && globalThis.late === undefined", "q.js", Ct).AsBoolean);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WhatTheCallbackThrowsRejectsTheImport(bool evaluated)
    {
        var host = new InMemoryModuleHost().Add("m", "export default 1;");
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host, ThrowOnUnhandledRejection = false });

        JsValue promise = engine.MainRealm.ImportModule("m", evaluate =>
        {
            if (evaluated)
            {
                evaluate();
            }

            throw new InvalidOperationException("the host failed");
        }, Ct);

        JsPromise settled = engine.MainRealm.AsPromise(promise)!;
        Assert.Equal(JsPromiseState.Rejected, settled.State);
        Assert.Contains("the host failed", engine.ToDisplayString(settled.Result));
    }
}
