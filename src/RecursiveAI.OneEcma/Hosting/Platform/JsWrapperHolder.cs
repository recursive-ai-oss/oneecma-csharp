using System.Runtime.InteropServices;

namespace RecursiveAI.OneEcma;

/// <summary>
/// A .NET object that holds the script objects standing for it. Ask for it on a class that scripts you do not trust can reach: set
/// <see cref="JsExportAttribute.HoldsWrappers"/> on a <c>partial</c> class exported by reference, or implement it by hand with one field
/// and one property:
/// <code>
/// private JsWrapperSlot _wrappers;
/// ref JsWrapperSlot IJsWrapperHolder.WrapperSlot =&gt; ref _wrappers;
/// </code>
/// <para>
/// Why: the engine finds the wrapper of an object in a weak table. A script can link wrapped objects into a long chain through
/// references between the .NET objects themselves (a list object that refers to its element, say), and the .NET collector takes
/// quadratic time over such a chain of table entries, with every thread stopped and no limit able to intervene: seconds from a few
/// thousand links. An object that holds its wrappers is reached through an ordinary reference, and no such chain forms.
/// </para>
/// <para>
/// <b>Do not use it on objects that get copied.</b> A shallow copy (a record's <c>with</c>, <c>MemberwiseClone</c>, a cloning library
/// that copies fields) copies the field, and the copy then keeps the original's wrappers, and with them their realm and engine, in
/// memory until the copy is wrapped itself or is collected. <see cref="ScriptEngine.ReleaseWrappers"/> on the engine before dropping
/// it prevents that.
/// </para>
/// <para>
/// Otherwise nothing changes: each realm still has its own wrapper, returned for as long as the object lives, and a realm or engine
/// that is released or dropped is let go as before. One object may be used by engines on several threads.
/// </para>
/// </summary>
public interface IJsWrapperHolder
{
    /// <summary>The object's own field for what the engine keeps on it. Return a field of this object, never one shared between objects.</summary>
    ref JsWrapperSlot WrapperSlot { get; }
}

/// <summary>
/// What the engine keeps on an <see cref="IJsWrapperHolder"/>. Only the engine can read or fill it. It takes no part in equality: all
/// values are equal and hash alike, so a record that has such a field compares as it would without it. A copy of the object carries the
/// original's value of the field: see the caveat on <see cref="IJsWrapperHolder"/>.
/// </summary>
public struct JsWrapperSlot : IEquatable<JsWrapperSlot>
{
    internal HeldWrappers? Held;

    /// <summary>True: the slot is not part of an object's value.</summary>
    public readonly bool Equals(JsWrapperSlot other) => true;

    /// <inheritdoc/>
    public override readonly bool Equals(object? obj) => obj is JsWrapperSlot;

    /// <summary>Zero for every slot.</summary>
    public override readonly int GetHashCode() => 0;

    /// <summary>True: the slot is not part of an object's value.</summary>
    public static bool operator ==(JsWrapperSlot left, JsWrapperSlot right) => true;

    /// <summary>False: the slot is not part of an object's value.</summary>
    public static bool operator !=(JsWrapperSlot left, JsWrapperSlot right) => false;
}

/// <summary>
/// The wrappers one object holds, one for each realm that remembers one. This is the only record of them: such an object has no entry
/// in a realm's weak table.
/// </summary>
internal sealed class HeldWrappers
{
    // The object these belong to: a copy of it carries the same reference in its own slot.
    private readonly object _owner;

    // A realm is known by a token of its own that leads nowhere, so that the object does not keep a realm or engine alive by naming it.
    // The first realm has fields of its own, further ones a dictionary.
    private object? _realm;
    private JsHostObject? _wrapper;
    private Dictionary<object, JsHostObject>? _more;

    private HeldWrappers(object owner) => _owner = owner;

    /// <summary>
    /// Makes <paramref name="wrapper"/> the one <paramref name="holder"/> holds for the realm. Returns what to tell to <see cref="Drop"/>
    /// later, or null when the holder already held one for this realm.
    /// </summary>
    internal static HeldWrappers? Hold(IJsWrapperHolder holder, object realm, JsHostObject wrapper)
    {
        ref JsWrapperSlot slot = ref holder.WrapperSlot;
        HeldWrappers? held = Volatile.Read(ref slot.Held);
        while (held is null || !ReferenceEquals(held._owner, holder))
        {
            var made = new HeldWrappers(holder);
            HeldWrappers? found = Interlocked.CompareExchange(ref slot.Held, made, held);
            held = ReferenceEquals(found, held) ? made : found;
        }

        lock (held)
        {
            if (held._realm == realm)
            {
                held._wrapper = wrapper;
                return null;
            }
            else if (held._more is not null && held._more.ContainsKey(realm))
            {
                held._more[realm] = wrapper;
                return null;
            }
            else if (held._realm is null)
            {
                held._realm = realm;
                held._wrapper = wrapper;
            }
            else
            {
                (held._more ??= [])[realm] = wrapper;
            }

            return held;
        }
    }

