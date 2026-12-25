namespace RecursiveAI.OneEcma.TypeScript.Types;

// The store lets go of types nobody uses. A class type holds the whole program it was checked in, so a cache that kept every type
// would keep every old version of a host's modules. The caches therefore hold types made of a host's code weakly: as long as
// anything refers to one, the cache finds it and it stays the one identity; once nothing does, it is made again when asked for.
//
// Types made of nothing but the library and short literals are kept for good (TypeSymbol.IsKept). They refer to no host code,
// and union members are ordered by when their types were made: letting go of `Map<any, any>` while `Set<any>` stays would make
// their union print either way round, depending on when the collector ran.
internal sealed partial class TypeStore
{
    /// <summary>A literal type is kept for good only if its text is at most this long.</summary>
    private const int KeptLiteralLength = 64;

    private readonly Dictionary<string, WeakReference<TypeSymbol>> _intern = [];
    private readonly List<TypeSymbol> _kept = [];

    // every type interned or found during the present hold of the universe: a collection in the middle of a check must not
    // change which types it gets, or how often it works something out again
    private readonly List<TypeSymbol> _pinned = [];

    private readonly List<WeakReference<AliasCache>> _aliasCaches = [];
    private int _sweptAtCollection;

    /// <summary>How many entries the caches have, for tests.</summary>
    internal int CacheEntries
    {
        get
        {
            int count = _intern.Count;
            foreach (var reference in _aliasCaches)
            {
                if (reference.TryGetTarget(out var cache))
                {
                    count += cache.Count;
                }
            }

            return count;
        }
    }

    private bool TryFind(string key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out TypeSymbol? type)
    {
        if (_intern.TryGetValue(key, out var reference) && reference.TryGetTarget(out type))
        {
            Pin(type);
            Use(type);
            return true;
        }

        type = null;
        return false;
    }

    private void Intern(string key, TypeSymbol type)
    {
        _intern[key] = type.WeakSelf;
        if (type.IsKept || MadeOfKept(type))
        {
            Keep(type);
        }

        Pin(type);
    }

    internal void Keep(TypeSymbol type)
    {
        type.IsKept = true;
        _kept.Add(type);
    }

    private static bool MadeOfKept(TypeSymbol type) => type.Kind switch
    {
        TypeKind.Union or TypeKind.Intersection or TypeKind.Tuple or TypeKind.TemplateLiteral => AllKept(type.Types),
        TypeKind.KeyOf => type.Operand is { IsKept: true },
        TypeKind.IndexedAccess => type.Operand is { IsKept: true } && type.Index is { IsKept: true },
        // an open instantiation builds its branches when first read, so they are not asked for here
        TypeKind.Conditional => type.ConditionalRoot is null && type.Operand is { IsKept: true } && type.Index is { IsKept: true }
            && type.TrueType is { IsKept: true } && type.FalseType is { IsKept: true },
        _ => type.Target is { IsKept: true } && type.TypeArguments.Count > 0 && AllKept(type.TypeArguments),
    };

    internal static bool AllKept(IReadOnlyList<TypeSymbol> types)
    {
        for (int i = 0; i < types.Count; i++)
        {
            if (!types[i].IsKept)
            {
                return false;
            }
        }

        return true;
    }

    internal void Pin(TypeSymbol type)
    {
        long hold = Universe.Hold;
        if (type.PinnedIn != hold)
        {
            type.PinnedIn = hold;
            _pinned.Add(type);
        }
    }

    internal void Register(AliasCache cache) => _aliasCaches.Add(new WeakReference<AliasCache>(cache));

    /// <summary>
    /// Called as the universe's lock is let go: what was found under it is held no longer, and after a collection of the oldest
    /// generation the entries of dead types are dropped. No host call is needed, and nothing a check answers depends on it.
    /// </summary>
    internal void EndHold()
    {
        _pinned.Clear();
        if (_pinned.Capacity > 1 << 16)
        {
            _pinned.Capacity = 0;
        }

        int collections = GC.CollectionCount(GC.MaxGeneration);
        if (collections != _sweptAtCollection)
        {
            _sweptAtCollection = collections;
            Sweep();
        }
    }

    private void Sweep()
    {
        foreach (var pair in _intern)
        {
            if (!pair.Value.TryGetTarget(out _))
            {
                _intern.Remove(pair.Key);
            }
        }

        int live = 0;
        for (int i = 0; i < _aliasCaches.Count; i++)
        {
            var reference = _aliasCaches[i];
            if (reference.TryGetTarget(out var cache))
            {
                cache.Sweep();
                _aliasCaches[live++] = reference;
            }
        }

        _aliasCaches.RemoveRange(live, _aliasCaches.Count - live);

        Trim(_intern);

        // answers by type id, worked out again when asked: ids of dead types are never used again
        _relCache.Clear();
        // and lets go of the table: it stays as large as the busiest stretch between two collections made it, which
        // depends on when the collector happened to run
        if (_relCache.Capacity > 1024)
        {
            _relCache.TrimExcess();
        }
    }

    // between two collections the entries of dead types pile up, and a table does not shrink by itself
    internal static void Trim<T>(Dictionary<string, T> table)
    {
        if (table.Capacity > 1024 && table.Capacity / 4 > table.Count)
        {
            table.TrimExcess(table.Count * 2);
        }
    }
}

/// <summary>The instances of one generic type alias by its arguments. A library alias lives as long as the universe, so it holds them weakly.</summary>
internal sealed class AliasCache(bool ofLibrary)
{
    private readonly record struct Entry(WeakReference<TypeSymbol> Value, WeakReference<TypeSymbol>[] Arguments);

    private Dictionary<string, Entry>? _entries;

    public int Count => _entries?.Count ?? 0;

    public bool TryGetValue(string key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out TypeSymbol? type)
    {
        if (_entries is not null && _entries.TryGetValue(key, out var entry) && entry.Value.TryGetTarget(out type))
        {
            type.Store.Pin(type);
            type.Store.Use(type);
            return true;
        }

        type = null;
        return false;
    }

    public void Set(string key, IReadOnlyList<TypeSymbol> args, TypeSymbol type)
    {
        if (_entries is null)
        {
            _entries = [];
            type.Store.Register(this);
        }

        var arguments = new WeakReference<TypeSymbol>[args.Count];
        for (int i = 0; i < arguments.Length; i++)
        {
            arguments[i] = args[i].WeakSelf;
        }

        _entries[key] = new Entry(type.WeakSelf, arguments);
        if (ofLibrary && !type.IsKept && TypeStore.AllKept(args))
        {
            type.Store.Keep(type);
        }

        type.Store.Pin(type);
    }

    public void Remove(string key) => _entries?.Remove(key);

    public void Sweep()
    {
        foreach (var pair in _entries!)
        {
            // an instance that does not mention its arguments (`never`, say) stays alive after them, under a key nothing can ask for
            bool dead = !pair.Value.Value.TryGetTarget(out _);
            foreach (var argument in pair.Value.Arguments)
            {
                dead |= !argument.TryGetTarget(out _);
            }

            if (dead)
            {
                _entries.Remove(pair.Key);
            }
        }

        TypeStore.Trim(_entries);
    }
}
