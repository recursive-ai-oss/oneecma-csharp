namespace RecursiveAI.OneEcma.Tests;

/// <summary>Work a fresh engine skips until a script needs it: built-in areas, callee texts, deferred objects. Each skip must leave what a script can see unchanged.</summary>
public sealed class FreshEngineCostTests
{
    private static string Run(ScriptEngine engine, string script) => engine.ToDisplayString(engine.Evaluate(script, cancellationToken: TestContext.Current.CancellationToken));

    private static string Run(string script) => Run(new ScriptEngine(), script);

    [Fact]
    public void NumberMethodsDoNotBuildBooleanBigIntOrUriFunctions()
    {
        var engine = new ScriptEngine();
        Assert.Equal("3.14", Run(engine, "(3.14159).toFixed(2)"));
        Realm r = engine.RealmForTests;
        Assert.True(r.AreaStarted(Area.Number));
        Assert.False(r.AreaStarted(Area.Boolean));
        Assert.False(r.AreaStarted(Area.BigInt));
        Assert.False(r.AreaStarted(Area.Uri));
        Assert.Equal("function function function", Run(engine, "typeof Boolean + ' ' + typeof BigInt + ' ' + typeof encodeURIComponent"));
        Assert.True(r.AreaStarted(Area.Boolean) && r.AreaStarted(Area.BigInt) && r.AreaStarted(Area.Uri));
    }

    [Fact]
    public void GlobalKeyOrderIsTheOneTheSingleNumberAreaGave()
    {
        const string script = "Object.getOwnPropertyNames(globalThis).filter(k => /^(String|Boolean|Number|isNaN|isFinite|parseFloat|parseInt|decodeURI|escape|unescape|BigInt|Promise)$/.test(k)).join()";
        Assert.Equal("String,Boolean,Number,isNaN,isFinite,parseFloat,parseInt,decodeURI,escape,unescape,BigInt,Promise", Run(script));
    }

    [Fact]
    public void LocaleMethodsReplaceTheRootOnesWithoutChangingTheirShape()
    {
        Assert.Equal("1,234.5|1,000|-1", Run("[(1234.5).toLocaleString(), (1000n).toLocaleString(), 'a'.localeCompare('b')].join('|')"));
        Assert.Equal("toLocaleString 0 true", Run("var d = Object.getOwnPropertyDescriptor(Number.prototype, 'toLocaleString'); d.value.name + ' ' + d.value.length + ' ' + (d.writable && !d.enumerable && d.configurable)"));
    }

    [Theory]
    [InlineData("var a = {b: {}}; a.b.c()", "a.b.c is not a function")]
    [InlineData("var a = {}; a.b.c()", "Cannot read properties of undefined (reading 'c')")]
    [InlineData("var a = {b: 1}; a . b()", "a.b is not a function")]
    [InlineData("var a = {b: 1}; a /* c */ .b()", "a.b is not a function")]
    [InlineData("var a = {b: 1}; (a).b()", "a.b is not a function")]
    [InlineData("var a = {b: 1}; a?.b()", "a.b is not a function")]
    [InlineData("var a = {b: 1}; new a.b()", "a.b is not a constructor")]
    [InlineData("var a = {b: 1}; [...a.b]", "a.b is not iterable")]
    [InlineData("var a = {b: 1}; a.b`x`", "a.b is not a function")]
    [InlineData("var \\u0061 = {b: 1}; \\u0061.b()", "a.b is not a function")]
    public void CalleeTextReadsLikeV8WhateverTheSourceLooksLike(string script, string message)
    {
        var engine = new ScriptEngine();
        var e = Assert.Throws<JsException>(() => engine.Evaluate(script, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(message, e.Report?.Headline);
    }

    [Fact]
    public void UnscopablesIsBuiltOnFirstLook()
    {
        Assert.Equal("outer", Run("var keys = 'outer'; var a = []; var r; with (a) { r = keys; } r"));
        Assert.Equal("16 null true", Run("var u = Array.prototype[Symbol.unscopables]; Object.keys(u).length + ' ' + Object.getPrototypeOf(u) + ' ' + Object.isExtensible(u)"));
        Assert.Equal("at,copyWithin,entries,fill", Run("Object.keys(Array.prototype[Symbol.unscopables]).slice(0, 4).join()"));
        Assert.Equal("false", Run("Object.getOwnPropertyDescriptor(Array.prototype, Symbol.unscopables).writable + ''"));
    }

    [Fact]
    public void ARunThatOnlyEvaluatesStillReplays()
    {
        var engine = new ScriptEngine();
        Assert.Equal("6", Run(engine, "[1, 2, 3].reduce((s, x) => s + x, 0)"));
        Assert.True(engine.RecordLog.IsReplayable);
        Assert.True(engine.RecordLog.Length > 20);
    }
}
