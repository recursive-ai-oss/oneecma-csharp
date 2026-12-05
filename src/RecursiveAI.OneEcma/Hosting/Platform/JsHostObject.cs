namespace RecursiveAI.OneEcma;

/// <summary>
/// The identity of a platform interface, shared by every realm: what a Web IDL brand check ("does this object implement
/// <c>Element</c>?") compares. A brand names its parent, so an object branded <c>HTMLDivElement</c> also passes a check for
/// <c>HTMLElement</c>, <c>Element</c> and <c>Node</c>. Create one per interface, once, and keep it in a static field.
/// </summary>
public sealed class JsBrand
{
    private readonly JsBrand[] _chain;

    /// <summary>Creates the brand of an interface.</summary>
    /// <param name="name">The interface name, used in error messages (<c>Element</c>).</param>
    /// <param name="parent">The brand of the interface this one inherits from, or <see langword="null"/>.</param>
    public JsBrand(string name, JsBrand? parent = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        Name = name;
        Parent = parent;
        _chain = new JsBrand[(parent?._chain.Length ?? 0) + 1];
        parent?._chain.CopyTo(_chain, 0);
        _chain[^1] = this;
    }

    /// <summary>The interface name.</summary>
    public string Name { get; }

    /// <summary>The brand of the inherited interface, or <see langword="null"/>.</summary>
    public JsBrand? Parent { get; }

    /// <summary>Whether an object branded <see langword="this"/> implements the interface <paramref name="other"/> (the same brand or one of its descendants). Constant time.</summary>
    /// <param name="other">The interface to test for.</param>
    public bool Implements(JsBrand other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return ReferenceEquals(this, other) || (other._chain.Length <= _chain.Length && ReferenceEquals(_chain[other._chain.Length - 1], other));
    }

    internal bool ImplementsFast(JsBrand other) => ReferenceEquals(this, other) || (other._chain.Length <= _chain.Length && ReferenceEquals(_chain[other._chain.Length - 1], other));

    /// <inheritdoc/>
    public override string ToString() => Name;
}

/// <summary>
/// An object that stands for a .NET object in script: a platform object when it has a <see cref="Brand"/>. Script reads and writes reach the
/// target only through the members its prototype exposes. Created by <see cref="JsRealm.NewHostObject"/> or <see cref="JsInterface.NewObject"/>.
/// </summary>
public class JsHostObject : JsObject
{
    internal JsHostObject(JsObject? proto, object target)
        : base(proto)
    {
        Target = target;
    }

    /// <summary>The .NET object this script object stands for.</summary>
    public object Target { get; }

    /// <summary>The interface this object is an instance of, or <see langword="null"/> for an object made with <see cref="JsRealm.NewHostObject"/>.</summary>
    public JsBrand? Brand { get; internal set; }

    /// <summary>The interface (in this object's realm) it was created from, or <see langword="null"/>.</summary>
    public JsInterface? Interface { get; internal set; }
}
