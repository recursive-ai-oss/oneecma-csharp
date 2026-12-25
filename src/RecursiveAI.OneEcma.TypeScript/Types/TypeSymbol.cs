using System.Text;
using RecursiveAI.OneEcma.TypeScript.Syntax;

namespace RecursiveAI.OneEcma.TypeScript.Types;

/// <summary>What a <see cref="TypeSymbol"/> is.</summary>
public enum TypeKind
{
    /// <summary><c>any</c></summary>
    Any,

    /// <summary><c>unknown</c></summary>
    Unknown,

    /// <summary><c>never</c></summary>
    Never,

    /// <summary><c>void</c></summary>
    Void,

    /// <summary><c>undefined</c></summary>
    Undefined,

    /// <summary><c>null</c></summary>
    Null,

    /// <summary><c>string</c></summary>
    String,

    /// <summary><c>number</c></summary>
    Number,

    /// <summary><c>bigint</c></summary>
    BigInt,

    /// <summary><c>symbol</c></summary>
    Symbol,

    /// <summary><c>object</c></summary>
    NonPrimitive,
    /// <summary>A string literal type.</summary>
    StringLiteral,

    /// <summary>A number literal type.</summary>
    NumberLiteral,

    /// <summary><c>true</c> or <c>false</c>.</summary>
    BooleanLiteral,

    /// <summary>A bigint literal type.</summary>
    BigIntLiteral,
    /// <summary>A union.</summary>
    Union,

    /// <summary>An intersection.</summary>
    Intersection,

    /// <summary>A tuple.</summary>
    Tuple,
    /// <summary>Anonymous object type: type literal, object literal, function type, or the static side of a class/enum.</summary>
    Object,
    /// <summary>An interface.</summary>
    Interface,

    /// <summary>A class instance type.</summary>
    Class,

    /// <summary>An enum.</summary>
    Enum,

    /// <summary>An enum member.</summary>
    EnumMember,
    /// <summary>A type parameter.</summary>
    TypeParameter,
    // deferred (generic) forms, evaluated when their operands become concrete
    /// <summary><c>keyof T</c>, unresolved.</summary>
    KeyOf,

    /// <summary><c>T[K]</c>, unresolved.</summary>
    IndexedAccess,

    /// <summary>A conditional type, unresolved.</summary>
    Conditional,

    /// <summary>A mapped type, unresolved.</summary>
    Mapped,

    /// <summary>A template literal type such as <c>`on${string}`</c>.</summary>
    TemplateLiteral,
}

/// <summary>Declared access of a member.</summary>
public enum AccessLevel
{
    /// <summary>Accessible everywhere.</summary>
    Public,

    /// <summary>Accessible in the class and its subclasses.</summary>
    Protected,

    /// <summary>Accessible in the class only.</summary>
    Private,
}

/// <summary>What a member is.</summary>
public enum MemberKind
{
    /// <summary>A field or property.</summary>
    Property,

    /// <summary>A method.</summary>
    Method,

    /// <summary>A getter or setter.</summary>
    Accessor,
}

/// <summary>A link from a declaration to further documentation, written as a decorator or JSDoc tag the host named (see TypeScriptExtension.LinkMarkers).</summary>
/// <param name="Marker">The decorator or tag name.</param>
/// <param name="Name">What it links to.</param>
/// <param name="Span">Where the link is written.</param>
/// <param name="Summary">The doc summary of the linked declaration, when it is one in the same file.</param>
public sealed record DocLink(string Marker, string Name, SourceSpan Span, string? Summary);

/// <summary>JSDoc and metadata decorators of a declaration, carried to run time with the type.</summary>
public sealed class DocInfo
{
    /// <summary>No documentation.</summary>
    public static readonly DocInfo Empty = new();

    /// <summary>Doc comment text before the first tag.</summary>
    public string Summary { get; init; } = "";

    /// <summary>Doc comment tags.</summary>
    public IReadOnlyList<JsDocTag> Tags { get; init; } = [];

    /// <summary>Links written with the host's link markers, an extension feature (<see cref="TypeScriptExtension.LinkMarkers"/>).</summary>
    public IReadOnlyList<DocLink> Links { get; init; } = [];

    /// <summary>Marked transient by a marker of the host's, an extension feature (<see cref="TypeScriptExtension.TransientMarkers"/>).</summary>
    public bool IsTransient { get; init; }

    /// <summary>The first tag named <paramref name="name"/>, or null.</summary>
    public JsDocTag? Tag(string name) => Tags.FirstOrDefault(t => t.Name == name);

    /// <summary>Whether there is nothing to show.</summary>
    public bool IsEmpty => Summary.Length == 0 && Tags.Count == 0 && Links.Count == 0 && !IsTransient;
}

/// <summary>A parameter of a signature.</summary>
public sealed class ParameterSymbol
{
    /// <summary>Creates a parameter.</summary>
    public ParameterSymbol(string name, TypeSymbol type, bool isOptional = false, bool isRest = false, string? description = null)
    {
        Name = name;
        Type = type;
        IsOptional = isOptional;
        IsRest = isRest;
        Description = description;
    }

    /// <summary>Its name.</summary>
    public string Name { get; }

    /// <summary>Its type.</summary>
    public TypeSymbol Type { get; internal set; }

    /// <summary>Whether it may be left out.</summary>
    public bool IsOptional { get; }

    /// <summary>Whether it is a rest parameter.</summary>
    public bool IsRest { get; }

    /// <summary>`@param name text` from JSDoc.</summary>
    public string? Description { get; internal set; }
}

/// <summary>What an <c>x is T</c> or <c>asserts</c> return type says.</summary>
public sealed class TypePredicateInfo
{
    /// <summary>Index of the parameter it is about; -1 for <c>this</c>.</summary>
    public int ParameterIndex { get; init; } // -1 = this
    /// <summary>The asserted type, if any.</summary>
    public TypeSymbol? Type { get; init; }
    /// <summary>Whether it is an <c>asserts</c> predicate.</summary>
    public bool IsAsserts { get; init; }
}

/// <summary>The type of a function, method or constructor. It travels with lowered functions as host data.</summary>
public sealed class SignatureSymbol
{
    private TypeSymbol? _return;

    // when _return was built (see TypeUniverse.Visible); 0 for one set on a symbol of no universe
    private long _builtIn = Checking.TypeUniverse.NotBuilt;
    private Checking.TypeUniverse? _universe;

    /// <summary>Type parameters, empty when not generic.</summary>
    public IReadOnlyList<TypeSymbol> TypeParameters { get; internal set; } = [];

    /// <summary>Parameters, in order.</summary>
    public IReadOnlyList<ParameterSymbol> Parameters { get; internal set; } = [];

    /// <summary>Type of an explicit <c>this</c> parameter, if any.</summary>
    public TypeSymbol? ThisType { get; internal set; }

    /// <summary>The type predicate of the return type, if any.</summary>
    public TypePredicateInfo? Predicate { get; internal set; }

    /// <summary>Whether it is declared as a method.</summary>
    public bool IsMethod { get; internal set; }

