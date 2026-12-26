namespace RecursiveAI.OneEcma;

/// <summary>
/// Functions a host defined together, each made when a lookup first finds it: a slot holds this and the function's index. Making one
/// must run no script and no host code.
/// </summary>
internal abstract class LazyFunctions
{
    internal abstract NativeFunction Make(int index);
}

/// <summary>
/// The built-in methods of one object (a prototype, a namespace, a constructor) whose function objects are created when a lookup
/// finds them instead of when the area is built. The object's shape is in dictionary mode while methods are outstanding: each
/// outstanding method is an entry with an empty slot and a record of its name, length and code here. Finding the key creates the
/// function in that slot, so a reader that went through <see cref="Shape.Lookup"/> always sees a complete property, and the order
/// and attributes of every key are those of the area that defined it.
/// </summary>
/// <remarks>
/// A script that calls one method of <c>Array.prototype</c> pays for that one function. An object found many times is finished
/// (all functions created, ordinary shape restored), because dictionary lookups cannot be cached by property sites; anything that
/// lists or changes the properties finishes it at once through <see cref="JsObject.Realize"/>.
/// </remarks>
internal sealed class MethodTable : PendingContents
{
    /// <summary>Lookups that find a key on the object before it is finished. Sites cache ordinary shapes only, so a hot method call must not stay on the slow path.</summary>
    private const int HitsBeforeFinish = 64;

    private const int KnownShift = 16;

    private readonly Realm _realm;
    private readonly JsObject _owner;
    private int _outstanding;
    private int _id = -1;
    private bool _recording;
    private int _hits;
    private OriginalMembers? _keeps;

    private MethodTable(Realm realm, JsObject owner)
    {
        _realm = realm;
        _owner = owner;
    }

    /// <summary>
    /// Defines <paramref name="key"/> on <paramref name="target"/> as a built-in method created on first use. Returns false, defining
    /// nothing, when the object cannot hold deferred methods (it is not being built by an area, or its shape belongs to something else).
    /// </summary>
    internal static bool TryAdd(Realm realm, JsObject target, PropertyKey key, string name, int length, NativeFn fn, PropFlags flags, KnownBuiltin known = KnownBuiltin.None)
    {
        if (!realm.Filling || !(key.Ref is string k ? ReferenceEquals(k, name) || k == name : key.Ref is JsSymbol sym && name == "[" + sym.Description + "]"))
        {
            return false;
        }

        Shape shape = target.Shape;
        MethodTable table;
        if (shape.Pending is MethodTable existing)
        {
            if (!ReferenceEquals(existing._owner, target))
            {
                return false;
            }

            table = existing;
        }
        else if (shape.Pending is null && !target.Lazy)
        {
            table = Begin(realm, target, allowPrivate: true)!;
        }
        else
        {
            return false;
        }

        // No duplicate check: a key is defined once by the area that owns it (the area tests list every key of every object and fail on a repeat).
        shape = target.Shape;
        int slot = shape.AddDeferred(key, flags);
        if (slot >= target.Slots.Length)
        {
            Array.Resize(ref target.Slots, Math.Max(16, target.Slots.Length * 2));
        }

        // The slot holds the code and the length (with what NativeFunction.Known is to be above it) until the function is made; the name is the key's.
        target.Slots[slot] = new JsValue(fn, length | ((int)known << KnownShift));
        table._outstanding++;
        return true;
    }

    /// <summary>
    /// Defines the built-in method <paramref name="name"/> on <paramref name="target"/>, or swaps the code of the one the area already gave it
    /// (as ECMA-402 does for <c>toLocaleString</c>), in both cases without creating any function object. Returns false when the object
    /// cannot hold deferred methods or the existing property is not a deferred method with the same attributes.
    /// </summary>
    internal static bool TryDefineOrReplace(Realm realm, JsObject target, string name, int length, NativeFn fn)
    {
        if (!realm.Filling || target.Shape.Pending is not MethodTable table || !ReferenceEquals(table._owner, target))
        {
            return false;
        }

        var key = new PropertyKey(name);
        if (target.Shape.TryFindSlot(key, out int slot, out PropFlags flags))
        {
            if (flags != PropFlags.Hidden || target.Slots[slot].Ref is not NativeFn)
            {
                return false;
            }

            target.Slots[slot] = new JsValue(fn, length);
            return true;
        }

        return TryAdd(realm, target, key, name, length, fn, PropFlags.Hidden);
    }

    /// <summary>Has <paramref name="members"/> of <paramref name="target"/> kept when its functions are all made, ahead of the first change.
    /// False when the object defers nothing.</summary>
    internal static bool TryKeep(JsObject target, OriginalMembers members)
    {
        if (target.Shape.Pending is not MethodTable table || !ReferenceEquals(table._owner, target))
        {
            return false;
        }

        table._keeps = members;
        target.WatchesWrites = true;
        return true;
    }

    /// <summary>
    /// Called before a property is defined directly on an object that has an ordinary shape. While an area is being built, the object starts
    /// following (or recording) a <see cref="SharedLayout"/> now, so its constants and links cost no shape each.
    /// </summary>
    internal static void TryBegin(JsObject target)
    {
        Agent? agent = Agent.CurrentOrNull;
        if (agent is null || agent.Realm is not { Filling: true } realm || target.Lazy || target.Shape.Pending is not null)
        {
            return;
        }

        Begin(realm, target, allowPrivate: false);
    }

