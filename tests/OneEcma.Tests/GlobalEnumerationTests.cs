namespace RecursiveAI.OneEcma.Tests;

/// <summary>Listing the enumerable properties of a global object makes none of its built-ins, which are not enumerable.</summary>
public sealed class GlobalEnumerationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ScriptEngine Make(bool hostGlobal) => new(new ScriptEngineOptions { CreateGlobal = hostGlobal ? r => r.NewObject() : null });

    private static string Keys(ScriptEngine engine, bool onlyEnumerable = true)
        => string.Join(",", engine.MainRealm.OwnKeys(engine.MainRealm.Global, onlyEnumerable).Select(k => k.AsString));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheListedKeysAreThoseOfTheWholeGlobalAndNoBuiltInIsMade(bool hostGlobal)
    {
        const string Script = "var b = 1; globalThis['7'] = 1; globalThis['2'] = 1; globalThis.a = 2; delete globalThis.a; globalThis.a = 3;"
            + "Object.defineProperty(globalThis, 'hidden', { value: 1 }); var c = 1;";
        ScriptEngine engine = Make(hostGlobal);
        engine.Evaluate(Script, "t.js", Ct);
        string listed = Keys(engine);
        var made = new List<PropertyKey>();
        engine.MainRealm.Inner.Global.Shape.CollectKeys(made);
        Assert.DoesNotContain(made, k => k.String is "Temporal" or "Intl" or "RegExp");
        Assert.Equal("2,7,b,c,a", listed);
        Assert.Equal(listed, engine.Evaluate("Object.keys(globalThis).join()", "t.js", Ct).AsString);

        // Listing every name makes them all, and changes nothing about the enumerable ones.
        Assert.Contains("Math", Keys(engine, onlyEnumerable: false), StringComparison.Ordinal);
        Assert.Equal(listed, Keys(engine));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ABuiltInMadeEnumerableIsListed(bool hostGlobal)
    {
        ScriptEngine engine = Make(hostGlobal);
        engine.Evaluate("var z = 1; Object.defineProperty(globalThis, 'Math', { enumerable: true });", "t.js", Ct);
        Assert.Contains("Math", Keys(engine), StringComparison.Ordinal);
        Assert.Contains("z", Keys(engine), StringComparison.Ordinal);
    }

    // A window has a print of its own, a name the engine gives only its test host.
    [Fact]
    public void AHostsOwnMemberWithABuiltInsNameMakesNoBuiltIn()
    {
        var engine = new ScriptEngine(new ScriptEngineOptions
        {
            CreateGlobal = r =>
            {
                JsObject g = r.NewObject();
                r.DefineData(g, "print", JsValue.FromNumber(1), JsAttributes.Writable | JsAttributes.Enumerable | JsAttributes.Configurable);
                return g;
            },
        });
        Assert.Equal("print", Keys(engine));
        var made = new List<PropertyKey>();
        engine.MainRealm.Inner.Global.Shape.CollectKeys(made);
        Assert.DoesNotContain(made, k => k.String is "Temporal" or "Intl" or "RegExp");
    }

    [Fact]
    public void AFreshGlobalHasNoEnumerableBuiltIn()
    {
        ScriptEngine engine = Make(false);
        engine.Evaluate("Object.getOwnPropertyNames(globalThis)", "t.js", Ct);
        var all = new List<PropertyKey>();
        engine.MainRealm.Inner.Global.OwnKeys(all);
        Assert.DoesNotContain(all, k => engine.MainRealm.Inner.Global.PeekOwnProperty(k, out PropertyDescriptor d) && d.Enumerable);
    }
}
