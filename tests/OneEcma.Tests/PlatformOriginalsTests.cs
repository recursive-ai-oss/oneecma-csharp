namespace RecursiveAI.OneEcma.Tests;

/// <summary>An interface declared after script has changed the built-ins still takes the functions the realm was made with.</summary>
public sealed class PlatformOriginalsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public enum Change
    {
        Value,
        Getter,
        ThrowingGetter,
        Delete,
    }

    public static TheoryData<string, string, Change> Members()
    {
        var data = new TheoryData<string, string, Change>();
        foreach ((string owner, string names) in new[]
        {
            ("Array", "entries keys values forEach"),
            ("Map", "size entries keys values forEach has get set delete clear"),
            ("Set", "size entries values forEach has add delete clear"),
        })
        {
            foreach (string name in names.Split(' '))
            {
                foreach (Change change in Enum.GetValues<Change>())
                {
                    data.Add(owner, name, change);
                }
            }
        }

        return data;
    }

    private static void Declare(ScriptEngine engine, string owner)
    {
        JsInterface list = engine.MainRealm.DefineInterface(new JsInterfaceDefinition("List", new JsBrand("List")));
        var backing = new Dictionary<object, JsObject>();
        JsObject Backing(JsHostObject self) => backing.TryGetValue(self.Target, out JsObject? o) ? o : backing[self.Target] = owner == "Map" ? list.NewBackingMap() : list.NewBackingSet();
        switch (owner)
        {
            case "Array":
                list.ValueIterable();
                break;
            case "Map":
                list.Maplike(Backing);
                break;
            default:
                list.Setlike(Backing);
                break;
        }

        object target = new();
        engine.MainRealm.DefineData(engine.Global, "list", JsValue.FromObject(list.NewObject(target)));
    }

    // Uses every member of the interface.
    private static string Use(string owner) => owner switch
    {
        "Array" => """
            const like = { length: 2, 0: 'a', 1: 'b' }, p = List.prototype, seen = [];
            p.forEach.call(like, v => seen.push(v));
            [seen.join(''), [...p.keys.call(like)].join(''), [...p.values.call(like)].join(''), [...p.entries.call(like)].join('')].join()
            """,
        "Map" => """
            list.set('k', 1).set('l', 2); const seen = []; list.forEach(v => seen.push(v));
            [list.size, list.get('k'), list.has('k'), seen.join(''), [...list.keys()].join(''), [...list.values()].join(''), [...list.entries()].join(''), list.delete('k'), (list.clear(), list.size)].join()
            """,
        _ => """
            list.add('k').add('l'); const seen = []; list.forEach(v => seen.push(v));
            [list.size, list.has('k'), seen.join(''), [...list.keys()].join(''), [...list.values()].join(''), [...list.entries()].join(''), list.delete('k'), (list.clear(), list.size)].join()
            """,
    };

    private static string Used(string owner) => owner switch
    {
        "Array" => "ab,01,ab,0,a1,b",
        "Map" => "2,1,true,12,kl,12,k,1l,2,true,0",
        _ => "2,true,kl,kl,kl,k,kl,l,true,0",
    };

    [Theory]
    [MemberData(nameof(Members))]
    public void AChangedBuiltInIsNotTaken(string owner, string name, Change change)
    {
        var engine = new ScriptEngine();
        string redefine = change switch
        {
            Change.Value => $"Object.defineProperty(P, '{name}', {{ value: () => 'page', configurable: true }});",
            Change.Getter => $"Object.defineProperty(P, '{name}', {{ get() {{ ran++; return () => 'page'; }}, configurable: true }});",
            Change.ThrowingGetter => $"Object.defineProperty(P, '{name}', {{ get() {{ ran++; throw new Error('page'); }}, configurable: true }});",
            _ => $"delete P['{name}']; Object.defineProperty(Object.prototype, '{name}', {{ get() {{ ran++; throw new Error('page'); }}, configurable: true }});",
        };
        engine.Evaluate($"var ran = 0; const P = {owner}.prototype; const own = Object.getOwnPropertyDescriptor(P, '{name}'); " + redefine, cancellationToken: Ct);

        Declare(engine, owner);

        // The page's members are undone before the interface is used, which its own code may rely on.
        engine.Evaluate($"delete Object.prototype['{name}']; Object.defineProperty(P, '{name}', own);", cancellationToken: Ct);
        Assert.Equal("0", engine.Evaluate("String(ran)", cancellationToken: Ct).ToString());
        Assert.Equal(Used(owner), engine.Evaluate(Use(owner), cancellationToken: Ct).ToString());
        if (owner == "Array")
        {
            Assert.Equal("true", engine.Evaluate($"String(List.prototype['{name}'] === own.value)", cancellationToken: Ct).ToString());
        }
    }

    // As above, with the page's member still in place and no script holding the original.
    [Theory]
    [InlineData("Array", "forEach")]
    [InlineData("Map", "get")]
    [InlineData("Set", "has")]
    public void AnOriginalNoScriptEverSawStillWorks(string owner, string name)
    {
        // Assigned in the ways script has: by name, by a computed name and through Reflect.
        string prototype = owner + ".prototype";
        foreach (string write in (string[])[$"{prototype}.{name} = f", $"{prototype}['{name}'] = f", $"Reflect.set({prototype}, '{name}', f)"])
        {
            AssertStillWorks(owner, write);
        }
    }

    private static void AssertStillWorks(string owner, string write)
    {
        var engine = new ScriptEngine();
        engine.Evaluate("const f = () => 'page'; " + write, cancellationToken: Ct);

        Declare(engine, owner);

        Assert.Equal(Used(owner), engine.Evaluate(Use(owner), cancellationToken: Ct).ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheFunctionsOfAnUntouchedRealmAreTheArrayOnes(bool warm)
    {
        var engine = new ScriptEngine();
        if (warm)
        {
            engine.Evaluate("for (let i = 0; i < 100; i++) [].forEach(x => x);", cancellationToken: Ct);
        }

        Declare(engine, "Array");

        const string Same = "['entries', 'keys', 'values', 'forEach'].every(n => List.prototype[n] === Array.prototype[n]) && List.prototype[Symbol.iterator] === Array.prototype.values";
        Assert.Equal("true", engine.Evaluate("String(" + Same + ")", cancellationToken: Ct).ToString());
    }

    [Fact]
    public void AWellKnownSymbolIsReadWithoutRunningScript()
    {
        var engine = new ScriptEngine();
        engine.Evaluate("const iterator = Symbol.iterator; Object.defineProperty(globalThis, 'Symbol', { get() { throw new Error('page'); } })", cancellationToken: Ct);

        JsValue symbol = engine.MainRealm.WellKnownSymbol("iterator");

        engine.MainRealm.DefineData(engine.Global, "got", symbol);
        Assert.Equal("true", engine.Evaluate("String(got === iterator)", cancellationToken: Ct).ToString());
    }

    // Bounding wrapper chains marks objects in the byte that also watches writes: the two must not be taken for each other.
    [Theory]
    [InlineData("const a = []; a.x = 1")]
    [InlineData("Array.prototype.x = 1")]
    [InlineData("Object.setPrototypeOf(Map.prototype, {})")]
    [InlineData("new WeakMap().set(Set.prototype, 1)")]
    public void AWatchedWriteIsNotTakenForAWrapperChange(string script)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { BoundWrapperChains = true } });

        Assert.Equal("11", engine.Evaluate(script + "; String(11)", cancellationToken: Ct).ToString());
    }
}
