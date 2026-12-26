namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Interface prototypes and constants keep their members in dictionaries until use makes shapes worth their memory.
/// What script sees must not tell.
/// </summary>
public class HostMemberStorageTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly JsBrand Base = new("Base");
    private static readonly JsBrand Derived = new("Derived", Base);

    private sealed class Box
    {
        internal int Value;
    }

    private static ScriptEngine Engine(bool compiled = false) => new(new ScriptEngineOptions
    {
        CompileHotCode = compiled,
        CompileThreshold = compiled ? 1 : 0,
        Configure = e => Define(e.MainRealm),
    });

    private static void Define(JsRealm r)
    {
        JsInterface b = r.DefineInterface(new JsInterfaceDefinition("Base", Base));
        b.Constant("ONE", JsValue.FromNumber(1));
        b.Constant("TWO", JsValue.FromNumber(2));
        b.Operation("get", 0, (self, _) => JsValue.FromNumber(((Box)self.Target).Value));
        b.Operation("add", 1, (self, args) => JsValue.FromNumber(((Box)self.Target).Value += (int)args[0].AsNumber));
        b.Attribute("value", self => JsValue.FromNumber(((Box)self.Target).Value));

        // Defined a second time: the later definition wins and keeps the earlier one's place.
        b.Operation("twice", 0, (_, _) => JsValue.FromNumber(1));
        b.Operation("last", 0, (_, _) => default);
        b.Operation("twice", 0, (_, _) => JsValue.FromNumber(2));
        JsInterface d = r.DefineInterface(new JsInterfaceDefinition("Derived", Derived) { Parent = b });
        d.Operation("own", 0, (_, _) => JsValue.FromString("own"));
        d.PairIterable(Pairs);
        d.Attribute("late", _ => JsValue.FromString("late"));
        r.DefineData(r.Global, "x", JsValue.FromObject(d.NewObject(new Box { Value = 5 })));
    }

    private static bool Pairs(JsHostObject self, int index, out JsValue key, out JsValue value)
    {
        key = value = JsValue.FromNumber(((Box)self.Target).Value);
        return index == 0;
    }

    private static string Run(ScriptEngine engine, string script) => engine.ToDisplayString(engine.Evaluate(script, "t.js", Ct));

    [Theory]
    [InlineData("Reflect.ownKeys(Base.prototype).map(String).join()", "constructor,ONE,TWO,get,add,value,twice,last,Symbol(Symbol.toStringTag)")]
    [InlineData("Object.keys(Base).join() + ';' + Base.TWO + x.ONE", "ONE,TWO;21")]
    [InlineData("const k = []; for (const n in x) k.push(n); k.join()", "own,entries,keys,values,forEach,late,ONE,TWO,get,add,value,twice,last")]
    [InlineData("x.twice() + ',' + x.own() + ',' + x.value + ',' + x.late + ',' + [...x].join(';')", "2,own,5,late,5,5")]
    [InlineData("const d = Object.getOwnPropertyDescriptor(Base.prototype, 'get'); [d.writable, d.enumerable, d.configurable, d.value.name, d.value.length, d.value === x.get]", "true,true,true,get,0,true")]
    [InlineData("const d = Object.getOwnPropertyDescriptor(Base.prototype, 'ONE'); [d.writable, d.enumerable, d.configurable]", "false,true,false")]
    [InlineData("String(Base.prototype.add)", "function add() { [native code] }")]
    [InlineData("'add' in x && !('nothing' in x) && x.nothing === undefined && x instanceof Base", "true")]
    public void MembersAreOrdinaryProperties(string script, string expected) => Assert.Equal(expected, Run(Engine(), script));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SitesFollowChangesBeforeAndAfterAnObjectIsFinished(bool compiled)
    {
        // The member is looked up often enough to finish the prototype, then redefined, shadowed and deleted under the same sites.
        const string Script = """
            const read = () => x.get(), absent = () => x.extra;
            let out = [absent()];
            Base.prototype.extra = 'e';
            out.push(absent());
            for (let i = 0; i < 200; i++) x.add(0), read();
            out.push(read(), absent());
            Base.prototype.get = () => 'changed';
            out.push(read());
            delete Base.prototype.get;
            try { read(); } catch (e) { out.push(e.message); }
            out.join('|')
            """;
        Assert.Equal("|e|5|e|changed|x.get is not a function", Run(Engine(compiled), Script));
    }

    [Fact]
    public void AnUntouchedPrototypeSeesAScriptsOwnDefinitions()
        => Assert.Equal("6,7,false", Run(Engine(), "Object.defineProperty(Base.prototype, 'get', { value: () => 6 }); Base.prototype.fresh = 7; [x.get(), x.fresh, delete Base.ONE]"));

    [Fact]
    public void AnOperationKeepsItsNameInReportsAndInTheLog()
    {
        ScriptEngine engine = Engine();
        var thrown = Assert.Throws<JsException>(() => engine.Evaluate("x.add.call({}, 1)", "t.js", Ct));
        Assert.Contains("Illegal invocation", thrown.Message, StringComparison.Ordinal);
        Assert.Equal("5,8", Run(engine, "[x.get(), x.add(3)]"));
        ReplayResult replay = ScriptEngine.Replay(RecordLog.FromArray(engine.RecordLog.ToArray()), new ReplayOptions
        {
            Configure = e => Define(e.MainRealm),
        }, Ct);
        Assert.Null(replay.Divergence);
        Assert.Null(replay.Exception);
    }

    [Fact]
    public void RealmsKeepTheirOwnMembers()
    {
        var engine = new ScriptEngine();
        JsRealm one = engine.CreateRealm(), two = engine.CreateRealm();
        Define(one);
        Define(two);
        one.Evaluate("Base.prototype.get = () => 'one'", "one.js", Ct);
        Assert.Equal("5", engine.ToDisplayString(two.Evaluate("x.get()", "two.js", Ct)));
        engine.MainRealm.DefineData(engine.MainRealm.Global, "other", JsValue.FromObject(two.Global));
        Assert.Equal("false,function", Run(engine, "var y = other.x; [y instanceof Object, typeof other.Base.prototype.add]"));
        engine.ReleaseRealm(one);
        Assert.Equal("5", engine.ToDisplayString(two.Evaluate("x.get()", "two.js", Ct)));
    }

    // Node, Element, HTMLElement, HTMLDivElement: what script reads on a div is mostly four prototypes up, and the three in between are
    // only ever looked through.
    private static readonly JsBrand NodeBrand = new("Node");
    private static readonly JsBrand ElementBrand = new("Element", NodeBrand);
    private static readonly JsBrand HtmlBrand = new("HTMLElement", ElementBrand);
    private static readonly JsBrand DivBrand = new("HTMLDivElement", HtmlBrand);

    private static JsInterface[] Chain(JsRealm r)
    {
        var chain = new List<JsInterface>();
        foreach (JsBrand brand in new[] { NodeBrand, ElementBrand, HtmlBrand, DivBrand })
        {
            JsInterface made = r.DefineInterface(new JsInterfaceDefinition(brand.Name, brand) { Parent = chain.LastOrDefault() });
            made.Operation("at" + brand.Name, 0, (_, _) => JsValue.FromString(brand.Name));
            chain.Add(made);
        }

        chain[0].Operation("append", 1, (_, args) => args[0]);
        chain[0].Attribute("first", self => JsValue.FromNumber(((Box)self.Target).Value), (self, v) => ((Box)self.Target).Value = (int)v.AsNumber);
        r.DefineData(r.Global, "div", JsValue.FromObject(chain[3].NewObject(new Box { Value = 1 })));
        return [.. chain];
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AReadAndASetterThroughPrototypesOnlyLookedThroughAreRemembered(bool compiled)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = compiled, CompileThreshold = compiled ? 1 : 0 });
        JsInterface[] chain = Chain(engine.MainRealm);
        var functions = (JsObject)engine.Evaluate("""
            const read = d => [d.append, d.first, d.nothing], write = d => { d.first = 2 };
            for (let i = 0; i < 100; i++) { read(div); write(div) }
            [read, write]
            """, "t.js", Ct).Ref!;

        static ChainHit[] Hits(JsValue function) => [.. ((ScriptFunction)function.Ref!).Code.Caches.Select(c => c?.Chain).OfType<ChainHit>()];
        ChainHit[] reads = Hits(engine.MainRealm.Get(functions, "0"));
        Assert.Equal(2, reads.Count(h => h.Found));
        Assert.Single(reads, h => !h.Found);
        Assert.Single(Hits(engine.MainRealm.Get(functions, "1")), h => h.Found && h.IsAccessor);

        // Which leaves the prototypes in between as they were: nothing made them worth their shapes.
        Assert.All(chain[1..], i => Assert.True(i.Prototype.Lazy));
    }

    [Fact]
    public void TheHostsOwnReadsThroughSuchPrototypesAreRememberedAndFollowChanges()
    {
        var engine = new ScriptEngine();
        JsRealm r = engine.MainRealm;
        JsInterface[] chain = Chain(r);
        var div = (JsObject)r.Get(r.Global, "div").Ref!;
        JsValue append = r.Get(div, "append");
        Assert.Equal(append, r.Get(div, "append"));
        Assert.True(chain[3].Members.Count > 0);

        // The host adds to a prototype in between, which grows where it is.
        chain[1].Operation("append", 0, (_, _) => default);
        Assert.NotEqual(append, r.Get(div, "append"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RememberedReadsFollowEveryChangeOnTheWay(bool compiled)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = compiled, CompileThreshold = compiled ? 1 : 0 });
        Chain(engine.MainRealm);
        const string Script = """
            const read = () => div.append, value = () => div.first, write = v => { div.first = v };
            const hot = () => { for (let i = 0; i < 100; i++) { read(); value(); write(1) } };
            const out = [];
            hot(); HTMLElement.prototype.append = 'added'; out.push(read());
            hot(); delete HTMLElement.prototype.append; out.push(typeof read());
            hot(); Object.defineProperty(Element.prototype, 'first', { get: () => 'shadow', set: v => out.push('set ' + v), configurable: true });
            write(3); out.push(value());
            delete Element.prototype.first;
            hot(); Node.prototype.append = 'replaced'; out.push(read());
            hot(); Object.setPrototypeOf(HTMLElement.prototype, { first: 'other' }); out.push(value(), read());
            out.join('|')
            """;
        Assert.Equal("added|function|set 3|shadow|replaced|other|", Run(engine, Script));
    }

    private static readonly JsBrand Sized = new("Sized");
    private static readonly JsBrand Leaf = new("Leaf", Sized);

    private static void Lengths(JsRealm r)
    {
        JsInterface s = r.DefineInterface(new JsInterfaceDefinition("Sized", Sized));
        s.Attribute("length", _ => JsValue.FromNumber(7));
        JsInterface l = r.DefineInterface(new JsInterfaceDefinition("Leaf", Leaf) { Parent = s });
        r.DefineData(r.Global, "leaf", JsValue.FromObject(l.NewObject(new object())));
    }

    [Theory]
    [InlineData("Object.setPrototypeOf(Array.prototype, Sized.prototype); Object.setPrototypeOf(Leaf.prototype, Array.prototype)", "length", "0")]
    [InlineData("const a = [1, 2]; Object.setPrototypeOf(a, Sized.prototype); Object.setPrototypeOf(Leaf.prototype, a)", "length", "2")]
    [InlineData("const s = new String('abc'); Object.setPrototypeOf(s, Sized.prototype); Object.setPrototypeOf(Leaf.prototype, s)", "length", "3")]
    [InlineData("function f(a, b, c, d) {} Object.setPrototypeOf(f, Sized.prototype); Object.setPrototypeOf(Leaf.prototype, f)", "length", "4")]
    [InlineData("const a = [5]; Object.setPrototypeOf(a, Sized.prototype); Object.setPrototypeOf(Leaf.prototype, a); Sized.prototype[0] = 'no'", "0", "5")]
    public void AReadOfAPlatformObjectAsksEveryKindOfObjectOnTheWay(string setUp, string name, string expected)
    {
        foreach (int threshold in new[] { 0, 1, 3 })
        {
            var engine = new ScriptEngine(new ScriptEngineOptions
            {
                CompileHotCode = threshold > 0,
                CompileThreshold = threshold,
                Configure = e => Lengths(e.MainRealm),
            });
            string script = setUp + $";const read = () => leaf['{name}'], dotted = () => leaf.length, out = [];"
                + "for (let i = 0; i < 100; i++) out.push(String(read())"
                + (name == "length" ? ", String(dotted())" : string.Empty) + "); [...new Set(out)].join()";
            Assert.Equal(expected, Run(engine, script));
        }
    }
}
