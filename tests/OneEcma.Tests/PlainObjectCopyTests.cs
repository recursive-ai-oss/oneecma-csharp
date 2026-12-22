namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// <c>for-in</c>, <c>Object.keys</c>, <c>Object.assign</c> and spread take the keys of a plain object from its shape. Each case changes
/// something that must make them ask the object again, or checks what a copy may share with its source.
/// </summary>
public class PlainObjectCopyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("var o = { a: 1, b: 2, c: 3 }, out = []; for (var k in o) { out.push(k); delete o.b; o.d = 4; } out.join()", "a,c")]
    [InlineData("var o = { a: 1, b: 2, c: 3 }, out = []; for (var k in o) { out.push(k); Object.defineProperty(o, 'c', { enumerable: false }); } out.join()", "a,b")]
    [InlineData("var o = Object.create({ b: 'p', z: 1 }); o.a = 1; o.b = 2; var out = []; for (var k in o) out.push(k); out.join()", "a,b,z")]
    [InlineData("var o = Object.create({ b: 'p', z: 1 }); o.a = 1; o.b = 2; var out = []; for (var k in o) { out.push(k); delete o.b; } out.join()", "a,b,z")]
    [InlineData("var o = { b: 1, a: 2, [Symbol('s')]: 3, 2: 4, 1: 5 }; var out = []; for (var k in o) out.push(k); [out.join(), Object.keys(o).join()].join('|')", "1,2,b,a|1,2,b,a")]
    [InlineData("var o = { a: 1, b: 2 }; JSON.stringify([Object.keys(o), Object.values(o), Object.entries(o), Object.getOwnPropertyNames(o), Object.keys({})])", "[[\"a\",\"b\"],[1,2],[[\"a\",1],[\"b\",2]],[\"a\",\"b\"],[]]")]
    [InlineData("var s = { a: 1, b: 2 }; var t = { set a(v) { s.b = 'changed'; s.c = 3; } }; Object.assign(t, s); [t.b, t.c].join()", "changed,")]
    [InlineData("var s = { a: 1, b: 2 }; var t = { set a(v) { delete s.b; } }; Object.assign(t, s); String('b' in t)", "false")]
    [InlineData("var t = Object.freeze({ a: 0 }); try { Object.assign(t, { a: 1 }); 'no' } catch (e) { e.constructor.name }", "TypeError")]
    [InlineData("var got; var P = { set a(v) { got = v; } }; var t = Object.create(P); Object.assign(t, { a: 1, b: 2 }); [got, Object.keys(t).join()].join()", "1,b")]
    [InlineData("var seen; Object.defineProperty(Object.prototype, 'q', { set(v) { seen = v; }, configurable: true }); var s = { ...JSON.parse('{\"q\":1}') }; var t = Object.assign({}, s); [seen, Object.keys(s).join(), Object.keys(t).length].join()", "1,q,0")]
    // A spread copy is its own object: writing to either side leaves the other alone.
    [InlineData("var s = { a: 1, b: 2, c: 3, d: 4, e: 5 }; var c = { ...s }; c.a = 'c'; c.f = 6; s.b = 's'; s.g = 7; JSON.stringify([s, c])", "[{\"a\":1,\"b\":\"s\",\"c\":3,\"d\":4,\"e\":5,\"g\":7},{\"a\":\"c\",\"b\":2,\"c\":3,\"d\":4,\"e\":5,\"f\":6}]")]
    [InlineData("var s = { a: 1, b: 2 }; var c = { z: 0, ...s, a: 'last', ...s }; var { a, ...rest } = c; JSON.stringify([c, rest])", "[{\"z\":0,\"a\":1,\"b\":2},{\"z\":0,\"b\":2}]")]
    [InlineData("var s = Object.create(null); s.x = 1; var c = { ...s }; String(Object.getPrototypeOf(c) === Object.prototype && c.x)", "1")]
    public void CopiesAndEnumeration(string source, string expected)
    {
        var e = new ScriptEngine();
        Assert.Equal(expected, e.ToDisplayString(e.Evaluate(source, "t.js", Ct)));
    }

    [Fact]
    public void AssigningIntoAnEmptyObjectAllocatesItsSlotsOnce()
    {
        var engine = new ScriptEngine();
        var o = (JsObject)engine.Evaluate("var s = {a:1,b:2,c:3,d:4,e:5,f:6,g:7,h:8,i:9}; var t = Object.assign({}, s); t", cancellationToken: TestContext.Current.CancellationToken).AsObject!;
        Assert.Equal(9, o.Slots.Length);
        Assert.Equal("a1b2c3d4e5f6g7h8i9z0", engine.Evaluate("t.z = 0; Object.entries(t).flat().join('')", cancellationToken: TestContext.Current.CancellationToken).AsString);
    }
}
