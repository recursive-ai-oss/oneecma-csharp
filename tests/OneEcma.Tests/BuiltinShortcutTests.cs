namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// <c>Object.assign</c> from a dictionary-like source and <c>concat</c> of dense arrays read the objects directly, and
/// <c>lastIndex</c> is read and written around <c>RegExp.prototype.test</c>. Each case must answer as the specification's steps do.
/// </summary>
public class BuiltinShortcutTests
{
    // An object that had a property deleted keeps its keys in a dictionary, which is what sends assign past the plain copy.
    private const string Dictionary = "function d(o) { o.zz = 1; o.yy = 2; delete o.zz; delete o.yy; return o; } ";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("var t = Object.assign({ b: 0 }, d({ a: 1, b: 2, [Symbol.for('s')]: 3 })); [Object.keys(t).join(), t.a, t.b, t[Symbol.for('s')]].join()", "b,a,1,2,3")]
    [InlineData("var s = d({ a: 1 }); Object.defineProperty(s, 'hidden', { value: 2 }); Object.defineProperty(s, 'g', { get() { return this.a + 1; }, enumerable: true }); JSON.stringify(Object.assign({}, s))", "{\"a\":1,\"g\":2}")]
    [InlineData("var s = d({ a: 1, b: 2, c: 3 }); var t = { set a(v) { delete s.b; s.c = 'new'; } }; Object.assign(t, s); [t.b, t.c].join()", ",new")]
    [InlineData("var s = d({ a: 1, b: 2 }); var t = { set a(v) { Object.defineProperty(s, 'b', { enumerable: false }); } }; Object.assign(t, s); String('b' in t)", "false")]
    [InlineData("var t = d({ a: 0 }); Object.defineProperty(t, 'a', { writable: false }); try { Object.assign(t, d({ a: 1 })); 'no' } catch (e) { e.message }", "Cannot assign to read only property 'a' of object '#<Object>'")]
    [InlineData("var got; var t = Object.create({ set a(v) { got = v; } }); Object.assign(t, d({ a: 1 })); [got, Object.keys(t).length].join()", "1,0")]
    [InlineData("var t = [0, 0]; Object.assign(t, d({ 1: 'one', 3: 'three' })); [t.length, t.join()].join()", "4,0,one,,three")]
    [InlineData("var t = Object.preventExtensions({}); try { Object.assign(t, d({ a: 1 })); 'no' } catch (e) { e.constructor.name }", "TypeError")]
    [InlineData("var a = [1, 2], b = [3, , 5], c = a.concat([], b, 6, a); [c.length, c.join(), 3 in c, 4 in c].join()", "8,1,2,3,,5,6,1,2,false,true")]
    [InlineData("var a = [1], b = [2]; b[Symbol.isConcatSpreadable] = false; var c = a.concat(b, [3]); [c.length, c[1] === b, c[2]].join()", "3,true,3")]
    [InlineData("var shared = [1, 2]; var a = [9]; a.constructor = { [Symbol.species]: function () { return shared; } }; var c = a.concat([7]); [c === shared, c.join()].join()", "true,9,7")]
    [InlineData("var a = [1]; var b = [2, 3]; b.length = 4; var c = a.concat(b); [c.length, c.join()].join()", "5,1,2,3,,")]
    [InlineData("var out = []; out = out.concat.apply([], [[1, 2], [3], []]); out.push(4); out.join()", "1,2,3,4")]
    [InlineData("var r = /a/g; r.lastIndex = { valueOf() { return 2; } }; [r.test('abab'), r.lastIndex].join()", "true,3")]
    [InlineData("var r = /a/; r.lastIndex = 7; [r.test('a'), r.lastIndex].join()", "true,7")]
    [InlineData("var r = /a/y; r.x = 1; r.y = 2; delete r.x; r.lastIndex = 1; [r.test('ba'), r.lastIndex, r.test('ba'), r.lastIndex].join()", "true,2,false,0")]
    [InlineData("var r = Object.freeze(/a/g); try { r.test('a'); 'no' } catch (e) { e.constructor.name }", "TypeError")]
    public void AnswersAsTheStepsDo(string source, string expected)
    {
        var e = new ScriptEngine();
        Assert.Equal(expected, e.ToDisplayString(e.Evaluate(Dictionary + source, "t.js", Ct)));
    }
}
