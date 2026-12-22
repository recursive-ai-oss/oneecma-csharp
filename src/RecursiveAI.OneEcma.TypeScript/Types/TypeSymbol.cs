using System.Text;
using RecursiveAI.OneEcma.TypeScript.Syntax;

namespace RecursiveAI.OneEcma.TypeScript.Types;

public enum TypeKind
{
    Any, Unknown, Never, Void, Undefined, Null, String, Number, BigInt, Symbol, NonPrimitive,
    StringLiteral, NumberLiteral, BooleanLiteral, BigIntLiteral,
    Union, Intersection, Tuple,
    /// <summary>Anonymous object type: type literal, object literal, function type, or the static side of a class/enum.</summary>
    Object,
    Interface, Class, Enum, EnumMember,
    TypeParameter,
    // deferred (generic) forms, evaluated when their operands become concrete
    KeyOf, IndexedAccess, Conditional, Mapped,
}

public enum AccessLevel { Public, Protected, Private }

public enum MemberKind { Property, Method, Accessor }

/// <summary>A link from a declaration to further documentation, written as a decorator or JSDoc tag the host named (see TypeScriptExtension.LinkMarkers).</summary>
/// <param name="Marker">The decorator or tag name.</param>
/// <param name="Name">What it links to.</param>
/// <param name="Span">Where the link is written.</param>
/// <param name="Summary">The doc summary of the linked declaration, when it is one in the same file.</param>
public sealed record DocLink(string Marker, string Name, SourceSpan Span, string? Summary);

/// <summary>JSDoc and metadata decorators of a declaration, carried to run time with the type.</summary>
public sealed class DocInfo
{
    public static readonly DocInfo Empty = new();

    public string Summary { get; init; } = "";

    public IReadOnlyList<JsDocTag> Tags { get; init; } = [];

    public IReadOnlyList<DocLink> Links { get; init; } = [];

    /// <summary>Marked transient by one of the host's markers.</summary>
    public bool IsTransient { get; init; }

    public JsDocTag? Tag(string name) => Tags.FirstOrDefault(t => t.Name == name);

    public bool IsEmpty => Summary.Length == 0 && Tags.Count == 0 && Links.Count == 0 && !IsTransient;
}

public sealed class ParameterSymbol
{
    public ParameterSymbol(string name, TypeSymbol type, bool isOptional = false, bool isRest = false, string? description = null)
    {
        Name = name;
        Type = type;
        IsOptional = isOptional;
        IsRest = isRest;
        Description = description;
    }

    public string Name { get; }

    public TypeSymbol Type { get; internal set; }

    public bool IsOptional { get; }

    public bool IsRest { get; }

    /// <summary>`@param name text` from JSDoc.</summary>
    public string? Description { get; internal set; }
}

public sealed class TypePredicateInfo
{
    public int ParameterIndex { get; init; } // -1 = this
    public TypeSymbol? Type { get; init; }
    public bool IsAsserts { get; init; }
}

public sealed class SignatureSymbol
{
    private TypeSymbol? _return;

    public IReadOnlyList<TypeSymbol> TypeParameters { get; internal set; } = [];

    public IReadOnlyList<ParameterSymbol> Parameters { get; internal set; } = [];

    public TypeSymbol? ThisType { get; internal set; }

    public TypePredicateInfo? Predicate { get; internal set; }

    public bool IsMethod { get; internal set; }

    public bool IsAsync { get; internal set; }

    public DocInfo Doc { get; internal set; } = DocInfo.Empty;

    public SourceSpan Span { get; internal set; }

    internal Func<TypeSymbol>? ReturnThunk { get; set; }

    internal TypeSymbol? CircularFallback { get; set; }

    public TypeSymbol ReturnType
    {
        get
        {
            if (Volatile.Read(ref _return) is { } done) return done;
            var th = ReturnThunk;
            // Asked again on this thread while its own return type is being worked out: the circular answer.
            if (th is null || !LazyGuard.Enter(this)) return CircularFallback ?? throw new InvalidOperationException("signature has no return type");
            try
            {
                // Shared (lib) symbols are read from several sessions at once: a second thread computes its own answer instead of
                // seeing a half-done lazy as circular; the first result stored wins, so every reader gets the same symbol.
                var r = th();
                var won = Interlocked.CompareExchange(ref _return, r, null) ?? r;
                ReturnThunk = null;
                return won;
            }
            finally { LazyGuard.Exit(this); }
        }
        internal set => _return = value;
    }