    /// <summary>Whether it is <c>async</c>.</summary>
    public bool IsAsync { get; internal set; }

    /// <summary>Its documentation.</summary>
    public DocInfo Doc { get; internal set; } = DocInfo.Empty;

    /// <summary>Where it is declared.</summary>
    public SourceSpan Span { get; internal set; }

    internal Func<TypeSymbol>? ReturnThunk { get; private set; }

    internal TypeSymbol? CircularFallback { get; set; }

    /// <summary>Leaves the return type to be worked out by <paramref name="thunk"/> when it is first asked for.</summary>
    internal void Defer(Checking.TypeUniverse universe, Func<TypeSymbol> thunk)
    {
        _universe = universe;
        ReturnThunk = thunk;
    }

    internal void CancelDeferred() => ReturnThunk = null;

    /// <summary>The declared or inferred return type.</summary>
    public TypeSymbol ReturnType
    {
        get
        {
            long built = Volatile.Read(ref _builtIn);
            return built == 0 || (_universe?.Visible(built) == true) ? _return! : FirstReturnType();
        }
        internal set
        {
            _return = value;
            Volatile.Write(ref _builtIn, _universe?.Hold ?? 0);
        }
    }

    private TypeSymbol FirstReturnType()
    {
        DeepSource.Check();
        using var scope = Checking.TypeUniverse.EnterScopeOfAny(_universe);
        if (_return is { } done) return done;
        var th = ReturnThunk;
        // asked again while its own return type is being worked out: the circular answer
        if (th is null || !LazyGuard.Enter(this)) return CircularFallback ?? throw new TypeLimitException("TS2589", "Type instantiation is excessively deep and possibly infinite.");
        try
        {
            var r = th();
            _return ??= r;
            Volatile.Write(ref _builtIn, _universe!.Hold);
            ReturnThunk = null;
            return _return;
        }
        finally { LazyGuard.Exit(this); }
    }

    /// <summary>Number of arguments a call must pass. Trailing parameters whose type accepts <c>void</c> may be left out.</summary>
    public int MinArgs
    {
        get
        {
            int min = Parameters.Count(p => !p.IsOptional && !p.IsRest);
            for (int i = Parameters.Count - 1; i >= 0; i--)
            {
                var p = Parameters[i];
                if (p.IsOptional || p.IsRest)
                {
                    continue;
                }

                if (p.Type.Kind != TypeKind.Void && !(p.Type.Kind == TypeKind.Union && p.Type.Types.Any(t => t.Kind == TypeKind.Void)))
                {
                    break;
                }

                min--;
            }

            return min;
        }
    }

    /// <summary>Whether the last parameter is a rest parameter.</summary>
    public bool HasRest => Parameters.Count > 0 && Parameters[^1].IsRest;

    /// <summary>Number of parameters.</summary>
    public int ParameterCount => Parameters.Count;

    /// <summary>The signature as TypeScript writes it.</summary>
    /// <remarks>The text may change in any version: do not compare or parse it.</remarks>
    public override string ToString() => TypePrinter.OrElided(() => TypePrinter.Signature(this, " => "));
}

/// <summary>A property, method or accessor of a type. It travels with lowered class fields as host data.</summary>
public sealed class MemberSymbol
{
    private TypeSymbol? _type;

    // when _type was built (see TypeUniverse.Visible); 0 for one given to the constructor
    private long _builtIn;
    private readonly Checking.TypeUniverse? _universe;
    private Func<TypeSymbol>? _thunk;

    /// <summary>Creates a member.</summary>
    public MemberSymbol(string name, TypeSymbol type) { Name = name; _type = type; }

    internal MemberSymbol(Checking.TypeUniverse universe, string name, Func<TypeSymbol> thunk) { Name = name; _universe = universe; _thunk = thunk; _builtIn = Checking.TypeUniverse.NotBuilt; universe.Store.Charge(TypeStore.MemberSize); }

    /// <summary>The name; <c>#x</c> for a private name.</summary>
    public string Name { get; }

    /// <summary>The property came from a spread in an object literal.</summary>
    internal bool FromSpread { get; init; }

    /// <summary>Its type.</summary>
    public TypeSymbol Type
    {
        get
        {
            long built = Volatile.Read(ref _builtIn);
            return built == 0 || (_universe?.Visible(built) == true) ? _type! : FirstType();
        }
    }

    private TypeSymbol FirstType()
    {
        DeepSource.Check();
        using var scope = Checking.TypeUniverse.EnterScopeOfAny(_universe);
        if (_type is { } done) return done;
        var th = _thunk;
        // asked again while its own type is being worked out (`x = this.y; y = this.x`)
        if (th is null || !LazyGuard.Enter(this))
            return OnCircular?.Invoke() ?? throw new InvalidOperationException($"the type of member '{Name}' depends on itself");
        try
        {
            var r = th();
            _type ??= r;
            Volatile.Write(ref _builtIn, _universe!.Hold);
            _thunk = null;
            return _type;
        }
        finally { LazyGuard.Exit(this); }
    }

    /// <summary>What to answer when the member's type is requested while it is being computed (reports the cycle).</summary>
    internal Func<TypeSymbol>? OnCircular { get; set; }

    /// <summary>Declared access.</summary>
    public AccessLevel Access { get; internal set; }

    /// <summary>Whether it is <c>readonly</c>.</summary>
    public bool IsReadonly { get; internal set; }

    /// <summary>Whether it is optional.</summary>
    public bool IsOptional { get; internal set; }

    /// <summary>Whether it is static.</summary>
    public bool IsStatic { get; internal set; }

    /// <summary>Whether it is abstract.</summary>
    public bool IsAbstract { get; internal set; }

    /// <summary>`#name` member.</summary>
    public bool IsPrivateName { get; internal set; }

    /// <summary>Property, method or accessor.</summary>
    public MemberKind Kind { get; internal set; }

    /// <summary>Accessor with a getter and no setter (also true for a method, which cannot be assigned).</summary>
    public bool IsGetterOnly { get; internal set; }

    /// <summary>Its documentation.</summary>
    public DocInfo Doc { get; internal set; } = DocInfo.Empty;

    /// <summary>Where it is declared.</summary>
    public SourceSpan Span { get; internal set; }

    /// <summary>The class or interface that declared the member.</summary>
    public TypeSymbol? Owner { get; internal set; }

    /// <summary>The declaring syntax, when there is one.</summary>
    public Node? Declaration { get; internal set; }

    internal MemberSymbol Clone(Checking.TypeUniverse universe, Func<TypeSymbol> thunk)
    {
        var m = new MemberSymbol(universe, Name, thunk)
        {
            Access = Access, IsReadonly = IsReadonly, IsOptional = IsOptional, IsStatic = IsStatic, IsAbstract = IsAbstract,
            IsPrivateName = IsPrivateName, Kind = Kind, IsGetterOnly = IsGetterOnly, Doc = Doc, Span = Span, Owner = Owner, Declaration = Declaration,
            OnCircular = OnCircular,
        };
        return m;
    }

