using RecursiveAI.OneEcma;

namespace OneEcma.Tests;

/// <summary>Reads of platform objects that are answered from what the interface remembers, past what the table or one site holds.</summary>
public sealed class MemberCacheTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const int Members = 700;

    private static (ScriptEngine Engine, JsInterface Leaf) Make(bool compiled)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = compiled, CompileThreshold = compiled ? 1 : 0 });
        JsInterface Define(string name, JsInterface? parent)
            => engine.MainRealm.DefineInterface(new JsInterfaceDefinition(name, new JsBrand(name, parent?.Brand)) { Parent = parent });
        JsInterface root = Define("Node", null);
        for (int i = 0; i < Members; i++)
        {
            int n = i;
            root.Attribute("a" + i, _ => JsValue.FromNumber(n));
        }

        var leaves = new List<JsInterface>();
        for (int i = 0; i < 6; i++)
        {
            JsInterface leaf = Define("Leaf" + i, root);
            leaves.Add(leaf);
            engine.MainRealm.DefineData(engine.MainRealm.Global, "n" + i, JsValue.FromObject(leaf.NewObject(new object())));
        }

        return (engine, leaves[0]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MoreNamesThanTheTableHoldsAreAllReadRight(bool compiled)
    {
        (ScriptEngine engine, JsInterface leaf) = Make(compiled);
        string result = engine.Evaluate(
            $$"""
            let wrong = 0;
            for (let round = 0; round < 4; round++)
                for (let i = 0; i < {{Members}}; i++) {
                    if (n0['a' + i] !== i) wrong++;
                    if (n0['none' + i] !== undefined) wrong++;
                }
            String(wrong)
            """,
            "t.js",
            Ct).ToString();
        Assert.Equal("0", result);
        Assert.InRange(leaf.Members.Count, 1, MemberCache.MaxEntries);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASiteWithMoreShapesThanItRecordsFollowsEveryChange(bool compiled)
    {
        (ScriptEngine engine, _) = Make(compiled);
        string result = engine.Evaluate(
            """
            const all = [n0, n1, n2, n3, n4, n5];
            for (let i = 1; i < 6; i++) for (let j = 0; j < i; j++) all[i]['own' + j] = j;
            const read = e => e.a1 + ':' + e.later + ':' + e['a2'] + ':' + e['later'];
            const each = () => { let last; for (let i = 0; i < 200; i++) last = all.map(read); return [...new Set(last)].join() };
            const out = [each()];
            Node.prototype.later = 'node'; out.push(each());
            Leaf3.prototype.later = 'leaf'; out.push(each());
            all[4].later = 'own'; out.push(each());
            delete Node.prototype.later; out.push(each());
            Object.setPrototypeOf(all[5], { __proto__: Node.prototype, later: 'moved' }); out.push(read(all[5]));
            Object.defineProperty(Node.prototype, 'a1', { get: () => 'new', configurable: true }); out.push(each());
            out.join(' | ')
            """,
            "t.js",
            Ct).ToString();
        Assert.Equal(
            "1:undefined:2:undefined | 1:node:2:node | 1:node:2:node,1:leaf:2:leaf | 1:node:2:node,1:leaf:2:leaf,1:own:2:own"
            + " | 1:undefined:2:undefined,1:leaf:2:leaf,1:own:2:own | 1:moved:2:moved | new:undefined:2:undefined,new:leaf:2:leaf,new:own:2:own,new:moved:2:moved",
            result);
    }

    [Fact]
    public void NamesThatShareABucketAreAllReadRight()
    {
        (ScriptEngine engine, JsInterface leaf) = Make(compiled: false);
        // Length, first, middle and last character are the same in all of these.
        string result = engine.Evaluate(
            """
            let wrong = 0;
            const names = [];
            for (let i = 0; i < 64; i++) names.push('x' + String(i).padStart(3, '0') + 'MM' + String(i).padStart(3, '0') + 'x');
            for (let round = 0; round < 3; round++) for (const n of names) if (n0[n] !== undefined) wrong++;
            Node.prototype[names[5]] = 'there';
            for (const n of names) if (n0[n] !== (n === names[5] ? 'there' : undefined)) wrong++;
            String(wrong)
            """,
            "t.js",
            Ct).ToString();
        Assert.Equal("0", result);
        Assert.InRange(leaf.Members.Count, 1, 64);
    }

    private sealed class Named : JsLegacyPlatformHandler
    {
        internal readonly List<string> Asked = [];

        public override bool SupportsIndexed => true;
        public override bool SupportsNamed => true;
        public override uint IndexedLength(JsHostObject self) => 0;
        public override bool TryGetIndexed(JsHostObject self, uint index, out JsValue value)
        {
            value = default;
            return false;
        }

        public override bool TryGetNamed(JsHostObject self, string name, out JsValue value)
        {
            Asked.Add(name);
            value = JsValue.FromString("named " + name);
            return name is "item" or "later";
        }

        public override void GetSupportedNames(JsHostObject self, List<string> names) => names.AddRange(["item", "later"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AMemberRememberedOnANamedCollectionFollowsNamedPropertyVisibility(bool compiled)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = compiled, CompileThreshold = compiled ? 1 : 0 });
        var handler = new Named();
        JsInterface list = engine.MainRealm.DefineInterface(new JsInterfaceDefinition("List", new JsBrand("List")) { LegacyHandler = handler });
        list.Operation("item", 1, (_, _) => JsValue.FromNumber(1));
        list.Operation("size", 0, (_, _) => JsValue.FromNumber(1));
        engine.MainRealm.DefineData(engine.MainRealm.Global, "list", JsValue.FromObject(list.NewObject(new object())));
        string result = engine.Evaluate(
            """
            const read = () => [typeof list.item, typeof list['size'], list.later, list['later']].join();
            const each = () => { let last; for (let i = 0; i < 100; i++) last = read(); return last };
            const out = [each()];
            List.prototype.later = 'member'; out.push(each());
            delete List.prototype.later; out.push(each());
            Object.prototype.later = 'deep'; out.push(each());
            delete Object.prototype.later;
            Object.defineProperty(list, 'size', { value: 'own', configurable: true }); out.push(each());
            delete list.size; out.push(each());
            out.join(' | ')
            """,
            "t.js",
            Ct).ToString();
        Assert.Equal(
            "function,function,named later,named later | function,function,member,member | function,function,named later,named later"
            + " | function,function,deep,deep | function,string,named later,named later | function,function,named later,named later",
            result);
        // A name the interface has never costs a call of the named getter.
        Assert.DoesNotContain("item", handler.Asked);
    }

    [Fact]
    public void ARememberedReadCostsTheFuelTheFirstReadCost()
    {
        var engine = new ScriptEngine();
        JsInterface list = engine.MainRealm.DefineInterface(new JsInterfaceDefinition("List", new JsBrand("List")) { LegacyHandler = new Named() });
        list.Operation("item", 1, (_, _) => JsValue.FromNumber(1));
        engine.MainRealm.DefineData(engine.MainRealm.Global, "list", JsValue.FromObject(list.NewObject(new object())));
        engine.Evaluate("function read(k) { for (let i = 0; i < 10; i++) { list.item; list[k] } }", "t.js", Ct);
        long Cost()
        {
            long before = engine.AgentInternal.Fuel;
            engine.Evaluate("read('item')", "t.js", Ct);
            return before - engine.AgentInternal.Fuel;
        }

        list.Members.Clear();
        long cold = Cost();
        Assert.True(list.Members.Count > 0);
        Assert.Equal(cold, Cost());
    }
}
