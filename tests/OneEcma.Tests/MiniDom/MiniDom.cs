using System.Globalization;
using System.Text;

namespace RecursiveAI.OneEcma.Tests.MiniDom;

// A small DOM written only against the public low-level host API: interfaces with brands and inheritance, HTMLConstructor and custom elements,
// legacy platform objects (NodeList, HTMLCollection, DOMStringMap), a Window global with a named properties object, iterables, maplike and
// setlike. It is the sample a Web IDL binding generator's output looks like.

/// <summary>The brands (interface identities) of the mini DOM; shared by every realm.</summary>
public static class Brands
{
    public static readonly JsBrand EventTarget = new("EventTarget");
    public static readonly JsBrand Node = new("Node", EventTarget);
    public static readonly JsBrand Element = new("Element", Node);
    public static readonly JsBrand HtmlElement = new("HTMLElement", Element);
    public static readonly JsBrand HtmlDivElement = new("HTMLDivElement", HtmlElement);
    public static readonly JsBrand Document = new("Document", Node);
    public static readonly JsBrand Window = new("Window", EventTarget);
    public static readonly JsBrand NodeList = new("NodeList");
    public static readonly JsBrand HtmlCollection = new("HTMLCollection");
    public static readonly JsBrand DomStringMap = new("DOMStringMap");
    public static readonly JsBrand Headers = new("Headers");
    public static readonly JsBrand AttributeMap = new("AttributeMap");
    public static readonly JsBrand TokenSet = new("TokenSet");
    public static readonly JsBrand Stream = new("ReadableStream");
    public static readonly JsBrand PairStream = new("PairStream");
}

public class DomEventTarget
{
    internal readonly List<(string Type, JsCallback Callback)> Listeners = [];

    /// <summary>The EventHandler IDL attribute value (onclick): a nullable callback function with [LegacyTreatNonObjectAsNull].</summary>
    internal JsCallback? OnClick;
}

public class DomNode : DomEventTarget
{
    public DomNode(string nodeName, int nodeType)
    {
        NodeName = nodeName;
        NodeType = nodeType;
    }

    public string NodeName { get; }

    public int NodeType { get; }

    public DomNode? Parent { get; internal set; }

    public List<DomNode> Children { get; } = [];

    public DomDocument? OwnerDocument { get; internal set; }

    public void Append(DomNode child)
    {
        child.Parent?.Children.Remove(child);
        child.Parent = this;
        Children.Add(child);
    }

    public IEnumerable<DomElement> Descendants()
    {
        foreach (DomNode c in Children)
        {
            if (c is DomElement e)
            {
                yield return e;
            }

            foreach (DomElement d in c.Descendants())
            {
                yield return d;
            }
        }
    }
}

public class DomElement : DomNode
{
    public DomElement(string tag)
        : base(tag.ToUpperInvariant(), 1)
    {
        LocalName = tag;
    }

    public string LocalName { get; }

    public Dictionary<string, string> Attributes { get; } = new(StringComparer.Ordinal);

    public string Id => Attributes.TryGetValue("id", out string? v) ? v : string.Empty;

    internal JsObject? DatasetCache { get; set; }

    /// <summary>The attribute's value or null; also the member a CLR-interop host calls.</summary>
    public string? GetAttribute(string name) => Attributes.TryGetValue(name, out string? v) ? v : null;
}

public class DomHtmlElement(string tag) : DomElement(tag)
{
}

public sealed class DomDivElement() : DomHtmlElement("div")
{
}

public sealed class DomDocument : DomNode
{
    public DomDocument()
        : base("#document", 9)
    {
        Body = new DomHtmlElement("body");
        Append(Body);
    }

    public DomHtmlElement Body { get; }
}

public sealed class DomWindow : DomEventTarget
{
    public DomWindow(DomDocument? document = null) => Document = document ?? new DomDocument();

    public DomDocument Document { get; }

    public List<string> Log { get; } = [];
}

public sealed class DomChunkSource(IReadOnlyList<JsValue> chunks)
{
    public IReadOnlyList<JsValue> Chunks { get; } = chunks;

    public int Cancelled { get; set; }
}

public sealed class DomHeaders
{
    public List<(string Name, string Value)> Pairs { get; } = [];
}

public sealed class CustomElementDefinition
{
    public required string Name { get; init; }

    public required JsObject Constructor { get; init; }

    /// <summary>The construction stack of HTML 4.13.5: elements being upgraded, null once the constructor took them.</summary>
    public List<DomElement?> ConstructionStack { get; } = [];
}

