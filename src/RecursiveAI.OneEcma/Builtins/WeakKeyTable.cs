using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma;

/// <summary>
/// The entries of a <c>WeakMap</c> or <c>WeakSet</c>. A <see cref="ConditionalWeakTable{TKey, TValue}"/> holds a value while its key
/// lives, even after the table is dead if the value leads back to it. A well-known symbol lives as long as the process, so such an
/// entry would keep its engine for good; those go in an ordinary dictionary, which dies with the collection.
/// </summary>
internal sealed class WeakKeyTable<TValue>
    where TValue : class, new()
{
    private readonly ConditionalWeakTable<object, TValue> _weak = new();
    private Dictionary<object, TValue>? _permanent;

    private static bool Permanent(object key) => key is JsSymbol && WellKnown.Contains(key);

    internal bool TryGetValue(object key, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out TValue value)
    {
        if (Permanent(key))
        {
            value = null;
            return _permanent is not null && _permanent.TryGetValue(key, out value);
        }

        return _weak.TryGetValue(key, out value);
    }

    // Billed like a Map entry, once per key and table.
    private void BillNewEntry(object key)
    {
        if (!TryGetValue(key, out _))
        {
            Agent.CurrentOrNull?.Alloc(80);
        }
    }

    internal void Add(object key, TValue value)
    {
        BillNewEntry(key);
        if (Permanent(key))
        {
            (_permanent ??= []).Add(key, value);
        }
        else
        {
            _weak.Add(key, value);
        }
    }

    internal void AddOrUpdate(object key, TValue value)
    {
        BillNewEntry(key);
        if (Permanent(key))
        {
            (_permanent ??= [])[key] = value;
        }
        else
        {
            _weak.AddOrUpdate(key, value);
        }
    }

    internal bool Remove(object key) => Permanent(key) ? _permanent is not null && _permanent.Remove(key) : _weak.Remove(key);
}
