using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma;

/// <summary>
/// The keys and attributes of a dictionary-mode <see cref="Shape"/>, in slot order, with a hash index from key to slot that is built
/// on request. A removed key keeps its slot, marked deleted, until the owner moves the live keys into a new store.
/// </summary>
/// <remarks>
/// The index is one array of small cells, because large host objects exist once in every realm and a general dictionary's entries,
/// which repeat the key and its hash, took several times the room. It is open addressing with double hashing over a power-of-two
/// table that is never more than half used. A cell holds the slot plus one in the bits below the table size and bits of the key's
/// hash above them, so that most other keys are passed without being looked at. Zero is an empty cell. All ones below the table size
/// (no slot can give that) is a removed one, which the next insertion on its way takes over, so that adding and deleting one key again
/// and again does not lengthen any search. Cells are 16 bits wide while the table allows it. Strings hash with the runtime's
/// per-process random seed, so a script cannot choose keys that collide.
/// </remarks>
internal sealed class DictStore
{
    private const byte DeletedBit = 0x80;
    private const int MaxSmallTable = 1 << 16;

    private PropertyKey[] _keys;
    private byte[] _bits;

    // At most one of the two is set.
    private ushort[]? _small;
    private uint[]? _large;

    internal DictStore(int capacity = 0)
    {
        _keys = capacity == 0 ? [] : new PropertyKey[capacity];
        _bits = capacity == 0 ? [] : new byte[capacity];
    }

    /// <summary>Slots in use, deleted ones included.</summary>
    internal int Count { get; private set; }

    internal bool Indexed => _small is not null || _large is not null;

    internal PropertyKey KeyAt(int slot) => _keys[Checked(slot)];

    internal PropFlags FlagsAt(int slot) => (PropFlags)(_bits[Checked(slot)] & ~DeletedBit);

    internal bool IsDeleted(int slot) => (_bits[Checked(slot)] & DeletedBit) != 0;

    internal void SetFlags(int slot, PropFlags flags) => _bits[Checked(slot)] = (byte)((_bits[slot] & DeletedBit) | (byte)flags);

    // The arrays have spare room past Count.
    private int Checked(int slot)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)slot, (uint)Count, nameof(slot));
        return slot;
    }

    /// <summary>Appends a key that no live slot holds.</summary>
    internal void Add(PropertyKey key, PropFlags flags)
    {
        Debug.Assert(!Indexed || Find(key) < 0, "the key is already there");
        // Whatever has to grow is allocated before anything changes, so running out of memory leaves the store as it was.
        int slot = Count;
        if (slot == _keys.Length)
        {
            int capacity = Math.Max(4, slot * 2);
            var keys = new PropertyKey[capacity];
            var bits = new byte[capacity];
            _keys.AsSpan().CopyTo(keys);
            _bits.AsSpan().CopyTo(bits);
            _keys = keys;
            _bits = bits;
        }

        // Every cell in use, removed ones included, belongs to one of the Count slots, so this keeps the table at most half used.
        if (Indexed && (slot + 1) * 2 > (_small?.Length ?? _large!.Length))
        {
            BuildIndex(slot + 1);
        }

        _keys[slot] = key;
        _bits[slot] = (byte)flags;
        Count = slot + 1;
        if (_small is not null)
        {
            Insert(_small, key, slot);
        }
        else if (_large is not null)
        {
            Insert(_large, key, slot);
        }
    }

    /// <summary>Marks a live slot as deleted.</summary>
    internal void Remove(int slot)
    {
        PropertyKey key = KeyAt(slot);
        _bits[slot] |= DeletedBit;
        if (_small is not null)
        {
            Unindex(_small, key, slot);
        }
        else if (_large is not null)
        {
            Unindex(_large, key, slot);
        }
    }

    /// <summary>Indexes the live keys, dropping any index there was.</summary>
    internal void BuildIndex() => BuildIndex(Count);

    // Sized for that many slots, which may be more than are in use yet.
    private void BuildIndex(int slots)
    {
        int size = (int)Math.Max(8, BitOperations.RoundUpToPowerOf2((uint)slots * 2));
        if (size <= MaxSmallTable)
        {
            var cells = new ushort[size];
            Fill(cells);
            _small = cells;
            _large = null;
        }
        else
        {
            var cells = new uint[size];
            Fill(cells);
            _large = cells;
            _small = null;
        }
    }

    /// <summary>The live slot that holds <paramref name="key"/>, or -1. Only while <see cref="Indexed"/>.</summary>
    internal int Find(PropertyKey key) => _small is { } small ? Find(small, key) : Find(_large!, key);

    private void Fill<T>(T[] cells)
        where T : unmanaged, IBinaryInteger<T>
    {
        for (int i = 0; i < Count; i++)
        {
            if ((_bits[i] & DeletedBit) == 0)
            {
                Insert(cells, _keys[i], i);
            }
        }
    }

    // Where the search for a hash starts. Multiplying first lets every bit of the hash take part, which matters for symbols, whose
    // identity hashes are weaker than string hashes.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Home(uint hash, uint mask) => (hash * 0x9E3779B9u) >> BitOperations.LeadingZeroCount(mask);

    // How far the search moves from one cell to the next: odd, so it visits every cell of the table. Keys that start at the same place
    // mostly go on in different directions.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Step(uint hash) => (hash >> 8) | 1;

    // The hash bits a cell keeps beside the slot.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Fragment<T>(uint hash, uint mask)
        where T : unmanaged, IBinaryInteger<T>
        => typeof(T) == typeof(ushort) ? (hash >> 16) & ~mask : hash & ~mask;

    private int Find<T>(T[] cells, PropertyKey key)
        where T : unmanaged, IBinaryInteger<T>
    {
        uint hash = (uint)key.GetHashCode(), mask = (uint)cells.Length - 1, fragment = Fragment<T>(hash, mask);
        for (uint at = Home(hash, mask), step = Step(hash); ; at = (at + step) & mask)
        {
            uint cell = uint.CreateTruncating(cells[at]);
            if (cell == 0)
            {
                return -1;
            }

            if ((cell & ~mask) == fragment && cell != mask)
            {
                int slot = (int)(cell & mask) - 1;
                if (_keys[slot].Equals(key))
                {
                    return slot;
                }
            }
        }
    }

    private static void Insert<T>(T[] cells, PropertyKey key, int slot)
        where T : unmanaged, IBinaryInteger<T>
    {
        uint hash = (uint)key.GetHashCode(), mask = (uint)cells.Length - 1;
        uint at = Home(hash, mask), step = Step(hash);
        while (uint.CreateTruncating(cells[at]) is var cell && cell != 0 && cell != mask)
        {
            at = (at + step) & mask;
        }

        cells[at] = T.CreateTruncating(Fragment<T>(hash, mask) | (uint)(slot + 1));
    }

    private static void Unindex<T>(T[] cells, PropertyKey key, int slot)
        where T : unmanaged, IBinaryInteger<T>
    {
        uint hash = (uint)key.GetHashCode(), mask = (uint)cells.Length - 1;
        for (uint at = Home(hash, mask), step = Step(hash); ; at = (at + step) & mask)
        {
            uint cell = uint.CreateTruncating(cells[at]);
            if (cell == 0)
            {
                return;
            }

            if ((cell & mask) == (uint)(slot + 1))
            {
                cells[at] = T.CreateTruncating(mask);
                return;
            }
        }
    }
}
