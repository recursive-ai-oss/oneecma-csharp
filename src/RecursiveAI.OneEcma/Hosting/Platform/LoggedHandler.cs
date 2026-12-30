using System.Runtime.CompilerServices;
using RecursiveAI.OneEcma.Runtime;

namespace RecursiveAI.OneEcma;

/// <summary>Room for the receiver-independent arguments of one handler call without allocating.</summary>
[InlineArray(3)]
internal struct HandlerArgs
{
    private JsValue _first;
}

/// <summary>
/// Stands between a legacy platform object and its host's <see cref="JsLegacyPlatformHandler"/>: every question the engine asks the handler
/// (is this index supported, what is the value, set, delete, list the names) is a recorded host call, like an operation or an attribute. A
/// replay answers from the log instead of asking a host whose state it did not rebuild, and an answer that is a platform object makes the
/// call run again, as it does for any host function that returns one.
/// <para>A handler may read another platform object through the engine, and script decides how long such a chain is, so every question first
/// makes sure the reserve for host code is free. The check sits where the host's code is about to run: a replay that answers from the log
/// runs none and asks for nothing.</para>
/// </summary>
internal sealed class LoggedHandler : JsLegacyPlatformHandler
{
    private readonly JsLegacyPlatformHandler _inner;

    // Read once, when the interface is defined: they must not change afterwards, and no later use of them runs the host's code.
    private readonly bool _supportsIndexed;
    private readonly bool _supportsNamed;
    private readonly bool _hasIndexedSetter;
    private readonly bool _hasNamedSetter;
    private readonly bool _hasNamedDeleter;
    private readonly bool _overrideBuiltIns;
    private readonly bool _unenumerableNamed;
    private readonly HostCalls.Site _isIndex;
    private readonly HostCalls.Site _getIndex;
    private readonly HostCalls.Site _setIndex;
    private readonly HostCalls.Site _indices;
    private readonly HostCalls.Site _isName;
    private readonly HostCalls.Site _getName;
    private readonly HostCalls.Site _setName;
    private readonly HostCalls.Site _deleteName;
    private readonly HostCalls.Site _names;
    private readonly HostFunction _fIsIndex;
    private readonly HostFunction _fGetIndex;
    private readonly HostFunction _fSetIndex;
    private readonly HostFunction _fIndices;
    private readonly HostFunction _fIsName;
    private readonly HostFunction _fGetName;
    private readonly HostFunction _fSetName;
    private readonly HostFunction _fDeleteName;
    private readonly HostFunction _fNames;

    internal LoggedHandler(JsLegacyPlatformHandler inner, string interfaceName)
    {
        _inner = inner;
        _supportsIndexed = inner.SupportsIndexed;
        _supportsNamed = inner.SupportsNamed;
        _hasIndexedSetter = inner.HasIndexedSetter;
        _hasNamedSetter = inner.HasNamedSetter;
        _hasNamedDeleter = inner.HasNamedDeleter;
        _overrideBuiltIns = inner.OverrideBuiltIns;
        _unenumerableNamed = inner.UnenumerableNamed;
        _isIndex = new HostCalls.Site(interfaceName + " indexed property check") { Live = true };
        _getIndex = new HostCalls.Site(interfaceName + " indexed property getter") { Live = true };
        _setIndex = new HostCalls.Site(interfaceName + " indexed property setter") { Live = true };
        _indices = new HostCalls.Site(interfaceName + " supported property indices") { Live = true };
        _isName = new HostCalls.Site(interfaceName + " named property check") { Live = true };
        _getName = new HostCalls.Site(interfaceName + " named property getter") { Live = true };
        _setName = new HostCalls.Site(interfaceName + " named property setter") { Live = true };
        _deleteName = new HostCalls.Site(interfaceName + " named property deleter") { Live = true };
        _names = new HostCalls.Site(interfaceName + " supported property names") { Live = true };

        _fIsIndex = (t, a) => JsValue.FromBoolean(Room(inner).IsSupportedIndex(Self(t), Index(a[0])));
        _fGetIndex = (t, a) => Room(inner).TryGetIndexed(Self(t), Index(a[0]), out JsValue v) ? v : JsValue.Hole;
        _fSetIndex = (t, a) =>
        {
            Room(inner).SetIndexed(Self(t), Index(a[0]), a[1], a[2].IsTrue);
            return default;
        };
        _fIndices = (t, _) =>
        {
            var list = new List<uint>();
            Room(inner).GetSupportedIndices(Self(t), list);
            var items = new List<JsValue>(list.Count);
            foreach (uint i in list)
            {
                items.Add(JsValue.FromNumber(i));
            }

            return JsValue.FromObject(Ops.CreateArray(items));
        };
        _fIsName = (t, a) => JsValue.FromBoolean(Room(inner).IsSupportedName(Self(t), a[0].AsString));
        _fGetName = (t, a) => Room(inner).TryGetNamed(Self(t), a[0].AsString, out JsValue v) ? v : JsValue.Hole;
        _fSetName = (t, a) =>
        {
            Room(inner).SetNamed(Self(t), a[0].AsString, a[1], a[2].IsTrue);
            return default;
        };
        _fDeleteName = (t, a) => JsValue.FromBoolean(Room(inner).DeleteNamed(Self(t), a[0].AsString));
        _fNames = (t, _) =>
        {
            var list = new List<string>();
            Room(inner).GetSupportedNames(Self(t), list);
            var items = new List<JsValue>(list.Count);
            foreach (string s in list)
            {
                items.Add(JsValue.FromString(s));
            }

            return JsValue.FromObject(Ops.CreateArray(items));
        };
    }

