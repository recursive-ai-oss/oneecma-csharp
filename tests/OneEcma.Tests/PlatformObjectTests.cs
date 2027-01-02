using RecursiveAI.OneEcma.Tests.MiniDom;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>Platform objects (Web IDL bindings) on the low-level host API, exercised through the mini DOM.</summary>
public sealed class PlatformObjectTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly ScriptEngine _engine;
    private readonly MiniDomRuntime _dom;

    public PlatformObjectTests()
    {
        MiniDomRuntime? dom = null;
        _engine = new ScriptEngine(new ScriptEngineOptions
        {
            Limits = new EngineLimits { Fuel = 50_000_000, MaxAllocatedBytes = 256L << 20 },
            CreateGlobal = r => (dom = MiniDomRuntime.Create(r)).WindowObject,
        });
        _dom = dom!;
    }

    // As the runtime would have thrown it: code may not construct these itself.
    private static Exception Thrown<T>() where T : Exception, new() => new T();

    private string Js(string source) => _engine.ToDisplayString(_engine.Evaluate(source, "t.js", Ct));

    private void IsTrue(string expr) => Assert.Equal("true", Js("String(" + expr + ")"));

    private JsException Fails(string source)
    {
        JsException e = Assert.Throws<JsException>(() => _engine.Evaluate(source, "t.js", Ct));
        Assert.NotNull(e.Report);
        return e;
    }

    [Theory]
    [InlineData("d.mark = 2")]
    [InlineData("HTMLDivElement.prototype.mark = 2")]
    [InlineData("Node.prototype.mark = 2")]
    [InlineData("Object.prototype.mark = 2")]
    [InlineData("Object.defineProperty(Element.prototype, 'mark', { get: () => 2 })")]
    [InlineData("Object.setPrototypeOf(HTMLElement.prototype, { __proto__: Element.prototype, mark: 2 })")]
    public void ANameFoundNowhereIsSeenOnceSomethingGetsIt(string add)
    {
        Js("var d = document.createElement('div'), k = 'mark'; function read() { return d[k]; }");
        Assert.Equal("undefined,undefined,undefined", Js("[read(), read(), read()].join(',').replace(/^,,$/, 'undefined,undefined,undefined')"));
        var element = (JsHostObject)_engine.Evaluate("d", "t.js", Ct).Ref!;
        Assert.True(element.Interface!.Members.Find(element, "mark") is { Holder: null });
        Js(add);
        Assert.Equal("2", Js("String(read())"));
    }

    // ---- 1. brand checks -----------------------------------------------------------------------------------------

    [Fact]
    public void AnInstanceOfADerivedInterfacePassesABaseInterfaceCheck()
    {
        Js("var d = document.createElement('div'); document.body.appendChild(d);");
        IsTrue("Element.prototype.getAttribute.call(d, 'x') === null");
        IsTrue("Node.prototype.appendChild.call(d, document.createElement('p')) instanceof HTMLElement");
        IsTrue("Object.getOwnPropertyDescriptor(Element.prototype, 'tagName').get.call(d) === 'DIV'");
        IsTrue("d instanceof HTMLDivElement && d instanceof HTMLElement && d instanceof Element && d instanceof Node && d instanceof EventTarget");
        IsTrue("!(document.body instanceof HTMLDivElement)");
        IsTrue("Node.isNode(d) && !Node.isNode({})");
    }

    [Fact]
    public void AWrongThisIsIllegalInvocationInV8Wording()
    {
        Assert.Equal("TypeError: Illegal invocation", Js("try { Element.prototype.getAttribute.call({}, 'a') } catch (e) { e.name + ': ' + e.message }"));
        Assert.Equal("Illegal invocation", Js("try { Object.getOwnPropertyDescriptor(Element.prototype, 'tagName').get.call(document) } catch (e) { e.message }"));
        Assert.Equal("Illegal invocation", Js("try { Element.prototype.getAttribute.call(5, 'a') } catch (e) { e.message }"));
        Assert.Equal("Illegal invocation", Js("try { Element.prototype.getAttribute.call(null, 'a') } catch (e) { e.message }"));
        IsTrue("(() => { try { Element.prototype.getAttribute.call({}) } catch (e) { return e instanceof TypeError } })()");

        // Node's wording for the same mistake, for reference: a class from V8's API templates says exactly this.
        IsTrue("Object.getOwnPropertyDescriptor(Node.prototype, 'nodeName').get.name === 'get nodeName'");
        IsTrue("Element.prototype.getAttribute.name === 'getAttribute' && Element.prototype.getAttribute.length === 1");
    }

    [Fact]
    public void TheReportNamesTheInterfaceTheMemberAndWhatThisWas()
    {
        JsException e = Fails("const f = document.body.getAttribute;\nf('id');");
        Assert.Equal("Illegal invocation", e.Report!.Headline);
        string text = e.Report.ToString();
        Assert.Contains("Element.getAttribute", text, StringComparison.Ordinal);
        Assert.Contains("`this` is undefined here, but Element.getAttribute needs an Element object", text, StringComparison.Ordinal);
        Assert.Contains("bind it first", text, StringComparison.Ordinal);
        Assert.Contains(e.Report.Stack, f => f.IsHost && f.Function == "Element.getAttribute");

        JsException e2 = Fails("Element.prototype.getAttribute.call({a: 1}, 'x')");
        Assert.Contains("`this` is an object with key a here", e2.Report!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void AnUndefinedThisIsTheGlobalObjectWhenThatImplementsTheInterface()
    {
        // 3.7.7: a [Global] interface's operations may be called as plain functions.
        Js("log('a', 1); const f = log; f('b');");
        Assert.Equal(["a 1", "b"], _dom.Window.Log);
        IsTrue("(function () { return this; })() === window");
    }

    [Fact]
    public void ABrandCheckIsCheap()
    {
        // The check is a type test and an array compare: a hundred thousand calls finish well inside the default budget.
        Assert.Equal("100000", Js("let n = 0; for (let i = 0; i < 100000; i++) { document.body.getAttribute('x'); n++; } String(n)"));
        Assert.True(JsBrandChainsAreConstantTime());
    }

    private static bool JsBrandChainsAreConstantTime() => Brands.HtmlDivElement.Implements(Brands.Node) && !Brands.Node.Implements(Brands.HtmlDivElement) && !Brands.NodeList.Implements(Brands.Node);

    // ---- 2. interface objects -------------------------------------------------------------------------------------

    [Fact]
    public void InterfaceObjectsHaveTheShapeWebIdlGives()
    {
        IsTrue("Object.getPrototypeOf(HTMLElement) === Element && Object.getPrototypeOf(Node) === EventTarget && Object.getPrototypeOf(EventTarget) === Function.prototype");
        IsTrue("Object.getPrototypeOf(HTMLElement.prototype) === Element.prototype");
        IsTrue("HTMLElement.name === 'HTMLElement' && typeof HTMLElement === 'function'");
        IsTrue("JSON.stringify(Object.getOwnPropertyDescriptor(window, 'Node'), ['writable','enumerable','configurable']) === '{\"writable\":true,\"enumerable\":false,\"configurable\":true}'");
        IsTrue("JSON.stringify(Object.getOwnPropertyDescriptor(Node, 'prototype'), ['writable','enumerable','configurable']) === '{\"writable\":false,\"enumerable\":false,\"configurable\":false}'");
        IsTrue("Node.prototype.constructor === Node && !Object.getOwnPropertyDescriptor(Node.prototype, 'constructor').enumerable");
        IsTrue("JSON.stringify(Object.getOwnPropertyDescriptor(Node.prototype, 'appendChild'), ['writable','enumerable','configurable']) === '{\"writable\":true,\"enumerable\":true,\"configurable\":true}'");
        IsTrue("Object.getOwnPropertyDescriptor(Element.prototype, 'tagName').set === undefined && Object.getOwnPropertyDescriptor(Element.prototype, 'tagName').enumerable");
    }

    [Fact]
    public void InterfacesWithoutAConstructorSayIllegalConstructor()
    {
        Assert.Equal("Illegal constructor", Js("try { new Node() } catch (e) { e.message }"));
        Assert.Equal("Illegal constructor", Js("try { Node() } catch (e) { e.message }"));
        JsException e = Fails("new Document()");
        Assert.Equal("Illegal constructor", e.Report!.Headline);
        Assert.Contains("instances of Document are created by the platform", e.Report.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ConstructibleInterfacesNeedNew()
    {
        IsTrue("new Headers() instanceof Headers");
        Assert.Equal("Class constructor Headers cannot be invoked without 'new'", Js("try { Headers() } catch (e) { e.message }"));
        Js("class H2 extends Headers { x() { return 5; } } var h2 = new H2();");
        IsTrue("h2 instanceof Headers && h2.x() === 5 && Object.getPrototypeOf(h2) === H2.prototype");
        IsTrue("new EventTarget() instanceof EventTarget");
    }

    [Fact]
    public void HtmlConstructorLetsAClassExtendHtmlElement()
    {
        Js("""
           class XFoo extends HTMLElement {
             constructor() { super(); this.made = true; }
             hello() { return 'hi ' + this.tagName + ' ' + this.getAttribute('k'); }
           }
           customElements.define('x-foo', XFoo);
           var a = new XFoo();
           """);
        IsTrue("a.made === true && a instanceof XFoo && a instanceof HTMLElement && Object.getPrototypeOf(a) === XFoo.prototype");
        IsTrue("a.hello() === 'hi X-FOO null'");
        IsTrue("(a.setAttribute('k', 'v'), a.hello()) === 'hi X-FOO v'");
        IsTrue("Element.prototype.getAttribute.call(a, 'k') === 'v'");

        // createElement constructs the registered class.
        IsTrue("document.createElement('x-foo') instanceof XFoo");

        // new HTMLElement() and an unregistered subclass are illegal.
        Assert.Equal("Illegal constructor", Js("try { new HTMLElement() } catch (e) { e.message }"));
        Assert.Contains("not a defined custom element class", Js("class Nope extends HTMLElement {}; try { new Nope() } catch (e) { e.message }"), StringComparison.Ordinal);
    }

    [Fact]
    public void AnElementAlreadyInTheDocumentIsUpgradedInPlace()
    {
        Js("var u = document.createElement('x-up'); document.body.appendChild(u); var before = u;");
        IsTrue("!('up' in u) && !(u instanceof HTMLDivElement)");
        Js("class XUp extends HTMLElement { constructor() { super(); this.up = 1; } } customElements.define('x-up', XUp);");
        IsTrue("u === before && u.up === 1 && u instanceof XUp");
    }

    // ---- 3. toStringTag, constants, static, unforgeable, iterables -------------------------------------------------

    [Fact]
    public void ToStringTagConstantsStaticsAndUnscopables()
    {
        Assert.Equal("[object HTMLElement]", Js("Object.prototype.toString.call(document.body)"));
        Assert.Equal("[object HTMLDivElement]", Js("Object.prototype.toString.call(document.createElement('div'))"));
        IsTrue("JSON.stringify(Object.getOwnPropertyDescriptor(Node.prototype, Symbol.toStringTag), ['writable','enumerable','configurable']) === '{\"writable\":false,\"enumerable\":false,\"configurable\":true}'");
        IsTrue("Node.ELEMENT_NODE === 1 && Node.prototype.DOCUMENT_NODE === 9 && Element.ELEMENT_NODE === 1");
        IsTrue("JSON.stringify(Object.getOwnPropertyDescriptor(Node, 'TEXT_NODE'), ['value','writable','enumerable','configurable']) === '{\"value\":3,\"writable\":false,\"enumerable\":true,\"configurable\":false}'");
        IsTrue("Object.getOwnPropertyDescriptor(Node, 'isNode').enumerable && Node.isNode.length === 1");
        IsTrue("Element.prototype[Symbol.unscopables].scrollTo === true && Object.getPrototypeOf(Element.prototype[Symbol.unscopables]) === null");
    }

    [Fact]
    public void UnforgeableAndReplaceableMembers()
    {
        IsTrue("JSON.stringify(Object.getOwnPropertyDescriptor(window, 'document'), ['enumerable','configurable']) === '{\"enumerable\":true,\"configurable\":false}'");
        IsTrue("delete window.document === false");
        Assert.Contains("Cannot redefine property: document", Js("try { Object.defineProperty(window, 'document', { value: 1 }) } catch (e) { e.message }"), StringComparison.Ordinal);
        Assert.Contains("Cannot set property document of", Js("'use strict'; try { document = 1 } catch (e) { e.message }"), StringComparison.Ordinal);
        IsTrue("window.window === window");
        Js("globalThis.window = 5;");
        IsTrue("Object.getOwnPropertyDescriptor(globalThis, 'window').value === 5 && window === 5");
    }

    [Fact]
    public void ValueIterableUsesTheArrayFunctions()
    {
        Js("var a = document.createElement('i'), b = document.createElement('b'); document.body.appendChild(a); document.body.appendChild(b); var nl = document.body.childNodes;");
        IsTrue("NodeList.prototype[Symbol.iterator] === Array.prototype.values && NodeList.prototype.forEach === Array.prototype.forEach");
        IsTrue("[...nl].length === 2 && [...nl][0] === a && Array.from(nl)[1] === b");
        IsTrue("(() => { const seen = []; nl.forEach((n, i, list) => seen.push(n.tagName + i + (list === nl))); return seen.join() === 'I0true,B1true'; })()");
        IsTrue("[...nl.keys()].join() === '0,1' && nl.entries().next().value[1] === a");
        IsTrue("Object.prototype.toString.call(nl) === '[object NodeList]'");
    }

    [Fact]
    public void PairIterableOfHeaders()
    {
        Js("var h = new Headers(); h.append('a', '1'); h.append('b', '2');");
        IsTrue("JSON.stringify([...h]) === '[[\"a\",\"1\"],[\"b\",\"2\"]]'");
        IsTrue("h[Symbol.iterator] === h.entries && JSON.stringify([...h.keys()]) === '[\"a\",\"b\"]' && JSON.stringify([...h.values()]) === '[\"1\",\"2\"]'");
        Assert.Equal("[object Headers Iterator]", Js("Object.prototype.toString.call(h.entries())"));
        IsTrue("(() => { const out = []; h.forEach(function (v, k, o) { out.push(k + v + (o === h) + (this === h)); }, h); return out.join() === 'a1truetrue,b2truetrue'; })()");
        IsTrue("(() => { const it = h.entries(); h.append('c', '3'); return [...it].length === 3; })()");
        Assert.Equal("Illegal invocation", Js("try { h.entries().next.call({}) } catch (e) { e.message }"));
        Assert.Equal("callback", Js("try { h.forEach(5) } catch (e) { /argument 'callback'/.test(e.message) ? 'callback' : e.message }"));
        IsTrue("Object.getPrototypeOf(Object.getPrototypeOf(h.entries())) === Object.getPrototypeOf(Object.getPrototypeOf([][Symbol.iterator]()))");
    }

    [Fact]
    public void MaplikeAndSetlikeWorkOnTheBackingCollections()
    {
        Js("document.body.setAttribute('id', 'main'); document.body.setAttribute('class', 'a b'); var attrs = document.body.attributes; var cl = document.body.classList;");
        IsTrue("attrs.size === 2 && attrs.get('id') === 'main' && attrs.has('class') && !attrs.has('zz') && attrs.get('zz') === undefined");
        IsTrue("JSON.stringify([...attrs.keys()]) === '[\"id\",\"class\"]' && [...attrs][0][1] === 'main'");
        IsTrue("attrs.set === undefined && attrs.delete === undefined && 'size' in attrs");
        IsTrue("(() => { const o = []; attrs.forEach((v, k, m) => o.push(k + m === attrs)); return o.length === 2; })()");
        IsTrue("cl.size === 2 && cl.has('a') && [...cl].join() === 'a,b' && cl[Symbol.iterator] === cl.values && cl.keys === cl.values");
        IsTrue("cl.add('c') === cl && cl.size === 3 && cl.delete('a') === true && [...cl].join() === 'b,c'");
        IsTrue("(() => { let same = true; cl.forEach((v, k, s) => { same = same && s === cl; }); return same; })()");
        cl_clear();
        Assert.Contains("1 argument required, but 0 found", Js("try { attrs.has() } catch (e) { e.message }"), StringComparison.Ordinal);
        Assert.Contains("Illegal invocation", Js("try { Object.getOwnPropertyDescriptor(Object.getPrototypeOf(cl), 'size').get.call({}) } catch (e) { e.message }"), StringComparison.Ordinal);

        void cl_clear()
        {
            IsTrue("(cl.clear(), cl.size === 0)");
        }
    }

    // ---- 4. legacy platform objects ---------------------------------------------------------------------------------

    [Fact]
    public void IndexedPropertiesOfALegacyPlatformObject()
    {
        Js("var a = document.createElement('i'), b = document.createElement('b'); document.body.appendChild(a); document.body.appendChild(b); var nl = document.body.childNodes;");
        IsTrue("nl[0] === a && nl[1] === b && nl[2] === undefined && nl.length === 2 && nl['1'] === b && nl[-1] === undefined");
        IsTrue("0 in nl && 1 in nl && !(2 in nl) && nl.hasOwnProperty(0) && !nl.hasOwnProperty(2)");
        IsTrue("JSON.stringify(Object.getOwnPropertyDescriptor(nl, 0), ['writable','enumerable','configurable']) === '{\"writable\":false,\"enumerable\":true,\"configurable\":true}'");
        IsTrue("Object.getOwnPropertyDescriptor(nl, 0).value === a");
        IsTrue("JSON.stringify(Object.keys(nl)) === '[\"0\",\"1\"]' && Object.getOwnPropertyNames(nl).join() === '0,1'");
        IsTrue("delete nl[0] === false && delete nl[5] === true");
        Assert.Contains("Cannot assign to read only property '0' of object", Js("'use strict'; try { nl[0] = 1 } catch (e) { e.message }"), StringComparison.Ordinal);
        IsTrue("(nl[0] = 1, nl[0] === a)");
        Assert.Contains("Cannot redefine property: 0", Js("try { Object.defineProperty(nl, '0', { value: 1 }) } catch (e) { e.message }"), StringComparison.Ordinal);
        IsTrue("Reflect.defineProperty(nl, '0', { value: 1 }) === false && Reflect.defineProperty(nl, 'extra', { value: 1, configurable: true }) === true");
        IsTrue("Reflect.preventExtensions(nl) === false && Object.isExtensible(nl)");
        Assert.Contains("Cannot prevent extensions", Js("try { Object.freeze(nl) } catch (e) { e.message }"), StringComparison.Ordinal);
        IsTrue("(nl.foo = 1, nl.foo === 1) && Object.getOwnPropertyNames(nl).join() === '0,1,extra,foo'");
        IsTrue("Array.prototype.map.call(nl, n => n.tagName).join() === 'I,B'");
        IsTrue("JSON.stringify(Array.prototype.slice.call(nl).map(n => n.tagName)) === '[\"I\",\"B\"]'");
        IsTrue("(() => { const o = []; for (const k in nl) o.push(k); return o.join() === '0,1,foo,length,item,entries,keys,values,forEach'; })()");
    }

    [Fact]
    public void NamedPropertiesAndTheOrderOfResolution()
    {
        Js("""
           var x = document.createElement('div'); x.id = 'main';
           var y = document.createElement('span'); y.id = 'length';
           document.body.appendChild(x); document.body.appendChild(y);
           var col = document.getElementsByTagName('div');
           var all = document.body.children;
           """);
        IsTrue("col.main === x && col[0] === x && col.namedItem('main') === x && col.length === 1");
        IsTrue("all.main === x && typeof all.length === 'number'");

        // 3.9.7 visibility: "length" is a property of the prototype, so the element named "length" stays hidden.
        IsTrue("all.length === 2 && all.namedItem('length') === y && !Object.getOwnPropertyNames(all).includes('length')");
        IsTrue("Object.getOwnPropertyNames(all).join() === '0,1,main'");
        IsTrue("JSON.stringify(Object.getOwnPropertyDescriptor(all, 'main'), ['writable','enumerable','configurable']) === '{\"writable\":false,\"enumerable\":true,\"configurable\":true}'");
        IsTrue("'main' in all && !('nope' in all) && all.nope === undefined");
        Assert.Contains("Cannot assign to read only property 'main'", Js("'use strict'; try { all.main = 1 } catch (e) { e.message }"), StringComparison.Ordinal);
        IsTrue("(all.main = 1, all.main === x)");
    }

    // A site that learnt a prototype's property from an ordinary object must still ask a platform object whose names come first.
    [Fact]
    public void ANamedPropertyIsNotHiddenByWhatASiteLearntFromAnOrdinaryObject()
    {
        Js("var d = document.createElement('div'); var ds = d.dataset; ds.toString = 'named';");
        Js("var o = Object.create(DOMStringMap.prototype); function f(x) { return typeof x.toString }");
        IsTrue("(f(o), f(o), f(ds) === 'string' && f(o) === 'function')");
        IsTrue("(Object.setPrototypeOf(ds, Object.create(DOMStringMap.prototype)), o = Object.create(Object.getPrototypeOf(ds)), f(o), f(o), f(ds) === 'string')");
    }

    [Fact]
    public void DatasetIsALegacyObjectWithSettersDeletersAndOverriddenBuiltIns()
    {
        Js("var d = document.createElement('div'); document.body.appendChild(d); var ds = d.dataset;");
        IsTrue("d.dataset === ds && ds.fooBar === undefined");
        IsTrue("(ds.fooBar = 'x', d.getAttribute('data-foo-bar') === 'x' && ds.fooBar === 'x')");
        IsTrue("'fooBar' in ds && Object.keys(ds).join() === 'fooBar'");
        IsTrue("JSON.stringify(Object.getOwnPropertyDescriptor(ds, 'fooBar'), ['value','writable','enumerable','configurable']) === '{\"value\":\"x\",\"writable\":true,\"enumerable\":true,\"configurable\":true}'");
        IsTrue("(d.setAttribute('data-n', '7'), ds.n === '7')");
        IsTrue("delete ds.fooBar === true && d.getAttribute('data-foo-bar') === null && ds.fooBar === undefined");

        // LegacyOverrideBuiltIns: a named property shadows a property of the prototype chain.
        IsTrue("ds.constructor === DOMStringMap");
        IsTrue("(ds.constructor = 'shadow', ds.constructor === 'shadow' && d.getAttribute('data-constructor') === 'shadow')");
        IsTrue("Object.defineProperty(ds, 'viaDefine', { value: 3 }) === ds && d.getAttribute('data-via-define') === '3'");
        Assert.Contains("Cannot redefine", Js("try { Object.defineProperty(ds, 'acc', { get() { return 1; } }) } catch (e) { e.message }"), StringComparison.Ordinal);
    }

    [Fact]
    public void TheWindowExposesNamedPropertiesOnAnObjectInItsPrototypeChain()
    {
        Js("var el = document.createElement('div'); el.id = 'main'; document.body.appendChild(el);");
        IsTrue("window.main === el && main === el && typeof main === 'object'");
        IsTrue("Object.getOwnPropertyDescriptor(window, 'main') === undefined");
        Js("var props = Object.getPrototypeOf(Window.prototype);");
        IsTrue("Object.getPrototypeOf(props) === EventTarget.prototype && Object.getPrototypeOf(Window.prototype) === props");
        IsTrue("props.hasOwnProperty('main') && Object.getOwnPropertyDescriptor(props, 'main').value === el");
        IsTrue("Object.getOwnPropertyDescriptor(props, 'main').enumerable === false && !Object.keys(props).includes('main')");
        IsTrue("Reflect.defineProperty(props, 'x', { value: 1 }) === false && Reflect.deleteProperty(props, 'main') === false && Reflect.preventExtensions(props) === false");
        IsTrue("Reflect.setPrototypeOf(props, Object.prototype) === false && Reflect.setPrototypeOf(props, EventTarget.prototype) === true");

        // An own property of the global object wins over a named property (3.9.7 and 3.7.4.1).
        Js("var main = 'mine';");
        IsTrue("main === 'mine' && window.main === 'mine'");
        // The named properties object still shows the name: only what is above it on the chain hides a name there.
        IsTrue("props.main === el && Window.prototype.main === el && Object.getOwnPropertyDescriptor(props, 'main').value === el");
        Assert.Equal("ReferenceError", Js("try { nothingHere } catch (e) { e.name }"));
    }

    [Fact]
    public void OnlyObjectsAboveTheNamedPropertiesObjectHideAName()
    {
        Js("""
            var ids = ['onProto', 'onTarget', 'onObject', 'toString'];
            var els = ids.map(id => { var e = document.createElement('div'); e.id = id; document.body.appendChild(e); return e; });
            var props = Object.getPrototypeOf(Window.prototype);
            Window.prototype.onProto = 'p';
            EventTarget.prototype.onTarget = 't';
            Object.prototype.onObject = 'o';
            """);
        IsTrue("window.onProto === 'p' && props.onProto === els[0] && Object.getOwnPropertyDescriptor(props, 'onProto').value === els[0]");
        IsTrue("window.onTarget === 't' && !Object.hasOwn(props, 'onTarget') && props.onTarget === 't'");
        IsTrue("window.onObject === 'o' && !Object.hasOwn(props, 'onObject')");
        IsTrue("!Object.hasOwn(props, 'toString') && typeof window.toString === 'function'");
        IsTrue("delete EventTarget.prototype.onTarget && Object.hasOwn(props, 'onTarget') && window.onTarget === els[1]");
        Js("delete Object.prototype.onObject;");
    }

    private sealed class BoomHandler : JsLegacyPlatformHandler
    {
        public override bool SupportsIndexed => true;

        public override bool TryGetIndexed(JsHostObject self, uint index, out JsValue value) => throw new InvalidOperationException("nope");
    }

    [Fact]
    public void LegacyHandlerFailuresReachScriptAsErrors()
    {
        JsRealm realm = _engine.MainRealm;
        JsInterface boom = realm.DefineInterface(new JsInterfaceDefinition("Boom", new JsBrand("Boom")) { LegacyHandler = new BoomHandler() });
        realm.DefineData(realm.Global, "boom", JsValue.FromObject(boom.NewObject(new object())));
        Assert.Equal("System.InvalidOperationException", Js("try { boom[0] } catch (e) { e.dotnetType }"));
        JsException e = Fails("boom[3]");
        Assert.Equal("InvalidOperationException: nope", e.Report!.Headline);
        Assert.IsType<InvalidOperationException>(e.InnerException);
        Assert.Contains("Boom indexed property getter", e.Report.ToString(), StringComparison.Ordinal);

        // A script error raised while converting a value for a setter passes through unchanged.
        Js("var d = document.createElement('div'); var ds = d.dataset;");
        Assert.Equal("RangeError", Js("try { ds.a = { toString() { throw new RangeError('x'); } } } catch (e) { e.name }"));
    }

    private sealed class NamedK : JsLegacyPlatformHandler
    {
        public override bool SupportsNamed => true;

        public override bool TryGetNamed(JsHostObject self, string name, out JsValue value)
        {
            value = JsValue.FromNumber(1);
            return name == "k";
        }
    }

    [Fact]
    public void APrototypeChainOfPlatformObjectsOfAnyLengthEndsInAValueOrARangeError()
    {
        JsRealm realm = _engine.MainRealm;
        JsInterface item = realm.DefineInterface(new JsInterfaceDefinition("Item", new JsBrand("Item")) { LegacyHandler = new NamedK() });
        _engine.DefineGlobalFunction("item", 0, (_, _) => JsValue.FromObject(item.NewObject(new object())));
        Js("var chain = item(); for (var i = 0; i < 5000; i++) chain = Object.setPrototypeOf(item(), chain);");

        // A read walks the chain as a loop; what asks each platform object about the rest of it counts levels.
        Assert.Equal("undefined", Js("typeof chain.absent"));
        Assert.Equal("1", Js("String(chain.k)"));
        Assert.Equal("RangeError", Js("try { chain.absent = 1 } catch (e) { e.name }"));
    }

    [Fact]
    public void AGuardedLegacyPlatformObjectAsksBeforeItsSettersAndDeleterRun()
    {
        Js("var d = document.createElement('div'); var ds = d.dataset; ds.kept = 'v';");
        JsRealm realm = _engine.MainRealm;
        var asked = new List<string>();
        realm.GuardObject(realm.Get(realm.Global, "ds").AsObject!, m =>
        {
            asked.Add(m.Kind + " " + realm.ToDisplayString(m.Key));
            throw realm.NewException("TypeError", "no");
        });

        Assert.Equal("v undefined v", Js("""
            for (const attack of [() => ds.kept = 'x', () => ds['added'] = 'x', () => delete ds.kept, () => Object.defineProperty(ds, 'kept', { value: 'x' }), () => Reflect.set({}, 'kept', 'x', ds)]) {
              try { attack() } catch {}
            }
            [ds.kept, ds.added, d.getAttribute('data-kept')].join(' ').replace('  ', ' undefined ')
            """));
        Assert.Equal(["DefineProperty kept", "DefineProperty added", "DeleteProperty kept", "DefineProperty kept", "DefineProperty kept"], asked);
    }

    // ---- 5. a host-defined global --------------------------------------------------------------------------------------

    [Fact]
    public void TheGlobalObjectIsAPlatformObjectWithItsOwnPrototypeChain()
    {
        IsTrue("globalThis === window && Object.getPrototypeOf(window) === Window.prototype && window instanceof Window && window instanceof EventTarget");
        IsTrue("Object.getPrototypeOf(Object.getPrototypeOf(Object.getPrototypeOf(Window.prototype))) === Object.prototype");
        IsTrue("Object.prototype.toString.call(window) === '[object Window]'");
        IsTrue("typeof Array === 'function' && typeof Map === 'function' && Array.isArray([]) && typeof Intl === 'object'");
        IsTrue("(0, eval)('this') === window && this === window");
        IsTrue("Object.getOwnPropertyDescriptor(window, 'log').enumerable === true");
        IsTrue("window.hasOwnProperty('log') && !Window.prototype.hasOwnProperty('log')");
        Js("var viaVar = 3; function viaFn() {} let viaLet = 4;");
        IsTrue("window.viaVar === 3 && typeof window.viaFn === 'function' && window.viaLet === undefined");
        Assert.Same(_dom.WindowObject, _engine.Global);
        Assert.Same(_dom.WindowObject, _engine.MainRealm.Global);
        window_listener();

        void window_listener()
        {
            Js("var got = 0; addEventListener('go', function () { got++; }); dispatchEvent('go'); window.dispatchEvent('go');");
            IsTrue("got === 2");
        }
    }

    [Fact]
    public void ASecondRealmGetsItsOwnHostGlobalAndSharesTheBrands()
    {
        MiniDomRuntime? domB = null;
        JsRealm b = _engine.CreateRealm(r => (domB = MiniDomRuntime.Create(r)).WindowObject);
        Assert.Same(domB!.WindowObject, b.Global);
        Assert.True(b.Evaluate("window === globalThis && window instanceof Window && typeof Map === 'function'", "t.js", Ct).AsBoolean);

        // One C# object, one wrapper per realm; each with its realm's prototype.
        JsHostObject inA = _dom.Wrap(_dom.Window.Document.Body);
        JsHostObject inB = domB.Wrap(_dom.Window.Document.Body);
        Assert.NotSame(inA, inB);
        Assert.Same(inA, _dom.Wrap(_dom.Window.Document.Body));
        Assert.Same(inA.Target, inB.Target);
        Assert.Same(domB.HtmlElement.Prototype, _engine.MainRealm.GetPrototypeOf(inB));
        Assert.Same(_dom.HtmlElement.Prototype, _engine.MainRealm.GetPrototypeOf(inA));

        // Brand checks ignore realms: A's method works on B's object and the other way round.
        _engine.MainRealm.DefineData(_engine.Global, "fromB", JsValue.FromObject(inB));
        IsTrue("Element.prototype.getAttribute.call(fromB, 'x') === null && !(fromB instanceof HTMLElement)");
        b.DefineData(b.Global, "fromA", JsValue.FromObject(inA));
        Assert.True(b.Evaluate("Element.prototype.getAttribute.call(fromA, 'x') === null && !(fromA instanceof HTMLElement)", "t.js", Ct).AsBoolean);

        // A TypeError thrown by B's function is B's TypeError.
        _engine.MainRealm.DefineData(_engine.Global, "bGet", b.Get(b.Get(b.Get(b.Global, "Element").AsObject!, "prototype").AsObject!, "getAttribute"));
        IsTrue("(() => { try { bGet.call({}) } catch (e) { return !(e instanceof TypeError); } })()");
    }

    [Fact]
    public void NewTargetFromAnotherRealmFallsBackToThatRealmsPrototype()
    {
        MiniDomRuntime? domB = null;
        JsRealm b = _engine.CreateRealm(r => (domB = MiniDomRuntime.Create(r)).WindowObject);
        _engine.MainRealm.DefineData(_engine.Global, "NT", b.Evaluate("(function () {})", "t.js", Ct));
        Js("NT.prototype = null; var h = Reflect.construct(Headers, [], NT);");
        Assert.Same(domB!.Headers.Prototype, _engine.MainRealm.GetPrototypeOf(((JsHostObject)_engine.Evaluate("h", "t.js", Ct).AsObject!)));
        Assert.Same(b, _engine.MainRealm.RealmOf(_engine.Evaluate("NT", "t.js", Ct).AsObject!));
    }

    // ---- WindowProxy -----------------------------------------------------------------------------------------------------

    [Fact]
    public void AWindowProxyHasItsChildWindowsAtTheirIndexes()
    {
        JsRealm a = _engine.MainRealm;
        JsObject proxy = a.NewWindowProxy(_dom.WindowObject);
        a.SetGlobalThisValue(proxy);
        Js("var kids = [{}, {}]; var at = i => i < kids.length ? kids[i] : undefined; Object.prototype[1] = 'inherited'; Object.prototype[5] = 'inherited';");
        JsRealm.SetWindowProxyIndexedProperties(proxy, _engine.Evaluate("at", "t.js", Ct).AsObject);

        Assert.Equal("true,true,true,true", Js("[window[0] === kids[0], window['1'] === kids[1], window[5] === 'inherited', window[7] === undefined].join()"));
        Assert.Equal("true,true,false,false", Js("[0 in window, 5 in window, 7 in window, Object.prototype.hasOwnProperty.call(window, 5)].join()"));
        IsTrue("(d => d.value === kids[0] && !d.writable && d.enumerable && d.configurable)(Object.getOwnPropertyDescriptor(window, 0))");
        IsTrue("Object.keys(window).slice(0, 2).join() === '0,1' && Reflect.ownKeys(window).filter(k => k === '0').length === 1");
        IsTrue("!Reflect.set(window, 0, 1) && !Reflect.set(window, 7, 1) && !Reflect.defineProperty(window, 7, { value: 1 })");
        IsTrue("!Reflect.deleteProperty(window, 0) && Reflect.deleteProperty(window, 7)");
        Js("kids.pop()");
        IsTrue("window[1] === 'inherited' && delete window[1]");

        // What a guard gives a realm it turns away answers for its own indexes: nothing of the child windows.
        JsRealm other = _engine.CreateRealm();
        JsObject refused = other.NewObject();
        a.GuardWindowProxy(proxy, asking => ReferenceEquals(asking, a) ? null : refused);
        other.DefineData(other.Global, "w", JsValue.FromObject(proxy));
        Assert.Equal("undefined,false,0", _engine.ToDisplayString(other.Evaluate("[String(w[0]), 0 in w, Reflect.ownKeys(w).length].join()", "t.js", Ct)));
        a.GuardWindowProxy(proxy, null);

        JsRealm.SetWindowProxyTarget(proxy, _dom.WindowObject);
        IsTrue("window[0] === undefined && Reflect.set(window, 0, 1) && window[0] === 1");
    }

    [Fact]
    public void ALookThatNeedsNoChildWindowAsksOnlyWhetherThereIsOne()
    {
        JsRealm a = _engine.MainRealm;
        JsObject proxy = a.NewWindowProxy(_dom.WindowObject);
        a.SetGlobalThisValue(proxy);
        Js("var made = 0; var at = (i, presence) => i < 2 ? (presence ? true : ++made && {}) : undefined;");
        JsRealm.SetWindowProxyIndexedProperties(proxy, _engine.Evaluate("at", "t.js", Ct).AsObject);

        IsTrue("Object.prototype.hasOwnProperty.call(window, 0) && Object.hasOwn(window, 1) && !Object.hasOwn(window, 2)");
        IsTrue("1 in window && !(2 in window) && Object.prototype.propertyIsEnumerable.call(window, 0) && !delete window[0]");
        IsTrue("Reflect.ownKeys(window).slice(0, 2).join() === '0,1' && !Reflect.set(window, 0, 1)");
        Assert.True(proxy.IsDeferred(new PropertyKey("0")));
        IsTrue("made === 0");
        IsTrue("typeof window[0] === 'object' && made === 1");
    }

    [Fact]
    public void AWindowProxyKeepsItsIdentityWhenTheWindowIsSwapped()
    {
        JsRealm a = _engine.MainRealm;
        JsObject proxy = a.NewWindowProxy(_dom.WindowObject);
        a.SetGlobalThisValue(proxy);
        Assert.Same(proxy, a.GlobalThisValue);
        IsTrue("window === globalThis && this === globalThis && (function () { return this; })() === window");
        IsTrue("window.document === document && window.Array === Array && 'document' in window");
        IsTrue("window instanceof Window && Object.getPrototypeOf(window) === Window.prototype");
        Js("window.stash = 1; var w = window; var oldDoc = document;");
        IsTrue("stash === 1 && Object.keys(w).includes('stash')");
        Js("window.log('via proxy');");
        Assert.Equal(["via proxy"], _dom.Window.Log);
        IsTrue("Reflect.preventExtensions(window) === false && Reflect.setPrototypeOf(window, null) === false && Object.isExtensible(window)");
        IsTrue("delete window.stash && !('stash' in window)");

        // Navigation: a new Window in a new realm; the proxy is the same object.
        MiniDomRuntime? domB = null;
        JsRealm b = _engine.CreateRealm(r => (domB = MiniDomRuntime.Create(r)).WindowObject);
        JsRealm.SetWindowProxyTarget(proxy, b.Global);
        Assert.Same(b.Global, JsRealm.GetWindowProxyTarget(proxy));
        IsTrue("w === window");
        Assert.Same(domB!.Window.Document, ((DomDocument)((JsHostObject)a.Get(proxy, "document").AsObject!).Target));
        a.Set(proxy, "afterNav", JsValue.FromNumber(7));
        Assert.Equal(7, b.Get(b.Global, "afterNav").AsNumber);
        IsTrue("w.document !== oldDoc && w.stash === undefined");
        Js("w.log('after');");
        Assert.Equal(["after"], domB.Window.Log);
        Assert.Throws<ArgumentException>(() => JsRealm.SetWindowProxyTarget(_dom.WindowObject, b.Global));

        // A host that watches the proxy hears each key read or written through it, from either realm, and no more once it stops.
        var heard = new List<string>();
        JsRealm.ObserveWindowProxy(proxy, k => heard.Add(k.IsString ? k.AsString : "symbol"));
        Js("w.name; w.stash = 1; w.log('x'); w[0]; w[Symbol.toStringTag]; 'name' in w;");
        Assert.Equal(["name", "stash", "log", "0", "symbol"], heard);
        JsRealm.ObserveWindowProxy(proxy, null);
        Js("w.name");
        Assert.Equal(5, heard.Count);

        // A .NET exception of the observer's is an Error to the script, and what the observer reads through the proxy is not told of again.
        int calls = 0;
        JsRealm.ObserveWindowProxy(proxy, _ =>
        {
            calls++;
            a.Get(proxy, "name");
            throw new InvalidOperationException("no");
        });
        Js("var got = ''; try { w.name } catch (e) { got = e.constructor.name }");
        Assert.Equal(1, calls);
        Js("if (got !== 'Error') throw new Error('got ' + got)");

        // Running out of memory or stack in the observer is not an error the script can catch: the run ends at a limit.
        foreach ((Exception thrown, LimitKind kind) in new (Exception, LimitKind)[] { (Thrown<OutOfMemoryException>(), LimitKind.Memory), (Thrown<InsufficientExecutionStackException>(), LimitKind.NativeDepth) })
        {
            JsRealm.ObserveWindowProxy(proxy, _ => throw thrown);
            JsLimitException limit = Assert.Throws<JsLimitException>(() => Js("try { w.name } catch (e) { }"));
            Assert.Equal(kind, limit.Kind);
        }

        JsRealm.ObserveWindowProxy(proxy, null);
    }

    [Fact]
    public void AGuardedWindowProxyGivesARealmItTurnsAwayTheStandInAndNothingElse()
    {
        JsRealm a = _engine.MainRealm;
        JsObject proxy = a.NewWindowProxy(_dom.WindowObject);
        a.SetGlobalThisValue(proxy);
        Js("window.secret = 1; window.fn = function () { return 'A'; };");
        JsRealm b = _engine.CreateRealm(r => MiniDomRuntime.Create(r).WindowObject);
        b.DefineData(b.Global, "other", JsValue.FromObject(proxy));
        object Run(string source) => b.ToDisplayString(b.Evaluate(source, "b.js", Ct));
        Run("function read() { return other.secret; } function readOwn() { return other.window === other; }");
        JsObject standIn = b.Evaluate("(function () { const deny = () => { throw new RangeError('denied'); };"
            + " return new Proxy({ __proto__: null }, { get(t, k) { return k === 'open' ? 'yes' : deny(); }, set: deny, has: deny,"
            + " getOwnPropertyDescriptor: deny, defineProperty: deny, deleteProperty: deny, ownKeys() { return ['open']; },"
            + " getPrototypeOf() { return null; }, setPrototypeOf() { return false; }, preventExtensions() { return false; } }); })()", "s.js", Ct).AsObject!;
        bool denied = false;
        var asked = new List<JsRealm>();

        // Read often enough, before the guard is set, for the sites to have their caches.
        Run("for (var i = 0; i < 5000; i++) { read(); other.document; other.fn(); }");
        a.GuardWindowProxy(proxy, realm =>
        {
            asked.Add(realm);
            return denied ? standIn : null;
        });
        Assert.Equal("1,A,true", Run("[read(), other.fn(), readOwn()].join()"));
        Assert.All(asked, r => Assert.Same(b, r));
        Assert.NotEmpty(asked);
        asked.Clear();
        Js("window.secret; 'secret' in window; Object.keys(window); this.secret");
        Assert.Empty(asked);

        // The answer is asked at each access: the same sites, warm, are turned away from one access to the next.
        denied = true;
        foreach (string access in new[]
        {
            "read()", "other.secret", "other['secret']", "other.fn()", "other.document", "other.secret = 2", "'secret' in other", "delete other.secret",
            "Object.getOwnPropertyDescriptor(other, 'secret')", "Object.defineProperty(other, 'secret', { value: 3 })", "Reflect.get(other, 'secret')",
            "Object.prototype.hasOwnProperty.call(other, 'secret')", "with (other) { secret }", "new Proxy(other, {}).secret",
            "Object.create(other).secret", "Reflect.get({ __proto__: other }, 'secret', {})", "JSON.stringify(other)",
        })
        {
            Assert.Equal("RangeError", Run("try { " + access + "; 'reached' } catch (e) { e.constructor.name }"));
        }

        Assert.Equal("yes,open,null,false,false", Run("[other.open, Reflect.ownKeys(other).join(), String(Object.getPrototypeOf(other)), Reflect.setPrototypeOf(other, {}), Reflect.preventExtensions(other)].join()"));

        // A brand check does not see through to the window either, with an accessor or an operation of the asker's own realm.
        Assert.Equal("TypeError", Run("try { Object.getOwnPropertyDescriptor(globalThis, 'document').get.call(other); 'reached' } catch (e) { e.constructor.name }"));
        Assert.Equal("TypeError", Run("try { log.call(other, 'x'); 'reached' } catch (e) { e.constructor.name }"));
        Assert.Equal("1", Js("String(window.secret)"));

        // An observer hears of what reaches the window, not of what is refused.
        var heard = new List<string>();
        JsRealm.ObserveWindowProxy(proxy, k => heard.Add(k.AsString));
        Run("try { other.secret } catch {} try { other.secret = 4 } catch {}");
        Assert.Empty(heard);
        denied = false;
        Run("other.secret; other.seen = 1");
        Assert.Equal(["secret", "seen"], heard);
        JsRealm.ObserveWindowProxy(proxy, null);

        // What the guard throws is the access's failure: nothing of the window is reached.
        a.GuardWindowProxy(proxy, _ => throw new InvalidOperationException("no"));
        Assert.Equal("Error", Run("try { other.secret; 'reached' } catch (e) { e.constructor.name }"));
        // Whether something is still to be made is not a read: a host's question during another realm's run does not ask the guard.
        b.DefineData(b.Global, "unmade", JsValue.FromObject(b.NewFunction("unmade", 0, (_, _) =>
            JsValue.FromBoolean(proxy.IsDeferred("secret") || proxy.IsUnmadeAccessor("secret")))));
        Assert.Equal("false", Run("try { String(unmade()) } catch (e) { e.message }"));
        a.GuardWindowProxy(proxy, _ => { a.Get(proxy, "secret"); return null; });
        Assert.Equal("Error", Run("try { other.secret; 'reached' } catch (e) { e.constructor.name }"));

        a.GuardWindowProxy(proxy, null);
        Assert.Equal("1", Run("String(read())"));
        Assert.Throws<ArgumentException>(() => a.GuardWindowProxy(_dom.WindowObject, null));
    }

    // ---- 7. boundary errors ------------------------------------------------------------------------------------------------

    [Fact]
    public void ABadArgumentNamesTheMemberThePathAndTheTypes()
    {
        JsException e = Fails("const p = document.createElement('p');\ndocument.body.appendChild({ tag: p });");
        Assert.Equal("TypeError", e.Report!.Kind);
        Assert.Equal("Node.appendChild: argument 'node' must be a Node object, got an object with key tag", e.Report.Headline);
        string text = e.Report.ToString();
        Assert.Contains("`node` is an object with key tag, expected a Node object", text, StringComparison.Ordinal);
        Assert.Contains("= note: host function: appendChild(Node node)", text, StringComparison.Ordinal);
        Assert.Contains(e.Report.Stack, f => f.IsHost && f.Function == "Node.appendChild");

        JsException n = Fails("document.body.setAttribute('only')");
        Assert.Equal("Element.setAttribute: 2 arguments required, but 1 found.", n.Report!.Headline);
        Assert.Contains("called with 1 argument, needs at least 2", n.Report.ToString(), StringComparison.Ordinal);

        JsException t = Fails("document.body.setAttribute(5, 'x')");
        Assert.Contains("argument 'name' must be a string (DOMString), got number 5", t.Report!.Headline, StringComparison.Ordinal);

        JsException o = Fails("document.body.scrollTo({ left: 1, top: '10' })");
        Assert.Equal("Element.scrollTo: argument 'options.top' must be a number (unrestricted double), got string \"10\"", o.Report!.Headline);

        JsException d = Fails("customElements.define('x-bad', {})");
        Assert.Contains("argument 'constructor' must be a constructor", d.Report!.Headline, StringComparison.Ordinal);
    }

    [Fact]
    public void ThePlatformErrorsKeepV8MessageAndStackFormat()
    {
        Assert.Equal("TypeError: Illegal invocation", Js("try { Element.prototype.getAttribute.call({}) } catch (e) { e.stack.split('\\n')[0] }"));
        string stack = Js("try { document.body.appendChild(1) } catch (e) { e.stack }");
        Assert.StartsWith("TypeError: Node.appendChild: argument 'node'", stack, StringComparison.Ordinal);
        Assert.Contains("    at t.js:1:", stack, StringComparison.Ordinal);
    }

    // ---- limits and recording ----------------------------------------------------------------------------------------------

    [Fact]
    public void CreatingPlatformObjectsIsChargedToTheMemoryLimit()
    {
        MiniDomRuntime? dom = null;
        var engine = new ScriptEngine(new ScriptEngineOptions
        {
            Limits = new EngineLimits { Fuel = 500_000_000, MaxAllocatedBytes = 8L << 20 },
            CreateGlobal = r => (dom = MiniDomRuntime.Create(r)).WindowObject,
        });
        JsLimitException e = Assert.Throws<JsLimitException>(() => engine.Evaluate("const keep = []; for (;;) keep.push(new Headers());", "t.js", Ct));
        Assert.Equal(LimitKind.Memory, e.Kind);
        Assert.NotNull(dom);
    }

    [Fact]
    public void OperationsAreRecordedLikeAnyHostFunctionAndReplay()
    {
        JsValue v = _engine.Evaluate("document.body.setAttribute('k', 'v'); const h = document.body.getAttribute('k'); h + ':' + document.body.tagName", "t.js", Ct);
        Assert.Equal("v:BODY", v.AsString);
        MiniDomRuntime? dom = null;
        ReplayResult r = ScriptEngine.Replay(_engine.RecordLog, new ReplayOptions { CreateGlobal = realm => (dom = MiniDomRuntime.Create(realm)).WindowObject }, Ct);
        Assert.Null(r.Divergence);
        Assert.Null(r.Exception);
        Assert.Equal("v:BODY", r.Value.AsString);
        Assert.NotNull(dom);
    }

    [Fact]
    public void AFailedRunIsExplainedByReplayingPlatformCalls()
    {
        JsException e = Fails("const el = document.createElement('div');\nel.setAttribute('a', 'b');\nel.getAttribute('a').nope.deeper");
        Assert.Contains("Cannot read properties of undefined", e.Report!.Headline, StringComparison.Ordinal);
        Assert.DoesNotContain("explanation unavailable", e.Report.ToString(), StringComparison.Ordinal);
    }
}
