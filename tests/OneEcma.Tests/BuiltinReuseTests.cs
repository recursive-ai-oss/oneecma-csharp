namespace RecursiveAI.OneEcma.Tests;

// Spread, rest, Object.assign and join keep a key list or a text builder from one call to the next. Each of these runs one
// of them inside another, or after one that threw.
public class BuiltinReuseTests
{
    // A non-enumerable key keeps a source off the plain-object path, so its keys are listed.
    private const string Source = "const src = (o) => Object.defineProperty(o, 'hidden', { value: 0 });\n";

    [Theory]
    [InlineData("const a = src({ x: 1, get y() { return JSON.stringify({ ...src({ p: 2, q: 3 }) }); }, z: 4 }); JSON.stringify({ ...a })", """{"x":1,"y":"{\"p\":2,\"q\":3}","z":4}""")]
    [InlineData("const a = src({ x: 1, get y() { return Object.keys(Object.assign({}, src({ p: 2 }))).join(); }, z: 4 }); JSON.stringify(Object.assign({}, a))", """{"x":1,"y":"p","z":4}""")]
    [InlineData("const a = src({ x: 1, get y() { const { m, ...n } = src({ m: 1, o: 2 }); return n.o; }, z: 4 }); const { x, ...rest } = a; JSON.stringify(rest)", """{"y":2,"z":4}""")]
    [InlineData("try { ({ ...src({ get x() { throw 1; } , y: 2 }) }); } catch {} JSON.stringify({ ...src({ z: 3 }) })", """{"z":3}""")]
    [InlineData("[1, { toString: () => [2, { toString: () => [3, 4].join('+') }].join('*') }, 5].join('-')", "1-2*3+4-5")]
    [InlineData("try { [1, { toString() { throw 1; } }].join(); } catch {} [7, 8].join()", "7,8")]
    [InlineData("const long = 'x'.repeat(5000); [long, long].join('').length + [1, 2].join()", "100001,2")]
    [InlineData("[new Map([[1, 2]]).get(1), new Set([3]).has(3), new WeakMap([[Math, 4]]).get(Math), new WeakSet([Math]).has(Math)].join()", "2,true,4,true")]
    public void Result(string script, string expected) =>
        Assert.Equal(expected, new ScriptEngine().Evaluate(Source + script, cancellationToken: TestContext.Current.CancellationToken).ToString());
}
