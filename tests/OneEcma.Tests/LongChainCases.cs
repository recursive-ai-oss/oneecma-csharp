using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>Values and module graphs that are long because a running script or its host made them so, not because source nests.</summary>
internal static class LongChainCases
{
    /// <summary>Scripts; <c>N</c> in the text is the number of links.</summary>
    internal static readonly (string Name, string Script)[] Scripts =
    [
        // Proxies with no traps.
        ("proxy-get", Proxy("{}", "p.x")),
        ("proxy-set", Proxy("{}", "p.x = 1")),
        ("proxy-has", Proxy("{}", "'x' in p")),
        ("proxy-delete", Proxy("{x:1}", "delete p.x")),
        ("proxy-define", Proxy("{}", "Object.defineProperty(p, 'x', {value: 1})")),
        ("proxy-descriptor", Proxy("{x:1}", "Object.getOwnPropertyDescriptor(p, 'x')")),
        ("proxy-keys", Proxy("{x:1}", "Object.keys(p)")),
        ("proxy-getproto", Proxy("{}", "Object.getPrototypeOf(p)")),
        ("proxy-setproto", Proxy("{}", "Object.setPrototypeOf(p, null)")),
        ("proxy-extensible", Proxy("{}", "Object.isExtensible(p)")),
        ("proxy-prevent", Proxy("{}", "Object.preventExtensions(p)")),
        ("proxy-freeze", Proxy("{x:1}", "Object.freeze(p)")),
        ("proxy-assign", Proxy("{x:1}", "Object.assign({}, p); ({...p}); for (var k in p) {}")),
        ("proxy-tostring", Proxy("[]", "Object.prototype.toString.call(p)")),
        ("proxy-isarray", Proxy("[]", "Array.isArray(p)")),
        ("proxy-json", Proxy("[1]", "JSON.stringify(p)")),
        ("proxy-concat", Proxy("[1]", "[].concat(p); Array.prototype.map.call(p, x => x)")),
        ("proxy-string", Proxy("{}", "String(p)")),
        ("proxy-thrown", Proxy("{a:1}", "throw p")),
        ("proxy-explained", Proxy("{a:1}", "p.b.c")),
        ("proxy-called-value", Proxy("{a:1}", "p()")),
        ("proxy-call", Proxy("function () { return 1 }", "p()")),
        ("proxy-construct", Proxy("function () {}", "new p()")),
        ("proxy-new-target", Proxy("function () {}", "Reflect.construct(Array, [], p); Reflect.construct(function () {}, [], p)")),
        ("proxy-instanceof", Proxy("function () {}", "({}) instanceof p")),
        ("proxy-fn-text", Proxy("function () {}", "typeof p; Function.prototype.toString.call(p); p.name")),
        ("proxy-fn-bind", Proxy("function () {}", "p.bind()")),
        ("proxy-fn-realm", Proxy("function () {}", "Reflect.construct(Boolean, [], p)")),
        ("proxy-species", Proxy("[]", "p.map(x => x); p.slice()")),
        ("proxy-prototype-get", "var p = {}; for (var i = 0; i < N; i++) p = Object.create(new Proxy(p, {})); p.x"),
        ("proxy-prototype-set", "var p = {}; for (var i = 0; i < N; i++) p = Object.create(new Proxy(p, {})); p.x = 1"),
        ("proxy-prototype-has", "var p = {}; for (var i = 0; i < N; i++) p = Object.create(new Proxy(p, {})); 'x' in p"),
        ("proxy-prototype-forin", "var p = {a:1}; for (var i = 0; i < N; i++) p = Object.create(new Proxy(p, {})); for (var k in p) {} ({}) instanceof function () {}; Object.prototype.isPrototypeOf.call({}, p)"),
        ("proxy-handler", "var h = {}; for (var i = 0; i < N; i++) h = new Proxy(h, {}); new Proxy({x:1}, h).x"),
        ("proxy-handler-of-handler", "var h = {}; for (var i = 0; i < N; i++) h = new Proxy({}, h); new Proxy({x:1}, h).x"),
        ("proxy-reflect-get", "var p = {}; for (var i = 0; i < N; i++) p = new Proxy(p, {get: Reflect.get}); p.x"),
        ("proxy-reflect-set", "var p = {}; for (var i = 0; i < N; i++) p = new Proxy(p, {set: Reflect.set}); p.x = 1"),
        ("proxy-reflect-has", "var p = {}; for (var i = 0; i < N; i++) p = new Proxy(p, {has: Reflect.has}); 'x' in p"),
        ("proxy-reflect-keys", "var p = {}; for (var i = 0; i < N; i++) p = new Proxy(p, {ownKeys: Reflect.ownKeys, getOwnPropertyDescriptor: Reflect.getOwnPropertyDescriptor}); Object.keys(p)"),
        ("proxy-reflect-proto", "var p = {}; for (var i = 0; i < N; i++) p = new Proxy(p, {getPrototypeOf: Reflect.getPrototypeOf}); Object.getPrototypeOf(p)"),
        ("proxy-reflect-apply", "var p = function () {}; for (var i = 0; i < N; i++) p = new Proxy(p, {apply: Reflect.apply}); p()"),
        ("proxy-script-trap", "var p = {}; for (var i = 0; i < N; i++) p = new Proxy(p, {get(t, k) { return t[k] }}); p.x"),
        ("proxy-revoked", "var p = {}; for (var i = 0; i < N; i++) p = new Proxy(p, {}); var r = Proxy.revocable(p, {}); r.revoke(); r.proxy.x"),

        // Bound functions.
        ("bound-call", Bound("f()")),
        ("bound-new", Bound("new f()")),
        ("bound-instanceof", Bound("({}) instanceof f")),
        ("bound-method", Bound("f.call(1); f.apply(1, []); Reflect.apply(f, 1, []); Reflect.construct(f, []); [1].map(f)")),
        ("bound-thrown", Bound("throw f")),
        ("bound-realm", Bound("Reflect.construct(Boolean, [], f)")),
        ("bound-args", "var f = function () { return arguments.length }; for (var i = 0; i < N; i++) f = f.bind(null, i); f()"),
        ("bound-proxy", "var f = function () {}; for (var i = 0; i < N; i++) f = new Proxy(f.bind(), {}); f(); new f()"),
        ("bound-forEach", "var f = function () {}; for (var i = 0; i < N; i++) f = Array.prototype.forEach.bind([1], f); f()"),
        ("bound-call-call", "var f = function () {}; for (var i = 0; i < N; i++) f = Function.prototype.call.bind(f); f()"),
        ("bound-reflect-apply", "var f = function () {}; for (var i = 0; i < N; i++) f = Reflect.apply.bind(null, f, null, []); f()"),
        ("bound-reflect-construct", "var f = function () {}; for (var i = 0; i < N; i++) f = Reflect.construct.bind(null, f, []); f()"),

        // Accessors and coercions that are built-ins all the way down.
        ("getter-reflect", "var o = {x:1}; for (var i = 0; i < N; i++) o = Object.defineProperty({}, 'x', {get: Reflect.get.bind(null, o, 'x')}); o.x"),
        ("setter-reflect", "var o = {x:1}; for (var i = 0; i < N; i++) o = Object.defineProperty({}, 'x', {set: Reflect.set.bind(null, o, 'x')}); o.x = 2"),
        ("error-to-string", "var e = Error('a'); for (var i = 0; i < N; i++) { var n = new Error(); n.message = e; e = n } String(e)"),
        ("error-name", "var e = Error('a'); for (var i = 0; i < N; i++) { var n = new Error(); n.name = e; e = n } '' + e"),
        ("error-thrown-name", "var e = Error('a'); for (var i = 0; i < N; i++) { var n = new Error(); n.name = e; n.message = e; e = n } throw e"),
        ("to-primitive", "var o = 'a'; for (var i = 0; i < N; i++) o = { toString: String.bind(null, o) }; '' + o"),
        ("to-number", "var o = 1; for (var i = 0; i < N; i++) o = { valueOf: Number.bind(null, o) }; +o"),
        ("to-locale", "var o = 'a'; for (var i = 0; i < N; i++) o = { toLocaleString: Array.prototype.toLocaleString.bind([o]) }; o.toLocaleString()"),

        // Nested containers.
        ("join", Nest("[a]", "a.join()")),
        ("array-string", Nest("[a]", "String(a); a + ''")),
        ("flat", Nest("[a]", "a.flat(Infinity)")),
        ("stringify", Nest("{a}", "JSON.stringify(a)")),
        ("stringify-array", Nest("[a]", "JSON.stringify(a, null, 1)")),
        ("stringify-to-json", Nest("{toJSON() { return 1 }, a}", "JSON.stringify(a)")),
        ("parse", "JSON.parse('['.repeat(N) + ']'.repeat(N))"),
        ("parse-reviver", "JSON.parse('['.repeat(N) + ']'.repeat(N), (k, v) => v)"),
        ("parse-thrown", "throw JSON.parse('{\"a\":'.repeat(N) + '1' + '}'.repeat(N))"),
        ("thrown-array", Nest("[a]", "throw a")),
        ("thrown-object", Nest("{a}", "throw a")),
        ("thrown-map", Nest("new Map([[a, a]])", "throw a")),
        ("thrown-set", Nest("new Set([a])", "throw a")),
        ("explained-object", Nest("{a}", "a.b.c")),
        ("called-object", Nest("{a}", "a()")),
        ("called-array", Nest("[a]", "a.x.y")),
        ("cause", "var e = Error('a'); for (var i = 0; i < N; i++) e = Error('a', {cause: e}); e.stack; throw e"),
        ("aggregate", "var e = Error('a'); for (var i = 0; i < N; i++) e = new AggregateError([e], 'm'); throw e"),
        ("suppressed", "var e = Error('a'); for (var i = 0; i < N; i++) e = new SuppressedError(e, e, 'm'); throw e"),

        // Iterators.
        ("map", Helpers("it.map(x => x)", "it.next()")),
        ("map-native", Helpers("it.map(Number)", "it.next()")),
        ("filter", Helpers("it.filter(Boolean)", "it.next()")),
        ("take", Helpers("it.take(5)", "it.next()")),
        ("drop", Helpers("it.drop(0)", "it.next()")),
        ("flat-map", Helpers("it.flatMap(x => [x])", "it.next()")),
        ("concat", Helpers("Iterator.concat(it)", "it.next()")),
        ("zip", Helpers("Iterator.zip([it])", "it.next()")),
        ("zip-keyed", Helpers("Iterator.zipKeyed({a: it})", "it.next()")),
        ("helper-return", Helpers("it.map(x => x)", "it.next(); it.return()")),
        ("helper-return-unstarted", Helpers("it.drop(0)", "it.return()")),
        ("helper-spread", Helpers("it.take(9)", "[...it]; for (var x of it) {}")),
        ("flat-map-nested", Helpers("[0].values().flatMap(() => it)", "it.next(); it.return()")),
        ("wrap", "var it = { next: () => ({done: false, value: 1}) }; for (var i = 0; i < N; i++) it = Iterator.from({ next: it.next.bind(it) }); it.next(); it.return()"),
        ("wrap-native-next", "var it = [1].values(); for (var i = 0; i < N; i++) it = Iterator.from({ next: it.next.bind(it) }); it.next()"),
        ("yield-star", "function* w(g) { yield* g } var g = [1].values(); for (var i = 0; i < N; i++) g = w(g); g.next(); g.next()"),
        ("yield-star-return", "function* w(g) { yield* g } var g = w([1, 2].values()); for (var i = 0; i < N; i++) { g = w(g) } g.return(1)"),
        ("yield-star-started", "function* w(g) { yield 0; yield* g } var g = w([]); for (var i = 0; i < N; i++) { g = w(g); g.next() } g.next()"),
        ("generator-next", "function* w(g) { while (true) yield g.next().value } var g = [1].values(); for (var i = 0; i < N; i++) g = w(g); g.next()"),
        ("for-of-generators", "function* w(g) { for (const x of g) yield x } var g = [1]; for (var i = 0; i < N; i++) g = w(g); for (const x of g) {}"),
        ("await", "async function w(p) { return await p } var p = 1; for (var i = 0; i < N; i++) p = w(p); p"),
        ("await-pending", "async function w(p) { await null; return w2(p) } async function w2(p) { return await p } var p = 1; for (var i = 0; i < N; i++) p = w(p); p"),
        ("async-generator", "async function* w(g) { yield* g } var g = [1]; for (var i = 0; i < N; i++) g = w(g); g.next(); g.next(); g.return()"),
        ("async-from-sync", "function* w(g) { yield* g } var g = [1]; for (var i = 0; i < N; i++) g = w(g); (async () => { for await (const x of g) {} })()"),
        ("from-async", "var g = [1]; for (var i = 0; i < N; i++) g = Array.fromAsync.bind(Array, g); g()"),

        // Queues and patterns the script builds.
        ("async-generator-queue", "async function* g() { await 0; while (true) yield 1 } var it = g(); for (var i = 0; i < N; i++) it.next()"),
        ("async-generator-queue-throws", "async function* g() { await 0; throw 1 } var it = g(); for (var i = 0; i < N; i++) it.next().catch(() => {})"),
        ("async-generator-queue-done", "async function* g() { await 0 } var it = g(); for (var i = 0; i < N; i++) it.return(i)"),
        ("regexp-groups", "new RegExp('(?:'.repeat(N) + 'a' + ')'.repeat(N)).test('a')"),
        ("regexp-captures", "new RegExp('('.repeat(N) + 'a*' + ')*'.repeat(N)).exec('aaa')"),
        ("regexp-lookahead", "new RegExp('(?='.repeat(N) + 'a' + ')'.repeat(N)).test('a')"),
        ("regexp-classes", "new RegExp('['.repeat(N) + 'a' + ']'.repeat(N), 'v').test('a')"),
        ("regexp-match", "/(a|b)*c/.test('a'.repeat(N)); /^(?:a(?=a*))*?$/.test('a'.repeat(N))"),
        ("locale-tag", "new Intl.Locale('en' + '-u-' + 'aaa-'.repeat(N) + 'bbb'); Intl.getCanonicalLocales('en' + '-x' + '-a'.repeat(N))"),
        ("properties", "var o = {}; for (var i = 0; i < N; i++) o['k' + i] = i; delete o.k0; Object.keys(o).length"),

        // Disposal.
        ("dispose", "var s = new DisposableStack(); for (var i = 0; i < N; i++) { var t = new DisposableStack(); t.use(s); s = t } s.dispose()"),
        ("dispose-throws", "var s = new DisposableStack(); s.defer(() => { throw 1 }); for (var i = 0; i < N; i++) { var t = new DisposableStack(); t.use(s); t.defer(() => { throw 2 }); s = t } s.dispose()"),
        ("dispose-async", "var s = new AsyncDisposableStack(); for (var i = 0; i < N; i++) { var t = new AsyncDisposableStack(); t.use(s); s = t } s.disposeAsync()"),
        ("dispose-moved", "var s = new DisposableStack(); for (var i = 0; i < N; i++) { var t = new DisposableStack(); t.defer(s.dispose.bind(s)); s = t.move() } s.dispose()"),
        ("dispose-suppressed", "{ using a = { [Symbol.dispose]() { var e = 1; for (var i = 0; i < N; i++) e = new SuppressedError(e, e); throw e } }; }"),

        // Promises.
        ("then-chain", "var p = Promise.resolve(1); for (var i = 0; i < N; i++) p = p.then(x => x); p"),
        ("then-pending", "var r; var p = new Promise(x => r = x); for (var i = 0; i < N; i++) p = p.then(); r(1); p"),
        ("resolve-chain", "var r, q = new Promise(x => r = x), p = q; for (var i = 0; i < N; i++) { const u = p; p = new Promise(x => x(u)) } r(1); p"),
        ("thenables", "var t = 1; for (var i = 0; i < N; i++) { const u = t; t = { then(r) { r(u) } } } Promise.resolve(t)"),
        ("thenable-native", "var t = 1; for (var i = 0; i < N; i++) { t = { then: Function.prototype.call.bind(Promise.prototype.then, Promise.resolve(t)) } } Promise.resolve(t)"),
        ("rejected-chain", "var p = Promise.reject(Error('a')); for (var i = 0; i < N; i++) p = p.finally(() => {}); p"),
        ("combinators", "var p = 1; for (var i = 0; i < N; i++) p = Promise.all([p]); p"),
        ("any", "var p = Promise.reject(1); for (var i = 0; i < N; i++) p = Promise.any([p]); p"),
        ("resolver-bound", "var r; new Promise(x => r = x); for (var i = 0; i < N; i++) r = r.bind(); r(1)"),
        // Prototype chains of objects with internal methods of their own.
        ("typed-array-prototypes", Prototypes("new Uint8Array(0)", "o.x; 'x' in o; o.x = 1; o[0]")),
        ("error-prototypes", Prototypes("new Error('a')", "o.x; 'x' in o; o.stack; o.x = 1")),
        ("error-prototypes-thrown", Prototypes("new Error('a')", "throw o")),
        ("bound-instanceof", "var f = function () {}; for (var i = 0; i < N; i++) { f = f.bind(); Object.defineProperty(f, Symbol.hasInstance, { value: undefined }) } ({}) instanceof f"),
        ("error-named-by-errors", "var p = new Error(); for (var i = 0; i < N; i++) { var e = new Error(); e.name = p; p = e } p.stack"),
        ("error-message-errors", "var p = new Error(); for (var i = 0; i < N; i++) { var e = new Error(); e.message = p; p = e } String(p); p.stack; throw p"),
    ];