/// <summary>Everything the mini DOM defines in one realm.</summary>
public sealed class MiniDomRuntime
{
    private readonly Dictionary<string, CustomElementDefinition> _definitions = new(StringComparer.Ordinal);

    private MiniDomRuntime(JsRealm realm, DomWindow window)
    {
        Realm = realm;
        Window = window;
    }

    public JsRealm Realm { get; }

    public DomWindow Window { get; }

    public JsHostObject WindowObject { get; private set; } = null!;

    /// <summary>The messages of exceptions thrown by event listeners, which the platform reports and goes on.</summary>
    public List<string> Reported { get; } = [];

    public JsInterface EventTarget { get; private set; } = null!;

    public JsInterface Node { get; private set; } = null!;

    public JsInterface Element { get; private set; } = null!;

    public JsInterface HtmlElement { get; private set; } = null!;

    public JsInterface HtmlDivElement { get; private set; } = null!;

    public JsInterface Document { get; private set; } = null!;

    public JsInterface NodeList { get; private set; } = null!;

    public JsInterface HtmlCollection { get; private set; } = null!;

    public JsInterface DomStringMap { get; private set; } = null!;

    public JsInterface Headers { get; private set; } = null!;

    public JsInterface AttributeMap { get; private set; } = null!;

    public JsInterface TokenSet { get; private set; } = null!;

    public JsInterface Stream { get; private set; } = null!;

    public JsInterface PairStream { get; private set; } = null!;

    public JsInterface WindowInterface { get; private set; } = null!;

    /// <summary>Defines the interfaces in <paramref name="realm"/> and creates the Window; use it as the realm's <see cref="JsGlobalFactory"/>.</summary>
    public static MiniDomRuntime Create(JsRealm realm, DomWindow? window = null)
    {
        var rt = new MiniDomRuntime(realm, window ?? new DomWindow());
        rt.DefineAll();
        return rt;
    }

    private static JsValue A(ReadOnlySpan<JsValue> a, int i) => i < a.Length ? a[i] : default;

    private string Str(JsValue v) => Realm.ToDisplayString(v);

    // ---- wrappers ---------------------------------------------------------------------------------------------

    public JsHostObject Wrap(DomNode node) => Realm.TryGetWrapper(node, out JsHostObject? known) ? known : WrapNew(node);

    // Apart from Wrap so that the closure is allocated only when a wrapper is made, not on every lookup.
    private JsHostObject WrapNew(DomNode node) => Realm.GetWrapper(node, () => node switch
    {
        DomDivElement => HtmlDivElement.NewObject(node),
        DomHtmlElement => HtmlElement.NewObject(node),
        DomElement => Element.NewObject(node),
        DomDocument => Document.NewObject(node),
        _ => Node.NewObject(node),
    });

    private JsValue WrapOrNull(DomNode? node) => node is null ? JsValue.Null : JsValue.FromObject(Wrap(node));

    public CustomElementDefinition? DefinitionFor(JsObject constructor) => _definitions.Values.FirstOrDefault(d => ReferenceEquals(d.Constructor, constructor));

    // ---- definitions --------------------------------------------------------------------------------------------

