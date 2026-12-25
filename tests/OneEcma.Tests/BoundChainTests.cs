namespace RecursiveAI.OneEcma.Tests;

/// <summary>A chain of bound functions is called in one step; what a script can see is what calling it link by link gives.</summary>
public sealed class BoundChainTests
{
    private const string Script = """
        var out = [];
        function log() { return this.t + ':' + [].join.call(arguments, ''); }
        var f = log.bind({ t: 'inner' }).bind({ t: 'x' }, 'a').bind(null).bind(null, 'b', 'c').bind(null).bind(null, 'd');
        out.push(f(), f('e', 'f'), f.call({ t: 'y' }, 'g'), f.length, f.name);
        var one = log.bind({ t: 'o' }).bind(null, 'a').bind(null);
        out.push(one(), one('b'));
        var none = log.bind({ t: 'n' }).bind(null).bind(null);
        out.push(none(), none('z'));
        function keep() { arguments[0] = 'changed'; return arguments.length; }
        var k = keep.bind(null, 'p').bind(null);
        out.push(k(), k(), keep.bind(null, 'q').bind(null)(1), one());
        function P(a, b) { this.v = [a, b, new.target === P, new.target === b1, new.target === b2, new.target === b3, new.target === Q].join(); }
        function Q() {}
        var b1 = P.bind(null, 1), b2 = b1.bind(null), b3 = b2.bind(null, 2);
        var other = P.bind(null).bind(null);
        out.push(new b3().v, new b2(5).v, Reflect.construct(b3, [], b3).v, Reflect.construct(b3, [], b2).v, Reflect.construct(b3, [], b1).v);
        out.push(Reflect.construct(b2, [], b3).v, Reflect.construct(b2, [], Q).v, Reflect.construct(b3, [], other).v, Object.getPrototypeOf(Reflect.construct(b3, [], Q)) === Q.prototype);
        out.push(new b3() instanceof b3, new b3() instanceof P, b3 instanceof Function);
        function* gen(a, b) { yield a; yield b; }
        out.push([...gen.bind(null, 1).bind(null, 2)()].join());
        out.push(Math.max.bind(null, 3).bind(null, 9).bind(null)(4), new (Array.bind(null, 1).bind(null, 2))(3).join());
        var arrow = (() => 1).bind(null).bind(null);
        try { new arrow(); } catch (e) { out.push(e.constructor.name); }
        var deep = function () { return arguments.length + ':' + arguments[0] + ':' + arguments[arguments.length - 1]; };
        for (var i = 0; i < 20000; i++) deep = i % 3 ? deep.bind(null) : deep.bind(null, i);
        out.push(deep('end'));
        out.join('\n');
        """;

    // What Node prints for the script.
    private const string Expected = """
        inner:abcd
        inner:abcdef
        inner:abcdg
        0
        bound bound bound bound bound bound log
        o:a
        o:ab
        n:
        n:z
        1
        1
        2
        o:a
        1,2,true,false,false,false,false
        1,5,true,false,false,false,false
        1,2,true,false,false,false,false
        1,2,true,false,false,false,false
        1,2,true,false,false,false,false
        1,,false,false,false,true,false
        1,,false,false,false,false,true
        1,2,false,false,false,false,false
        true
        true
        true
        true
        1,2
        9
        1,2,3
        TypeError
        6668:0:end
        """;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AChainBehavesAsItsLinksOneByOne(bool compile)
    {
        var options = compile ? new ScriptEngineOptions { CompileThreshold = 1 } : new ScriptEngineOptions { CompileHotCode = false };
        var engine = new ScriptEngine(options);
        for (int run = 0; run < 3; run++)
        {
            JsValue result = engine.Evaluate("(function () {\n" + Script.Replace("out.join('\\n');", "return out.join('\\n');", StringComparison.Ordinal) + "\n})()", "s.js", TestContext.Current.CancellationToken);
            Assert.Equal(Expected.ReplaceLineEndings("\n"), result.ToString());
        }
    }
}