    /// <summary>One line: `private readonly name?: type` or `name(a: number): string`.</summary>
    /// <remarks>The text may change in any version: do not compare or parse it.</remarks>
    public string Signature()
    {
        var sb = new StringBuilder();
        if (Access != AccessLevel.Public)
        {
            sb.Append(Access == AccessLevel.Private ? "private " : "protected ");
        }

        if (IsStatic)
        {
            sb.Append("static ");
        }

        if (Kind == MemberKind.Method && Type.CallSignatures.Count > 0)
        {
            sb.Append(Name);
            if (IsOptional)
            {
                sb.Append('?');
            }

            sb.Append(TypePrinter.Signature(Type.CallSignatures[0], ": "));
            if (Type.CallSignatures.Count > 1)
            {
                sb.Append($" (+{Type.CallSignatures.Count - 1} overloads)");
            }

            return sb.ToString();
        }

        if (IsReadonly || IsGetterOnly)
        {
            sb.Append("readonly ");
        }

        sb.Append(Name);
        if (IsOptional)
        {
            sb.Append('?');
        }

        sb.Append(": ").Append(Type);
        return sb.ToString();
    }

    /// <summary>The member as TypeScript writes it.</summary>
    /// <remarks>The text may change in any version: do not compare or parse it.</remarks>
    public override string ToString() => TypePrinter.OrElided(Signature);
}

/// <summary>An index signature.</summary>
/// <param name="KeyType">Type of the keys.</param>
/// <param name="ValueType">Type of the values.</param>
/// <param name="IsReadonly">Whether it is <c>readonly</c>.</param>
public readonly record struct IndexInfo(TypeSymbol KeyType, TypeSymbol ValueType, bool IsReadonly);

/// <summary>Name and flags of one tuple element.</summary>
/// <param name="Name">The label, if any.</param>
/// <param name="IsOptional">Whether it may be absent.</param>
/// <param name="IsRest">Whether it is a rest element.</param>
public readonly record struct TupleElementInfo(string? Name, bool IsOptional, bool IsRest)
{
    /// <summary>A spread of a generic type (<c>...T</c>), replaced by the elements of <c>T</c> once it is known.</summary>
    public bool IsVariadic { get; init; }
}

/// <summary>
/// The runtime type model and single source of truth: produced by the checker, read by lowering (attached as HostData),
/// diagnostics and JSON Schema generation. Instances are immutable once resolved and interned per <see cref="TypeStore"/>.
/// <para>
/// Parts of a type are worked out when first read, also after a check that succeeded. A type can unfold further than any limit
/// (<c>interface N&lt;T&gt; { next: N&lt;T[]&gt; }</c>), so a caller that follows members, signatures or type arguments on its own must
/// bound its walk and be ready for <see cref="TypeLimitException"/>, or <see cref="InsufficientExecutionStackException"/> on a
/// thread with little stack left. <see cref="object.ToString"/> throws neither, and <see cref="Schema.JsonSchema"/> and lowering
/// report them as their own documented exceptions.
/// </para>
/// </summary>
public sealed class TypeSymbol
{
    internal TypeSymbol(TypeStore store, int id, TypeKind kind)
    {
        Store = store;
        Id = id;
        Kind = kind;
        ChargedIn = store.CheckNumber;
        store.Charge(TypeStore.TypeSize);
    }

    internal TypeStore Store { get; }

    /// <summary>The last check that was charged for it.</summary>
    internal int ChargedIn { get; set; }

    /// <summary>Unique within its store.</summary>
    public int Id { get; }

    /// <summary>What the type is.</summary>
    public TypeKind Kind { get; internal set; }

    /// <summary>Declared name of an interface, class, enum, enum member or type parameter.</summary>
    public string? Name { get; internal set; }

    /// <summary>For union types written as an alias or the built-in `boolean`.</summary>
    public string? DisplayName { get; internal set; }

    /// <summary>Literal value: string, double, bool or the digits of a bigint.</summary>
    public object? Value { get; internal set; }

    /// <summary>Literal produced by a literal expression that has not been widened (`let x = "a"` widens to string).</summary>
    internal bool IsFresh { get; set; }

    /// <summary>Object literal that is checked for excess properties when assigned.</summary>
    internal bool IsFreshObject { get; set; }

    /// <summary>Whether it stands for a type that could not be determined.</summary>
    public bool IsError { get; internal set; }

    /// <summary>Whether it has type parameters.</summary>
    public bool IsGeneric { get; internal set; }

    /// <summary>Union/intersection members; tuple element types.</summary>
    public IReadOnlyList<TypeSymbol> Types { get; internal set; } = [];

    /// <summary>Names and flags of tuple elements.</summary>
    public IReadOnlyList<TupleElementInfo> TupleElements { get; internal set; } = [];

    /// <summary>Whether it is a <c>readonly</c> tuple.</summary>
    public bool IsReadonlyTuple { get; internal set; }

    /// <summary>Interface/class declaration this type instantiates (or null when it is itself the declaration).</summary>
    public TypeSymbol? Target { get; internal set; }

    /// <summary>Type arguments of an instantiation.</summary>
    public IReadOnlyList<TypeSymbol> TypeArguments { get; internal set; } = [];

    /// <summary>Type parameters of a generic interface, class or alias-instantiated declaration.</summary>
    public IReadOnlyList<TypeSymbol> TypeParameters { get; internal set; } = [];

    /// <summary>Anonymous object type this one instantiates, with <see cref="Mapper"/>.</summary>
    /// <summary>
    /// Set on the stand-in for an instantiation of a recursive generic alias (`Tree&lt;T&gt;` inside the body of `Tree`): the arguments it was made with and how to
    /// instantiate the alias with other ones, so substitution maps `Tree&lt;T&gt;` to `Tree&lt;number&gt;` without unfolding the type.
    /// </summary>
    internal IReadOnlyList<TypeSymbol>? AliasArgs { get; set; }

    internal Func<IReadOnlyList<TypeSymbol>, TypeSymbol>? AliasInstantiate { get; set; }

    /// <summary>A stand-in for a recursive alias whose body is still being resolved: nothing may be concluded from it yet.</summary>
    internal bool IsUnfilled => Kind == TypeKind.Union && Types.Count == 0;

    internal TypeSymbol? Origin { get; set; }

    /// <summary>Made of nothing but the library and short literals, so the store holds it for good.</summary>
    internal bool IsKept { get; set; }

    /// <summary>The member a widening enum member type stands for.</summary>
    internal TypeSymbol? RegularMember { get; set; }

    /// <summary>The polymorphic <c>this</c> of a class or interface declaration, once made.</summary>
    internal TypeSymbol? ThisParameter { get; set; }

    private WeakReference<TypeSymbol>? _weakSelf;

    /// <summary>The one weak reference the store's caches share. Made under the universe's lock.</summary>
    internal WeakReference<TypeSymbol> WeakSelf => _weakSelf ??= new(this);

    /// <summary>The hold of the universe in which the store last pinned this type.</summary>
    internal long PinnedIn { get; set; }

    internal TypeMapper? Mapper { get; set; }