    /// <summary>Module graphs: the module named <c>main</c> is evaluated.</summary>
    internal static readonly (string Name, Func<int, Dictionary<string, string>> Modules)[] Graphs =
    [
        // Not a long graph: a frame holding a namespace whose exports are not initialized when an error is explained.
        ("namespace-local", _ => new() { ["main"] = "import * as ns from 'main'; function f() { var held = ns, made = Object.create(ns); null.x } f(); export let constructor, message, later;" }),
        ("export-star", n => Chain(n, i => $"export * from 'm{i + 1}';", "export const x = 1;", "import { x } from 'm0'; x;")),
        ("export-star-namespace", n => Chain(n, i => $"export * from 'm{i + 1}'; export const a{i} = {i};", "export const x = 1;", "import * as ns from 'm0'; Object.keys(ns).length;")),
        ("export-star-missing", n => Chain(n, i => $"export * from 'm{i + 1}';", "export const x = 1;", "import { y } from 'm0'; y;")),
        ("export-star-twice", n => Twice(n)),
        ("export-named", n => Chain(n, i => $"export {{ x }} from 'm{i + 1}';", "export const x = 1;", "import { x } from 'm0'; x;")),
        ("export-imported", n => Chain(n, i => $"import {{ x }} from 'm{i + 1}'; export {{ x }};", "export const x = 1;", "import { x } from 'm0'; x;")),
        ("export-namespace", n => Chain(n, i => $"export * as x from 'm{i + 1}';", "export const x = 1;", "import { x } from 'm0'; var o = x; while (o.x) o = o.x; o;")),
        ("namespace-thrown", n => Chain(n, i => $"export * as x from 'm{i + 1}';", "export const x = 1;", "import * as ns from 'm0'; throw ns;")),
        ("import-chain", n => Chain(n, i => $"import 'm{i + 1}';", "1;", "import 'm0';")),
        ("import-throws", n => Chain(n, i => $"import 'm{i + 1}';", "throw 1;", "import 'm0';")),
        ("import-cycle", n => Chain(n, i => $"import 'm{i + 1}';", "import 'm0';", "import 'm0';")),
        ("await-chain", n => Chain(n, i => $"import 'm{i + 1}';", "await 1;", "import 'm0';")),
        ("await-rejects", n => Chain(n, i => $"import 'm{i + 1}';", "await 1; throw 1;", "import 'm0';")),
        ("await-everywhere", n => Chain(n, i => $"import 'm{i + 1}'; await 1;", "await 1;", "import 'm0';")),
        ("await-import", n => Chain(n, i => $"await import('m{i + 1}');", "1;", "await import('m0');")),
        ("dynamic-import", n => Chain(n, i => $"import('m{i + 1}');", "1;", "import('m0');")),
        ("import-missing", n => Chain(n, i => $"import 'm{i + 1}';", "import 'nowhere';", "import 'm0';")),
    ];

