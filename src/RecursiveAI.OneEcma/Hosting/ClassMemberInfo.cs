namespace RecursiveAI.OneEcma;

/// <summary>The kind of a class member reported by <see cref="JsRealm.TryGetClassMembers"/>.</summary>
public enum ClassMemberInfoKind
{
    /// <summary>A method.</summary>
    Method,

    /// <summary>A getter.</summary>
    Getter,

    /// <summary>A setter.</summary>
    Setter,

    /// <summary>A field.</summary>
    Field,
}

/// <summary>A member of a class built from a syntax tree, with the host data the host attached to it.</summary>
/// <param name="Name">The key as written: the name of a method or field, <c>#name</c> for a private one, or <see langword="null"/> for a computed key whose text is not a literal.</param>
/// <param name="IsPrivate">True for a private name.</param>
/// <param name="IsStatic">True for a <c>static</c> member.</param>
/// <param name="Kind">Method, getter, setter or field.</param>
/// <param name="HostData">The value the host passed when it built the member's function or field; never null (a member without host data is not listed).</param>
public readonly record struct ClassMemberInfo(string? Name, bool IsPrivate, bool IsStatic, ClassMemberInfoKind Kind, object? HostData);