    // RangeError, which script can catch, when the thread has less than the reserve left.
    private static JsLegacyPlatformHandler Room(JsLegacyPlatformHandler handler)
    {
        Agent agent = Agent.Current;
        if (!agent.HasHostRoom())
        {
            throw agent.StackRanOutBeforeHostCode();
        }

        return handler;
    }

    private static JsHostObject Self(JsValue t) => (JsHostObject)t.Ref!;

    private static uint Index(JsValue v) => (uint)v.AsNumber;

    public override bool SupportsIndexed => _supportsIndexed;

    public override bool SupportsNamed => _supportsNamed;

    public override bool HasIndexedSetter => _hasIndexedSetter;

    public override bool HasNamedSetter => _hasNamedSetter;

    public override bool HasNamedDeleter => _hasNamedDeleter;

    public override bool OverrideBuiltIns => _overrideBuiltIns;

    public override bool UnenumerableNamed => _unenumerableNamed;

    public override uint IndexedLength(JsHostObject self) => _inner.IndexedLength(self);

    public override bool IsSupportedIndex(JsHostObject self, uint index)
    {
        Agent agent = Agent.Current;
        if (HostCalls.IsUnlogged(agent, out _))
        {
            return !HostCalls.Direct(agent, _isIndex, new IndexCheck(_inner, self, index)).IsHole;
        }

        HandlerArgs a = default;
        a[0] = JsValue.FromNumber(index);
        return HostCalls.Invoke(_fIsIndex, _isIndex, JsValue.FromObject(self), ((ReadOnlySpan<JsValue>)a)[..1]).IsTrue;
    }

    public override void GetSupportedIndices(JsHostObject self, List<uint> indices)
    {
        JsValue r = HostCalls.Invoke(_fIndices, _indices, JsValue.FromObject(self), default);
        if (r.Ref is JsObject list)
        {
            long n = Ops.LengthOfArrayLike(list);
            for (long i = 0; i < n; i++)
            {
                indices.Add((uint)list.Get(new PropertyKey(Ops.NumberToStr(i))).AsNumber);
            }
        }
    }

    public override bool TryGetIndexed(JsHostObject self, uint index, out JsValue value)
    {
        Agent agent = Agent.Current;
        if (HostCalls.IsUnlogged(agent, out _))
        {
            return Answered(HostCalls.Direct(agent, _getIndex, new IndexValue(_inner, self, index)), out value);
        }

        HandlerArgs a = default;
        a[0] = JsValue.FromNumber(index);
        value = HostCalls.Invoke(_fGetIndex, _getIndex, JsValue.FromObject(self), ((ReadOnlySpan<JsValue>)a)[..1]);
        if (value.IsHole)
        {
            value = default;
            return false;
        }

        return true;
    }

    public override void SetIndexed(JsHostObject self, uint index, JsValue value, bool creating)
    {
        HandlerArgs a = default;
        a[0] = JsValue.FromNumber(index);
        a[1] = value;
        a[2] = JsValue.FromBoolean(creating);
        HostCalls.Invoke(_fSetIndex, _setIndex, JsValue.FromObject(self), ((ReadOnlySpan<JsValue>)a)[..3]);
    }