    private void DefineAll()
    {
        JsRealm r = Realm;

        EventTarget = r.DefineInterface(new JsInterfaceDefinition("EventTarget", Brands.EventTarget)
        {
            Constructor = (_, nt) => JsValue.FromObject(EventTarget.NewObject(new DomEventTarget(), nt)),
        });
        const string AddSignature = "addEventListener(DOMString type, EventListener? callback)";
        EventTarget.Operation("addEventListener", 2, (self, a) =>
        {
            if (a.Length < 2)
            {
                throw JsPlatform.ArgumentsRequired("EventTarget.addEventListener", AddSignature, 2, a.Length);
            }

            // EventListener is a callback interface: a function, or an object whose handleEvent is read when the event fires.
            JsCallback? cb = JsCallbacks.ToInterface(r, a[1], "handleEvent", "EventTarget.addEventListener", AddSignature, "callback", JsCallbackConversion.Nullable);
            if (cb is not null)
            {
                ((DomEventTarget)self.Target).Listeners.Add((Str(a[0]), cb));
            }

            return default;
        });
        EventTarget.Operation("removeEventListener", 2, (self, a) =>
        {
            JsCallback? cb = JsCallbacks.ToInterface(r, A(a, 1), "handleEvent", "EventTarget.removeEventListener", "removeEventListener(DOMString type, EventListener? callback)", "callback", JsCallbackConversion.Nullable);
            string removeType = Str(A(a, 0));
            ((DomEventTarget)self.Target).Listeners.RemoveAll(l => l.Type == removeType && l.Callback.IsSameCallback(cb));
            return default;
        });
        EventTarget.Operation("dispatchEvent", 1, (self, a) =>
        {
            string type = Str(A(a, 0));
            var target = (DomEventTarget)self.Target;
            foreach ((string t, JsCallback cb) in target.Listeners.ToArray())
            {
                if (t == type)
                {
                    // DOM 2.10 "inner invoke": an exception is reported and the next listener still runs.
                    if (!cb.TryInvoke(JsValue.FromObject(self), [A(a, 0)], out _, out JsException? error))
                    {
                        Reported.Add(error!.Message);
                    }
                }
            }

            if (type == "click" && target.OnClick is { } h && !h.TryInvoke(JsValue.FromObject(self), [A(a, 0)], out _, out JsException? e2))
            {
                Reported.Add(e2!.Message);
            }

            return JsValue.True;
        });
        EventTarget.Attribute("onclick", self => ((DomEventTarget)self.Target).OnClick is { } h ? h.Value : JsValue.Null, (self, v) =>
            ((DomEventTarget)self.Target).OnClick = JsCallbacks.ToFunction(r, v, "EventTarget.onclick", "onclick: EventHandler", "value", JsCallbackConversion.TreatNonObjectAsNull));

        Node = r.DefineInterface(new JsInterfaceDefinition("Node", Brands.Node) { Parent = EventTarget });
        foreach ((string n, int v) in new[] { ("ELEMENT_NODE", 1), ("TEXT_NODE", 3), ("DOCUMENT_NODE", 9) })
        {
            Node.Constant(n, JsValue.FromNumber(v));
        }

        Node.Attribute("nodeName", self => JsValue.FromString(((DomNode)self.Target).NodeName));
        Node.Attribute("nodeType", self => JsValue.FromNumber(((DomNode)self.Target).NodeType));
        Node.Attribute("parentNode", self => WrapOrNull(((DomNode)self.Target).Parent));
        Node.Attribute("childNodes", self => JsValue.FromObject(NodeListFor(self)));
        Node.Operation("appendChild", 1, (self, a) =>
        {
            if (a.Length < 1)
            {
                throw JsPlatform.ArgumentsRequired("Node.appendChild", "appendChild(Node node)", 1, a.Length);
            }

            JsHostObject child = Node.RequireInstance(a[0], "Node.appendChild", "appendChild(Node node)", "node");
            ((DomNode)self.Target).Append((DomNode)child.Target);
            return a[0];
        });
        Node.StaticOperation("isNode", 1, (_, a) => JsValue.FromBoolean(Node.IsInstance(A(a, 0))));

        Element = r.DefineInterface(new JsInterfaceDefinition("Element", Brands.Element) { Parent = Node });
        Element.Attribute("tagName", self => JsValue.FromString(((DomNode)self.Target).NodeName));
        Element.Attribute("id", self => JsValue.FromString(((DomElement)self.Target).Id), (self, v) => ((DomElement)self.Target).Attributes["id"] = Str(v));
        Element.Attribute("dataset", self => JsValue.FromObject(DatasetFor(self)));
        Element.Attribute("children", self => JsValue.FromObject(HtmlCollectionFor(((DomElement)self.Target).Children.OfType<DomElement>().ToList())));
        Element.Attribute("attributes", self => JsValue.FromObject(AttributesFor((DomElement)self.Target)));
        Element.Attribute("classList", self => JsValue.FromObject(ClassListFor((DomElement)self.Target)));
        Element.Operation("getAttribute", 1, (self, a) =>
        {
            if (a.Length < 1)
            {
                throw JsPlatform.ArgumentsRequired("Element.getAttribute", "getAttribute(DOMString name)", 1, a.Length);
            }

            return ((DomElement)self.Target).Attributes.TryGetValue(Str(a[0]), out string? v) ? JsValue.FromString(v) : JsValue.Null;
        });
        Element.Operation("setAttribute", 2, (self, a) =>
        {
            if (a.Length < 2)
            {
                throw JsPlatform.ArgumentsRequired("Element.setAttribute", "setAttribute(DOMString name, DOMString value)", 2, a.Length);
            }

            if (!a[0].IsString)
            {
                throw JsPlatform.ArgumentType(r, "Element.setAttribute", "setAttribute(DOMString name, DOMString value)", "name", "a string (DOMString)", a[0], "String(name)");
            }

            ((DomElement)self.Target).Attributes[a[0].AsString] = Str(a[1]);
            return default;
        });
        Element.Operation("scrollTo", 0, (self, a) =>
        {
            // ScrollToOptions { unrestricted double top, left }: a member of a dictionary argument gets its own path.
            if (a.Length > 0 && a[0].IsObject)
            {
                JsValue top = r.Get(a[0].AsObject!, "top");
                if (!top.IsUndefined && !top.IsNumber)
                {
                    throw JsPlatform.ArgumentType(r, "Element.scrollTo", "scrollTo(optional ScrollToOptions options)", "options.top", "a number (unrestricted double)", top);
                }
            }

            ((DomElement)self.Target).Attributes["scrolled"] = "1";
            return default;
        }, JsExtendedAttributes.Unscopable);

        HtmlElement = r.DefineInterface(new JsInterfaceDefinition("HTMLElement", Brands.HtmlElement)
        {
            Parent = Element,
            Constructor = HtmlConstructor,
        });
        HtmlElement.Attribute("title", self => JsValue.FromString(((DomElement)self.Target).Attributes.GetValueOrDefault("title") ?? string.Empty), (self, v) => ((DomElement)self.Target).Attributes["title"] = Str(v));

        HtmlDivElement = r.DefineInterface(new JsInterfaceDefinition("HTMLDivElement", Brands.HtmlDivElement) { Parent = HtmlElement });
        HtmlDivElement.Attribute("align", self => JsValue.FromString(((DomElement)self.Target).Attributes.GetValueOrDefault("align") ?? string.Empty), (self, v) => ((DomElement)self.Target).Attributes["align"] = Str(v));

        Document = r.DefineInterface(new JsInterfaceDefinition("Document", Brands.Document) { Parent = Node });
        Document.Operation("createElement", 1, (self, a) =>
        {
            if (a.Length < 1)
            {
                throw JsPlatform.ArgumentsRequired("Document.createElement", "createElement(DOMString localName)", 1, a.Length);
            }

            string name = Str(a[0]).ToLowerInvariant();
            if (_definitions.TryGetValue(name, out CustomElementDefinition? def))
            {
                // HTML 4.13.4 "create an element", synchronous custom elements flag set: construct the class.
                JsValue made = r.Construct(JsValue.FromObject(def.Constructor));
                if (!HtmlElement.IsInstance(made))
                {
                    throw new JsException(r.NewError("TypeError", "The result of constructing '" + name + "' is not an HTMLElement"));
                }

                return made;
            }

            return JsValue.FromObject(Wrap(CreateElement(name)));
        });
        Document.Operation("getElementById", 1, (self, a) =>
        {
            string id = Str(A(a, 0));
            return WrapOrNull(((DomDocument)self.Target).Descendants().FirstOrDefault(e => e.Id == id));
        });
        Document.Operation("getElementsByTagName", 1, (self, a) =>
        {
            string tag = Str(A(a, 0)).ToUpperInvariant();
            return JsValue.FromObject(HtmlCollectionFor(((DomDocument)self.Target).Descendants().Where(e => e.NodeName == tag).ToList()));
        });
        r.DefineCallbackInterface("NodeFilter", [new("FILTER_ACCEPT", JsValue.FromNumber(1)), new("FILTER_REJECT", JsValue.FromNumber(2)), new("FILTER_SKIP", JsValue.FromNumber(3))]);
        Document.Operation("filterElements", 1, (self, a) =>
        {
            JsCallback filter = JsCallbacks.ToInterface(r, A(a, 0), "acceptNode", "Document.filterElements", "filterElements(NodeFilter filter)", "filter")!;
            var kept = new List<JsValue>();
            foreach (DomElement e in ((DomDocument)self.Target).Descendants().ToList())
            {
                // The filter's exceptions propagate (DOM 6.1 "filter": an abrupt completion is rethrown).
                JsValue verdict = filter.Invoke(default, [JsValue.FromObject(Wrap(e))]);
                if (r.ToNumber(verdict) == 1)
                {
                    kept.Add(JsValue.FromString(e.NodeName));
                }
            }

            return JsValue.FromObject(r.NewArray(kept));
        });
        Document.Attribute("body", self => JsValue.FromObject(Wrap(((DomDocument)self.Target).Body)));

        NodeList = r.DefineInterface(new JsInterfaceDefinition("NodeList", Brands.NodeList) { LegacyHandler = new NodeListHandler(this) });
        NodeList.Attribute("length", self => JsValue.FromNumber(((List<DomNode>)self.Target).Count));
        NodeList.Operation("item", 1, (self, a) =>
        {
            double d = Realm.ToNumber(A(a, 0));
            var list = (List<DomNode>)self.Target;
            return d >= 0 && d < list.Count && d == Math.Floor(d) ? JsValue.FromObject(Wrap(list[(int)d])) : JsValue.Null;
        });
        NodeList.ValueIterable();

        HtmlCollection = r.DefineInterface(new JsInterfaceDefinition("HTMLCollection", Brands.HtmlCollection) { LegacyHandler = new HtmlCollectionHandler(this) });
        HtmlCollection.Attribute("length", self => JsValue.FromNumber(((List<DomElement>)self.Target).Count));
        HtmlCollection.Operation("namedItem", 1, (self, a) =>
        {
            string n = Str(A(a, 0));
            return WrapOrNull(((List<DomElement>)self.Target).FirstOrDefault(e => e.Id == n));
        });
        HtmlCollection.ValueIterable();

        DomStringMap = r.DefineInterface(new JsInterfaceDefinition("DOMStringMap", Brands.DomStringMap) { LegacyHandler = new DatasetHandler(r) });

        Headers = r.DefineInterface(new JsInterfaceDefinition("Headers", Brands.Headers)
        {
            Constructor = (_, nt) => JsValue.FromObject(Headers.NewObject(new DomHeaders(), nt)),
        });
        Headers.Operation("append", 2, (self, a) =>
        {
            if (a.Length < 2)
            {
                throw JsPlatform.ArgumentsRequired("Headers.append", "append(ByteString name, ByteString value)", 2, a.Length);
            }

            ((DomHeaders)self.Target).Pairs.Add((Str(a[0]), Str(a[1])));
            return default;
        });
        Headers.PairIterable((JsHostObject self, int i, out JsValue k, out JsValue v) =>
        {
            List<(string Name, string Value)> pairs = ((DomHeaders)self.Target).Pairs;
            if (i < pairs.Count)
            {
                k = JsValue.FromString(pairs[i].Name);
                v = JsValue.FromString(pairs[i].Value);
                return true;
            }

            k = default;
            v = default;
            return false;
        });

        AttributeMap = r.DefineInterface(new JsInterfaceDefinition("AttributeMap", Brands.AttributeMap));
        AttributeMap.Maplike(self => (JsObject)self.Target, readOnly: true);
        TokenSet = r.DefineInterface(new JsInterfaceDefinition("TokenSet", Brands.TokenSet));
        TokenSet.Setlike(self => (JsObject)self.Target);

        JsNamespace console = r.DefineNamespace("console");
        console.Operation("log", 0, (_, a) =>
        {
            Window.Log.Add("console: " + string.Join(" ", a.ToArray().Select(Str)));
            return default;
        });
        console.Attribute("level", (_, _) => JsValue.FromString("info"));
        console.Constant("VERBOSE", JsValue.FromNumber(4));
        JsNamespace css = r.DefineNamespace("CSS");
        css.Operation("supports", 2, (_, a) => a.Length < 2 ? throw JsPlatform.ArgumentsRequired("CSS.supports", "supports(CSSOMString property, CSSOMString value)", 2, a.Length) : JsValue.FromBoolean(Str(a[0]) == "display"));

        // [LegacyFactoryFunction=Image(optional unsigned long width)] on HTMLElement-like img elements: new Image(w).
        HtmlElement.LegacyFactoryFunction("Image", 0, (a, nt) =>
        {
            var img = new DomHtmlElement("img") { OwnerDocument = Window.Document };
            if (a.Length > 0)
            {
                img.Attributes["width"] = Str(a[0]);
            }

            return JsValue.FromObject(HtmlElement.NewObject(img, nt));
        });

        // async iterable<any>(optional options) and async iterable<unsigned long, any>: the Streams shape.
        Stream = r.DefineInterface(new JsInterfaceDefinition("ReadableStream", Brands.Stream)
        {
            Constructor = (a, nt) =>
            {
                var chunks = new List<JsValue>();
                if (A(a, 0).AsObject is { } arr)
                {
                    int n = (int)r.ToNumber(r.Get(arr, "length"));
                    for (int i = 0; i < n; i++)
                    {
                        chunks.Add(r.Get(arr, JsValue.FromString(i.ToString(CultureInfo.InvariantCulture))));
                    }
                }

                return JsValue.FromObject(Stream.NewObject(new DomChunkSource(chunks), nt));
            },
        });
        Stream.AsyncIterable(new JsAsyncIterableDefinition(StreamNext)
        {
            Initialize = (self, a) =>
            {
                if (a.Length > 0 && !a[0].IsNullish && a[0].AsObject is null)
                {
                    throw JsPlatform.ArgumentType(r, "ReadableStream.values", "values(optional ReadableStreamIteratorOptions options)", "options", "an object", a[0]);
                }

                return new StreamCursor { PreventCancel = a.Length > 0 && a[0].AsObject is { } o && JsRealm.ToBoolean(r.Get(o, "preventCancel")) };
            },
            Return = (self, state, _) =>
            {
                if (!((StreamCursor)state!).PreventCancel)
                {
                    ((DomChunkSource)self.Target).Cancelled++;
                }

                return Task.Delay(1);
            },
            Length = 0,
        });
        Stream.Attribute("cancelCount", self => JsValue.FromNumber(((DomChunkSource)self.Target).Cancelled));
        PairStream = r.DefineInterface(new JsInterfaceDefinition("PairStream", Brands.PairStream)
        {
            Constructor = (a, nt) => JsValue.FromObject(PairStream.NewObject(new DomChunkSource([JsValue.FromString("a"), JsValue.FromString("b")]), nt)),
        });
        PairStream.AsyncIterable(new JsAsyncIterableDefinition(PairNext) { IsPair = true, Initialize = (_, _) => new StreamCursor() });

        // The Window: a [Global] interface, so its members are own properties of the global object; named properties come from a
        // named properties object between Window.prototype and EventTarget.prototype.
        WindowInterface = r.DefineInterface(new JsInterfaceDefinition("Window", Brands.Window)
        {
            Parent = EventTarget,
            IsGlobal = true,
            LegacyHandler = new WindowNamedHandler(this),
        });
        WindowInterface.Attribute("document", self => JsValue.FromObject(Wrap(((DomWindow)self.Target).Document)), null, JsExtendedAttributes.Unforgeable);
        WindowInterface.Attribute("window", _ => JsValue.FromObject(r.GlobalThisValue), null, JsExtendedAttributes.Replaceable);
        WindowInterface.Attribute("self", _ => JsValue.FromObject(r.GlobalThisValue), (self, v) => r.DefineData(self, "self", v));
        WindowInterface.Attribute("customElements", _ => JsValue.FromObject(CustomElementsObject()));
        WindowInterface.Operation("log", 1, (self, a) =>
        {
            ((DomWindow)self.Target).Log.Add(string.Join(" ", a.ToArray().Select(Str)));
            return default;
        });
        WindowObject = WindowInterface.NewObject(Window);
    }

