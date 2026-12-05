using RecursiveAI.OneEcma.Tests.MiniDom;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>Callback interfaces, namespaces, legacy factory functions and async iterables on the platform-object API, through the mini DOM.</summary>
public sealed class PlatformConstructsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly ScriptEngine _engine;
    private readonly MiniDomRuntime _dom;

    public PlatformConstructsTests()
    {
        MiniDomRuntime? dom = null;
        _engine = new ScriptEngine(new ScriptEngineOptions
        {
            Limits = new EngineLimits { Fuel = 50_000_000, MaxAllocatedBytes = 256L << 20 },
            CreateGlobal = r => (dom = MiniDomRuntime.Create(r)).WindowObject,
        });
        _dom = dom!;
    }

    private string Js(string source) => _engine.ToDisplayString(_engine.Evaluate(source, "t.js", Ct));

    private async Task<string> JsAsync(string source) => _engine.ToDisplayString(await _engine.EvaluateAsync(source, "t.js", Ct));

    private void IsTrue(string expr) => Assert.Equal("true", Js("String(" + expr + ")"));

    private JsException Fails(string source)
    {
        JsException e = Assert.Throws<JsException>(() => _engine.Evaluate(source, "t.js", Ct));
        Assert.NotNull(e.Report);
        return e;
    }

    // ---- callback interfaces -----------------------------------------------------------------------------------

    [Fact]
    public void AFunctionAndAnObjectBothWorkAsAnEventListener()
    {
        Assert.Equal("fn:true obj:true", Js("""
            var out = [];
            var t = new EventTarget();
            t.addEventListener('e', function (ev) { out.push('fn:' + (this === t)); });
            var o = { handleEvent(ev) { out.push('obj:' + (this === o)); } };
            t.addEventListener('e', o);
            t.dispatchEvent('e');
            out.join(' ')
            """));
    }

    [Fact]
    public void TheOperationIsReadWhenTheEventFiresNotWhenTheListenerIsAdded()
    {
        Assert.Equal("1", Js("var n = 0; var o = {}; var t = new EventTarget(); t.addEventListener('e', o); o.handleEvent = () => { n++; }; t.dispatchEvent('e'); String(n)"));
    }

    [Fact]
    public void AListenerWithoutTheOperationIsReportedAndTheNextOneRuns()
    {
        Assert.Equal("2", Js("var n = 0; var t = new EventTarget(); t.addEventListener('e', {}); t.addEventListener('e', () => { n++; }); t.addEventListener('e', () => { throw new Error('boom'); }); t.addEventListener('e', () => { n++; }); t.dispatchEvent('e'); String(n)"));
        Assert.Equal(2, _dom.Reported.Count);
        Assert.Equal("TypeError: callback.handleEvent is not a function", _dom.Reported[0]);
        Assert.Equal("Error: boom", _dom.Reported[1]);
    }

    [Fact]
    public void ABadListenerNamesTheMemberAndTheArgument()
    {
        JsException e = Fails("const t = new EventTarget();\nt.addEventListener('e', 5);");
        string text = e.Report!.ToString();
        Assert.Contains("EventTarget.addEventListener", text, StringComparison.Ordinal);
        Assert.Contains("callback", text, StringComparison.Ordinal);
        Assert.Contains("handleEvent", text, StringComparison.Ordinal);
        Assert.Equal("TypeError", Js("try { new EventTarget().addEventListener('e', 'x') } catch (x) { x.name }"));
        Js("new EventTarget().addEventListener('e', null); new EventTarget().addEventListener('e', undefined);");
    }

    [Fact]
    public void RemoveEventListenerComparesTheScriptObject()
    {
        Assert.Equal("1", Js("var n = 0; var f = () => { n++; }; var o = { handleEvent() { n += 10; } }; var t = new EventTarget(); t.addEventListener('e', f); t.addEventListener('e', o); t.removeEventListener('e', o); t.dispatchEvent('e'); String(n)"));
    }

    [Fact]
    public void AnEventHandlerAttributeTreatsNonObjectsAsNull()
    {
        Assert.Equal("null|fn|null|null", Js("""
            var t = new EventTarget(); var r = [];
            r.push(String(t.onclick));
            var f = () => {}; t.onclick = f; r.push(t.onclick === f ? 'fn' : 'other');
            t.onclick = 5; r.push(String(t.onclick));
            t.onclick = {}; r.push(String(t.onclick));
            r.join('|')
            """));
        Assert.Equal("1", Js("var n = 0; var t = new EventTarget(); t.onclick = () => { n++; }; t.dispatchEvent('click'); String(n)"));
    }

    [Fact]
    public void ACallbackInterfaceWithConstantsHasAnInterfaceObjectWithoutAPrototype()
    {
        IsTrue("NodeFilter.FILTER_ACCEPT === 1 && NodeFilter.FILTER_REJECT === 2 && NodeFilter.FILTER_SKIP === 3");
        IsTrue("typeof NodeFilter === 'function' && NodeFilter.length === 0 && NodeFilter.name === 'NodeFilter' && !('prototype' in NodeFilter)");
        IsTrue("Object.getOwnPropertyDescriptor(NodeFilter, 'FILTER_SKIP').writable === false && Object.getOwnPropertyDescriptor(NodeFilter, 'FILTER_SKIP').enumerable");
        IsTrue("Object.getOwnPropertyDescriptor(globalThis, 'NodeFilter').enumerable === false");
        Assert.Equal("NodeFilter is not a constructor", Js("try { new NodeFilter() } catch (e) { e.message }"));
        Assert.Equal("Illegal constructor", Js("try { NodeFilter() } catch (e) { e.message }"));
    }

    [Fact]
    public void AFilterIsAFunctionOrAnObjectWithAcceptNode()
    {
        Js("document.body.appendChild(document.createElement('p')); document.body.appendChild(document.createElement('div'));");
        Assert.Equal("P", Js("document.filterElements(e => e.tagName === 'P' ? NodeFilter.FILTER_ACCEPT : NodeFilter.FILTER_SKIP).join()"));
        Assert.Equal("BODY,P,DIV", Js("document.filterElements({ acceptNode(e) { return NodeFilter.FILTER_ACCEPT; } }).join()").Replace("HTML,", string.Empty, StringComparison.Ordinal));
        Assert.Equal("boom", Js("try { document.filterElements({ acceptNode() { throw new Error('boom'); } }) } catch (e) { e.message }"));
        JsException e = Fails("document.filterElements({});");
        Assert.Equal("filter.acceptNode is not a function", e.Report!.Headline);
        Assert.Contains("Document.filterElements", e.Report.ToString(), StringComparison.Ordinal);
        JsException e2 = Fails("document.filterElements(1);");
        Assert.Contains("filter", e2.Report!.ToString(), StringComparison.Ordinal);
    }

    // ---- namespaces ----------------------------------------------------------------------------------------------

    [Fact]
    public void ANamespaceIsAPlainObjectWithTheNameAsItsToStringTag()
    {
        IsTrue("Object.getPrototypeOf(console) === Object.prototype && Object.getPrototypeOf(CSS) === Object.prototype");
        Assert.Equal("[object console]", Js("Object.prototype.toString.call(console)"));
        Assert.Equal("[object CSS]", Js("String(CSS)"));
        IsTrue("JSON.stringify(Object.getOwnPropertyDescriptor(console, Symbol.toStringTag)) === '{\"value\":\"console\",\"writable\":false,\"enumerable\":false,\"configurable\":true}'");
        IsTrue("Object.getOwnPropertyDescriptor(globalThis, 'console').writable && !Object.getOwnPropertyDescriptor(globalThis, 'console').enumerable");
        IsTrue("typeof console === 'object' && !('constructor' in Object.create(null)) && console.constructor === Object");
    }

    [Fact]
    public void NamespaceOperationsAttributesAndConstantsHaveTheirDescriptors()
    {
        IsTrue("JSON.stringify(Object.keys(console)) === '[\"log\",\"level\",\"VERBOSE\"]'");
        IsTrue("Object.getOwnPropertyDescriptor(console, 'log').writable && Object.getOwnPropertyDescriptor(console, 'log').enumerable && Object.getOwnPropertyDescriptor(console, 'log').configurable");
        IsTrue("Object.getOwnPropertyDescriptor(console, 'level').get.name === 'get level' && Object.getOwnPropertyDescriptor(console, 'level').set === undefined");
        IsTrue("!Object.getOwnPropertyDescriptor(console, 'VERBOSE').writable && !Object.getOwnPropertyDescriptor(console, 'VERBOSE').configurable");
        Assert.Equal("info", Js("console.level = 'x'; console.level"));
        Js("const { log } = console; log('a', 1); console.log('b');");
        Assert.Equal(["console: a 1", "console: b"], _dom.Window.Log);
        IsTrue("CSS.supports('display', 'block') && !CSS.supports('x', 'y')");
        Assert.Equal("CSS.supports: 2 arguments required, but 1 found.", Js("try { CSS.supports('display') } catch (e) { e.message }"));
    }

    [Fact]
    public void ADuplicateNamespaceIsRefusedAndAPartialOneAddsMembers()
    {
        JsRealm realm = _dom.Realm;
        Assert.Throws<InvalidOperationException>(() => realm.DefineNamespace("console"));
        Assert.NotNull(realm.GetNamespace("console"));
        Assert.Null(realm.GetNamespace("nope"));
        realm.GetNamespace("console")!.Operation("warn", 0, (_, _) => JsValue.FromString("w"));
        Assert.Equal("w", Js("console.warn()"));
    }

    // ---- legacy factory functions ----------------------------------------------------------------------------------

    [Fact]
    public void AFactoryFunctionCreatesInstancesWithTheInterfacePrototype()
    {
        IsTrue("new Image() instanceof HTMLElement && Object.getPrototypeOf(new Image()) === HTMLElement.prototype");
        IsTrue("Image.prototype === HTMLElement.prototype && Image.name === 'Image' && Image.length === 0");
        IsTrue("Object.getOwnPropertyDescriptor(Image, 'prototype').writable === false && !Object.getOwnPropertyDescriptor(Image, 'prototype').configurable && !Object.getOwnPropertyDescriptor(Image, 'prototype').enumerable");
        IsTrue("HTMLElement.prototype.constructor === HTMLElement && Image !== HTMLElement");
        Assert.Equal("IMG:5", Js("var i = new Image(5); i.tagName + ':' + i.getAttribute('width')"));
        IsTrue("Object.getOwnPropertyDescriptor(globalThis, 'Image').writable && !Object.getOwnPropertyDescriptor(globalThis, 'Image').enumerable");
    }

    [Fact]
    public void AFactoryFunctionNeedsNew()
    {
        Assert.Equal("Class constructor Image cannot be invoked without 'new'", Js("try { Image() } catch (e) { e.message }"));
        IsTrue("(() => { class X extends Image {} return new X() instanceof X && new X() instanceof HTMLElement; })()");
    }

    // ---- async iterable --------------------------------------------------------------------------------------------

    [Fact]
    public async Task AnAsyncIterableWorksWithForAwait()
    {
        Assert.Equal("a,b,c", await JsAsync("(async () => { var out = []; for await (const c of new ReadableStream(['a', 'b', 'c'])) out.push(c); return out.join(); })()"));
        Assert.Equal("a,b", await JsAsync("(async () => { var out = []; for await (const c of new ReadableStream(['a', 'b']).values()) out.push(c); return out.join(); })()"));
    }

    [Fact]
    public async Task TheAsyncIteratorHasTheSpecShape()
    {
        IsTrue("ReadableStream.prototype[Symbol.asyncIterator] === ReadableStream.prototype.values");
        IsTrue("!('keys' in ReadableStream.prototype) && !('entries' in ReadableStream.prototype) && !('forEach' in ReadableStream.prototype)");
        IsTrue("ReadableStream.prototype.values.length === 0 && ReadableStream.prototype.values.name === 'values'");
        Js("var it = new ReadableStream(['a']).values(); var ip = Object.getPrototypeOf(it);");
        IsTrue("Object.prototype.toString.call(it) === '[object ReadableStream AsyncIterator]'");
        IsTrue("Object.getPrototypeOf(ip) === Object.getPrototypeOf(Object.getPrototypeOf((async function*(){}).prototype))");
        IsTrue("it[Symbol.asyncIterator]() === it");
        IsTrue("Object.getOwnPropertyDescriptor(ip, 'next').enumerable && Object.getOwnPropertyDescriptor(ip, 'return').writable");
        Assert.Equal("{\"value\":\"a\",\"done\":false}|{\"done\":true}", await JsAsync("(async () => JSON.stringify(await it.next()) + '|' + JSON.stringify(await it.next()))()"));
    }

    [Fact]
    public async Task CallsQueueInOrderEvenWhenMadeTogether()
    {
        Assert.Equal("a b c true", await JsAsync("(async () => { var it = new ReadableStream(['a','b','c']).values(); var ps = [it.next(), it.next(), it.next(), it.next()]; var rs = await Promise.all(ps); return rs[0].value + ' ' + rs[1].value + ' ' + rs[2].value + ' ' + rs[3].done; })()"));
    }

    [Fact]
    public async Task ReturnFinishesTheIteratorAndRunsTheCleanupOnce()
    {
        Assert.Equal("x:true|true", await JsAsync("(async () => { var it = new ReadableStream(['a','b']).values(); await it.next(); var r = await it.return('x'); var n = await it.next(); return r.value + ':' + r.done + '|' + n.done; })()"));
        Assert.Equal("cancelled 1", await JsAsync("(async () => { var s = new ReadableStream(['a','b']); for await (const c of s) break; return 'cancelled ' + s.cancelCount; })()"));
    }

    [Fact]
    public async Task TheInitializationStepsConvertTheArguments()
    {
        JsException e = Assert.Throws<JsException>(() => _engine.Evaluate("new ReadableStream([]).values(7)", "t.js", Ct));
        Assert.Contains("options", e.Report!.ToString(), StringComparison.Ordinal);
        Assert.Equal("ok", await JsAsync("(async () => { for await (const c of new ReadableStream(['a']).values({ preventCancel: true })) break; return 'ok'; })()"));
    }

    [Fact]
    public async Task AFailedStepRejectsAndFinishesTheIterator()
    {
        string r = await JsAsync("(async () => { var it = new ReadableStream(['a', 'FAIL', 'b']).values(); await it.next(); var m; try { await it.next(); } catch (e) { m = e.message; } var n = await it.next(); return m + '|' + n.done; })()");
        Assert.EndsWith("|true", r, StringComparison.Ordinal);
        Assert.Contains("chunk failed", r, StringComparison.Ordinal);
        Assert.Contains("InvalidOperationException", r, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AWrongReceiverGivesARejectedPromise()
    {
        Assert.Equal("TypeError:Illegal invocation", await JsAsync("(async () => { var it = new ReadableStream([]).values(); try { await Object.getPrototypeOf(it).next.call({}); } catch (e) { return e.name + ':' + e.message; } })()"));
    }

    [Fact]
    public async Task APairAsyncIterableHasKeysValuesAndEntries()
    {
        IsTrue("PairStream.prototype[Symbol.asyncIterator] === PairStream.prototype.entries");
        IsTrue("typeof PairStream.prototype.keys === 'function' && typeof PairStream.prototype.values === 'function'");
        Assert.Equal("0=a,1=b|0,1|a,b", await JsAsync("""
            (async () => {
              var s = new PairStream(); var e = [], k = [], v = [];
              for await (const [i, c] of s) e.push(i + '=' + c);
              for await (const i of s.keys()) k.push(i);
              for await (const c of s.values()) v.push(c);
              return e.join() + '|' + k.join() + '|' + v.join();
            })()
            """));
    }

    // ---- replay -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ARunWithCallbacksNamespacesAndAsyncIterationReplays()
    {
        string v = await JsAsync("""
            (async () => {
              var n = 0; var t = new EventTarget();
              t.addEventListener('e', () => { n++; }); t.addEventListener('e', { handleEvent() { n += 10; } });
              t.dispatchEvent('e'); console.log('n', n); new Image(3);
              var out = [];
              for await (const c of new ReadableStream(['a', 'b'])) out.push(c);
              return out.join() + n + CSS.supports('display', 'x');
            })()
            """);
        Assert.Equal("a,b11true", v);
        MiniDomRuntime? dom = null;
        ReplayResult r = ScriptEngine.Replay(_engine.RecordLog, new ReplayOptions { CreateGlobal = realm => (dom = MiniDomRuntime.Create(realm)).WindowObject }, Ct);
        Assert.Null(r.Divergence);
        Assert.NotNull(dom);
    }

    [Fact]
    public void TheDetailedWrongReceiverMessageIsOptIn()
    {
        Assert.Equal("Illegal invocation", Js("try { Node.prototype.appendChild.call({}, 1) } catch (e) { e.message }"));

        MiniDomRuntime? dom = null;
        var engine = new ScriptEngine(new ScriptEngineOptions
        {
            DetailedIllegalInvocation = true,
            CreateGlobal = r => (dom = MiniDomRuntime.Create(r)).WindowObject,
        });
        string Run(string src) => engine.ToDisplayString(engine.Evaluate(src, "t.js", Ct));
        Assert.Equal("Illegal invocation: Node.prototype.appendChild called on an object that is not a Node", Run("try { Node.prototype.appendChild.call({}, 1) } catch (e) { e.message }"));
        string primitive = Run("try { Element.prototype.getAttribute.call(5, 'a') } catch (e) { e.message }");
        Assert.StartsWith("Illegal invocation: Element.prototype.getAttribute called on ", primitive, StringComparison.Ordinal);
        Assert.EndsWith(", which is not an Element", primitive, StringComparison.Ordinal);
        Assert.NotNull(dom);

        // The members a custom-elements implementation needs are public.
        Assert.True(JsRealm.IsConstructor(engine.MainRealm.Get(engine.MainRealm.Global, "Node")));
        Assert.False(JsRealm.IsConstructor(engine.MainRealm.Get(engine.MainRealm.Global, "console")));
        JsObject target = engine.MainRealm.NewObject();
        Assert.True(engine.MainRealm.SetPrototypeOf(target, null));
    }
}
