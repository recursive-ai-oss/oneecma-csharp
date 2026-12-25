namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A function makes its <c>prototype</c> object when it is first needed. An object that inherits from such a function must not be able
/// to tell: each script gives what Node gives, in both tiers.
/// </summary>
public class InheritedLazyPrototypeTests
{
    // Every round starts from a function whose prototype nothing has looked at, and the sites inside `act` are warm after the first.
    [Theory]
    [InlineData("o.prototype = 1; return [o.prototype, Object.keys(o), typeof f.prototype]", "1,prototype,object")]
    [InlineData("'use strict'; o.prototype = 1; return [o.prototype, o.hasOwnProperty('prototype')]", "1,true")]
    [InlineData("var k = 'prototype'; o[k] = 2; return [o[k], Object.keys(o)]", "2,prototype")]
    [InlineData("Object.assign(o, { prototype: 3 }); return [o.prototype, Object.keys(o)]", "3,prototype")]
    [InlineData("var c = Object.create(o); c.prototype = 4; return [c.prototype, Object.keys(c), Object.keys(o).length]", "4,prototype,0")]
    [InlineData("return [o.prototype === f.prototype, o.prototype.constructor === f]", "true,true")]
    [InlineData("return ['prototype' in o, 'name' in o, 'length' in o, o.hasOwnProperty('prototype')]", "true,true,true,false")]
    [InlineData("return [delete o.prototype, 'prototype' in o, delete f.prototype, 'prototype' in o]", "true,true,false,true")]
    [InlineData("Object.defineProperty(o, 'prototype', { value: 5 }); return [o.prototype, typeof f.prototype]", "5,object")]
    [InlineData("var r = {}; return [Reflect.set(o, 'prototype', 6, r), r.prototype, Object.keys(o).length]", "true,6,0")]
    [InlineData("var r = {}; return [Reflect.set(f, 'prototype', 6, r), r.prototype, typeof f.prototype]", "true,6,object")]
    [InlineData("o.name = 'n'; o.length = 9; return [o.name, o.length, Object.keys(o).length, f.name, f.length]", "f,2,0,f,2")]
    [InlineData("o.other = 7; return [o.other, typeof o.prototype, Object.keys(f).length]", "7,object,0")]
    [InlineData("Object.preventExtensions(o); o.prototype = 8; return [typeof o.prototype, Object.keys(o).length]", "object,0")]
    public void AnInheritedPrototypeBehavesAsCreated(string act, string expected)
    {
        string script = $$"""
            function act(f, o) { {{act}} }
            var r; for (var i = 0; i < 4; i++) { var f = function (a, b) {}; r = String(act(f, Object.create(f))); } r
            """;
        foreach (bool compiled in (bool[])[false, true])
        {
            var engine = new ScriptEngine(new ScriptEngineOptions { CompileHotCode = compiled, CompileThreshold = compiled ? 1 : 0 });
            Assert.Equal(expected, engine.Evaluate(script, cancellationToken: TestContext.Current.CancellationToken).AsString);
        }
    }

    [Theory]
    [InlineData("typeof fs[i].prototype")]
    [InlineData("var o = Object.create(fs[i]); o.prototype = 1; typeof fs[i].prototype")]
    [InlineData("typeof Object.create(fs[i]).prototype")]
    public void APrototypeRefusedForMemoryIsMadeOnTheNextUse(string then)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var engine = new ScriptEngine(new ScriptEngineOptions { Limits = new EngineLimits { MaxAllocatedBytes = 4_000_000 } });
        engine.Evaluate("var fs = [], i = 0; for (var k = 0; k < 15000; k++) fs.push(function () {});", cancellationToken: ct);
        JsLimitException limit = Assert.Throws<JsLimitException>(() => engine.Evaluate("for (; i < fs.length; i++) fs[i].prototype;", cancellationToken: ct));
        Assert.Equal(LimitKind.Memory, limit.Kind);

        string got = engine.RunWithBudget(() => engine.ToDisplayString(engine.Evaluate(then, cancellationToken: ct)), freshAllocation: true);

        Assert.Equal("object", got);
    }
}
