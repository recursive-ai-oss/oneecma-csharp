using System.Buffers;

namespace RecursiveAI.OneEcma;

/// <summary>
/// What a compile appends to, one entry per instruction. A few functions of a large script have a hundred thousand instructions:
/// their arrays are borrowed from the shared pool, so that each does not allocate several times its size while growing.
/// </summary>
internal sealed class EmitBuffer<T>
    where T : struct
{
    /// <summary>The largest array a buffer allocates and keeps; larger ones are borrowed until <see cref="Clear"/>.</summary>
    private const int Kept = 4096;

    private T[] _items = new T[64];
    private bool _borrowed;

    internal int Count { get; private set; }

    internal T this[int index]
    {
        get => (uint)index < (uint)Count ? _items[index] : throw new ArgumentOutOfRangeException(nameof(index));
        set
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)Count, nameof(index));
            _items[index] = value;
        }
    }

    internal void Add(T item)
    {
        if (Count == _items.Length)
        {
            Grow();
        }

        _items[Count++] = item;
    }

    internal T[] ToArray() => _items.AsSpan(0, Count).ToArray();

    internal void Clear()
    {
        Count = 0;
        if (_borrowed)
        {
            ArrayPool<T>.Shared.Return(_items);
            _items = new T[64];
            _borrowed = false;
        }
    }

    private void Grow()
    {
        int length = _items.Length * 2;
        bool borrow = length > Kept;
        T[] larger = borrow ? ArrayPool<T>.Shared.Rent(length) : new T[length];
        _items.AsSpan(0, Count).CopyTo(larger);
        if (_borrowed)
        {
            ArrayPool<T>.Shared.Return(_items);
        }

        _items = larger;
        _borrowed = borrow;
    }
}
