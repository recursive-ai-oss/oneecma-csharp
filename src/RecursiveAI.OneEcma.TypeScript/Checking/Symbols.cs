using RecursiveAI.OneEcma.TypeScript.Syntax;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Checking;

internal enum AutoKind { None, Value, Array }

internal enum SymKind { Variable, Parameter, Function, Class, Enum, Interface, TypeAlias, TypeParameter, Import, Global, Namespace }

/// <summary>A generic or plain type alias; its body is resolved once in terms of its type parameters, then substituted per use.</summary>
internal sealed class AliasInfo
{
    public AliasInfo(string name, TypeAliasDeclaration node, Scope scope, ModuleChecker owner)
    {
        Name = name;
        Node = node;
        Scope = scope;
        Owner = owner;
    }

    public string Name { get; }

    public TypeAliasDeclaration Node { get; }

    public Scope Scope { get; }

    public ModuleChecker Owner { get; }

    public IReadOnlyList<TypeSymbol>? TypeParameters { get; set; }

    public TypeSymbol? Body { get; set; }

    public bool Resolving { get; set; }

    /// <summary>Stand-in handed out for a reference to this alias made inside its own body, at a position that defers (array element, function, object member, type argument).</summary>
    public TypeSymbol? Placeholder { get; set; }

    /// <summary>The body refers to the alias inside itself, so instantiations go through placeholders instead of unfolding.</summary>
    public bool Recursive { get; set; }

    /// <summary>Instantiations of a generic alias made inside its own body (deferred); filled from the body once it exists.</summary>
    public List<(TypeSymbol Placeholder, IReadOnlyList<TypeSymbol> Args)> Pending { get; } = [];

    /// <summary>Session defer depth when resolution of the body began: a self-reference deeper than this is deferred, at this depth it is a true cycle.</summary>
    public int DeferAtStart { get; set; }

    public bool IsIntrinsic { get; set; }

    public Scope? AliasScope { get; set; }

    public Dictionary<string, TypeSymbol> Cache { get; } = [];
}

/// <summary>
/// A value computed once on demand. Unlike <see cref="Lazy{T}"/>, asking again while it is being computed (a declaration that depends on itself)
/// gets <c>onCircular</c> back instead of an exception, so the checker reports a diagnostic and moves on.
/// </summary>
internal sealed class Guarded<T>(Func<T> factory, Func<T> onCircular) where T : class
{
    private T? _value;
    private bool _busy;

    public T Value
    {
        get
        {
            if (_value is not null)
            {
                return _value;
            }

            if (_busy)
            {
                return onCircular();
            }

            _busy = true;
            try
            {
                _value = factory();
            }
            finally
            {
                _busy = false;
            }

            return _value;
        }
    }
}

internal sealed class Sym
{
    private static int _next;
    private TypeSymbol? _valueType;
    private bool _resolvingValue;
    private TypeSymbol? _declType;
    private bool _resolvingDecl;

    public Sym(string name, SymKind kind, ModuleChecker? owner)
    {
        Name = name;
        Kind = kind;
        Owner = owner;
        Id = Interlocked.Increment(ref _next);
    }

    public string Name { get; }

    public SymKind Kind { get; }

    public int Id { get; }

    public ModuleChecker? Owner { get; }

    public Node? Decl { get; set; }

    /// <summary>The variable's type follows its assignments.</summary>
    public AutoKind Auto { get; set; }

    /// <summary>The function whose body declares a variable.</summary>
    public FnCtx? DeclaringFunction { get; set; }

    /// <summary>The initializer of a `const` whose truth says something about other references.</summary>
    public Expression? Condition { get; set; }

    /// <summary>For a `const` destructured from an object: that object and the property taken.</summary>
    public Expression? SourceObject { get; set; }

    public string? SourceKey { get; set; }

    public bool AssignedInClosure { get; set; }

    public int LastAssignment { get; set; }

    public bool ImplicitAnyReported { get; set; }

    public SourceSpan Span { get; set; }

    public DocInfo Doc { get; set; } = DocInfo.Empty;

    // ----- value facet
    public bool HasValue { get; set; }

    public Func<TypeSymbol>? ValueThunk { get; set; }

    public bool IsConst { get; set; }

    /// <summary>Imported bindings and enum/namespace objects cannot be assigned.</summary>
    public bool IsReadonlyBinding { get; set; }