    public int MinArgs => Parameters.Count(p => !p.IsOptional && !p.IsRest);

    public bool HasRest => Parameters.Count > 0 && Parameters[^1].IsRest;

    public int ParameterCount => Parameters.Count;

    public override string ToString() => TypePrinter.Signature(this, " => ");
}

public sealed class MemberSymbol
{
    private TypeSymbol? _type;
    private Func<TypeSymbol>? _thunk;

    public MemberSymbol(string name, TypeSymbol type) { Name = name; _type = type; }

    internal MemberSymbol(string name, Func<TypeSymbol> thunk) { Name = name; _thunk = thunk; }

    public string Name { get; }

    public TypeSymbol Type
    {
        get
        {
            if (Volatile.Read(ref _type) is { } done) return done;
            var th = _thunk;
            // asked again on this thread while its own type is being worked out (`x = this.y; y = this.x`)
            if (th is null || !LazyGuard.Enter(this))
                return OnCircular?.Invoke() ?? throw new InvalidOperationException($"the type of member '{Name}' depends on itself");
            try
            {
                // Shared (lib) symbols are read from several sessions at once: a second thread computes its own answer instead of
                // seeing a half-done lazy as circular; the first result stored wins, so every reader gets the same symbol.
                var r = th();
                var won = Interlocked.CompareExchange(ref _type, r, null) ?? r;
                _thunk = null;
                return won;
            }
            finally { LazyGuard.Exit(this); }
        }
    }

    /// <summary>What to answer when the member's type is requested while it is being computed (reports the cycle).</summary>
    internal Func<TypeSymbol>? OnCircular { get; set; }

    public AccessLevel Access { get; internal set; }

    public bool IsReadonly { get; internal set; }

    public bool IsOptional { get; internal set; }

    public bool IsStatic { get; internal set; }

    public bool IsAbstract { get; internal set; }

    /// <summary>`#name` member.</summary>
    public bool IsPrivateName { get; internal set; }

    public MemberKind Kind { get; internal set; }

    /// <summary>Accessor with a getter and no setter (also true for a method, which cannot be assigned).</summary>
    public bool IsGetterOnly { get; internal set; }

    public DocInfo Doc { get; internal set; } = DocInfo.Empty;

    public SourceSpan Span { get; internal set; }

    /// <summary>The class or interface that declared the member.</summary>
    public TypeSymbol? Owner { get; internal set; }

    public Node? Declaration { get; internal set; }

    internal MemberSymbol Clone(Func<TypeSymbol> thunk)
    {
        var m = new MemberSymbol(Name, thunk)
        {
            Access = Access, IsReadonly = IsReadonly, IsOptional = IsOptional, IsStatic = IsStatic, IsAbstract = IsAbstract,
            IsPrivateName = IsPrivateName, Kind = Kind, IsGetterOnly = IsGetterOnly, Doc = Doc, Span = Span, Owner = Owner, Declaration = Declaration,
        };
        return m;
    }

    /// <summary>One line: `private readonly name?: type` or `name(a: number): string`.</summary>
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

    public override string ToString() => Signature();
}

public readonly record struct IndexInfo(TypeSymbol KeyType, TypeSymbol ValueType, bool IsReadonly);

public readonly record struct TupleElementInfo(string? Name, bool IsOptional, bool IsRest);

/// <summary>
/// The runtime type model and single source of truth: produced by the checker, read by lowering (attached as HostData),
/// diagnostics and JSON Schema generation. Instances are immutable once resolved and interned per <see cref="TypeStore"/>.
/// </summary>
public sealed class TypeSymbol
{
    internal TypeSymbol(TypeStore store, int id, TypeKind kind)
    {
        Store = store;
        Id = id;
        Kind = kind;
    }

    internal TypeStore Store { get; }

    public int Id { get; }

    public TypeKind Kind { get; internal set; }

