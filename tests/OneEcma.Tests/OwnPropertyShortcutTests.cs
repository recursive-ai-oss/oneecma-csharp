namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Two answers taken from shapes: whether an ordinary object has a property, and that a computed write adding one may skip the
/// prototype. Neither may differ from what the property descriptors and the prototype say at the time.
/// </summary>
public class OwnPropertyShortcutTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Eval(string source)
    {
        var e = new ScriptEngine();
        return e.ToDisplayString(e.Evaluate(source, "t.js", Ct));
    }

    [Theory]
    [InlineData("({})")]
    [InlineData("({ a: 1, b: undefined, 0: 2, 'a b': 3 })")]
    [InlineData("({ get a() { throw 1; }, set b(v) {} })")]
    [InlineData("Object.freeze({ a: 1 })")]
    [InlineData("(function () { var o = Object.create(null); o.a = 1; return o; })()")]
    [InlineData("Object.create({ a: 1 })")]
    [InlineData("(function () { var o = {}; for (var i = 0; i < 200; i++) o['p' + i] = i; o.a = 1; delete o.p7; return o; })()")]
    [InlineData("(function () { var o = { a: 1, b: 2 }; delete o.a; o[Symbol.iterator] = 1; return o; })()")]
    [InlineData("[1, , 3]")]
    [InlineData("new String('ab')")]
    [InlineData("(function () { return arguments; })(1)")]
    [InlineData("new Uint8Array(2)")]
    [InlineData("new Proxy({}, { getOwnPropertyDescriptor() { return { value: 1, configurable: true }; } })")]
    [InlineData("Object.prototype")]
    [InlineData("Map.prototype")]
    [InlineData("Math")]
    [InlineData("JSON")]
    [InlineData("Reflect")]
    [InlineData("globalThis")]
    [InlineData("new Error('x')")]
    [InlineData("(function () {})")]
    public void HasOwnPropertyAgreesWithTheDescriptor(string subject) => Assert.Equal("", Eval(
        "var o = " + subject + ", bad = [];\n" +
        "var keys = ['a', 'b', 'p7', 'p8', '0', '1', '2', 'length', 'a b', 'size', 'PI', 'parse', 'get', 'stack', 'message', 'prototype', 'name', 'toString', 'missing', Symbol.iterator, Symbol.toStringTag];\n" +
        "for (var round = 0; round < 3; round++) for (var k of keys) {\n" +
        "  var a = Object.prototype.hasOwnProperty.call(o, k), b = Object.hasOwn(o, k), c = o != null && Object.getOwnPropertyDescriptor(o, k) !== undefined;\n" +
        "  if (a !== c || b !== c) bad.push(String(k));\n" +
        "}\n" +
        "bad.join()"));

    // put() is the computed write; every case adds through it to objects of one shape, changes something, and adds again.
    private const string Prelude =
        "var out = []; function put(o, k, v) { o[k] = v; return o; }\n" +
        "function show(o) { var d = Object.getOwnPropertyDescriptor(o, 'k'); out.push(d ? 'own:' + d.value : 'none'); }\n" +
        "function warm(make) { var o; for (var i = 0; i < 4; i++) o = put(make(), 'k', i); show(o); }\n" +
        "function lit() { return {}; }\n";

    [Theory]
    [InlineData("warm(lit); Object.defineProperty(Object.prototype, 'k', { set(v) { out.push('set ' + v); }, configurable: true }); show(put({}, 'k', 9)); out.join()", "own:3,set 9,none")]
    [InlineData("warm(lit); Object.defineProperty(Object.prototype, 'k', { value: 0, configurable: true }); show(put({}, 'k', 9)); out.join()", "own:3,none")]
    [InlineData("'use strict'; warm(lit); Object.defineProperty(Object.prototype, 'k', { value: 0, configurable: true }); try { (function () { 'use strict'; var o = {}; o['k'] = 1; })(); } catch (e) { out.push(e.message); } out.join()", "own:3,Cannot assign to read only property 'k' of object '#<Object>'")]
    [InlineData("warm(lit); Object.prototype.k = 'w'; show(put({}, 'k', 9)); delete Object.prototype.k; show(put({}, 'k', 10)); out.join()", "own:3,own:9,own:10")]
    [InlineData("warm(lit); Object.defineProperty(Object.prototype, 'k', { set(v) { out.push('set ' + v); }, configurable: true }); show(put({}, 'k', 1)); delete Object.prototype.k; warm(lit); out.join()", "own:3,set 1,none,own:3")]
    [InlineData("warm(lit); show(put(Object.preventExtensions({}), 'k', 9)); show(put(Object.seal({}), 'k', 9)); show(put(Object.freeze({}), 'k', 9)); out.join()", "own:3,none,none,none")]
    [InlineData("warm(lit); var o = {}; Object.setPrototypeOf(o, new Proxy({}, { set(t, k, v) { out.push('trap ' + v); return true; } })); show(put(o, 'k', 9)); out.join()", "own:3,trap 9,none")]
    [InlineData("warm(lit); var o = Object.create({ set k(v) { out.push('mine ' + v); } }); show(put(o, 'k', 9)); out.join()", "own:3,mine 9,none")]
    // Prototypes without a prototype of their own, ordinary and in dictionary mode.
    [InlineData("var P = Object.create(null); var make = () => Object.create(P); warm(make); Object.defineProperty(P, 'k', { set(v) { out.push('set ' + v); }, configurable: true }); show(put(make(), 'k', 9)); out.join()", "own:3,set 9,none")]
    [InlineData("var P = Object.create(null); for (var i = 0; i < 200; i++) P['p' + i] = i; var make = () => Object.create(P); warm(make); Object.defineProperty(P, 'k', { value: 1, configurable: true }); show(put(make(), 'k', 9)); delete P.k; show(put(make(), 'k', 9)); out.join()", "own:3,none,own:9")]
    [InlineData("var P = Object.create(null); var make = () => Object.create(P); warm(make); Object.setPrototypeOf(P, { set k(v) { out.push('up ' + v); } }); show(put(make(), 'k', 9)); out.join()", "own:3,up 9,none")]
    [InlineData("var P = Object.create(null); var make = () => Object.create(P); warm(make); Object.setPrototypeOf(P, new Proxy({}, { set(t, k, v) { out.push('trap ' + v); return true; } })); show(put(make(), 'k', 9)); out.join()", "own:3,trap 9,none")]
    // The receiver's own state: the key is there already, or the object is not an ordinary one.
    [InlineData("warm(lit); var o = { k: 1 }; show(put(o, 'k', 9)); show(put(Object.defineProperty({}, 'k', { value: 5 }), 'k', 9)); out.join()", "own:3,own:9,own:5")]
    [InlineData("var a = []; put({}, 'x', 1); put({}, 'x', 1); var o = put([], 'x', 2); out.push(o.x, o.length); out.join()", "2,0")]
    public void ComputedAddsSeeTheChainAsItIs(string body, string expected) => Assert.Equal(expected, Eval(Prelude + body));

    [Fact]
    public void ComputedAddsKeepOrderAndAttributes() => Assert.Equal(
        "b,a,c|true,true,true|b,a,c",
        Eval("function put(o, k) { o[k] = k; } var s; for (var i = 0; i < 3; i++) { var o = {}; put(o, 'b'); put(o, 'a'); put(o, 'c'); " +
             "var d = Object.getOwnPropertyDescriptor(o, 'a'); s = Object.keys(o).join() + '|' + [d.writable, d.enumerable, d.configurable].join() + '|' + Object.values(o).join(); } s"));
}