    /// <summary>Flow at the declaration, used when the declaration's initializer is checked from the statement walk.</summary>
    public Flow? DeclFlow { get; set; }

    // ----- type facet
    public bool HasType { get; set; }

    public Func<TypeSymbol>? TypeThunk { get; set; }

    public AliasInfo? Alias { get; set; }

    /// <summary>Declarations that merge into one interface.</summary>
    public List<InterfaceDeclaration> InterfaceDecls { get; } = [];

    /// <summary>A variable written with <c>declare</c>: it exists before the script runs.</summary>
    public bool IsAmbient { get; set; }

    /// <summary>The declarations of an enum, which may be written in parts.</summary>
    public List<EnumDeclaration> EnumDecls { get; } = [];

    // ----- import / export forwarding
    public Func<Sym?>? ForwardThunk { get; set; }

    private Sym? _forward;
    private bool _forwardResolved;

    public bool IsTypeOnly { get; set; }

    public Func<ModuleChecker?>? NamespaceModule { get; set; }

    /// <summary>For a name declared with <c>namespace</c>: what its blocks export.</summary>
    public NamespaceInfo? Namespace { get; set; }

    /// <summary>`let`, `const` or `var` for variables.</summary>
    public string? Keyword { get; set; }

    /// <summary>For `import * as ns`: the module namespace object type.</summary>
    public Func<TypeSymbol>? NamespaceThunk { get; set; }

    public Sym Resolved()
    {
        if (ForwardThunk is null)
        {
            return this;
        }

        // Follow the import/re-export chain iteratively; a cycle (a.ts re-exports what b.ts re-exports from a.ts) stays an unresolved import.
        Sym cur = this;
        HashSet<Sym>? seen = null;
        while (cur.ForwardThunk is not null)
        {
            if (!cur._forwardResolved)
            {
                cur._forwardResolved = true;
                cur._forward = cur.ForwardThunk();
            }

            if (cur._forward is not { } next)
            {
                return cur;
            }

            seen ??= [];
            if (!seen.Add(cur))
            {
                return this;
            }

            cur = next;
        }

        return cur;
    }

    public bool IsUnresolvedImport => ForwardThunk is not null && Resolved() == this;

    public TypeSymbol? GetValueType()
    {
        var s = Resolved();
        if (!ReferenceEquals(s, this))
        {
            return s.GetValueType();
        }

        if (_valueType is not null)
        {
            return _valueType;
        }

        if (!HasValue && NamespaceThunk is null)
        {
            return null;
        }

        if (_resolvingValue)
        {
            Owner?.ReportCircular(this);
            return Owner?.Store.Error;
        }

        _resolvingValue = true;
        try
        {
            _valueType = NamespaceThunk is not null ? NamespaceThunk() : ValueThunk!();
        }
        finally
        {
            _resolvingValue = false;
        }

        return _valueType;
    }

    public void SetValueType(TypeSymbol t) => _valueType = t;

    /// <summary>Type named by this symbol in type positions (interface/class/enum/alias without type parameters, or a type parameter).</summary>
    public TypeSymbol? GetDeclaredType()
    {
        var s = Resolved();
        if (!ReferenceEquals(s, this))
        {
            return s.GetDeclaredType();
        }

        if (_declType is not null)
        {
            return _declType;
        }

        if (!HasType)
        {
            return null;
        }

        if (_resolvingDecl)
        {
            return Owner?.Store.Error;
        }

        _resolvingDecl = true;
        try
        {
            _declType = TypeThunk!();
        }
        finally
        {
            _resolvingDecl = false;
        }

        return _declType;
    }

    public void SetDeclaredType(TypeSymbol t) => _declType = t;

    public bool HasValueFacet => Resolved() is var r && (r.HasValue || r.NamespaceThunk is not null);

    public bool HasTypeFacet => Resolved().HasType;
}

internal sealed class Scope
{
    public Scope(Scope? parent, bool isFunction = false, Dictionary<string, Sym>? symbols = null)
    {
        Symbols = symbols ?? [];
        Parent = parent;
        IsFunction = isFunction;
        TypeParamsInScope = parent?.TypeParamsInScope ?? [];
    }

    public Scope? Parent { get; }

    public bool IsFunction { get; }

    public Dictionary<string, Sym> Symbols { get; }