    /// <summary>Declared name of an interface, class, enum, enum member or type parameter.</summary>
    public string? Name { get; internal set; }

    /// <summary>For union types written as an alias or the built-in `boolean`.</summary>
    public string? DisplayName { get; internal set; }

    /// <summary>Literal value: string, double, bool or the digits of a bigint.</summary>
    public object? Value { get; internal set; }

    /// <summary>Literal produced by a literal expression that has not been widened (`let x = "a"` widens to string).</summary>
    public bool IsFresh { get; internal set; }

    /// <summary>Object literal that is checked for excess properties when assigned.</summary>
    public bool IsFreshObject { get; internal set; }

    public bool IsError { get; internal set; }

    public bool IsGeneric { get; internal set; }

    /// <summary>Union/intersection members; tuple element types.</summary>
    public IReadOnlyList<TypeSymbol> Types { get; internal set; } = [];

    public IReadOnlyList<TupleElementInfo> TupleElements { get; internal set; } = [];

    public bool IsReadonlyTuple { get; internal set; }

    /// <summary>Interface/class declaration this type instantiates (or null when it is itself the declaration).</summary>
    public TypeSymbol? Target { get; internal set; }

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

    internal TypeSymbol? Origin { get; set; }

    internal TypeMapper? Mapper { get; set; }

    /// <summary>Type parameters in scope where an anonymous object type was written (so substitution knows whether it is affected).</summary>
    internal IReadOnlyList<TypeSymbol> OuterTypeParameters { get; set; } = [];

    // type parameter
    public TypeSymbol? Constraint { get; internal set; }

    public TypeSymbol? Default { get; internal set; }

    public bool IsThisType { get; internal set; }

    // deferred forms
    public TypeSymbol? Operand { get; internal set; }            // KeyOf operand; IndexedAccess object; Conditional check; Mapped constraint
    public TypeSymbol? Index { get; internal set; }              // IndexedAccess index; Conditional extends
    public TypeSymbol? TrueType { get; internal set; }
    public TypeSymbol? FalseType { get; internal set; }
    public bool IsDistributive { get; internal set; }
    internal MappedInfo? Mapped { get; set; }

    // declaration data
    public DocInfo Doc { get; internal set; } = DocInfo.Empty;

    public SourceSpan Span { get; internal set; }

    public string? ModulePath { get; internal set; }

    public bool IsAbstract { get; internal set; }

    public bool IsConst { get; internal set; }

    /// <summary>For an enum, the type of its runtime object; for a class, the constructor/static side (`typeof C`).</summary>
    public TypeSymbol? StaticSide { get; internal set; }

    /// <summary>Instance type for a static side.</summary>
    public TypeSymbol? InstanceType { get; internal set; }

    /// <summary>Declared for a static side or enum object: the class/enum it belongs to.</summary>
    public bool IsStaticSide => InstanceType is not null;

    internal bool UsesThisType { get; set; }

    internal string? IntrinsicName { get; set; }

    /// <summary>Accessibility of the constructor (static side of a class).</summary>
    public AccessLevel ConstructorAccess { get; internal set; }

    internal Action<TypeSymbol>? Resolver { get; set; }

    internal IReadOnlyList<MemberSymbol> OwnMembersRaw { get; set; } = [];

    internal IReadOnlyList<SignatureSymbol> CallSigsRaw { get; set; } = [];

    internal IReadOnlyList<SignatureSymbol> ConstructSigsRaw { get; set; } = [];

    internal IReadOnlyList<TypeSymbol> BaseTypesRaw { get; set; } = [];

    internal IndexInfo? StringIndexRaw { get; set; }

    internal IndexInfo? NumberIndexRaw { get; set; }

    internal Dictionary<string, MemberSymbol>? AllMembersCache { get; set; }

    /// <summary>
    /// Makes this symbol a stand-in for <paramref name="body"/>: the placeholder a recursive alias hands out while its body is still being resolved
    /// (`type J = string | J[]` needs J inside `J[]` before J exists). Everything is copied; members are copied on first use, like any lazily resolved type.
    /// </summary>
    internal void BecomeCopyOf(TypeSymbol body)
    {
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
        TrueType = body.TrueType;
        FalseType = body.FalseType;
        IsDistributive = body.IsDistributive;
        Mapped = body.Mapped;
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
    }

