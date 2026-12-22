namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A property site remembers where it found, wrote or added a property: on large (dictionary mode) objects, for several receiver
/// shapes, and across the step that adds a property. Each case warms one site, changes something, and uses the same site again.
/// </summary>
public class PropertySiteCacheTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Eval(string source)
    {
        var e = new ScriptEngine();
        return e.ToDisplayString(e.Evaluate(source, "t.js", Ct));
    }

    // big() has more keys than an ordinary shape holds; read, write and call are one site each.
    private const string Prelude =
        "var out = []; function big(extra) { var o = {}; for (var i = 0; i < 200; i++) o['p' + i] = i; o.k = 'K'; return Object.assign(o, extra); }\n" +
        "function read(o) { return o.k; } function write(o, v) { o.k = v; } function call(o) { return o.m(); }\n" +
        "function r(o) { var v; for (var i = 0; i < 5; i++) v = read(o); out.push(String(v)); }\n" +
        "function w(o, v) { for (var i = 0; i < 5; i++) write(o, v); out.push(String(o.k)); }\n" +
        "function c(o) { var v; for (var i = 0; i < 5; i++) v = call(o); out.push(String(v)); }\n";

    [Theory]
    [InlineData("var o = big(); r(o); o.z = 1; r(o); delete o.k; r(o); o.k = 'again'; r(o)", "K,K,undefined,again")]
    [InlineData("var o = big(); r(o); delete o.p0; o.k = 'moved'; r(o); for (var i = 1; i < 190; i++) delete o['p' + i]; r(o)", "K,moved,moved")]
    [InlineData("var o = big(); r(o); Object.defineProperty(o, 'k', { get() { return 'g'; }, configurable: true }); r(o); Object.defineProperty(o, 'k', { value: 'data' }); r(o)", "K,g,data")]
    [InlineData("var o = big(); w(o, 1); Object.freeze(o); w(o, 2)", "1,1")]
    [InlineData("var o = big(); w(o, 1); Object.defineProperty(o, 'k', { writable: false }); w(o, 2)", "1,1")]
    [InlineData("var o = big(); w(o, 1); var seen; Object.defineProperty(o, 'k', { set(v) { seen = v; }, get() { return 's' + seen; }, configurable: true }); w(o, 2)", "1,s2")]
    [InlineData("var o = big(); w(o, 1); delete o.k; Object.preventExtensions(o); w(o, 2)", "1,undefined")]
    // A method on the prototype of a large receiver: the receiver can shadow it later without changing identity.
    [InlineData("var P = { m() { return 'proto'; } }; var o = Object.create(P); for (var i = 0; i < 200; i++) o['p' + i] = i; c(o); o.q = 1; c(o); o.m = () => 'own'; c(o); delete o.m; c(o)", "proto,proto,own,proto")]
    [InlineData("var P = big(); P.m = () => 'one'; var o = Object.create(P); c(o); P.m = () => 'two'; c(o); delete P.m; Object.setPrototypeOf(P, { m: () => 'three' }); c(o)", "one,two,three")]
    public void LargeObjects(string body, string expected) => Assert.Equal(expected, Eval(Prelude + body + "; out.join()"));

    [Theory]
    [InlineData("var s = []; for (var i = 0; i < 7; i++) { var o = {}; o['x' + i] = 0; o.k = 'v' + i; s.push(o); } for (var n = 0; n < 4; n++) for (var o of s) read(o); for (var o of s) r(o)", "v0,v1,v2,v3,v4,v5,v6")]
    [InlineData("var a = { a: 1, k: 'a' }, b = { b: 1, k: 'b' }; r(a); r(b); delete a.k; r(a); r(b); a.k = 'back'; r(a)", "a,b,undefined,b,back")]
    [InlineData("var P = { k: 'P' }, a = Object.create(P), b = Object.create(P); b.z = 1; r(a); r(b); P.k = 'P2'; r(a); b.k = 'own'; r(b); delete P.k; r(a)", "P,P,P2,own,undefined")]
    [InlineData("var a = { a: 1, k: 0 }, b = { b: 1, k: 0 }; w(a, 1); w(b, 2); w(a, 3); Object.freeze(a); w(a, 4); w(b, 5)", "1,2,3,3,5")]
    [InlineData("class A { m() { return 'A'; } } class B extends A {} class C extends B { constructor() { super(); this.z = 1; } } var a = new A(), b = new B(), x = new C(); c(a); c(b); c(x); B.prototype.m = () => 'B'; c(a); c(b); c(x)", "A,A,A,A,B,B")]
    public void SeveralShapesAtOneSite(string body, string expected) => Assert.Equal(expected, Eval(Prelude + body + "; out.join()"));

    // make() holds one adding site: the second and later calls take the remembered step.
    private const string Adding =
        "var out = []; var P = {}; function make() { var o = Object.create(P); o.k = 1; return o; } for (var i = 0; i < 5; i++) make();\n" +
        "function show() { var o = make(); out.push(Object.keys(o).join() + ':' + o.k); }\n";

    [Theory]
    [InlineData("show()", "k:1")]
    [InlineData("var got; Object.defineProperty(P, 'k', { set(v) { got = v; }, get() { return 'set ' + got; }, configurable: true }); show()", ":set 1")]
    [InlineData("Object.defineProperty(P, 'k', { value: 'ro', configurable: true }); show(); delete P.k; show()", ":ro,k:1")]
    [InlineData("Object.defineProperty(Object.prototype, 'k', { set(v) { out.push('object setter'); }, configurable: true }); show()", "object setter,:undefined")]
    [InlineData("Object.setPrototypeOf(P, new Proxy({}, { set() { out.push('trap'); return true; } })); show()", "trap,:undefined")]
    public void AddingByAssignment(string body, string expected) => Assert.Equal(expected, Eval(Adding + body + "; out.join()"));

    [Theory]
    [InlineData("function set(o) { o.k = 1; return Object.keys(o).length; } var a = {}, b = {}; set({}); set({}); Object.preventExtensions(b); [set(a), set(b)].join()", "1,0")]
    [InlineData("'use strict'; function set(o) { o.k = 1; } set({}); set({}); try { set(Object.preventExtensions({})); 'no' } catch (e) { e.message }", "Cannot add property k, object is not extensible")]
    [InlineData("function P(a, b) { this.a = a; if (b) this.b = b; this.c = 1; } var xs = [new P(1, 2), new P(3), new P(4, 5), new P(6)]; xs.map(x => Object.keys(x).join('')).join()", "abc,ac,abc,ac")]
    [InlineData("function P() {} var a = new P(); for (var i = 0; i < 20; i++) a['x' + i] = i; var b = new P(); b.y = 1; var c = new P(); for (var i = 0; i < 40; i++) c['z' + i] = i; JSON.stringify([b, Object.keys(c).length, a.x19, c.z39])", "[{\"y\":1},40,19,39]")]
    [InlineData("var o = { a: 1, b: 2, a: 3, ...{ c: 4, d: 5 }, e: 6, __proto__: null, get f() { return 7; } }; Object.keys(o).join('') + o.a + o.f", "abcdef37")]
    // Integer and string keys through o[k], with a setter and a read-only property on the chain.
    [InlineData("var o = {}; var k = 3; o[k] = 'a'; o[k] = 'b'; o['x'] = 1; [o[3], o['x'], o[4]].join()", "b,1,")]
    [InlineData("var seen; var P = { set 1(v) { seen = v; } }; var o = Object.create(P); o[1] = 'via'; [seen, Object.keys(o).length].join()", "via,0")]
    [InlineData("var P = [1, 2]; var o = Object.create(P); o[1] = 'own'; o[5] = 'five'; [Object.keys(o).join(''), o[0], o[1], P[1]].join()", "15,1,own,2")]
    [InlineData("var o = Object.freeze({ 0: 'f' }); o[0] = 'x'; o[1] = 'y'; [o[0], o[1]].join()", "f,")]
    // A mapped arguments object answers from the parameters, not from its slots.
    [InlineData("function f(a) { a = 2; return [arguments[0], arguments['0']].join(); } f(1)", "2,2")]
    [InlineData("function f(a) { arguments[0] = 3; var x = a; Object.defineProperty(arguments, '0', { value: 4 }); arguments[0] = 5; return [x, a, arguments[0]].join(); } f(1)", "3,5,5")]
    public void AddsAndKeyedAccess(string source, string expected) => Assert.Equal(expected, Eval(source));

    // Setters found on a prototype, then changed: the adding and writing site must follow.
    [Theory]
    [InlineData("var got = []; var P = { set k(v) { got.push('a' + v); } }; var o = Object.create(P); function w(v) { o.k = v; } w(1); w(2); Object.defineProperty(P, 'k', { set(v) { got.push('b' + v); }, configurable: true }); w(3); delete P.k; w(4); [got.join(), o.k].join()", "a1,a2,b3,4")]
    [InlineData("var got = []; class A { set k(v) { got.push(v + (this === o ? 'o' : '?')); } } var o = new A(); function w(o, v) { o.k = v; } w(o, 1); w(o, 2); Object.defineProperty(o, 'k', { value: 'own', writable: true }); w(o, 3); [got.join(), o.k].join()", "1o,2o,3")]
    [InlineData("'use strict'; var P = {}; Object.defineProperty(P, 'k', { get() {}, set(v) {}, configurable: true }); var o = Object.create(P); function w() { o.k = 1; } w(); w(); Object.defineProperty(P, 'k', { set: undefined }); try { w(); 'no' } catch (e) { e.constructor.name }", "TypeError")]
    public void SettersOnThePrototype(string source, string expected) => Assert.Equal(expected, Eval(source));

    // A function called back from a built-in reuses its frame; each call must start clean.
    [Theory]
    [InlineData("[1, 2, 3].map(function (x) { var y; if (x === 1) y = 'set'; return y + ':' + x + ':' + arguments.length; }).join()", "set:1:3,undefined:2:3,undefined:3:3")]
    [InlineData("var fs = [1, 2, 3].map(function (x) { var y = x * 2; return () => y + x + this.b; }, { b: 1 }); fs.map(f => f()).join()", "4,7,10")]
    [InlineData("function f(n) { return n === 0 ? 'z' : [n - 1].map(f)[0] + n; } f(3) + f(2)", "z123z12")]
    [InlineData("var n = 0; function f(a) { n++; if (a === 2) throw new Error('two'); return a; } try { [1, 2].forEach(f); } catch (e) {} [[3, 4].map(f).join(), n].join()", "3,4,4")]
    public void CallbacksFromBuiltIns(string source, string expected) => Assert.Equal(expected, Eval(source));
}
