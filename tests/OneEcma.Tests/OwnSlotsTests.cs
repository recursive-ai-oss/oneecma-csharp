namespace RecursiveAI.OneEcma.Tests;

/// <summary>Spread, Object.assign, keys, values and entries read ordinary objects from their layout; a script cannot tell.</summary>
public sealed class OwnSlotsTests
{
    private const string Source = "var s = Symbol('s'); var o = { b: 1, a: 2, [s]: 3 }; Object.defineProperty(o, 'h', { value: 4, enumerable: false }); o.z = 5; ";

    [Theory]
    [InlineData(Source + "var c = { ...o }; [Object.keys(c), c[s], 'h' in c].join('|')", "b,a,z|3|false")]
    [InlineData(Source + "var c = Object.assign({ z: 0 }, o); [Object.keys(c), c[s], c.z].join('|')", "z,b,a|3|5")]
    [InlineData(Source + "[Object.keys(o), Object.values(o), Object.entries(o)].join('|')", "b,a,z|1,2,5|b,1,a,2,z,5")]
    [InlineData("var o = { a: 1, get b() { o.c = 9; return 2; }, c: 3 }; var c = { ...o }; JSON.stringify([c, Object.keys(c)])", "[{\"a\":1,\"b\":2,\"c\":9},[\"a\",\"b\",\"c\"]]")]
    [InlineData("var o = { a: 1, b: 2, c: 3 }; var t = { set a(v) { o.b = 20; delete o.c; } }; Object.assign(t, o); [t.b, 'c' in t].join()", "20,false")]
    [InlineData("var o = { a: 1, get b() { delete o.c; return 2; }, c: 3 }; JSON.stringify([Object.values(o), Object.keys(o)])", "[[1,2],[\"a\",\"b\"]]")]
    [InlineData("JSON.stringify({ ...{ x: 1, 2: 'two', 1: 'one' }, ...'ab' })", "{\"0\":\"a\",\"1\":\"b\",\"2\":\"two\",\"x\":1}")]
    public void BehavesAsBefore(string source, string expected) =>
        Assert.Equal(expected, new ScriptEngine().Evaluate(source, cancellationToken: TestContext.Current.CancellationToken).AsString);
}
