namespace RecursiveAI.OneEcma.Tests;

public sealed class ForInShortcutTests
{
    private static string Run(ScriptEngine e, string src) => e.ToDisplayString(e.Evaluate(src, cancellationToken: TestContext.Current.CancellationToken));

    [Fact]
    public void BuiltInPrototypeChainsTakeTheShortcutOnAFreshEngine()
    {
        var e = new ScriptEngine();
        int before = ForInState.Shortcuts;
        Assert.Equal("a,b", Run(e, "var r = []; for (var k in { a: 1, b: 2 }) r.push(k); r.join()"));
        Assert.Equal("0,1", Run(e, "var r2 = []; for (var k in [5, 6]) r2.push(k); r2.join()"));
        Assert.Equal("0,1", Run(e, "var r3 = []; for (var k in 'ab') r3.push(k); r3.join()"));
        Assert.True(ForInState.Shortcuts >= before + 3, "the walks did not take the shortcut: " + (ForInState.Shortcuts - before));
    }

    [Fact]
    public void AKeyAddedToABuiltInPrototypeIsStillSeenAndShadowingStillWorks()
    {
        var e = new ScriptEngine();
        Assert.Equal("a", Run(e, "var r = []; for (var k in { a: 1 }) r.push(k); r.join()"));
        Assert.Equal("a,zz", Run(e, "Object.prototype.zz = 1; var r4 = []; for (var k in { a: 1 }) r4.push(k); r4.join()"));
        Assert.Equal("a", Run(e, "var o = { a: 1 }; Object.defineProperty(o, 'zz', { value: 2, enumerable: false }); var r5 = []; for (var k in o) r5.push(k); r5.join()"));
        Assert.Equal("0,1,zz", Run(e, "var r6 = []; for (var k in [7, 8]) r6.push(k); r6.join()"));
        Assert.Equal("m,x,zz", Run(e, "Array.prototype.m = 1; var p = { x: 1 }; var r7 = []; for (var k in [].constructor === Array ? Object.assign(Object.create(Array.prototype), { x: 1 }) : p) r7.push(k); r7.sort().join()"));
    }
}

/// <summary>A loop that has run out hands its walk to the next one.</summary>
public sealed class ForInReuseTests
{
    [Theory]
    [InlineData("var s = ''; for (var a in {x:1,y:2}) { for (var b in [7]) s += a + b; for (var c in {z:1}) s += c } s", "x0zy0z")]
    [InlineData("function* g(o) { for (var k in o) yield k } var p = g({a:1,b:2}); var s = p.next().value; for (var k in [1,2]) s += k; for (var k in {q:1}) s += k; s + p.next().value", "a01qb")]
    [InlineData("var s = ''; var base = {inherited:1}; for (var i = 0; i < 3; i++) { var o = Object.create(base); o['own' + i] = 1; for (var k in o) s += k + ' ' } s", "own0 inherited own1 inherited own2 inherited ")]
    [InlineData("var s = ''; for (var i = 0; i < 2; i++) { for (var k in [1,2,3]) { if (k === '1') break; s += k } for (var k in 'ab') s += k } s", "001001")]
    public void AReusedWalkStartsFromNothing(string source, string expected)
    {
        var engine = new ScriptEngine();
        Assert.Equal(expected, engine.ToDisplayString(engine.Evaluate(source, "forin.js", TestContext.Current.CancellationToken)));
    }
}

/// <summary>A loop over an array reads its elements without the iterator's result objects, with the same outcome.</summary>
public sealed class DenseArrayIterationTests
{
    [Theory]
    [InlineData("var a = [1,2,3], s = ''; for (var x of a) { s += x; if (a.length < 5) a.push(x + 3) } s", "12345")]
    [InlineData("var a = [1,2,3,4], s = ''; for (var x of a) { s += x; a.length = 2 } s", "12")]
    [InlineData("var a = [1,,3], s = ''; Array.prototype[1] = 'p'; for (var x of a) s += x; delete Array.prototype[1]; s", "1p3")]
    [InlineData("var s = ''; for (var k of [7,,7].keys()) s += k; s", "012")]
    [InlineData("var [a, b, c = 'd'] = [1, , ]; a + ':' + b + ':' + c", "1:undefined:d")]
    [InlineData("var i = [1,2,3].values(), s = ''; for (var x of i) { s += x; break } for (var y of i) s += '+' + y; s", "1+2+3")]
    [InlineData("var it = Object.getPrototypeOf([].values()), next = it.next, n = 0; it.next = function () { n++; return next.call(this) }; for (var x of [1,2]) ; it.next = next; String(n)", "3")]
    public void ReadsWhatTheIteratorWould(string source, string expected)
    {
        var engine = new ScriptEngine();
        Assert.Equal(expected, engine.ToDisplayString(engine.Evaluate(source, "forof.js", TestContext.Current.CancellationToken)));
    }
}
