namespace RecursiveAI.OneEcma.Tests;

/// <summary>The arrays <c>Object.keys</c> makes for objects of one shape read one store, which no write may reach.</summary>
public sealed class SharedKeyListTests
{
    [Theory]
    [InlineData("k.push('c')", "a,b,c")]
    [InlineData("k[0] = 'z'", "z,b")]
    [InlineData("k[2] = 'z'", "a,b,z")]
    [InlineData("k.pop()", "a")]
    [InlineData("k.shift()", "b")]
    [InlineData("k.unshift('z')", "z,a,b")]
    [InlineData("k.splice(0, 1, 'z')", "z,b")]
    [InlineData("k.reverse()", "b,a")]
    [InlineData("k.sort(function () { return -1 })", null)]
    [InlineData("k.fill('z')", "z,z")]
    [InlineData("k.copyWithin(0, 1)", "b,b")]
    [InlineData("k.length = 1", "a")]
    [InlineData("delete k[0]", ",b")]
    [InlineData("Object.defineProperty(k, 0, { value: 'z' })", "z,b")]
    [InlineData("Reflect.set(k, 1, 'z')", "a,z")]
    [InlineData("Array.prototype.push.call(k, 'c')", "a,b,c")]
    public void AWriteStaysWithItsArray(string write, string? written)
    {
        // Twice round, so that the calls also run as compiled code; the second round meets the store the first one made.
        foreach (int rounds in new[] { 1, 20_000 })
        {
            string source = $$"""
                function once() {
                  var o = { a: 1, b: 2 };
                  var k = Object.keys(o), other = Object.keys({ a: 3, b: 4 });
                  {{write}};
                  return [String(k), String(other), String(Object.keys(o)), String(Object.getOwnPropertyNames(o))].join('|');
                }
                var r; for (var i = 0; i < {{rounds}}; i++) r = once(); r
                """;
            string[] got = Run(source).Split('|');

            if (written is not null)
            {
                Assert.Equal(written, got[0]);
            }

            Assert.Equal(["a,b", "a,b", "a,b"], got[1..]);
        }
    }

    [Theory]
    [InlineData("var o = { a: 1 }; Object.keys(o) === Object.keys(o) ? 'same' : 'new'", "new")]
    [InlineData("var k = Object.keys({ a: 1 }); Object.freeze(k); String(Object.isFrozen(Object.keys({ a: 2 }))) + Object.isExtensible(k)", "falsefalse")]
    [InlineData("var o = {}; var r = []; for (var i = 0; i < 40; i++) { o['k' + i] = i; r = Object.keys(o); r[0] = 'z'; } Object.keys(o)[0] + r.length", "k040")]
    public void EveryCallMakesItsOwnArray(string source, string expected) => Assert.Equal(expected, Run(source));

    [Fact]
    public void TheStoreIsSharedUntilWritten()
    {
        var engine = new ScriptEngine();
        CancellationToken ct = TestContext.Current.CancellationToken;
        engine.Evaluate("var a = Object.keys({ x: 1 }), b = Object.keys({ x: 2 });", cancellationToken: ct);
        var a = (JsArray)engine.Evaluate("a", cancellationToken: ct).AsObject!;
        var b = (JsArray)engine.Evaluate("b", cancellationToken: ct).AsObject!;
        Assert.True(a.Items == b.Items);

        engine.Evaluate("a[0] = 'y'", cancellationToken: ct);

        Assert.False(a.Items == b.Items);
        Assert.Equal("x", b.Items[0].AsString);
    }

    private static string Run(string source) => new ScriptEngine().Evaluate(source, cancellationToken: TestContext.Current.CancellationToken).AsString;
}
