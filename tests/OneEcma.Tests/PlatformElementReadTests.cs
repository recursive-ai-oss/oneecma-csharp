using Xunit;

namespace RecursiveAI.OneEcma.Tests;

// The array methods read a platform object's elements from its indexed getter directly when nothing is recorded.
public sealed class PlatformElementReadTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Sparse : JsLegacyPlatformHandler
    {
        public int Calls;

        public override bool SupportsIndexed => true;

        public override uint IndexedLength(JsHostObject self) => 4;

        public override bool IsSupportedIndex(JsHostObject self, uint index) => index is 0 or 1 or 3;

        public override bool TryGetIndexed(JsHostObject self, uint index, out JsValue value)
        {
            Calls++;
            value = JsValue.FromString("i" + index);
            return index is 0 or 1 or 3;
        }
    }

    private static (ScriptEngine Engine, Sparse Handler) Create(bool recorded)
    {
        var engine = new ScriptEngine(new ScriptEngineOptions { ExplainErrors = false });
        if (!recorded)
        {
            engine.RecordLog.NotReplayableReason = "not recorded in this test";
        }

        var handler = new Sparse();
        JsInterface list = engine.MainRealm.DefineInterface(new JsInterfaceDefinition("List", new JsBrand("List")) { LegacyHandler = handler });
        list.Attributes(["length"], _ => (_ => JsValue.FromNumber(4), null));
        list.ValueIterable();
        JsHostObject made = list.NewObject(new object());
        engine.DefineGlobalFunction("list", 0, (_, _) => JsValue.FromObject(made));
        engine.Evaluate("var l = list(), A = Array.prototype;", cancellationToken: Ct);
        return (engine, handler);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ArrayMethodsSeeHolesPrototypesAndTamperedMembers(bool recorded)
    {
        (ScriptEngine engine, _) = Create(recorded);
        string Run(string code) => engine.Evaluate(code, cancellationToken: Ct).ToString();

        const string Probe = "var seen = []; l.forEach((v, i) => seen.push(i + ':' + v)); [seen.join(), A.indexOf.call(l, 'i3'), A.indexOf.call(l, 'two'), A.lastIndexOf.call(l, 'i1'), A.includes.call(l, 'two'), A.reduce.call(l, (a, v) => a + v), [...l].join(), A.map.call(l, v => v).length].join(' ')";
        Assert.Equal("0:i0,1:i1,3:i3 3 -1 1 false i0i1i3 i0,i1,,i3 4", Run(Probe));

        // A hole is looked up on the prototypes, a supported index is the object's own whatever they have.
        Run("List.prototype[2] = 'two'; List.prototype[0] = 'not this'; Object.prototype[1] = 'nor this'");
        Assert.Equal("0:i0,1:i1,2:two,3:i3 3 2 1 true i0i1twoi3 i0,i1,two,i3 4", Run(Probe));

        // Own and inherited length getters that script put there are the ones called.
        Assert.Equal("-1", Run("Object.defineProperty(List.prototype, 'length', { get() { return 1 } }); A.indexOf.call(l, 'i1')"));
        Assert.Equal("1", Run("Object.defineProperty(l, 'length', { get() { return 2 }, configurable: true }); A.indexOf.call(l, 'i1')"));
        Assert.Equal("-1", Run("delete l.length; Object.setPrototypeOf(l, { get length() { return 0 } }); A.indexOf.call(l, 'i0')"));
    }

    [Theory]
    [InlineData(true, 7)]
    [InlineData(false, 5)]
    public void ASearchAsksOncePerElementWhenNothingIsRecorded(bool recorded, int calls)
    {
        (ScriptEngine engine, Sparse handler) = Create(recorded);
        handler.Calls = 0;
        engine.Evaluate("A.indexOf.call(l, 'i3')", cancellationToken: Ct);

        // Indices 0, 1 and 3 answer: once each, or recorded once for HasProperty and once for Get. Index 2 is not there, which
        // the short way has to ask again to look on the prototypes.
        Assert.Equal(calls, handler.Calls);
    }
}
