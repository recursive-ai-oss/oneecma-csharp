namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A site that writes a global remembers where the binding is. It must go back to the general write as soon as the binding stops
/// taking a value as it is, whether the global object is the engine's own or a Window, and in either tier.
/// </summary>
public sealed class GlobalStoreCacheTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static JsRealm Realm(bool window, bool compileAtOnce)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = compileAtOnce, CompileThreshold = compileAtOnce ? 1 : 0 });
        if (!window)
        {
            return engine.MainRealm;
        }

        JsRealm realm = engine.CreateRealm(r => r.DefineInterface(new JsInterfaceDefinition("Window", new JsBrand("Window")) { IsGlobal = true }).NewObject(new object()));
        realm.SetGlobalThisValue(realm.NewWindowProxy(realm.Global));
        return realm;
    }

    private static string Run(JsRealm realm, string source) => realm.Engine.ToDisplayString(realm.Evaluate(source, "t.js", Ct));

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ASiteFollowsEachChangeOfTheBinding(bool window, bool compileAtOnce)
    {
        JsRealm realm = Realm(window, compileAtOnce);
        Run(realm, "var x = 0, me = this, seen; function sloppy(v) { x = v; } function strict(v) { 'use strict'; x = v; }" +
            " function y(v) { z = v; } function ys(v) { 'use strict'; z = v; }" +
            " function fails(f) { try { f(9); return 'ok'; } catch (e) { return e.constructor.name; } }");
        Assert.Equal("3,3", Run(realm, "sloppy(1); sloppy(2); strict(3); strict(3); String([x, me.x])"));
        Assert.Equal("1,2,3", Run(realm, "z = 0; y(1); var a = z; y(1); y(2); var b = z; ys(3); ys(3); String([a, b, z])"));
        Assert.Equal("3,ReferenceError,9", Run(realm, "var before = z; delete me.z; var r = fails(ys); y(9); String([before, r, z])"));
        Assert.Equal("3,ok,TypeError", Run(realm, "Object.defineProperty(me, 'z', { value: 3, writable: false, configurable: true }); y(5); String([z, fails(y), fails(ys)])"));
        Assert.Equal("6,6,9", Run(realm, "Object.defineProperty(me, 'z', { get() { return seen; }, set(v) { seen = v; }, configurable: true }); y(6); var c = seen; ys(6); var d = seen; fails(ys); String([c, d, seen])"));
        // A later script's lexical binding shadows the property the sites knew.
        Assert.Equal("100,7,100", Run(realm, "let z = 100; var e = z; y(7); var f = z; z = 100; String([e, f, z])"));
        Assert.Equal("1,8", Run(realm, "let w = 1; function setW(v) { w = v; } var g = w; setW(8); setW(8); String([g, w])"));
        Assert.Equal("TypeError,2", Run(realm, "const k = 2; function setK(v) { k = v; } String([fails(setK), k])"));
        // A copy of the global object keeps what it copied.
        Assert.Equal("3,4", Run(realm, "sloppy(3); sloppy(3); var copy = { ...me }; sloppy(4); String([copy.x, x])"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AGuardPlacedLaterIsAskedAboutTheNextWrite(bool compileAtOnce)
    {
        JsRealm realm = Realm(window: false, compileAtOnce);
        Run(realm, "var x = 0; function set(v) { x = v; } set(1); set(2); set(3)");
        int asked = 0;
        realm.GuardObject(realm.Global, _ => asked++);
        Assert.Equal("5", Run(realm, "set(4); set(5); String(x)"));
        Assert.True(asked >= 2, $"asked {asked} times");
    }
}