    internal void Resolve()
    {
        var r = Resolver;
        if (r is not null)
        {
            Resolver = null;
            r(this);
        }
    }

    /// <summary>Members declared directly on this type.</summary>
    public IReadOnlyList<MemberSymbol> OwnMembers
    {
        get { Resolve(); return OwnMembersRaw; }
    }

    public IReadOnlyList<SignatureSymbol> CallSignatures
    {
        get { Resolve(); return CallSigsRaw; }
    }

    public IReadOnlyList<SignatureSymbol> ConstructSignatures
    {
        get { Resolve(); return ConstructSigsRaw; }
    }

    /// <summary>`extends` types of an interface or class (the class's base class is first).</summary>
    public IReadOnlyList<TypeSymbol> BaseTypes
    {
        get { Resolve(); return BaseTypesRaw; }
    }

    public IndexInfo? StringIndex
    {
        get { Resolve(); return StringIndexRaw; }
    }

    public IndexInfo? NumberIndex
    {
        get { Resolve(); return NumberIndexRaw; }
    }

    /// <summary>Own and inherited members (own wins), by name. Source of truth for context assembly and schema generation.</summary>
    public IReadOnlyDictionary<string, MemberSymbol> Members => Store.AllMembers(this);

    public MemberSymbol? GetMember(string name) => Store.AllMembers(this).TryGetValue(name, out var m) ? m : null;

    public bool IsLiteral => Kind is TypeKind.StringLiteral or TypeKind.NumberLiteral or TypeKind.BooleanLiteral or TypeKind.BigIntLiteral;

    public bool IsUnion => Kind == TypeKind.Union;

    public bool IsFunction => Kind == TypeKind.Object && CallSignatures.Count > 0;

    /// <summary>Array or readonly array instantiation, or a tuple.</summary>
    public bool IsArrayLike => Kind == TypeKind.Tuple || Store.IsArrayReference(this);

    public TypeSymbol? ArrayElementType => Kind == TypeKind.Tuple ? Store.Union(Types) : Store.IsArrayReference(this) ? TypeArguments[0] : null;

    /// <summary>The nominal declaration: a class, interface or enum (itself when not an instantiation).</summary>
    public TypeSymbol Declaration => Target ?? this;

    /// <summary>Whether this class (transitively) extends a class named <paramref name="name"/>.</summary>
    public bool Extends(string name)
    {
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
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
    public string Signature() => TypePrinter.OneLine(this);

    /// <summary>Short description: JSDoc summary plus public member signatures (a few lines).</summary>
    public string Describe(int maxMembers = 12) => TypePrinter.Describe(this, maxMembers);

    public override string ToString() => TypePrinter.Print(this);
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
    public TypeSymbol Template { get; init; } = null!;
    public string? ReadonlyModifier { get; init; }            // "readonly" | "+readonly" | "-readonly"
    public string? OptionalModifier { get; init; }            // "?" | "+?" | "-?"

    /// <summary>The `X` of a homomorphic `{ [K in keyof X]: ... }` (also `K extends keyof X`); modifiers are copied from it.</summary>
    public TypeSymbol? Source { get; init; }
}

public static class TypePrinter
{
    public static string Print(TypeSymbol t) => Print(t, 0);