    public IReadOnlyList<TypeSymbol> TypeParamsInScope { get; set; }

    public Sym? LookupValue(string name)
    {
        for (var s = this; s is not null; s = s.Parent)
        {
            if (s.Symbols.TryGetValue(name, out var sym) && sym.HasValueFacet)
            {
                return sym;
            }
        }

        return null;
    }

    public Sym? LookupType(string name)
    {
        for (var s = this; s is not null; s = s.Parent)
        {
            if (s.Symbols.TryGetValue(name, out var sym) && sym.HasTypeFacet)
            {
                return sym;
            }
        }

        return null;
    }

    public Sym? LookupAny(string name)
    {
        for (var s = this; s is not null; s = s.Parent)
        {
            if (s.Symbols.TryGetValue(name, out var sym))
            {
                return sym;
            }
        }

        return null;
    }

    public Scope NearestFunction()
    {
        for (var s = this; s is not null; s = s.Parent)
        {
            if (s.IsFunction || s.Parent is null)
            {
                return s;
            }
        }

        return this;
    }
}

/// <summary>Narrowed types of references at one program point.</summary>
internal sealed class Flow
{
    public Dictionary<string, TypeSymbol> Narrowed { get; private init; } = [];

    /// <summary>Keys whose root binding is a `const` (they survive into closures).</summary>
    public HashSet<string> ConstKeys { get; private init; } = [];

    public bool Unreachable { get; set; }

    /// <summary>Keys of variables whose type follows their assignments.</summary>
    public HashSet<string> Evolving { get; private init; } = [];

    public static TypeSymbol Merge(TypeSymbol a, TypeSymbol b, TypeStore s)
    {
        // an array nothing was added to yet takes the other side's elements
        if (a.IsArrayLike && b.IsArrayLike)
        {
            if (a.ArrayElementType?.Kind == TypeKind.Never) { return b; }
            if (b.ArrayElementType?.Kind == TypeKind.Never) { return a; }
        }

        return s.Union(a, b);
    }

    /// <summary>Keys assigned while this flow was current (merged back as invalidations after a branch).</summary>
    public HashSet<string> Assigned { get; } = [];

    public void CopyFrom(Flow o)
    {
        Narrowed.Clear();
        foreach (var kv in o.Narrowed) { Narrowed[kv.Key] = kv.Value; }
        ConstKeys.Clear();
        foreach (var k in o.ConstKeys) { ConstKeys.Add(k); }
        Evolving.UnionWith(o.Evolving);
        Unreachable = o.Unreachable;
    }

    public static Flow Empty() => new();

    public Flow Clone() => new() { Narrowed = new Dictionary<string, TypeSymbol>(Narrowed), ConstKeys = [.. ConstKeys], Evolving = [.. Evolving], Unreachable = Unreachable };

    public Flow ForClosure()
    {
        var f = new Flow();
        foreach (var k in ConstKeys)
        {
            if (Narrowed.TryGetValue(k, out var t))
            {
                f.Narrowed[k] = t;
                f.ConstKeys.Add(k);
            }
        }

        return f;
    }

    public void Set(string key, TypeSymbol t, bool isConst)
    {
        Narrowed[key] = t;
        if (isConst)
        {
            ConstKeys.Add(key);
        }
    }

    /// <summary>Forget the key and everything below it (assignment to `a` invalidates `a.b`).</summary>
    public void Invalidate(string key)
    {
        foreach (var k in Narrowed.Keys.Where(k => k == key || k.StartsWith(key + ".", StringComparison.Ordinal)).ToList())
        {
            Narrowed.Remove(k);
            ConstKeys.Remove(k);
        }
    }

    public static Flow Join(Flow a, Flow b, TypeStore s)
    {
        if (a.Unreachable)
        {
            return b.Clone();
        }

        if (b.Unreachable)
        {
            return a.Clone();
        }

        var r = new Flow { Evolving = [.. a.Evolving, .. b.Evolving] };
        foreach (var (k, t) in a.Narrowed)
        {
            if (b.Narrowed.TryGetValue(k, out var u))
            {
                r.Narrowed[k] = r.Evolving.Contains(k) ? Merge(t, u, s) : s.Union(t, u);
                if (a.ConstKeys.Contains(k) && b.ConstKeys.Contains(k))
                {
                    r.ConstKeys.Add(k);
                }
            }
        }

        return r;
    }
}
