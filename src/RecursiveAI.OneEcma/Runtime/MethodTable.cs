namespace RecursiveAI.OneEcma;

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

    private readonly Realm _realm;
    private readonly JsObject _owner;
    private int _outstanding;
    private int _hits;

    private MethodTable(Realm realm, JsObject owner)
    {
        _realm = realm;
        _owner = owner;
    }

    /// <summary>
    /// Defines <paramref name="key"/> on <paramref name="target"/> as a built-in method created on first use. Returns false, defining
    /// nothing, when the object cannot hold deferred methods (it is not being built by an area, or its shape belongs to something else).
    /// </summary>
    internal static bool TryAdd(Realm realm, JsObject target, PropertyKey key, string name, int length, NativeFn fn, PropFlags flags)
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
            table = new MethodTable(realm, target);
            Shape dictionary = shape.IsDictionary ? shape : shape.ToDictionary(lazyIndex: true);
            dictionary.Pending = table;
            target.Shape = dictionary;
            realm.NoteFilled(table);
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

        // The slot holds the code and the length until the function is made; the name is the key's.
        target.Slots[slot] = new JsValue(fn, length);
        table._outstanding++;
        return true;
    }

    /// <summary>The area that was building the object is done: from now on changes to the object finish it first.</summary>
    internal void Seal()
    {
        if (_outstanding > 0 && ReferenceEquals(_owner.Shape.Pending, this))
        {
            _owner.Lazy = true;
        }
        else
        {
            Finish();
        }
    }

    /// <summary>True while the area that defines the object is still adding to it; lookups then scan, since the area defines keys far more often than anything looks them up.</summary>
    internal bool Open => _realm.Filling;

    internal override Shape? Resolve(Shape shape, PropertyKey key) => null;

    internal override void Complete() => Finish();

    /// <summary>Called by a lookup that found slot <paramref name="slot"/> in <paramref name="shape"/>.</summary>
    internal void Found(Shape shape, int slot)
    {
        if (!ReferenceEquals(shape, _owner.Shape))
        {
            return;
        }

        if (shape.IsDeferred(slot))
        {
            Create(shape, slot);
        }

        if (!_realm.Filling && ++_hits >= HitsBeforeFinish)
        {
            Finish();
        }
    }

    private void Create(Shape shape, int slot)
    {
        JsValue spec = _owner.Slots[slot];
        _outstanding--;
        shape.ClearDeferred(slot);
        string name = shape.KeyAt(slot).Ref is string s ? s : "[" + ((JsSymbol)shape.KeyAt(slot).Ref!).Description + "]";
        _owner.Slots[slot] = JsValue.FromObject(new NativeFunction(_realm, name, (int)spec.Num, (NativeFn)spec.Ref!));
    }

    /// <summary>Creates every outstanding function and restores the ordinary shape (when no key was deleted).</summary>
    private void Finish()
    {
        Shape shape = _owner.Shape;
        if (!ReferenceEquals(shape.Pending, this))
        {
            return;
        }

        for (int i = 0; _outstanding > 0 && i < shape.Count; i++)
        {
            if (shape.IsDeferred(i))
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
    }
}