    internal static string Print(TypeSymbol t, int depth)
    {
        DeepSource.Check();
        if (t.DisplayName is not null)
        {
            return t.DisplayName;
        }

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
            case TypeKind.StringLiteral: return "\"" + ((string)t.Value!).Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal) + "\"";
            case TypeKind.NumberLiteral: return ((double)t.Value!).ToString("R", System.Globalization.CultureInfo.InvariantCulture);
            case TypeKind.BooleanLiteral: return (bool)t.Value! ? "true" : "false";
            case TypeKind.BigIntLiteral: return t.Value + "n";
            case TypeKind.TypeParameter: return t.Name ?? "T";
            case TypeKind.EnumMember: return (t.Target?.Name is { } en ? en + "." : "") + t.Name;
            case TypeKind.Enum: return t.Name ?? "enum";
            case TypeKind.KeyOf: return "keyof " + Wrap(t.Operand!, depth, forOperator: true);
            case TypeKind.IndexedAccess: return Wrap(t.Operand!, depth, forOperator: true) + "[" + Print(t.Index!, depth + 1) + "]";
            case TypeKind.Conditional: return $"{Print(t.Operand!, depth + 1)} extends {Print(t.Index!, depth + 1)} ? {Print(t.TrueType!, depth + 1)} : {Print(t.FalseType!, depth + 1)}";
            case TypeKind.Mapped:
                {
                    var m = t.Mapped!;
                    return $"{{ {(m.ReadonlyModifier is not null ? "readonly " : "")}[{m.Parameter.Name} in {Print(m.Constraint, depth + 1)}]{(m.OptionalModifier is not null ? "?" : "")}: {Print(m.Template, depth + 1)} }}";
                }

            case TypeKind.Union:
                {
                    var members = t.Types;
                    bool hasT = members.Any(x => x.Kind == TypeKind.BooleanLiteral && (bool)x.Value!), hasF = members.Any(x => x.Kind == TypeKind.BooleanLiteral && !(bool)x.Value!);
                    var plain = (hasT && hasF ? members.Where(x => x.Kind != TypeKind.BooleanLiteral) : members).ToList();
                    var ordered = plain.Where(x => x.Kind is not (TypeKind.Null or TypeKind.Undefined)).Concat(plain.Where(x => x.Kind is TypeKind.Null or TypeKind.Undefined));
                    var parts = ordered.Select(x => x.IsFunction && x.DisplayName is null && x.Kind == TypeKind.Object ? "(" + Print(x, depth + 1) + ")" : Print(x, depth + 1)).ToList();
                    if (hasT && hasF)
                    {
                        int at = plain.Count(x => x.Kind is not (TypeKind.Null or TypeKind.Undefined));
                        parts.Insert(Math.Min(at, parts.Count), "boolean");
                    }

                    return string.Join(" | ", parts);
                }

            case TypeKind.Intersection:
                return string.Join(" & ", t.Types.Select(x => x.Kind == TypeKind.Union || x.IsFunction ? "(" + Print(x, depth + 1) + ")" : Print(x, depth + 1)));
            case TypeKind.Tuple:
                {
                    var parts = new List<string>();
                    for (int i = 0; i < t.Types.Count; i++)
                    {
                        var e = t.TupleElements[i];
                        string ty = Print(t.Types[i], depth + 1);
                        string s = e.Name is not null ? $"{(e.IsRest ? "..." : "")}{e.Name}{(e.IsOptional ? "?" : "")}: {(e.IsRest ? ty + "[]" : ty)}" : e.IsRest ? $"...{ty}[]" : e.IsOptional ? ty + "?" : ty;
                        parts.Add(s);
                    }

                    return (t.IsReadonlyTuple ? "readonly " : "") + "[" + string.Join(", ", parts) + "]";
                }

            case TypeKind.Interface:
            case TypeKind.Class:
                {
                    string name = (t.Target ?? t).Name ?? "(anonymous)";
                    if (t.Target is not null && t.TypeArguments.Count > 0)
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

    private static string Wrap(TypeSymbol t, int depth, bool forOperator)
    {
        string s = Print(t, depth + 1);
        bool needs = t.DisplayName is null && (t.Kind is TypeKind.Union or TypeKind.Intersection or TypeKind.Conditional or TypeKind.KeyOf || (t.Kind == TypeKind.Object && t.IsFunction));
        return forOperator && needs ? "(" + s + ")" : s;
    }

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
            if (m.Kind == MemberKind.Method && m.Type.CallSignatures.Count > 0)
            {
                foreach (var s in m.Type.CallSignatures)
                {
                    parts.Add(m.Name + (m.IsOptional ? "?" : "") + Signature(s, ": "));
                }
            }
            else
            {
                parts.Add($"{(m.IsReadonly ? "readonly " : "")}{m.Name}{(m.IsOptional ? "?" : "")}: {Print(m.Type, depth + 1)}");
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