    private static MethodTable? Begin(Realm realm, JsObject target, bool allowPrivate)
    {
        Shape shape = target.Shape;
        int id = realm.NextTableId();
        if (id < 0 && !allowPrivate)
        {
            return null;
        }

        var table = new MethodTable(realm, target);
        SharedLayout? layout = id >= 0 && !shape.IsDictionary ? SharedLayout.Get(id) : null;
        Shape dictionary;
        if (layout is not null && shape.IsPrefixOf(layout))
        {
            // Every engine builds this object the same way, so follow the keys the first one recorded instead of storing them again.
            dictionary = shape.ToSharedDictionary(layout);
            if (target.Slots.Length < layout.Keys.Length)
            {
                Array.Resize(ref target.Slots, layout.Keys.Length);
            }
        }
        else
        {
            dictionary = shape.IsDictionary ? shape : shape.ToDictionary(lazyIndex: true);
            table._recording = id >= 0 && layout is null && !shape.IsDictionary;
        }

        table._id = id;
        dictionary.Pending = table;
        target.Shape = dictionary;
        realm.NoteFilled(table);
        return table;
    }

    /// <summary>
    /// Puts an object that a host is about to define members on into the same state as a built-in prototype: a dictionary, which costs
    /// an entry per key instead of a shape per key, until lookups make shapes worth their memory or something lists or changes it.
    /// Members are then added with <see cref="TryAppend"/>; any other definition finishes the object first, as usual.
    /// </summary>
    internal static void Defer(Realm realm, JsObject target)
    {
        Shape shape = target.Shape;
        if (shape.IsDictionary || shape.Pending is not null || target.Lazy)
        {
            return;
        }

        Shape dictionary = shape.ToDictionary(lazyIndex: true);
        dictionary.Pending = new MethodTable(realm, target);
        target.Shape = dictionary;
        target.Lazy = true;
    }

    /// <summary>
    /// Adds a new property to an object that is still deferred, leaving it so. Returns false, doing nothing, for any other object and
    /// for a key the object has.
    /// </summary>
    internal static bool TryAppend(JsObject target, PropertyKey key, JsValue value, PropFlags flags)
    {
        Shape shape = target.Shape;
        if (shape.Pending is not MethodTable table || !ReferenceEquals(table._owner, target) || shape.TryFindSlot(key, out _, out _))
        {
            return false;
        }

        target.AppendOwn(key, value, flags);
        if (value.Ref is LazyFunctions)
        {
            table._outstanding++;
        }

        return true;
    }

    /// <summary>The area that was building the object is done: from now on changes to the object finish it first.</summary>
    internal void Seal()
    {
        PublishLayout();
        if (ReferenceEquals(_owner.Shape.Pending, this))
        {
            // The object stays a dictionary until lookups make it worth an ordinary shape, whether or not methods are outstanding: building
            // a shape per key is what following a shared layout avoids.
            _owner.Lazy = true;
        }
    }

    internal override bool Building => _realm.Filling;

    internal override Shape? Resolve(Shape shape, PropertyKey key) => null;

    internal override void Complete() => Finish();

    /// <summary>Called by a lookup that found slot <paramref name="slot"/> in <paramref name="shape"/>.</summary>
    internal void Found(Shape shape, int slot)
    {
        if (!ReferenceEquals(shape, _owner.Shape))
        {
            return;
        }

        if (_owner.Slots[slot].Ref is NativeFn or LazyFunctions)
        {
            Create(shape, slot);
        }

        if (!_realm.Filling && ++_hits >= HitsBeforeFinish)
        {
            Finish();
        }
    }

    /// <summary>The first engine to finish an object records its keys for the engines that come after it.</summary>
    private void PublishLayout()
    {
        if (_recording)
        {
            _recording = false;
            Shape shape = _owner.Shape;
            if (ReferenceEquals(shape.Pending, this))
            {
                shape.PublishLayout(_id);
            }
        }
    }

    private void Create(Shape shape, int slot)
    {
        JsValue spec = _owner.Slots[slot];
        _outstanding--;
        if (spec.Ref is LazyFunctions list)
        {
            _owner.Slots[slot] = JsValue.FromObject(list.Make(spec.Payload));
            return;
        }

        string name = shape.KeyAt(slot).Ref is string s ? s : "[" + ((JsSymbol)shape.KeyAt(slot).Ref!).Description + "]";
        _owner.Slots[slot] = JsValue.FromObject(new NativeFunction(_realm, name, spec.Payload & ((1 << KnownShift) - 1), (NativeFn)spec.Ref!, known: (KnownBuiltin)(spec.Payload >> KnownShift)));
    }

    /// <summary>Creates every outstanding function and restores the ordinary shape (when no key was deleted).</summary>
    private void Finish()
    {
        Shape shape = _owner.Shape;
        if (!ReferenceEquals(shape.Pending, this))
        {
            return;
        }

        PublishLayout();
        for (int i = 0; _outstanding > 0 && i < shape.Count; i++)
        {
            if (_owner.Slots[i].Ref is NativeFn or LazyFunctions)
            {
                Create(shape, i);
            }
        }

        shape.Pending = null;
        _owner.Lazy = false;
        Shape? chain = shape.ToChain();
        if (chain is not null)
        {
            _owner.Shape = chain;
        }

        // Nothing has changed the object yet: whatever changes it comes here first. Read once it is ordinary.
        if (_keeps is { } members)
        {
            _owner.WatchesWrites = false;
            _realm.NoteOriginals(_owner, members);
        }
    }
}