    public override bool TryGetNamed(JsHostObject self, string name, out JsValue value)
    {
        Agent agent = Agent.Current;
        if (HostCalls.IsUnlogged(agent, out _))
        {
            return Answered(HostCalls.Direct(agent, _getName, new NameValue(_inner, self, name)), out value);
        }

        HandlerArgs a = default;
        a[0] = JsValue.FromString(name);
        value = HostCalls.Invoke(_fGetName, _getName, JsValue.FromObject(self), ((ReadOnlySpan<JsValue>)a)[..1]);
        if (value.IsHole)
        {
            value = default;
            return false;
        }

        return true;
    }

    public override bool IsSupportedName(JsHostObject self, string name)
    {
        Agent agent = Agent.Current;
        if (HostCalls.IsUnlogged(agent, out _))
        {
            return !HostCalls.Direct(agent, _isName, new NameCheck(_inner, self, name)).IsHole;
        }

        HandlerArgs a = default;
        a[0] = JsValue.FromString(name);
        return HostCalls.Invoke(_fIsName, _isName, JsValue.FromObject(self), ((ReadOnlySpan<JsValue>)a)[..1]).IsTrue;
    }

    public override void GetSupportedNames(JsHostObject self, List<string> names)
    {
        JsValue r = HostCalls.Invoke(_fNames, _names, JsValue.FromObject(self), default);
        if (r.Ref is JsObject list)
        {
            long n = Ops.LengthOfArrayLike(list);
            for (long i = 0; i < n; i++)
            {
                names.Add(list.Get(new PropertyKey(Ops.NumberToStr(i))).AsString);
            }
        }
    }

    public override void SetNamed(JsHostObject self, string name, JsValue value, bool creating)
    {
        HandlerArgs a = default;
        a[0] = JsValue.FromString(name);
        a[1] = value;
        a[2] = JsValue.FromBoolean(creating);
        HostCalls.Invoke(_fSetName, _setName, JsValue.FromObject(self), ((ReadOnlySpan<JsValue>)a)[..3]);
    }

    public override bool DeleteNamed(JsHostObject self, string name)
    {
        HandlerArgs a = default;
        a[0] = JsValue.FromString(name);
        return HostCalls.Invoke(_fDeleteName, _deleteName, JsValue.FromObject(self), ((ReadOnlySpan<JsValue>)a)[..1]).IsTrue;
    }

    // The questions that read only, asked when no log takes them. The hole is how a host function says "no such property", so it is
    // also the answer for that here, and a handler cannot give it as a value.
    private static bool Answered(JsValue answer, out JsValue value)
    {
        if (answer.IsHole)
        {
            value = default;
            return false;
        }

        value = answer;
        return true;
    }

    // A handler may read another platform object, and script decides how long such a chain is.
    private static void KeepRoom(Agent agent)
    {
        if (!agent.HasHostRoom())
        {
            throw agent.StackRanOutBeforeHostCode();
        }
    }

    private readonly struct IndexValue(JsLegacyPlatformHandler handler, JsHostObject self, uint index) : IHostCall
    {
        public JsValue Run(Agent agent)
        {
            KeepRoom(agent);
            return handler.TryGetIndexed(self, index, out JsValue value) ? value : JsValue.Hole;
        }
    }

    private readonly struct NameValue(JsLegacyPlatformHandler handler, JsHostObject self, string name) : IHostCall
    {
        public JsValue Run(Agent agent)
        {
            KeepRoom(agent);
            return handler.TryGetNamed(self, name, out JsValue value) ? value : JsValue.Hole;
        }
    }

    private readonly struct IndexCheck(JsLegacyPlatformHandler handler, JsHostObject self, uint index) : IHostCall
    {
        public JsValue Run(Agent agent)
        {
            KeepRoom(agent);
            return handler.IsSupportedIndex(self, index) ? default : JsValue.Hole;
        }
    }

    private readonly struct NameCheck(JsLegacyPlatformHandler handler, JsHostObject self, string name) : IHostCall
    {
        public JsValue Run(Agent agent)
        {
            KeepRoom(agent);
            return handler.IsSupportedName(self, name) ? default : JsValue.Hole;
        }
    }
}
