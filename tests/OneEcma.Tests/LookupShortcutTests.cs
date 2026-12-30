namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// Shortcuts that save property lookups: an assignment that adds a property the prototype chain has as writable data, computed keys that
/// are still ropes, and computed reads that go on to the prototype after the object has said it lacks the key.
/// </summary>
public class LookupShortcutTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Eval(string source)
    {
        var e = new ScriptEngine();
        return e.ToDisplayString(e.Evaluate(source, "t.js", Ct));
    }

    // add() is one assignment site; warm() runs it on enough fresh objects for the site to remember the walk, and records the last one.
    private const string Prelude =
        "var out = []; function add(o, v) { o.k = v; return o; }\n" +
        "var A = { k: 'A' }; var B = Object.create(A);\n" +
        "function show(o) { return (Object.getOwnPropertyDescriptor(o, 'k') ? 'own:' : 'none:') + o.k; }\n" +
        "function warm() { var o; for (var i = 0; i < 6; i++) o = add(Object.create(B), 'v'); out.push(show(o)); }\n";

    [Theory]
    [InlineData("warm(); warm(); out.push(A.k); out.join()", "own:v,own:v,A")]
    [InlineData("warm(); Object.defineProperty(A, 'k', { writable: false }); warm(); out.join()", "own:v,none:A")]
    [InlineData("warm(); Object.freeze(A); warm(); out.join()", "own:v,none:A")]
    [InlineData("warm(); Object.defineProperty(B, 'k', { value: 'B' }); warm(); out.join()", "own:v,none:B")]
    [InlineData("warm(); Object.defineProperty(A, 'k', { set(x) { out.push('set:' + x); }, get() { return 'g'; }, configurable: true }); warm(); out.join()", "own:v,set:v,set:v,set:v,set:v,set:v,set:v,none:g")]
    [InlineData("warm(); Object.setPrototypeOf(B, new Proxy(A, { set(t, k, x, r) { out.push('trap'); return true; } })); warm(); out.join()", "own:v,trap,trap,trap,trap,trap,trap,none:A")]
    [InlineData("for (var i = 0; i < 40; i++) A['p' + i] = i; delete A.p0; warm(); Object.defineProperty(A, 'k', { writable: false }); warm(); out.join()", "own:v,none:A")]
    [InlineData("warm(); var o = Object.preventExtensions(Object.create(B)); add(o, 'x'); out.push(show(o)); out.join()", "own:v,none:A")]
    public void AnAddPastAWritablePropertyFollowsTheChain(string body, string expected) => Assert.Equal(expected, Eval(Prelude + body));

    [Fact]
    public void AStrictAddPastAPropertyMadeReadOnlyThrows() => Assert.Equal(
        "Cannot assign to read only property 'k' of object '#<Object>'",
        Eval(Prelude + "function s(o) { 'use strict'; o.k = 1; } for (var i = 0; i < 5; i++) s(Object.create(B));\n" +
            "Object.defineProperty(A, 'k', { writable: false }); try { s(Object.create(B)); 'no' } catch (e) { e.message }"));

    [Fact]
    public void TheAddedPropertyIsAnOrdinaryOne() => Assert.Equal(
        "{\"value\":6,\"writable\":true,\"enumerable\":true,\"configurable\":true}",
        Eval("var P = Object.defineProperty({}, 'k', { value: 1, writable: true }); var o; for (var i = 0; i < 7; i++) { o = Object.create(P); o.k = i; }\n" +
            "JSON.stringify(Object.getOwnPropertyDescriptor(o, 'k'))"));

    // An error formats its stack when the property is first asked for, so a later change of the message does not show.
    [Fact]
    public void AnAddOverAPrototypeErrorsStackStillFormatsIt() => Assert.Equal(
        "Error: first,own",
        Eval("var p = new Error('first'); var o = Object.create(p); o.stack = 'own'; p.message = 'second'; p.stack.split('\\n')[0] + ',' + o.stack"));

    [Theory]
    [InlineData("var o = { ab: 1 }; var a = 'a', b = 'b'; o[a + b] = 2; o[a + b]", "2")]
    [InlineData("var o = {}; var a = 'a'; o[a + 'b'] = 3; Object.keys(o) + ':' + o.ab", "ab:3")]
    [InlineData("var o = Object.create({ ab: 'proto' }); var a = 'a'; var r = o[a + 'b']; o[a + 'b'] = 'own'; r + ',' + o[a + 'b']", "proto,own")]
    [InlineData("var o = Object.freeze({ ab: 1 }); var a = 'a'; o[a + 'b'] = 2; o[a + 'b']", "1")]
    [InlineData("var a = 'a'; var o = Object.freeze({ ab: 1 }); (function () { 'use strict'; try { o[a + 'b'] = 2; return 'no'; } catch (e) { return e.message; } })()", "Cannot assign to read only property 'ab' of object '#<Object>'")]
    [InlineData("var a = 'a'; try { undefined[a + 'b'] = 1 } catch (e) { e.message }", "Cannot set properties of undefined (setting 'ab')")]
    [InlineData("var a = [1, 2]; var l = 'len'; a[l + 'gth'] = 1; String(a)", "1")]
    [InlineData("var a = [1, 2]; var x = '1'; a[x + ''] = 9; a['' + x] + ':' + a.length", "9:2")]
    [InlineData("var seen = []; var p = new Proxy({}, { set(t, k) { seen.push(k); return true; }, get(t, k) { return 'got ' + k; } }); var a = 'a'; p[a + 'b'] = 1; seen + ',' + p[a + 'c']", "ab,got ac")]
    public void ComputedKeysThatAreRopes(string source, string expected) => Assert.Equal(expected, Eval(source));

    [Theory]
    [InlineData("var o = Object.create({ k: 'p' }); var n = 'k'; o[n]", "p")]
    [InlineData("var o = {}; var n = 'k'; String(o[n])", "undefined")]
    [InlineData("var o = Object.create(null); String(o['k'])", "undefined")]
    [InlineData("var o = Object.create({ get k() { return this === o; } }); String(o['k'])", "true")]
    [InlineData("var o = Object.create(new Proxy({}, { get(t, k, r) { return k + (r === o); } })); o['k']", "ktrue")]
    [InlineData("var o = Object.create(['x', 'y']); o[1] + ':' + o['length']", "y:2")]
    [InlineData("var o = Object.create(new String('ab')); o[0] + ':' + o['length']", "a:2")]
    [InlineData("var o = Object.create({ 7: 'seven' }); o[7]", "seven")]
    public void ComputedReadsThatGoOnToThePrototype(string source, string expected) => Assert.Equal(expected, Eval(source));
}