    private sealed class StreamCursor
    {
        internal int Index;
        internal bool PreventCancel;
    }

    private static async Task<JsAsyncItem> StreamNext(JsHostObject self, object? state)
    {
        var s = (DomChunkSource)self.Target;
        var c = (StreamCursor)state!;
        await Task.Delay(1).ConfigureAwait(false);
        if (c.Index >= s.Chunks.Count)
        {
            return JsAsyncItem.End;
        }

        JsValue chunk = s.Chunks[c.Index++];
        return chunk.IsString && chunk.AsString == "FAIL" ? throw new InvalidOperationException("chunk failed") : JsAsyncItem.Of(chunk);
    }

    private static async Task<JsAsyncItem> PairNext(JsHostObject self, object? state)
    {
        var s = (DomChunkSource)self.Target;
        var c = (StreamCursor)state!;
        await Task.Yield();
        return c.Index >= s.Chunks.Count ? JsAsyncItem.End : JsAsyncItem.Of(JsValue.FromNumber(c.Index), s.Chunks[c.Index++]);
    }

    private JsObject? _customElements;

    private JsObject CustomElementsObject()
    {
        if (_customElements is not null)
        {
            return _customElements;
        }

        JsObject o = Realm.NewObject();
        Realm.DefineData(o, "define", JsValue.FromObject(Realm.NewFunction("define", 2, (_, a) =>
        {
            string name = Str(A(a, 0));
            if (a.Length < 2 || !JsRealm.IsConstructor(A(a, 1)))
            {
                throw JsPlatform.ArgumentType(Realm, "CustomElementRegistry.define", "define(DOMString name, CustomElementConstructor constructor)", "constructor", "a constructor", A(a, 1));
            }

            if (_definitions.ContainsKey(name))
            {
                throw new JsException(Realm.NewError("Error", "NotSupportedError: the name '" + name + "' has already been used with this registry"));
            }

            JsObject ctor = A(a, 1).AsObject!;
            var def = new CustomElementDefinition { Name = name, Constructor = ctor };
            _definitions[name] = def;

            // HTML 4.13.4 "upgrade an element": elements already in the document with this name are constructed in place.
            foreach (DomElement e in Window.Document.Descendants().Where(e => e.LocalName == name).ToList())
            {
                def.ConstructionStack.Add(e);
                try
                {
                    Realm.Construct(JsValue.FromObject(ctor));
                }
                finally
                {
                    def.ConstructionStack.RemoveAt(def.ConstructionStack.Count - 1);
                }
            }

            return default;
        }, runAgainInReplay: true)), JsAttributes.Method);
        return _customElements = o;
    }