    /// <summary>The wrapper <paramref name="holder"/> holds for the realm, or null.</summary>
    internal static JsHostObject? Find(IJsWrapperHolder holder, object realm)
    {
        if (Volatile.Read(ref holder.WrapperSlot.Held) is not { } held || !ReferenceEquals(held._owner, holder))
        {
            return null;
        }

        lock (held)
        {
            return held._realm == realm ? held._wrapper : held._more is not null && held._more.TryGetValue(realm, out JsHostObject? wrapper) ? wrapper : null;
        }
    }

    internal bool BelongsTo(IJsWrapperHolder holder) => ReferenceEquals(_owner, holder);

    /// <summary>Lets go of the realm's wrapper.</summary>
    internal void Drop(object realm)
    {
        lock (this)
        {
            if (_realm == realm)
            {
                _realm = null;
                _wrapper = null;
            }
            else if (_more is not null && _more.Remove(realm) && _more.Count == 0)
            {
                _more = null;
            }
        }
    }

    /// <summary>The number of realms whose wrapper <paramref name="holder"/> holds (for tests).</summary>
    internal static int Count(IJsWrapperHolder holder)
    {
        if (Volatile.Read(ref holder.WrapperSlot.Held) is not { } held || !ReferenceEquals(held._owner, holder))
        {
            return 0;
        }

        lock (held)
        {
            return (held._realm is null ? 0 : 1) + (held._more?.Count ?? 0);
        }
    }
}

/// <summary>
/// One realm's knowledge of the objects that hold wrappers for it. Only the realm refers to it, so it dies when nothing leads to the realm
/// any more, except perhaps the wrappers on those objects. Its finalizer then lets go of them, so that a wrapper that does not lead back
/// to its realm (script can take its prototype away) does not stay on an object that lives on. A wrapper that does lead back keeps the
/// realm, and this, alive, as an entry of a weak table would.
/// </summary>
internal sealed class RealmHoldings
{
    // What the holders know the realm by. It leads nowhere, so that an object does not keep a realm alive by naming it.
    private readonly object _realm = new();

    // Weak handles: a realm keeps no holder and no object alive. A handle, unlike a WeakReference, has no finalizer of its own that
    // could run before this one's.
    private GCHandle[] _handles = new GCHandle[4];
    private int _count;

    internal void Hold(IJsWrapperHolder holder, JsHostObject wrapper)
    {
        // Under the lock: a host's finalizer can bring a dead realm back while this object's finalizer runs.
        lock (this)
        {
            // Room first, so that running out of memory leaves no wrapper on a holder that this does not know of.
            if (_count == _handles.Length)
            {
                Compact();
            }

            if (HeldWrappers.Hold(holder, _realm, wrapper) is { } held)
            {
                _handles[_count] = GCHandle.Alloc(held, GCHandleType.Weak);
                _count++;
            }
        }

        // The finalizer must not drop what is being held before the caller has it.
        GC.KeepAlive(this);
    }

    internal JsHostObject? Find(IJsWrapperHolder holder)
    {
        JsHostObject? found = HeldWrappers.Find(holder, _realm);

        // Past its last use of the fields this object could be finalized, which empties the holder while it is being read.
        GC.KeepAlive(this);
        return found;
    }

    /// <summary>Lets go of the wrapper <paramref name="holder"/> holds for the realm.</summary>
    internal void Forget(IJsWrapperHolder holder)
    {
        if (Volatile.Read(ref holder.WrapperSlot.Held) is { } held && held.BelongsTo(holder))
        {
            held.Drop(_realm);
        }

        GC.KeepAlive(this);
    }

    /// <summary>Lets go of every wrapper held for the realm.</summary>
    internal void DropAll()
    {
        lock (this)
        {
            for (int i = 0; i < _count; i++)
            {
                (_handles[i].Target as HeldWrappers)?.Drop(_realm);
                _handles[i].Free();
            }

            _count = 0;
        }
    }

    // Frees the handles of objects that have died, and doubles the room if more than half are still in use.
    private void Compact()
    {
        int live = 0;
        for (int i = 0; i < _count; i++)
        {
            if (_handles[i].Target is null)
            {
                _handles[i].Free();
            }
            else
            {
                _handles[live++] = _handles[i];
            }
        }

        Array.Clear(_handles, live, _count - live);
        _count = live;
        if (live > _handles.Length / 2)
        {
            Array.Resize(ref _handles, _handles.Length * 2);
        }
    }

    ~RealmHoldings() => DropAll();
}