    /// <summary>Type parameters in scope where an anonymous object type was written (so substitution knows whether it is affected).</summary>
    internal IReadOnlyList<TypeSymbol> OuterTypeParameters { get; set; } = [];

    // type parameter
    /// <summary>Constraint of a type parameter.</summary>
    public TypeSymbol? Constraint { get; internal set; }

    /// <summary>Default of a type parameter.</summary>
    public TypeSymbol? Default { get; internal set; }

    /// <summary>Whether it is the polymorphic <c>this</c>.</summary>
    public bool IsThisType { get; internal set; }

    /// <summary>A <c>&lt;const T&gt;</c> parameter: what is written for it is read as <c>as const</c> would read it.</summary>
    internal bool IsConstParameter { get; set; }

    /// <summary>Whether a signature declaring this type parameter writes <c>NoInfer</c>.</summary>
    internal bool HasNoInfer { get; set; }

    // deferred forms
    /// <summary>The operand of <c>keyof</c>, the object of an indexed access or the checked type of a conditional.</summary>
    internal TypeSymbol? Operand { get; set; }            // KeyOf operand; IndexedAccess object; Conditional check; Mapped constraint
    /// <summary>The index of an indexed access.</summary>
    internal TypeSymbol? Index { get; set; }              // IndexedAccess index; Conditional extends
    /// <summary>The true branch of a conditional type. On an instantiated type that is still open it is built by the first read.</summary>
    internal TypeSymbol? TrueType
    {
        get => ConditionalRoot is null || Store.Universe.Visible(Volatile.Read(ref _trueBuiltIn)) ? _trueType : Branch(ref _trueType, ref _trueBuiltIn, whenTrue: true);
        set => _trueType = value;
    }
    /// <summary>The false branch of a conditional type. On an instantiated type that is still open it is built by the first read.</summary>
    internal TypeSymbol? FalseType
    {
        get => ConditionalRoot is null || Store.Universe.Visible(Volatile.Read(ref _falseBuiltIn)) ? _falseType : Branch(ref _falseType, ref _falseBuiltIn, whenTrue: false);
        set => _falseType = value;
    }

    private TypeSymbol? _trueType;
    private TypeSymbol? _falseType;
    private long _trueBuiltIn = Checking.TypeUniverse.NotBuilt;
    private long _falseBuiltIn = Checking.TypeUniverse.NotBuilt;

    private TypeSymbol Branch(ref TypeSymbol? branch, ref long builtIn, bool whenTrue)
    {
        DeepSource.Check();
        var universe = Store.Universe;
        using var scope = universe.EnterScope();
        branch ??= Store.Substitute(whenTrue ? ConditionalRoot!.TrueType! : ConditionalRoot!.FalseType!, ConditionalMapper!);
        if (builtIn == Checking.TypeUniverse.NotBuilt)
        {
            Volatile.Write(ref builtIn, universe.Hold);
        }

        return branch;
    }

    /// <summary>
    /// An instantiation of a conditional type that is still open: the conditional as written, and what its parameters stand for here.
    /// The branches are built from the two when something reads them. Building them at once never ends for a recursive alias,
    /// because a branch that names the alias again holds another open conditional.
    /// </summary>
    internal TypeSymbol? ConditionalRoot { get; set; }

    internal TypeMapper? ConditionalMapper { get; set; }
    /// <summary>Whether a conditional type distributes over unions.</summary>
    internal bool IsDistributive { get; set; }
    internal MappedInfo? Mapped { get; set; }

    /// <summary>The literal chunks of a template literal type; <see cref="Types"/> holds what goes between them.</summary>
    internal IReadOnlyList<string> Texts { get; set; } = [];

    /// <summary>The type parameters a conditional type declares with <c>infer</c>.</summary>
    internal IReadOnlyList<TypeSymbol> InferParameters { get; set; } = [];

    // declaration data
    /// <summary>Its documentation.</summary>
    public DocInfo Doc { get; internal set; } = DocInfo.Empty;

    /// <summary>Where it is declared.</summary>
    public SourceSpan Span { get; internal set; }

    /// <summary>Module that declares it (<c>lib</c> for built-ins and host declarations).</summary>
    public string? ModulePath { get; internal set; }

    /// <summary>Whether it is an abstract class.</summary>
    public bool IsAbstract { get; internal set; }

    /// <summary>Whether it is a <c>const</c> enum or type parameter.</summary>
    public bool IsConst { get; internal set; }

    /// <summary>For an enum, the type of its runtime object; for a class, the constructor/static side (`typeof C`).</summary>
    public TypeSymbol? StaticSide { get; internal set; }

    /// <summary>Instance type for a static side.</summary>
    public TypeSymbol? InstanceType { get; internal set; }

    /// <summary>Declared for a static side or enum object: the class/enum it belongs to.</summary>
    public bool IsStaticSide => InstanceType is not null;

    internal bool UsesThisType { get; set; }

    /// <summary>For a class that extends a constructor of a type parameter's type (a mixin), that type parameter.</summary>
    internal TypeSymbol? MixinBase { get; set; }

    internal string? IntrinsicName { get; set; }

    /// <summary>Accessibility of the constructor (static side of a class).</summary>
    public AccessLevel ConstructorAccess { get; internal set; }

    private Action<TypeSymbol>? _resolver;

    // when what _resolver fills in was built (see TypeUniverse.Visible); 0 for a symbol that never had one
    private long _resolvedIn;

    /// <summary>Fills in the members, signatures, base types and index signatures when they are first asked for.</summary>
    internal Action<TypeSymbol>? Resolver
    {
        get => _resolver;
        set
        {
            _resolver = value;
            if (value is not null)
            {
                Volatile.Write(ref _resolvedIn, Checking.TypeUniverse.NotBuilt);
            }
        }
    }

    internal IReadOnlyList<MemberSymbol> OwnMembersRaw { get; set; } = [];

    internal IReadOnlyList<SignatureSymbol> CallSigsRaw { get; set; } = [];

    internal IReadOnlyList<SignatureSymbol> ConstructSigsRaw { get; set; } = [];

    internal IReadOnlyList<TypeSymbol> BaseTypesRaw { get; set; } = [];

    internal IndexInfo? StringIndexRaw { get; set; }

    internal IndexInfo? NumberIndexRaw { get; set; }

    internal Dictionary<string, MemberSymbol>? AllMembersCache { get; set; }

    private long _membersBuiltIn = Checking.TypeUniverse.NotBuilt;

    /// <summary>The members, when they may be read without the universe's lock.</summary>
    internal Dictionary<string, MemberSymbol>? VisibleMembers => Store.Universe.Visible(Volatile.Read(ref _membersBuiltIn)) ? AllMembersCache : null;

    internal void MembersBuilt() => Volatile.Write(ref _membersBuiltIn, Store.Universe.Hold);

    // the union of a tuple's elements, made on first read
    private TypeSymbol? _elementUnion;
    private long _elementUnionBuiltIn = Checking.TypeUniverse.NotBuilt;