    private static DomHtmlElement CreateElement(string name) => name switch
    {
        "div" => new DomDivElement(),
        _ => new DomHtmlElement(name),
    };

    /// <summary>[HTMLConstructor] (HTML 3.2.3): the host decides from new.target which element to hand to <c>super()</c>.</summary>
    private JsValue HtmlConstructor(ReadOnlySpan<JsValue> args, JsObject newTarget)
    {
        // Step 2: called as HTMLElement itself, not through a subclass.
        if (HtmlElement.IsActiveFunction(newTarget))
        {
            throw JsPlatform.IllegalConstructor("HTMLElement", false);
        }

        CustomElementDefinition def = DefinitionFor(newTarget)
            ?? throw new JsException(Realm.NewError("TypeError", "Illegal constructor: new.target is not a defined custom element class"));
        if (def.ConstructionStack.Count == 0)
        {
            var el = new DomHtmlElement(def.Name);
            return JsValue.FromObject(HtmlElement.NewObject(el, newTarget));
        }

        DomElement? upgrading = def.ConstructionStack[^1] ?? throw new JsException(Realm.NewError("TypeError", "Illegal constructor: the element was already constructed"));
        def.ConstructionStack[^1] = null;
        JsHostObject wrapper = Wrap(upgrading);
        Realm.SetPrototypeOf(wrapper, HtmlElement.PrototypeFor(newTarget));
        return JsValue.FromObject(wrapper);
    }

