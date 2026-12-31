namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// A property read that finds its value on a prototype several steps away, or an accessor on a prototype, is cached per site. Each case
/// reads through one site repeatedly, changes something along the prototype chain, and reads again: the cache must never answer for the old chain.
/// </summary>
public class PrototypeChainCacheTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Eval(string source)
    {
        var e = new ScriptEngine();
        return e.ToDisplayString(e.Evaluate(source, "t.js", Ct));
    }

    // read() is one site; warm() calls it enough for the site to cache; every case records what it saw before and after the change.
    private const string Prelude =
        "var out = []; function read(o) { return o.k; } function warm(o) { var v; for (var i = 0; i < 5; i++) v = read(o); out.push(String(v)); }\n" +
        "var A = { k: 'A' }; var B = Object.create(A); var C = Object.create(B); var o = Object.create(C);\n";

    [Theory]
    [InlineData("warm(o); A.k = 'A2'; warm(o); out.join()", "A,A2")]
    [InlineData("warm(o); B.k = 'B'; warm(o); delete B.k; warm(o); out.join()", "A,B,A")]
    [InlineData("warm(o); o.k = 'own'; warm(o); out.join()", "A,own")]
    [InlineData("warm(o); delete A.k; warm(o); out.join()", "A,undefined")]
    [InlineData("warm(o); Object.setPrototypeOf(C, { k: 'X' }); warm(o); out.join()", "A,X")]
    [InlineData("warm(o); Object.setPrototypeOf(B, null); warm(o); out.join()", "A,undefined")]
    [InlineData("warm(o); Object.setPrototypeOf(o, { k: 'Y' }); warm(o); out.join()", "A,Y")]
    [InlineData("warm(o); Object.defineProperty(A, 'k', { get() { return 'getter'; }, configurable: true }); warm(o); out.join()", "A,getter")]
    [InlineData("Object.defineProperty(A, 'k', { get() { return 'g1'; }, configurable: true }); warm(o); Object.defineProperty(A, 'k', { get() { return 'g2'; }, configurable: true }); warm(o); out.join()", "g1,g2")]
    [InlineData("Object.defineProperty(A, 'k', { get() { return 'g1'; }, configurable: true }); warm(o); Object.defineProperty(A, 'k', { value: 'data', configurable: true }); warm(o); out.join()", "g1,data")]
    [InlineData("Object.defineProperty(A, 'k', { get() { return 'g1'; }, configurable: true }); warm(o); Object.defineProperty(B, 'k', { value: 'shadow' }); warm(o); out.join()", "g1,shadow")]
    [InlineData("Object.defineProperty(A, 'k', { get() { return this === o ? 'recv' : 'other'; }, configurable: true }); warm(o); out.join()", "recv")]
    [InlineData("Object.defineProperty(A, 'k', { set(v) {}, configurable: true }); warm(o); out.join()", "undefined")]
    [InlineData("warm(o); var p = new Proxy({ k: 'P' }, {}); Object.setPrototypeOf(B, p); warm(o); out.join()", "A,P")]
    [InlineData("var seen = 0; var p = new Proxy(A, { get(t, key, r) { seen++; return t[key]; } }); Object.setPrototypeOf(C, p); warm(o); warm(o); out.join() + ',' + seen", "A,A,10")]
    [InlineData("Object.setPrototypeOf(C, new Proxy(A, {})); warm(o); Object.setPrototypeOf(C, B2 = { k: 'plain' }); warm(o); out.join()", "A,plain")]
    public void ChangesAlongTheChainAreSeen(string body, string expected) => Assert.Equal(expected, Eval(Prelude + body));

    [Theory]
    // Built-in prototypes follow a shared key layout until something changes them; a cached hit through one must see the change.
    [InlineData("var out = []; function read(a) { return a.length + ':' + a.map.name + ':' + a.zz; } var a = [1]; for (var i = 0; i < 5; i++) read(a); out.push(read(a)); Array.prototype.zz = 'new'; out.push(read(a)); delete Array.prototype.zz; out.push(read(a)); out.join()", "1:map:undefined,1:map:new,1:map:undefined")]
    [InlineData("var out = []; function read(a) { return a.map(x => x)[0] + ':' + a.at(0); } var a = [7]; for (var i = 0; i < 5; i++) read(a); out.push(read(a)); Array.prototype.at = function () { return 'patched'; }; out.push(read(a)); out.join()", "7:7,7:patched")]
    [InlineData("var out = []; function read(o) { return o.toString() === '[object Object]' ? 'orig' : 'changed'; } var o = {}; for (var i = 0; i < 5; i++) read(o); out.push(read(o)); Object.prototype.toString = function () { return 'x'; }; out.push(read(o)); out.join()", "orig,changed")]
    [InlineData("var out = []; function read(a) { return a.q; } var a = [1]; for (var i = 0; i < 5; i++) read(a); out.push(String(read(a))); Object.defineProperty(Array.prototype, 'q', { get() { return 'getter'; }, configurable: true }); out.push(String(read(a))); Object.defineProperty(Array.prototype, 'q', { value: 'val', configurable: true }); out.push(String(read(a))); out.join()", "undefined,getter,val")]
    public void BuiltInPrototypesThatFollowALayoutAreTracked(string body, string expected) => Assert.Equal(expected, Eval(body));

    [Theory]
    // Prototypes in dictionary mode: many keys, a deletion, or a defineProperty that changes attributes.
    [InlineData("for (var i = 0; i < 200; i++) A['p' + i] = i; warm(o); A.k = 'big'; warm(o); delete A.p3; warm(o); delete A.k; warm(o); out.join()", "A,big,big,undefined")]
    [InlineData("for (var i = 0; i < 200; i++) B['p' + i] = i; warm(o); B.k = 'B'; warm(o); delete B.k; warm(o); out.join()", "A,B,A")]
    [InlineData("for (var i = 0; i < 200; i++) B['p' + i] = i; warm(o); for (var i = 0; i < 190; i++) delete B['p' + i]; B.k = 'late'; warm(o); out.join()", "A,late")]
    [InlineData("delete A.k; A.k = 'again'; delete A.x; warm(o); delete A.k; warm(o); A.k = 'third'; warm(o); out.join()", "again,undefined,third")]
    [InlineData("delete A.k; A.j = 1; A.k = 'v'; warm(o); Object.defineProperty(A, 'k', { get() { return 'now-getter'; }, configurable: true }); warm(o); Object.defineProperty(A, 'k', { value: 'data-again' }); warm(o); out.join()", "v,now-getter,data-again")]
    [InlineData("delete A.k; A.j = 1; A.k = 'v'; warm(o); Object.setPrototypeOf(A, { k: 'under' }); delete A.k; warm(o); out.join()", "v,under")]
    [InlineData("delete B.zz; warm(o); Object.setPrototypeOf(C, Object.create(null)); warm(o); out.join()", "A,undefined")]
    public void DictionaryModePrototypesAreTracked(string body, string expected) => Assert.Equal(expected, Eval(Prelude + body));

    [Theory]
    // A read that found nothing is remembered too: the property appearing anywhere on the chain, or a new chain, ends that.
    [InlineData("warm(o); o.k = 'own'; warm(o); out.join()", "undefined,own")]
    [InlineData("warm(o); B.k = 'B'; warm(o); delete B.k; warm(o); out.join()", "undefined,B,undefined")]
    [InlineData("warm(o); Object.prototype.k = 'root'; warm(o); delete Object.prototype.k; warm(o); out.join()", "undefined,root,undefined")]
    [InlineData("warm(o); Object.defineProperty(C, 'k', { get() { return this === o ? 'recv' : 'other'; }, configurable: true }); warm(o); out.join()", "undefined,recv")]
    [InlineData("warm(o); Object.setPrototypeOf(B, { k: 'X' }); warm(o); out.join()", "undefined,X")]
    [InlineData("warm(o); Object.setPrototypeOf(B, new Proxy({}, { get() { return 'trap'; } })); warm(o); out.join()", "undefined,trap")]
    [InlineData("for (var i = 0; i < 200; i++) B['p' + i] = i; warm(o); B.k = 'late'; warm(o); out.join()", "undefined,late")]
    [InlineData("var d = Object.create(C); for (var i = 0; i < 200; i++) d['p' + i] = i; warm(d); d.k = 'own'; warm(d); out.join()", "undefined,own")]
    [InlineData("var n = Object.create(null); warm(n); n.k = 1; warm(n); out.join()", "undefined,1")]
    [InlineData("var a = [1]; warm(a); Array.prototype.k = 'arr'; warm(a); out.join()", "undefined,arr")]
    [InlineData("var a = [1]; warm(a); a.k = 'own'; warm(a); out.join()", "undefined,own")]
    [InlineData("function f() {} warm(f); Function.prototype.k = 'fn'; warm(f); out.join()", "undefined,fn")]
    [InlineData("var m = new Map(); warm(m); Map.prototype.k = 'map'; warm(m); out.join()", "undefined,map")]
    public void AbsentPropertiesThatAppearAreSeen(string body, string expected) =>
        Assert.Equal(expected, Eval(Prelude.Replace("var A = { k: 'A' };", "var A = {};", StringComparison.Ordinal) + body));

    // A site that meets more shapes than it records keeps a few walks that found nothing, and records a few more once those stop applying.
    [Theory]
    [InlineData("A.k = 'seen';", "seen")]
    [InlineData("B.k = 'seen';", "seen")]
    [InlineData("Object.prototype.k = 'seen';", "seen")]
    [InlineData("Object.defineProperty(C, 'k', { get() { return 'seen'; }, configurable: true });", "seen")]
    [InlineData("Object.setPrototypeOf(B, { k: 'seen' });", "seen")]
    [InlineData("Object.setPrototypeOf(B, new Proxy({}, { get() { return 'seen'; } }));", "seen")]
    public void ASiteThatHasUsedUpItsWalksSeesChanges(string change, string expected)
    {
        // Forty receiver shapes over the same prototypes, read through one site; then each round changes a prototype's shape.
        const string source =
            "var A = {}; var B = Object.create(A); var C = Object.create(B); function read(o) { return o.k; }\n" +
            "var all = []; for (var i = 0; i < 40; i++) { var o = Object.create(C); o['p' + i] = i; all.push(o); }\n" +
            "var bad = 0; function sweep(want) { for (var j = 0; j < 3; j++) for (var i = 0; i < 40; i++) if (String(read(all[i])) !== want) bad++; }\n" +
            "for (var round = 0; round < 40; round++) { sweep('undefined'); A['x' + round] = 1; Object.prototype['y' + round] = 1; } sweep('undefined');\n";
        Assert.Equal("0", Eval(source + change + " sweep('" + expected + "'); String(bad)"));
    }

    // Built-in prototypes keep deferred method slots until the key is first found.
    [Fact]
    public void ABuiltInPrototypeChangeIsSeenByTheCachedSite()
    {
        Assert.Equal("true,mine,undefined,true", Eval("var out = []; function read(o) { return o.map; } var a = [1]; var f = read(a); read(a); read(a); out.push(f === Array.prototype.map); var orig = Array.prototype.map; Array.prototype.map = function mine() {}; out.push(read(a).name); delete Array.prototype.map; out.push(typeof read(a)); Array.prototype.map = orig; out.push(read(a) === orig); out.join()"));
        Assert.Equal("7,acc,true", Eval("var out = []; function read(o) { return o.hasOwnProperty; } var o = {}; for (var i = 0; i < 4; i++) read(o); var h = Object.prototype.hasOwnProperty; Object.prototype.hasOwnProperty = 7; out.push(read(o)); Object.defineProperty(Object.prototype, 'hasOwnProperty', { get() { return 'acc'; }, configurable: true }); out.push(read(o)); Object.defineProperty(Object.prototype, 'hasOwnProperty', { value: h, writable: true, configurable: true }); out.push(read(o) === h); out.join()"));
        Assert.Equal("undefined,function", Eval("var out = []; function read(o) { return o.toISOString; } var d = new Date(0); for (var i = 0; i < 4; i++) read(d); Object.setPrototypeOf(d, Object.prototype); out.push(typeof read(d)); Object.setPrototypeOf(d, Date.prototype); out.push(typeof read(d)); out.join()"));
        Assert.Equal("patched", Eval("function read(o) { return o.then; } var p = Promise.resolve(1); for (var i = 0; i < 4; i++) read(p); Promise.prototype.then = 'patched'; read(p)"));
        Assert.Equal("2,2,2,2,patched", Eval("var out = []; function read(o) { return o.size; } var m = new Map([[1, 1], [2, 2]]); for (var i = 0; i < 4; i++) out.push(read(m)); Object.defineProperty(Map.prototype, 'size', { get() { return 'patched'; }, configurable: true }); out.push(read(m)); out.join()"));
        Assert.Equal("true,1,1", Eval("var out = []; function read(o) { return o.call; } function f() {} for (var i = 0; i < 4; i++) read(f); out.push(read(f) === Function.prototype.call); Function.prototype.call = 1; out.push(read(f)); out.push(read(class {})); out.join()"));
    }

    [Fact]
    public void ASiteSeeingManyReceiverShapesStillAnswersCorrectly()
    {
        const string src = "function read(o) { return o.k; } var P = { k: 'p' }; var n = 0; " +
            "for (var i = 0; i < 40; i++) { var o = Object.create(P); o['f' + i] = i; if (read(o) === 'p') n++; } " +
            "P.k = 'q'; for (var i = 0; i < 40; i++) { var o = Object.create(P); o['f' + i] = i; if (read(o) === 'q') n++; } n";
        Assert.Equal("80", Eval(src));
    }

    [Fact]
    public void AGetterOnThePrototypeSeesTheReceiverAndMayThrow()
    {
        Assert.Equal("1,2", Eval("var P = { get k() { return this.v; } }; function read(o) { return o.k; } var a = Object.create(P); a.v = 1; var b = Object.create(P); b.v = 2; var r = []; for (var i = 0; i < 4; i++) read(a); r.push(read(a)); r.push(read(b)); r.join()"));
        Assert.Equal("boom", Eval("var P = { get k() { throw new Error('boom'); } }; function read(o) { return o.k; } var a = Object.create(P); var m; for (var i = 0; i < 4; i++) { try { read(a); } catch (e) { m = e.message; } } m"));
    }

    // A site that has met more receiver shapes than it records walks for reuses a walk for any receiver that lacks the key and has
    // the same prototypes. Each case uses up one site, changes something, and reads again through receivers with new shapes.
    private const string Many =
        "var out = []; function read(o) { return o.k; } var A = { k: 'A' }; var B = Object.create(A); var n = 0;\n" +
        "function make(proto) { var o = Object.create(proto); o['s' + n++] = 1; return o; }\n" +
        "function warm(proto) { var seen = new Set(); for (var i = 0; i < 40; i++) seen.add(String(read(make(proto)))); out.push([...seen].join('|')); }\n";

    [Theory]
    [InlineData("warm(B); A.k = 'A2'; warm(B); out.join()", "A,A2")]
    [InlineData("warm(B); B.k = 'B'; warm(B); delete B.k; warm(B); out.join()", "A,B,A")]
    [InlineData("warm(B); delete A.k; warm(B); Object.prototype.k = 'root'; warm(B); delete Object.prototype.k; out.join()", "A,undefined,root")]
    [InlineData("warm(B); Object.setPrototypeOf(B, { k: 'X' }); warm(B); Object.setPrototypeOf(B, null); warm(B); out.join()", "A,X,undefined")]
    [InlineData("warm(B); var o = make(B); o.k = 'own'; out.push(read(o)); Object.defineProperty(o = make(B), 'k', { get() { return 'g'; } }); out.push(read(o)); out.join()", "A,own,g")]
    [InlineData("Object.defineProperty(A, 'k', { get() { return this.tag || 'none'; }, configurable: true }); warm(B); var o = make(B); o.tag = 'recv'; out.push(read(o)); out.join()", "none,recv")]
    // Another prototype with the same shape holds another value, or is the same shape on an exotic object.
    [InlineData("var P = { k: 'P' }, Q = { k: 'Q' }; warm(P); warm(Q); warm(P); out.join()", "P,Q,P")]
    [InlineData("var P = Object.create(Array.prototype); P.x = 1; var R = []; Object.setPrototypeOf(R, Array.prototype); warm(P); warm(R); out.join()", "undefined,undefined")]
    [InlineData("var P = Object.create(String.prototype); warm(P); var S = new String('abc'); S.k = 's'; warm(S); warm(P); out.join()", "undefined,s,undefined")]
    [InlineData("warm(B); var p = new Proxy(A, { get() { return 'trap'; } }); warm(Object.create(p)); warm(B); out.join()", "A,trap,A")]
    public void AUsedUpSiteStillSeesChanges(string body, string expected) => Assert.Equal(expected, Eval(Many + body));

    [Theory]
    // An object's own getter is remembered too; a redefinition, a removal or another object must be seen.
    [InlineData("warm(o); Object.defineProperty(o, 'k', { get() { return 'g2'; } }); warm(o); out.join()", "g1,g2")]
    [InlineData("warm(o); Object.defineProperty(o, 'k', { value: 'data' }); warm(o); out.join()", "g1,data")]
    [InlineData("warm(o); delete o.k; warm(o); out.join()", "g1,A")]
    [InlineData("warm(o); Object.defineProperty(o, 'k', { get: undefined }); warm(o); out.join()", "g1,undefined")]
    [InlineData("warm(o); var p = Object.create(A, { k: { get() { return 'other'; } } }); warm(p); warm(o); out.join()", "g1,other,g1")]
    [InlineData("var c = Object.create(o); warm(o); warm(c); out.join()", "g1,g1")]
    [InlineData("for (var i = 0; i < 200; i++) o['p' + i] = i; warm(o); Object.defineProperty(o, 'k', { get() { return 'g2'; } }); warm(o); o.q = 1; delete o.k; warm(o); out.join()", "g1,g2,A")]
    public void OwnGettersAreTracked(string body, string expected) =>
        Assert.Equal(expected, Eval(Prelude.Replace("var o = Object.create(C);", "var o = Object.create(C, { k: { get() { return 'g1'; }, configurable: true } });", StringComparison.Ordinal) + body));
}