    private TypeSymbol ElementUnion()
    {
        if (Store.Universe.Visible(Volatile.Read(ref _elementUnionBuiltIn)))
        {
            return _elementUnion!;
        }

        using var scope = Store.Universe.EnterScope();
        if (_elementUnion is null)
        {
            _elementUnion = Store.Union(Types);
            Volatile.Write(ref _elementUnionBuiltIn, Store.Universe.Hold);
        }

        return _elementUnion;
    }

    /// <summary>
    /// Makes this symbol a stand-in for <paramref name="body"/>: the placeholder a recursive alias hands out while its body is still being resolved
    /// (`type J = string | J[]` needs J inside `J[]` before J exists). Everything is copied; members are copied on first use, like any lazily resolved type.
    /// </summary>
    // Whether naming the members of `body` comes back to this type: it would be a union, say, with itself among its members,
    // and every walk over members would go round it for ever. Object, array and tuple types may hold themselves.
    private bool IsMemberOf(TypeSymbol body)
    {
        var pending = new Stack<TypeSymbol>();
        var seen = new HashSet<TypeSymbol>(ReferenceEqualityComparer.Instance);
        pending.Push(body);
        while (pending.TryPop(out var t))
        {
            if (ReferenceEquals(t, this))
            {
                return true;
            }

            if (!seen.Add(t))
            {
                continue;
            }

            CheckCancellation.Poll();
            if (t.Kind is TypeKind.Union or TypeKind.Intersection or TypeKind.TemplateLiteral)
            {
                foreach (var member in t.Types)
                {
                    pending.Push(member);
                }
            }
            else if (t.Kind is TypeKind.KeyOf or TypeKind.IndexedAccess)
            {
                pending.Push(t.Operand!);
                if (t.Kind == TypeKind.IndexedAccess)
                {
                    pending.Push(t.Index!);
                }
            }
        }

        return false;
    }

    /// <summary>Fills a stand-in. False, and an error type, when the body has the stand-in itself among its members.</summary>
    internal bool BecomeCopyOf(TypeSymbol body)
    {
        if (!ReferenceEquals(body, this) && IsMemberOf(body))
        {
            BecomeCopyOf(Store.Error);
            return false;
        }

        bool genericArgs = AliasArgs?.Any(a => a.IsGeneric) == true;
        Kind = body.Kind;
        Name = body.Name;
        Value = body.Value;
        IsFresh = body.IsFresh;
        IsFreshObject = body.IsFreshObject;
        IsError = body.IsError;
        IsGeneric = body.IsGeneric || genericArgs;
        Types = body.Types;
        TupleElements = body.TupleElements;
        IsReadonlyTuple = body.IsReadonlyTuple;
        Target = body.Target;
        TypeArguments = body.TypeArguments;
        TypeParameters = body.TypeParameters;
        Origin = body.Origin;
        Mapper = body.Mapper;
        OuterTypeParameters = body.OuterTypeParameters;
        Constraint = body.Constraint;
        Default = body.Default;
        IsThisType = body.IsThisType;
        Operand = body.Operand;
        Index = body.Index;
        _trueType = body._trueType;
        _falseType = body._falseType;
        ConditionalRoot = body.ConditionalRoot;
        ConditionalMapper = body.ConditionalMapper;
        IsDistributive = body.IsDistributive;
        Mapped = body.Mapped;
        Texts = body.Texts;
        InferParameters = body.InferParameters;
        Doc = body.Doc;
        Span = body.Span;
        ModulePath = body.ModulePath;
        IsAbstract = body.IsAbstract;
        IsConst = body.IsConst;
        StaticSide = body.StaticSide;
        UsesThisType = body.UsesThisType;
        IntrinsicName = body.IntrinsicName;
        ConstructorAccess = body.ConstructorAccess;
        Resolver = self =>
        {
            body.Resolve();
            self.OwnMembersRaw = body.OwnMembersRaw;
            self.CallSigsRaw = body.CallSigsRaw;
            self.ConstructSigsRaw = body.ConstructSigsRaw;
            self.BaseTypesRaw = body.BaseTypesRaw;
            self.StringIndexRaw = body.StringIndexRaw;
            self.NumberIndexRaw = body.NumberIndexRaw;
        };
        return true;
    }

    internal void Resolve()
    {
        if (!Store.Universe.Visible(Volatile.Read(ref _resolvedIn)))
        {
            FirstResolve();
        }
    }

    private void FirstResolve()
    {
        DeepSource.Check();
        var universe = Store.Universe;
        using var scope = universe.EnterScope();
        var r = _resolver;
        if (r is not null)
        {
            // unset while it runs, so that a type that names itself does not run it again
            _resolver = null;
            Volatile.Write(ref _resolvedIn, universe.Hold);
            bool built = false;
            try
            {
                r(this);
                built = true;
            }
            finally
            {
                // cancelled or failed part way: as if never asked, also for what was gathered from the half built type meanwhile
                if (!built)
                {
                    _resolver = r;
                    Volatile.Write(ref _resolvedIn, Checking.TypeUniverse.NotBuilt);
                    AllMembersCache = null;
                    Volatile.Write(ref _membersBuiltIn, Checking.TypeUniverse.NotBuilt);
                }
            }
        }
    }

    /// <summary>Members declared directly on this type.</summary>
    public IReadOnlyList<MemberSymbol> OwnMembers
    {
        get { Resolve(); return OwnMembersRaw; }
    }

    /// <summary>Call signatures.</summary>
    public IReadOnlyList<SignatureSymbol> CallSignatures
    {
        get { Resolve(); return CallSigsRaw; }
    }

    /// <summary>Construct signatures.</summary>
    public IReadOnlyList<SignatureSymbol> ConstructSignatures
    {
        get { Resolve(); return ConstructSigsRaw; }
    }

    /// <summary>`extends` types of an interface or class (the class's base class is first).</summary>
    public IReadOnlyList<TypeSymbol> BaseTypes
    {
        get { Resolve(); return BaseTypesRaw; }
    }

    /// <summary>The string index signature, if any.</summary>
    public IndexInfo? StringIndex
    {
        get { Resolve(); return StringIndexRaw; }
    }

    /// <summary>The number index signature, if any.</summary>
    public IndexInfo? NumberIndex
    {
        get { Resolve(); return NumberIndexRaw; }
    }

    /// <summary>Own and inherited members (own wins), by name. Source of truth for context assembly and schema generation.</summary>
    public IReadOnlyDictionary<string, MemberSymbol> Members => TypeStore.AllMembers(this);

    /// <summary>The member named <paramref name="name"/>, or null.</summary>
    public MemberSymbol? GetMember(string name) => TypeStore.AllMembers(this).TryGetValue(name, out var m) ? m : null;

    /// <summary>Whether it is a literal type.</summary>
    public bool IsLiteral => Kind is TypeKind.StringLiteral or TypeKind.NumberLiteral or TypeKind.BooleanLiteral or TypeKind.BigIntLiteral;

    /// <summary>Whether it is a union.</summary>
    public bool IsUnion => Kind == TypeKind.Union;

