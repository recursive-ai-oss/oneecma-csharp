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
