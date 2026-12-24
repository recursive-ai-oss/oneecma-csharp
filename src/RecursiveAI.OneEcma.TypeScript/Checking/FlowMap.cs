using System.Collections;
using System.Collections.Immutable;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Checking;

// A flow is copied at every test, and a long condition can narrow as many references as it has tests. Persistent sorted sets make
// a copy free and an update logarithmic; sorted keys also make "everything under `a.`" a range.

/// <summary>The narrowed type of each reference, by its key.</summary>
internal sealed class FlowMap : IEnumerable<KeyValuePair<string, TypeSymbol>>
{
    private static readonly ImmutableSortedSet<KeyValuePair<string, TypeSymbol>> s_empty =
        ImmutableSortedSet<KeyValuePair<string, TypeSymbol>>.Empty.WithComparer(Comparer<KeyValuePair<string, TypeSymbol>>.Create(static (a, b) => string.CompareOrdinal(a.Key, b.Key)));

    private ImmutableSortedSet<KeyValuePair<string, TypeSymbol>> _items = s_empty;

    public int Count => _items.Count;

    /// <summary>The same object for as long as nothing changes, and for every copy until then.</summary>
    public object State => _items;

    public TypeSymbol this[string key]
    {
        set => _items = _items.Remove(Probe(key)).Add(new(key, value));
    }

    public IEnumerable<string> Keys => _items.Select(static i => i.Key);

    public bool TryGetValue(string key, out TypeSymbol value)
    {
        bool found = _items.TryGetValue(Probe(key), out var item);
        value = item.Value;
        return found;
    }

    public bool Remove(string key)
    {
        var before = _items;
        _items = before.Remove(Probe(key));
        return !ReferenceEquals(before, _items);
    }

    /// <summary>The keys that start with <paramref name="prefix"/>, as a list of their own so the caller can remove them.</summary>
    public List<string> KeysStartingWith(string prefix)
    {
        var found = new List<string>();
        int i = _items.IndexOf(Probe(prefix));
        for (i = i < 0 ? ~i : i; i < _items.Count && _items[i].Key.StartsWith(prefix, StringComparison.Ordinal); i++)
        {
            found.Add(_items[i].Key);
        }

        return found;
    }

    public void Clear() => _items = s_empty;

    public void CopyFrom(FlowMap other) => _items = other._items;

    public FlowMap Clone() => new() { _items = _items };

    public ImmutableSortedSet<KeyValuePair<string, TypeSymbol>>.Enumerator GetEnumerator() => _items.GetEnumerator();

    IEnumerator<KeyValuePair<string, TypeSymbol>> IEnumerable<KeyValuePair<string, TypeSymbol>>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private static KeyValuePair<string, TypeSymbol> Probe(string key) => new(key, null!);
}

/// <summary>A set of reference keys.</summary>
internal sealed class FlowSet : IEnumerable<string>
{
    private ImmutableSortedSet<string> _items = ImmutableSortedSet.Create<string>(StringComparer.Ordinal);

    public void Add(string key) => _items = _items.Add(key);

    public void Remove(string key) => _items = _items.Remove(key);

    public bool Contains(string key) => _items.Contains(key);

    public void UnionWith(FlowSet other)
    {
        if (_items.Count == 0)
        {
            _items = other._items;
            return;
        }

        foreach (var key in other._items)
        {
            Add(key);
        }
    }

    public void CopyFrom(FlowSet other) => _items = other._items;

    public FlowSet Clone() => new() { _items = _items };

    public ImmutableSortedSet<string>.Enumerator GetEnumerator() => _items.GetEnumerator();

    IEnumerator<string> IEnumerable<string>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