    /// <summary>Whether it can be called.</summary>
    public bool IsFunction => Kind == TypeKind.Object && CallSignatures.Count > 0;

    /// <summary>Array or readonly array instantiation, or a tuple.</summary>
    public bool IsArrayLike => Kind == TypeKind.Tuple || TypeStore.IsArrayReference(this);

    /// <summary>Element type of an array type, else null.</summary>
    public TypeSymbol? ArrayElementType => Kind == TypeKind.Tuple ? ElementUnion() : TypeStore.IsArrayReference(this) ? TypeArguments[0] : null;

    /// <summary>The nominal declaration: a class, interface or enum (itself when not an instantiation).</summary>
    public TypeSymbol Declaration => Target ?? this;

    /// <summary>Whether this class (transitively) extends a class named <paramref name="name"/>.</summary>
    public bool Extends(string name)
    {
        DeepSource.Check();
        if (Kind != TypeKind.Class && Kind != TypeKind.Interface)
        {
            return false;
        }

        if (Declaration.Name == name)
        {
            return true;
        }

        foreach (var b in BaseTypes)
        {
            if (b.Extends(name))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>1-line signature: `class Foo&lt;T&gt; extends Bar`, `interface I`, `type`, or the printed type (functions as `(a: number) => string`).</summary>
    /// <remarks>The text may change in any version: do not compare or parse it.</remarks>
    public string Signature() => TypePrinter.OneLine(this);

    /// <summary>Short description: JSDoc summary plus public member signatures (a few lines).</summary>
    /// <remarks>The text may change in any version: do not compare or parse it.</remarks>
    public string Describe(int maxMembers = 12) => TypePrinter.Describe(this, maxMembers);

    /// <summary>The type as TypeScript writes it.</summary>
    /// <remarks>The text may change in any version: do not compare or parse it.</remarks>
    public override string ToString() => TypePrinter.OrElided(() => TypePrinter.Print(this));
}

/// <summary>Maps type parameters to types.</summary>
internal sealed class TypeMapper
{
    public static readonly TypeMapper Empty = new([], []);

    public TypeMapper(IReadOnlyList<TypeSymbol> from, IReadOnlyList<TypeSymbol> to)
    {
        From = from;
        To = to;
    }

    public IReadOnlyList<TypeSymbol> From { get; }

    public IReadOnlyList<TypeSymbol> To { get; }

    public bool IsEmpty => From.Count == 0;

    /// <summary>What this mapping has already made of each type. Types share their parts, so without this one instantiation does the same work once per path to a part.</summary>
    public Dictionary<TypeSymbol, TypeSymbol> Results { get; } = [];

    public TypeSymbol? Get(TypeSymbol tp)
    {
        for (int i = 0; i < From.Count; i++)
        {
            if (ReferenceEquals(From[i], tp))
            {
                return To[i];
            }
        }

        return null;
    }

    public bool Mentions(IReadOnlyList<TypeSymbol> tps)
    {
        foreach (var t in tps)
        {
            if (Get(t) is not null)
            {
                return true;
            }
        }

        return false;
    }

    public TypeMapper Replace(TypeSymbol tp, TypeSymbol to)
    {
        var t = To.ToList();
        for (int i = 0; i < From.Count; i++)
        {
            if (ReferenceEquals(From[i], tp))
            {
                t[i] = to;
            }
        }

        return new TypeMapper(From, t);
    }

    public TypeMapper With(TypeSymbol tp, TypeSymbol to) => new([.. From, tp], [.. To, to]);

    public TypeMapper Then(TypeMapper other) => new([.. From, .. other.From], [.. To, .. other.To]);
}

internal sealed class MappedInfo
{
    public TypeSymbol Parameter { get; init; } = null!;       // the K in [K in C]
    public TypeSymbol Constraint { get; init; } = null!;      // C
    /// <summary>The value type of each property. An instantiation builds it on first read, for the reason an open conditional's branches are.</summary>
    public TypeSymbol Template
    {
        get
        {
            long built = Volatile.Read(ref _builtIn);
            return built == 0 || (Universe?.Visible(built) == true) ? _template! : FirstTemplate();
        }
        init
        {
            _template = value;
            _builtIn = 0;
        }
    }

    private TypeSymbol? _template;
    private long _builtIn = Checking.TypeUniverse.NotBuilt;

    /// <summary>Needed with <see cref="TemplateSource"/>.</summary>
    internal Checking.TypeUniverse? Universe { get; init; }

    private TypeSymbol FirstTemplate()
    {
        DeepSource.Check();
        using var scope = Universe!.EnterScope();
        if (_template is null)
        {
            _template = TemplateSource!();
            Volatile.Write(ref _builtIn, Universe.Hold);
        }

        return _template;
    }

    internal Func<TypeSymbol>? TemplateSource { get; init; }
    public TypeSymbol? NameType { get; init; }                // the `as` clause
    public string? ReadonlyModifier { get; init; }            // "readonly" | "+readonly" | "-readonly"
    public string? OptionalModifier { get; init; }            // "?" | "+?" | "-?"

    /// <summary>The `X` of a homomorphic `{ [K in keyof X]: ... }` (also `K extends keyof X`); modifiers are copied from it.</summary>
    public TypeSymbol? Source { get; init; }
}

/// <summary>Writes types as TypeScript.</summary>
/// <remarks>The text is written for people and prompts. It may change in any version: do not compare or parse it.</remarks>
public static class TypePrinter
{
    /// <summary>The text of <paramref name="t"/>.</summary>
    public static string Print(TypeSymbol t) => Print(t, 0);

    // A type is a graph that can be exponentially larger written out than held in memory, so what is written is bounded.
    private const int MaxDepth = 8;

    // for ToString, which must not throw: printing reads parts of types, and those are only worked out then. The checker prints
    // types too, to name them: a limit met there has to stop the check like any other
    internal static string OrElided(Func<string> print)
    {
        try
        {
            return print();
        }
        catch (Exception e) when (!CheckCancellation.IsChecking && e is TypeLimitException or InsufficientExecutionStackException)
        {
            return "...";
        }
    }
    private const int MaxNodes = 1_000;
    private const int MaxMembers = 40;

    [ThreadStatic] private static int _nodes;
    [ThreadStatic] private static int _nesting;

    // for a text that is going to be cut: how much of it is wanted (0: all), and how much is already sure to come before
    // whatever is written next. An argument can be an object with thousands of members, printed for every instance that is named.
    [ThreadStatic] private static int _wanted;
    [ThreadStatic] private static int _written;

    private static bool HasEnough => _wanted > 0 && _written > _wanted;

    /// <summary>The text of <paramref name="t"/> as far as its first <paramref name="length"/> characters; what follows them is left out.</summary>
    internal static string Beginning(TypeSymbol t, int length)
    {
        var (wanted, written) = (_wanted, _written);
        (_wanted, _written) = (length, 0);
        try
        {
            return t.ToString();
        }
        finally
        {
            (_wanted, _written) = (wanted, written);
        }
    }

    internal static string Print(TypeSymbol t, int depth)
    {
        DeepSource.Check();
        if (HasEnough)
        {
            return "...";
        }

        if (t.DisplayName is not null)
        {
            _written += t.DisplayName.Length;
            return t.DisplayName;
        }

        if (_nesting == 0)
        {
            _nodes = 0;
        }

        if (depth > MaxDepth || ++_nodes > MaxNodes || _nesting > MaxDepth)
        {
            return "...";
        }

        _nesting++;
        int before = _written;
        try
        {
            string text = PrintKind(t, depth);
            _written = Math.Max(_written, before + text.Length);
            return text;
        }
        finally
        {
            _nesting--;
        }
    }

    // a text built by a template type can be 100,000 characters long, and a type can name many of them
    private const int MaxText = 10_000;

    private static string Shortened(string text)
    {
        int longest = _wanted > 0 ? Math.Min(MaxText, _wanted + 1) : MaxText;
        return text.Length <= longest ? text : string.Concat(text.AsSpan(0, longest), "...");
    }

    private static IEnumerable<string> Capped(IReadOnlyList<TypeSymbol> types, Func<TypeSymbol, string> print) =>
        types.Count <= MaxMembers ? types.Select(print) : types.Take(MaxMembers - 1).Select(print).Append($"... {types.Count - MaxMembers + 1} more ...").Append(print(types[^1]));

    private static string PrintKind(TypeSymbol t, int depth)
    {
        switch (t.Kind)
        {
            case TypeKind.Any: return "any";
            case TypeKind.Unknown: return "unknown";
            case TypeKind.Never: return "never";
            case TypeKind.Void: return "void";
            case TypeKind.Undefined: return "undefined";
            case TypeKind.Null: return "null";
            case TypeKind.String: return "string";
            case TypeKind.Number: return "number";
            case TypeKind.BigInt: return "bigint";
            case TypeKind.Symbol: return "symbol";
            case TypeKind.NonPrimitive: return "object";
            case TypeKind.StringLiteral: return "\"" + Shortened((string)t.Value!).Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal) + "\"";
            case TypeKind.NumberLiteral: return NumberText.Of((double)t.Value!);
            case TypeKind.BooleanLiteral: return (bool)t.Value! ? "true" : "false";
            case TypeKind.BigIntLiteral: return t.Value + "n";
            case TypeKind.TypeParameter: return t.Name ?? "T";
            case TypeKind.TemplateLiteral:
                {
                    var sb = new StringBuilder("`").Append(Shortened(t.Texts[0]));
                    for (int i = 0; i < t.Types.Count; i++)
                    {
                        sb.Append("${").Append(Print(t.Types[i], depth + 1)).Append('}').Append(Shortened(t.Texts[i + 1]));
                    }

                    return sb.Append('`').ToString();
                }

            case TypeKind.EnumMember: return (t.Target?.Name is { } en ? en + "." : "") + t.Name;
            case TypeKind.Enum: return t.Name ?? "enum";
            case TypeKind.KeyOf: return "keyof " + Wrap(t.Operand!, depth, forOperator: true);
            case TypeKind.IndexedAccess: return Wrap(t.Operand!, depth, forOperator: true) + "[" + Print(t.Index!, depth + 1) + "]";
            case TypeKind.Conditional: return $"{Print(t.Operand!, depth + 1)} extends {Print(t.Index!, depth + 1)} ? {Print(t.TrueType!, depth + 1)} : {Print(t.FalseType!, depth + 1)}";
            case TypeKind.Mapped:
                {
                    var m = t.Mapped!;
                    return $"{{ {(m.ReadonlyModifier is not null ? "readonly " : "")}[{m.Parameter.Name} in {Print(m.Constraint, depth + 1)}{(m.NameType is { } n ? " as " + Print(n, depth + 1) : "")}]{(m.OptionalModifier is not null ? "?" : "")}: {Print(m.Template, depth + 1)} }}";
                }

            case TypeKind.Union:
                {
                    var members = t.Types;
                    bool hasT = members.Any(x => x.Kind == TypeKind.BooleanLiteral && (bool)x.Value!), hasF = members.Any(x => x.Kind == TypeKind.BooleanLiteral && !(bool)x.Value!);
                    var plain = (hasT && hasF ? members.Where(x => x.Kind != TypeKind.BooleanLiteral) : members).ToList();
                    var ordered = plain.Where(x => x.Kind is not (TypeKind.Null or TypeKind.Undefined)).Concat(plain.Where(x => x.Kind is TypeKind.Null or TypeKind.Undefined));
                    var parts = Capped(ordered.ToList(), x => x.IsFunction && x.DisplayName is null && x.Kind == TypeKind.Object ? "(" + Print(x, depth + 1) + ")" : Print(x, depth + 1)).ToList();
                    if (hasT && hasF)
                    {
                        int at = plain.Count(x => x.Kind is not (TypeKind.Null or TypeKind.Undefined));
                        parts.Insert(Math.Min(at, parts.Count), "boolean");
                    }

                    return string.Join(" | ", parts);
                }

            case TypeKind.Intersection:
                return string.Join(" & ", Capped(t.Types, x => x.Kind == TypeKind.Union || x.IsFunction ? "(" + Print(x, depth + 1) + ")" : Print(x, depth + 1)));
            case TypeKind.Tuple:
                {
                    var parts = new List<string>();
                    for (int i = 0; i < t.Types.Count; i++)
                    {
                        if (HasEnough)
                        {
                            break;
                        }

                        var e = t.TupleElements[i];
                        string ty = Print(t.Types[i], depth + 1);
                        string s = e.Name is not null ? $"{(e.IsRest || e.IsVariadic ? "..." : "")}{e.Name}{(e.IsOptional ? "?" : "")}: {(e.IsRest ? ty + "[]" : ty)}" : e.IsRest ? $"...{ty}[]" : e.IsVariadic ? "..." + ty : e.IsOptional ? ty + "?" : ty;
                        parts.Add(s);
                    }

                    return (t.IsReadonlyTuple ? "readonly " : "") + "[" + string.Join(", ", parts) + "]";
                }

            case TypeKind.Interface:
            case TypeKind.Class:
                {
                    string name = (t.Target ?? t).Name ?? "(anonymous)";
                    if (t.Target is not null && t.TypeArguments.Count > 0 && !IsTypedArrayOverAnyBuffer(t))
                    {
                        if (name == "Array" && t.TypeArguments.Count == 1)
                        {
                            return Wrap(t.TypeArguments[0], depth, forOperator: true) + "[]";
                        }

                        if (name == "ReadonlyArray" && t.TypeArguments.Count == 1)
                        {
                            return "readonly " + Wrap(t.TypeArguments[0], depth, forOperator: true) + "[]";
                        }

                        return name + "<" + string.Join(", ", t.TypeArguments.Select(a => Print(a, depth + 1))) + ">";
                    }

                    return name;
                }

            case TypeKind.Object:
                return PrintObject(t, depth);
        }

        return "?";
    }

    // `Uint8Array` is how the default is written; spelling out the union of buffers everywhere only adds noise
    private static bool IsTypedArrayOverAnyBuffer(TypeSymbol t) =>
        t.Target is { ModulePath: "lib", TypeParameters: [{ Name: "TArrayBuffer", Default: { } usual }] }
        && t.TypeArguments is [var buffer] && ReferenceEquals(buffer, usual);

    private static string Wrap(TypeSymbol t, int depth, bool forOperator)
    {
        string s = Print(t, depth + 1);
        bool needs = t.DisplayName is null && (t.Kind is TypeKind.Union or TypeKind.Intersection or TypeKind.Conditional or TypeKind.KeyOf || (t.Kind == TypeKind.Object && t.IsFunction));
        return forOperator && needs ? "(" + s + ")" : s;
    }

    // a member named by a symbol reads as the computed name it was written with
    private static string Key(string name) =>
        name.StartsWith("@@symbol:", StringComparison.Ordinal) || name.StartsWith("@@dynamic:", StringComparison.Ordinal) ? "[symbol]"
        : name.StartsWith("@@", StringComparison.Ordinal) ? $"[Symbol.{name[2..]}]"
        : name;

    private static string PrintObject(TypeSymbol t, int depth)
    {
        if (t.IsStaticSide)
        {
            return "typeof " + (t.InstanceType!.Declaration.Name ?? "(anonymous)");
        }

        var calls = t.CallSignatures;
        var ctors = t.ConstructSignatures;
        var members = t.Members;
        if (calls.Count == 1 && ctors.Count == 0 && members.Count == 0 && t.StringIndex is null && t.NumberIndex is null)
        {
            return Signature(calls[0], " => ");
        }

        if (ctors.Count == 1 && calls.Count == 0 && members.Count == 0)
        {
            return "new " + Signature(ctors[0], " => ");
        }

        if (depth > 2)
        {
            return "{ ... }";
        }

        var parts = new List<string>();
        foreach (var c in calls)
        {
            parts.Add(Signature(c, ": "));
        }

        foreach (var c in ctors)
        {
            parts.Add("new " + Signature(c, ": "));
        }

        if (t.StringIndex is { } si)
        {
            parts.Add($"{(si.IsReadonly ? "readonly " : "")}[key: string]: {Print(si.ValueType, depth + 1)}");
        }

        if (t.NumberIndex is { } ni)
        {
            parts.Add($"{(ni.IsReadonly ? "readonly " : "")}[key: number]: {Print(ni.ValueType, depth + 1)}");
        }

        foreach (var m in members.Values)
        {
            if (HasEnough)
            {
                break;
            }

            _written += m.Name.Length;
            if (m.Kind == MemberKind.Method && m.Type.CallSignatures.Count > 0)
            {
                foreach (var s in m.Type.CallSignatures)
                {
                    parts.Add(Key(m.Name) + (m.IsOptional ? "?" : "") + Signature(s, ": "));
                }
            }
            else
            {
                parts.Add($"{(m.IsReadonly ? "readonly " : "")}{Key(m.Name)}{(m.IsOptional ? "?" : "")}: {Print(m.Type, depth + 1)}");
            }
        }

        return parts.Count == 0 ? "{}" : "{ " + string.Join("; ", parts) + " }";
    }

    internal static string Signature(SignatureSymbol s, string returnSep)
    {
        var sb = new StringBuilder();
        if (s.TypeParameters.Count > 0)
        {
            sb.Append('<').Append(string.Join(", ", s.TypeParameters.Select(tp => tp.Name + (tp.Constraint is { } c ? " extends " + c : "")))).Append('>');
        }

        sb.Append('(');
        sb.Append(string.Join(", ", s.Parameters.Select(p => $"{(p.IsRest ? "..." : "")}{p.Name}{(p.IsOptional ? "?" : "")}: {p.Type}")));
        sb.Append(')').Append(returnSep);
        sb.Append(s.Predicate is { } pr && pr.Type is not null && s.Parameters.Count > Math.Max(pr.ParameterIndex, 0)
            ? $"{(pr.IsAsserts ? "asserts " : "")}{(pr.ParameterIndex >= 0 ? s.Parameters[pr.ParameterIndex].Name : "this")} is {pr.Type}"
            : s.ReturnType.ToString());
        return sb.ToString();
    }

    internal static string OneLine(TypeSymbol t)
    {
        switch (t.Kind)
        {
            case TypeKind.Class:
                {
                    var d = t.Declaration;
                    string tps = d.TypeParameters.Count > 0 ? "<" + string.Join(", ", d.TypeParameters.Select(p => p.Name)) + ">" : "";
                    string ext = d.BaseTypes.Count > 0 && d.BaseTypes[0].Kind == TypeKind.Class ? " extends " + Print(d.BaseTypes[0]) : "";
                    return (d.IsAbstract ? "abstract " : "") + "class " + d.Name + tps + ext;
                }

            case TypeKind.Interface:
                {
                    var d = t.Declaration;
                    string tps = d.TypeParameters.Count > 0 ? "<" + string.Join(", ", d.TypeParameters.Select(p => p.Name)) + ">" : "";
                    string ext = d.BaseTypes.Count > 0 ? " extends " + string.Join(", ", d.BaseTypes.Select(b => Print(b))) : "";
                    return "interface " + d.Name + tps + ext;
                }

            case TypeKind.Enum: return (t.IsConst ? "const " : "") + "enum " + t.Name;
            default:
                return Print(t);
        }
    }

    internal static string Describe(TypeSymbol t, int maxMembers)
    {
        var d = t.Declaration;
        var sb = new StringBuilder();
        sb.Append(OneLine(t));
        if (d.Doc.Summary.Length > 0)
        {
            sb.Append(" — ").Append(FirstLine(d.Doc.Summary));
        }

        if (t.Kind is TypeKind.Class or TypeKind.Interface or TypeKind.Object)
        {
            int n = 0;
            foreach (var m in t.Members.Values.Where(m => m.Access == AccessLevel.Public && !m.IsPrivateName))
            {
                if (n++ >= maxMembers)
                {
                    sb.Append("\n  ...");
                    break;
                }

                sb.Append("\n  ").Append(m.Signature());
                if (m.Doc.Summary.Length > 0)
                {
                    sb.Append(" — ").Append(FirstLine(m.Doc.Summary));
                }
            }
        }
        else if (t.Kind == TypeKind.Enum)
        {
            sb.Append(" { ").Append(string.Join(", ", t.Types.Select(m => m.Name))).Append(" }");
        }

        return sb.ToString();
    }

    private static string FirstLine(string s)
    {
        int i = s.IndexOf('\n', StringComparison.Ordinal);
        return i < 0 ? s : s[..i];
    }
}

/// <summary>Per-thread record of the lazies being computed, so a re-entrant read on the same thread is a real cycle and a read on another thread is not.</summary>
internal static class LazyGuard
{
    [ThreadStatic] private static HashSet<object>? _inProgress;

    public static bool Enter(object o) => (_inProgress ??= new HashSet<object>(ReferenceEqualityComparer.Instance)).Add(o);

    public static void Exit(object o) => _inProgress?.Remove(o);
}
