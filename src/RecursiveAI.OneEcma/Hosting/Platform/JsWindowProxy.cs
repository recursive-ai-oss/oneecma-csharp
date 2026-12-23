namespace RecursiveAI.OneEcma;

/// <summary>
/// A WindowProxy exotic object (HTML 7.2.2): the object script sees as <c>window</c>, <c>self</c> and the top-level <c>this</c>. It forwards every
/// internal method to the Window it currently stands for, so a navigation can swap the Window (and its realm) while the proxy's identity stays.
/// Same-origin behavior only: there is no cross-origin restriction layer.
/// </summary>
internal sealed class JsWindowProxy : JsObject
{
    internal JsObject Window;

    internal JsWindowProxy(JsObject window)
        : base((JsObject?)null)
    {
        Window = window;
        OverridesGet = true;
        OverridesSet = true;
        SlowWrite = true;
    }

    internal override bool IsPlainStorage => false;

    internal override string ClassName => Window.ClassName;

    // HTML 7.2.2.2: [[SetPrototypeOf]] is SetImmutablePrototype.
    internal override bool ImmutablePrototype => true;

    internal override JsObject? GetPrototypeOf() => Window.GetPrototypeOf();

    internal override bool IsExtensibleOp() => true;

    // HTML 7.2.2.4: [[PreventExtensions]] returns false.
    internal override bool PreventExtensions() => false;

    internal override bool GetOwnProperty(PropertyKey key, out PropertyDescriptor desc) => Window.GetOwnProperty(key, out desc);

    internal override bool DefineOwnProperty(PropertyKey key, in PropertyDescriptor desc) => Window.DefineOwnProperty(key, desc);

    internal override bool HasProperty(PropertyKey key) => Window.HasProperty(key);

    internal override bool TryGetOwn(PropertyKey key, JsValue receiver, out JsValue value) => Window.TryGetOwn(key, receiver, out value);

    internal override JsValue Get(PropertyKey key, JsValue receiver) => Window.Get(key, receiver);

    internal override bool Set(PropertyKey key, JsValue value, JsValue receiver) => Window.Set(key, value, receiver);

    internal override bool Delete(PropertyKey key) => Window.Delete(key);

    internal override void OwnKeys(List<PropertyKey> keys) => Window.OwnKeys(keys);
}