    // ---- legacy platform objects ---------------------------------------------------------------------------------

    private readonly Dictionary<DomNode, JsHostObject> _nodeLists = [];

    private JsHostObject NodeListFor(JsHostObject self)
    {
        var node = (DomNode)self.Target;
        if (!_nodeLists.TryGetValue(node, out JsHostObject? list))
        {
            // [SameObject]: the live list is the node's own child list.
            _nodeLists[node] = list = NodeList.NewObject(node.Children);
        }

        return list;
    }

    private JsHostObject HtmlCollectionFor(List<DomElement> items) => HtmlCollection.NewObject(items);

    private JsObject DatasetFor(JsHostObject self)
    {
        var el = (DomElement)self.Target;
        return el.DatasetCache ??= DomStringMap.NewObject(el);
    }

    private JsHostObject AttributesFor(DomElement el)
    {
        JsObject map = AttributeMap.NewBackingMap();
        JsValue setFn = Realm.Get(map, "set");
        foreach (KeyValuePair<string, string> kv in el.Attributes)
        {
            Realm.Call(setFn, JsValue.FromObject(map), JsValue.FromString(kv.Key), JsValue.FromString(kv.Value));
        }

        return AttributeMap.NewObject(map);
    }

    private JsHostObject ClassListFor(DomElement el)
    {
        JsObject set = TokenSet.NewBackingSet();
        JsValue addFn = Realm.Get(set, "add");
        foreach (string c in el.Attributes.GetValueOrDefault("class", string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            Realm.Call(addFn, JsValue.FromObject(set), JsValue.FromString(c));
        }

        return TokenSet.NewObject(set);
    }

    private sealed class NodeListHandler(MiniDomRuntime rt) : JsLegacyPlatformHandler
    {
        public override bool SupportsIndexed => true;

        public override uint IndexedLength(JsHostObject self) => (uint)((List<DomNode>)self.Target).Count;

        public override bool TryGetIndexed(JsHostObject self, uint index, out JsValue value)
        {
            var list = (List<DomNode>)self.Target;
            if (index < list.Count)
            {
                value = JsValue.FromObject(rt.Wrap(list[(int)index]));
                return true;
            }

            value = default;
            return false;
        }
    }

    private sealed class HtmlCollectionHandler(MiniDomRuntime rt) : JsLegacyPlatformHandler
    {
        public override bool SupportsIndexed => true;

        public override bool SupportsNamed => true;

        public override uint IndexedLength(JsHostObject self) => (uint)((List<DomElement>)self.Target).Count;

        public override bool TryGetIndexed(JsHostObject self, uint index, out JsValue value)
        {
            var list = (List<DomElement>)self.Target;
            value = index < list.Count ? JsValue.FromObject(rt.Wrap(list[(int)index])) : default;
            return index < list.Count;
        }

        public override bool TryGetNamed(JsHostObject self, string name, out JsValue value)
        {
            DomElement? e = ((List<DomElement>)self.Target).FirstOrDefault(x => x.Id == name);
            value = e is null ? default : JsValue.FromObject(rt.Wrap(e));
            return e is not null;
        }

        public override void GetSupportedNames(JsHostObject self, List<string> names)
        {
            foreach (DomElement e in (List<DomElement>)self.Target)
            {
                if (e.Id.Length > 0 && !names.Contains(e.Id))
                {
                    names.Add(e.Id);
                }
            }
        }
    }

    /// <summary>DOMStringMap (HTML 3.2.6.6): <c>el.dataset.fooBar</c> reads, writes and deletes the attribute <c>data-foo-bar</c>.</summary>
    private sealed class DatasetHandler(JsRealm realm) : JsLegacyPlatformHandler
    {
        public override bool SupportsNamed => true;

        public override bool HasNamedSetter => true;

        public override bool HasNamedDeleter => true;

        public override bool OverrideBuiltIns => true;

        private static string ToAttribute(string name)
        {
            var sb = new StringBuilder("data-");
            foreach (char c in name)
            {
                if (c is >= 'A' and <= 'Z')
                {
                    sb.Append('-').Append((char)(c + 32));
                }
                else
                {
                    sb.Append(c);
                }
            }

            return sb.ToString();
        }

        private static string ToProperty(string attribute)
        {
            var sb = new StringBuilder();
            bool up = false;
            foreach (char c in attribute.AsSpan(5))
            {
                if (c == '-')
                {
                    up = true;
                }
                else
                {
                    sb.Append(up && c is >= 'a' and <= 'z' ? (char)(c - 32) : c);
                    up = false;
                }
            }

            return sb.ToString();
        }

        public override bool TryGetNamed(JsHostObject self, string name, out JsValue value)
        {
            if (((DomElement)self.Target).Attributes.TryGetValue(ToAttribute(name), out string? v))
            {
                value = JsValue.FromString(v);
                return true;
            }

            value = default;
            return false;
        }

        public override void GetSupportedNames(JsHostObject self, List<string> names)
        {
            foreach (string k in ((DomElement)self.Target).Attributes.Keys)
            {
                if (k.StartsWith("data-", StringComparison.Ordinal))
                {
                    names.Add(ToProperty(k));
                }
            }
        }

        public override void SetNamed(JsHostObject self, string name, JsValue value, bool creating)
            => ((DomElement)self.Target).Attributes[ToAttribute(name)] = realm.ToDisplayString(value);

        public override bool DeleteNamed(JsHostObject self, string name)
        {
            ((DomElement)self.Target).Attributes.Remove(ToAttribute(name));
            return true;
        }
    }

    /// <summary>The Window's named property getter: elements with an id are properties of the global object (HTML 7.2.2.3).</summary>
    private sealed class WindowNamedHandler(MiniDomRuntime rt) : JsLegacyPlatformHandler
    {
        public override bool SupportsNamed => true;

        public override bool UnenumerableNamed => true;

        public override bool TryGetNamed(JsHostObject self, string name, out JsValue value)
        {
            DomElement? e = rt.Window.Document.Descendants().FirstOrDefault(x => x.Id == name);
            value = e is null ? default : JsValue.FromObject(rt.Wrap(e));
            return e is not null;
        }

        public override void GetSupportedNames(JsHostObject self, List<string> names)
        {
            foreach (DomElement e in rt.Window.Document.Descendants())
            {
                if (e.Id.Length > 0 && !names.Contains(e.Id))
                {
                    names.Add(e.Id);
                }
            }
        }
    }

    public override string ToString() => "MiniDom(" + Window.Document.Children.Count.ToString(CultureInfo.InvariantCulture) + ")";
}
