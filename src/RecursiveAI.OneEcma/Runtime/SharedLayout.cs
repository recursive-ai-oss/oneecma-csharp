namespace RecursiveAI.OneEcma;

/// <summary>
/// The keys and attributes of one built-in object, in slot order, shared by every engine in the process. The built-in areas create the same
/// objects with the same keys every time, so the first engine to finish an object publishes its layout and later engines only check, key by
/// key, that they are adding what the layout says; they allocate no entry list and no key index. A shape that stops following its layout
/// (a key added, removed or reconfigured, or a mismatch while building) copies the part it has into private storage first.
/// </summary>
/// <remarks>Immutable once published and safe to read from any thread. Holds strings and well-known symbols only, never an object of an engine.</remarks>
internal sealed class SharedLayout
{
    /// <summary>Tables per area that can be shared; an area that makes more objects than this builds the rest privately.</summary>
    internal const int TablesPerArea = 256;

    private static readonly SharedLayout?[]?[] s_published = new SharedLayout?[32][];

    internal readonly PropertyKey[] Keys;
    internal readonly PropFlags[] Flags;
    private Dictionary<PropertyKey, int>? _index;

    internal SharedLayout(PropertyKey[] keys, PropFlags[] flags)
    {
        Keys = keys;
        Flags = flags;
    }

    internal static SharedLayout? Get(int id)
    {
        SharedLayout?[]? area = (uint)(id / TablesPerArea) < (uint)s_published.Length ? Volatile.Read(ref s_published[id / TablesPerArea]) : null;
        return area is null ? null : Volatile.Read(ref area[id % TablesPerArea]);
    }

    /// <summary>Publishes the layout for <paramref name="id"/> unless another engine did first.</summary>
    internal static void Publish(int id, SharedLayout layout)
    {
        if ((uint)(id / TablesPerArea) < (uint)s_published.Length)
        {
            SharedLayout?[] area = Volatile.Read(ref s_published[id / TablesPerArea]) ?? Interlocked.CompareExchange(ref s_published[id / TablesPerArea], new SharedLayout?[TablesPerArea], null) ?? s_published[id / TablesPerArea]!;
            Interlocked.CompareExchange(ref area[id % TablesPerArea], layout, null);
        }
    }

    /// <summary>The slot of <paramref name="key"/>, built once per process on the first lookup that needs it.</summary>
    internal bool TryGet(PropertyKey key, out int slot)
    {
        Dictionary<PropertyKey, int> index = _index ?? BuildIndex();
        return index.TryGetValue(key, out slot);
    }

    private Dictionary<PropertyKey, int> BuildIndex()
    {
        var m = new Dictionary<PropertyKey, int>(Keys.Length, PropertyKeyComparer.Instance);
        for (int i = 0; i < Keys.Length; i++)
        {
            m[Keys[i]] = i;
        }

        return Interlocked.CompareExchange(ref _index, m, null) ?? m;
    }
}
