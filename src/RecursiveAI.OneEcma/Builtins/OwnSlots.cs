namespace RecursiveAI.OneEcma;

/// <summary>
/// The own properties of an ordinary object, read from its layout instead of one lookup per key. A layout that is not a
/// dictionary never changes, so as long as the object still has it each listed property is where it was, with the attributes
/// it had; only the value in the slot can differ. Callers that run script between properties check <see cref="Holds"/> and
/// fall back to the internal methods once it fails.
/// </summary>
internal readonly struct OwnSlots
{
    private readonly Shape _shape;
    private readonly Entry[] _entries;

    private OwnSlots(Shape shape, Entry[] entries)
    {
        _shape = shape;
        _entries = entries;
    }

    /// <summary>One property, in the order of [[OwnPropertyKeys]].</summary>
    internal readonly record struct Entry(PropertyKey Key, int Slot, PropFlags Flags)
    {
        internal bool Enumerable => (Flags & PropFlags.Enumerable) != 0;

        internal bool IsData => (Flags & PropFlags.Accessor) == 0;
    }

    internal ReadOnlySpan<Entry> Entries => _entries;

    internal bool Holds(JsObject o) => ReferenceEquals(o.Shape, _shape);

    /// <summary>
    /// False for exotic objects, dictionaries, and objects with integer-like keys, which are not listed in creation order.
    /// </summary>
    internal static bool TryGet(JsObject o, out OwnSlots slots)
    {
        Shape shape = o.Shape;
        if (o.GetType() != typeof(JsObject) || o.Lazy || shape.IsDictionary || shape.DigitKeys != 0)
        {
            slots = default;
            return false;
        }

        // The layout chain runs from the last property to the first; strings come before symbols, each in creation order.
        var entries = new Entry[shape.Count];
        int symbols = 0;
        for (Shape s = shape; s.Parent is not null; s = s.Parent)
        {
            if (s.Key.IsSymbol)
            {
                symbols++;
            }
        }

        int nextString = entries.Length - symbols - 1;
        int nextSymbol = entries.Length - 1;
        for (Shape s = shape; s.Parent is not null; s = s.Parent)
        {
            entries[s.Key.IsSymbol ? nextSymbol-- : nextString--] = new Entry(s.Key, s.Count - 1, s.Flags);
        }

        slots = new OwnSlots(shape, entries);
        return true;
    }
}