    private static string Proxy(string target, string operation) => $"var p = {target}; for (var i = 0; i < N; i++) p = new Proxy(p, {{}}); {operation}";

    private static string Prototypes(string link, string operation) => $"var o = {link}; for (var i = 0; i < N; i++) o = Object.setPrototypeOf({link}, o); {operation}";

    private static string Bound(string operation) => "var f = function () {}; for (var i = 0; i < N; i++) f = f.bind(); " + operation;

    private static string Nest(string wrap, string operation) => $"var a = []; for (var i = 0; i < N; i++) a = {wrap}; {operation}";

    private static string Helpers(string wrap, string operation) => $"var it = [1, 2].values(); for (var i = 0; i < N; i++) {{ const u = it; it = {wrap.Replace("it", "u", StringComparison.Ordinal)} }} {operation}";

    internal static string Script(string script, int links) => Regex.Replace(script, @"\bN\b", links.ToString(CultureInfo.InvariantCulture));

    private static Dictionary<string, string> Chain(int n, Func<int, string> link, string last, string main)
    {
        var modules = new Dictionary<string, string>(StringComparer.Ordinal) { ["main"] = main };
        for (int i = 0; i < n; i++)
        {
            modules["m" + i] = i + 1 < n ? link(i) : last;
        }

        return modules;
    }

    // Two modules on every level, each re-exporting both of the next: the paths double with every level.
    private static Dictionary<string, string> Twice(int n)
    {
        var modules = new Dictionary<string, string>(StringComparer.Ordinal) { ["main"] = "import * as ns from 'a0'; ns.x;" };
        for (int i = 0; i < n / 2; i++)
        {
            var text = new StringBuilder();
            text.Append(i + 1 < n / 2 ? $"export * from 'a{i + 1}'; export * from 'b{i + 1}';" : "export * from 'leaf';");
            modules["a" + i] = text.ToString();
            modules["b" + i] = text.ToString();
        }

        modules["leaf"] = "export const x = 1;";
        return modules;
    }
}
