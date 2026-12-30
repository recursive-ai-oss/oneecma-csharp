namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A function's "prototype" object is made when something can observe it; assigning other properties to the function is not such a
/// thing, and nothing about the function may show the difference.
/// </summary>
public sealed class FunctionPrototypeDeferralTests
{
    [Theory]
    [InlineData("function f() {} f.a = 1; f.b = 2; Object.getOwnPropertyNames(f).join()", "length,name,prototype,a,b")]
    [InlineData("function f() {} f.a = 1; f[0] = 2; Reflect.ownKeys(f).join()", "0,length,name,prototype,a")]
    [InlineData("function f() {} f.a = 1; Object.keys(f).join() + '|' + f.a", "a|1")]
    [InlineData("function f() {} f.a = 1; var r = []; for (var k in f) r.push(k); r.join()", "a")]
    [InlineData("function f() {} f.a = 1; var p = f.prototype; (p.constructor === f) + ',' + (f.prototype === p) + ',' + (new f() instanceof f) + ',' + f.a", "true,true,true,1")]
    [InlineData("function f() {} f.a = 1; var d = Object.getOwnPropertyDescriptor(f, 'prototype'); [d.writable, d.enumerable, d.configurable, typeof d.value].join()", "true,false,false,object")]
    [InlineData("function f() {} f.a = 1; var o = { x: 7 }; f.prototype = o; (new f()).x + ',' + Object.getOwnPropertyNames(f).join()", "7,length,name,prototype,a")]
    [InlineData("function f() {} f.a = 1; delete f.a; f.b = 2; Object.getOwnPropertyNames(f).join()", "length,name,prototype,b")]
    [InlineData("function f() {} f.a = 1; (delete f.prototype) + ',' + typeof f.prototype", "false,object")]
    [InlineData("function f() {} f.a = 1; Object.freeze(f); Object.isFrozen(f) + ',' + Object.getOwnPropertyNames(f).join()", "true,length,name,prototype,a")]
    [InlineData("function f() {} f.a = 1; Object.defineProperty(f, 'b', { value: 2 }); Object.getOwnPropertyNames(f).join()", "length,name,prototype,a,b")]
    [InlineData("function f() {} f.a = 1; var o = Object.create(f); o.a + ',' + (o.prototype.constructor === f) + ',' + o.prototype.constructor.a", "1,true,1")]
    // One assignment site over many closures, so that the remembered add is used, then each is completed.
    [InlineData("var all = []; for (var i = 0; i < 8; i++) { var f = function () {}; f.a = i; f.b = i + 1; all.push(f); } all.map(g => Object.getOwnPropertyNames(g).join() + ':' + g.a + g.b + (g.prototype.constructor === g)).every((s, i) => s === 'length,name,prototype,a,b:' + i + (i + 1) + 'true')", "true")]
    // The same site serves functions that have made their object and functions that have not.
    [InlineData("var r = []; for (var i = 0; i < 8; i++) { var f = function () {}; if (i % 2) f.prototype; f.a = i; r.push(Object.getOwnPropertyNames(f).join() === 'length,name,prototype,a' && f.a === i && typeof f.prototype === 'object'); } r.every(x => x)", "true")]
    // More properties than a shape chain holds.
    [InlineData("function f() {} for (var i = 0; i < 200; i++) f['p' + i] = i; var p = f.prototype; var n = Object.getOwnPropertyNames(f); [n.length, n[2], n[3], n[202], p.constructor === f, f.p199, f.prototype === p].join()", "203,prototype,p0,p199,true,199,true")]
    [InlineData("var a = () => 1; a.x = 1; a.y = 2; Object.getOwnPropertyNames(a).join() + '|' + a.x + a.y", "length,name,x,y|12")]
    public void AddingPropertiesKeepsWhatAScriptSees(string source, string expected) =>
        Assert.Equal(expected, Ops(new ScriptEngine().Evaluate(source, cancellationToken: TestContext.Current.CancellationToken)));

    [Fact]
    public void AnAssignmentDoesNotMakeThePrototypeObject()
    {
        var engine = new ScriptEngine();
        var f = (ScriptFunction)engine.Evaluate("var f; for (var i = 0; i < 4; i++) { f = function () {}; f.a = 1; f.b = 2; } f", cancellationToken: TestContext.Current.CancellationToken).AsObject!;
        Assert.True(f.Lazy);
    }

    private static string Ops(JsValue v) => v.IsString ? v.AsString : v.ToString();
}
