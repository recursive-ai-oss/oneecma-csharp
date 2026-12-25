using System.Text;
using RecursiveAI.OneEcma.TypeScript.Syntax;

namespace RecursiveAI.OneEcma.TypeScript.Types;

/// <summary>Creates, interns and relates <see cref="TypeSymbol"/>s. One store per <see cref="Checking.TypeUniverse"/>; used under its lock.</summary>
internal sealed partial class TypeStore
{
    /// <summary>The universe whose lock guards everything that changes this store.</summary>
    internal Checking.TypeUniverse Universe { get; }

    private int _nextId = 1;
    /// <summary>The <c>any</c> type.</summary>
    public TypeSymbol Any { get; }
    /// <summary>The <c>unknown</c> type.</summary>
    public TypeSymbol Unknown { get; }
    /// <summary>The <c>never</c> type.</summary>
    public TypeSymbol Never { get; }
    /// <summary>The <c>void</c> type.</summary>
    public TypeSymbol Void { get; }
    /// <summary>The <c>undefined</c> type.</summary>
    public TypeSymbol Undefined { get; }
    /// <summary>The <c>null</c> type.</summary>
    public TypeSymbol Null { get; }
    /// <summary>The <c>string</c> type.</summary>
    public TypeSymbol String { get; }
    /// <summary>The <c>number</c> type.</summary>
    public TypeSymbol Number { get; }
    /// <summary>The <c>bigint</c> type.</summary>
    public TypeSymbol BigInt { get; }
    /// <summary>The <c>symbol</c> type.</summary>
    public TypeSymbol Symbol { get; }
    /// <summary>The <c>object</c> type.</summary>
    public TypeSymbol NonPrimitive { get; }
    /// <summary>The <c>true</c> type.</summary>
    public TypeSymbol True { get; }
    /// <summary>The <c>false</c> type.</summary>
    public TypeSymbol False { get; }
    /// <summary>The <c>boolean</c> type.</summary>
    public TypeSymbol Boolean { get; }

    /// <summary>Result of an expression that already produced a diagnostic; assignable both ways so errors do not cascade.</summary>
    public TypeSymbol Error { get; }

    /// <summary>`{}`.</summary>
    public TypeSymbol EmptyObject { get; }

    /// <summary>Resolves a global interface or class by name (set by the universe once the lib is bound).</summary>
    internal Func<string, TypeSymbol?> GlobalType { get; set; } = _ => null;

    /// <summary>Creates a store with the primitive types.</summary>
    public TypeStore(Checking.TypeUniverse universe)
    {
        Universe = universe;
        Any = Prim(TypeKind.Any);
        Unknown = Prim(TypeKind.Unknown);
        Never = Prim(TypeKind.Never);
        Void = Prim(TypeKind.Void);
        Undefined = Prim(TypeKind.Undefined);
        Null = Prim(TypeKind.Null);
        String = Prim(TypeKind.String);
        Number = Prim(TypeKind.Number);
        BigInt = Prim(TypeKind.BigInt);
        Symbol = Prim(TypeKind.Symbol);
        NonPrimitive = Prim(TypeKind.NonPrimitive);
        False = Literal(false);
        True = Literal(true);
        Boolean = Union([False, True]);
        Boolean.DisplayName = "boolean";
        Error = new TypeSymbol(this, _nextId++, TypeKind.Any) { IsError = true, IsKept = true };
        EmptyObject = NewObject([], [], [], null, null, []);
        EmptyObject.IsKept = true;
    }

    private TypeSymbol Prim(TypeKind k) => new(this, _nextId++, k) { IsKept = true };

    internal TypeSymbol Create(TypeKind kind) => new(this, _nextId++, kind);

    // ---------- literals ----------

    /// <summary>The literal type of a value.</summary>
    public TypeSymbol Literal(string s, bool fresh = false) => InternLiteral(TypeKind.StringLiteral, "s:" + s, s, fresh);

    /// <summary>The literal type of a value.</summary>
    public TypeSymbol Literal(double d, bool fresh = false) => InternLiteral(TypeKind.NumberLiteral, "n:" + d.ToString("R", System.Globalization.CultureInfo.InvariantCulture), d, fresh);

    /// <summary>The literal type of a value.</summary>
    public TypeSymbol Literal(bool b, bool fresh = false) => InternLiteral(TypeKind.BooleanLiteral, b ? "b:1" : "b:0", b, fresh);

    /// <summary>The literal type of a bigint.</summary>
    public TypeSymbol BigIntLiteral(string digits, bool fresh = false) => InternLiteral(TypeKind.BigIntLiteral, "g:" + digits, digits, fresh);

    private TypeSymbol InternLiteral(TypeKind kind, string key, object value, bool fresh)
    {
        if (fresh)
        {
            // in front, where the text of a literal cannot look like the mark
            key = "f" + key;
        }

        if (!TryFind(key, out var t))
        {
            t = new TypeSymbol(this, _nextId++, kind) { Value = value, IsFresh = fresh };
            Charge(value is string text ? 4L * text.Length : 0);
            t.IsKept = value is not string { Length: > KeptLiteralLength };
            Intern(key, t);
        }

        return t;
    }

    /// <summary>Widening ("fresh") version of a literal or enum member.</summary>
    public TypeSymbol Fresh(TypeSymbol t)
    {
        if (t.IsFresh)
        {
            return t;
        }

        switch (t.Kind)
        {
            case TypeKind.StringLiteral: return Literal((string)t.Value!, true);
            case TypeKind.NumberLiteral: return Literal((double)t.Value!, true);
            case TypeKind.BooleanLiteral: return Literal((bool)t.Value!, true);
            case TypeKind.BigIntLiteral: return BigIntLiteral((string)t.Value!, true);
            case TypeKind.EnumMember:
                {
                    string key = "fresh:" + t.Id;
                    if (!TryFind(key, out var f))
                    {
                        f = new TypeSymbol(this, _nextId++, TypeKind.EnumMember)
                        {
                            Name = t.Name, Value = t.Value, Target = t.Target, IsFresh = true, Span = t.Span, Doc = t.Doc,
                        };
                        f.RegularMember = t;
                        Intern(key, f);
                    }

                    return f;
                }
        }

        return t;
    }

    /// <summary>The non-fresh form of a literal or object literal type.</summary>
    public TypeSymbol Regular(TypeSymbol t)
    {
        DeepSource.Check();
        if (!t.IsFresh)
        {
            return t;
        }

        return t.Kind switch
        {
            TypeKind.StringLiteral => Literal((string)t.Value!),
            TypeKind.NumberLiteral => Literal((double)t.Value!),
            TypeKind.BooleanLiteral => Literal((bool)t.Value!),
            TypeKind.BigIntLiteral => BigIntLiteral((string)t.Value!),
            TypeKind.EnumMember => t.RegularMember ?? t,
            _ => t,
        };
    }

    /// <summary>Removes literal freshness from a type: `let x = "a"` is `string`; unions widen member-wise.</summary>
    public TypeSymbol Widen(TypeSymbol t)
    {
        DeepSource.Check();
        if (t.IsFresh)
        {
            return t.Kind switch
            {
                TypeKind.StringLiteral => String,
                TypeKind.NumberLiteral => Number,
                TypeKind.BooleanLiteral => Boolean,
                TypeKind.BigIntLiteral => BigInt,
                TypeKind.EnumMember => t.Target ?? t,
                _ => t,
            };
        }

        if (t.Kind == TypeKind.Union && t.Types.Any(m => m.IsFresh))
        {
            return Union(t.Types.Select(Widen));
        }

        return t;
    }

    /// <summary>`"a"` becomes `string`, `1` becomes `number`; other types unchanged.</summary>
    public TypeSymbol BaseOf(TypeSymbol t) => t.Kind switch
    {
        TypeKind.StringLiteral or TypeKind.TemplateLiteral => String,
        TypeKind.NumberLiteral => Number,
        TypeKind.BooleanLiteral => Boolean,
        TypeKind.BigIntLiteral => BigInt,
        TypeKind.EnumMember => t.Value is string ? String : Number,
        TypeKind.Enum => t.Types.Count > 0 && t.Types[0].Value is string ? String : Number,
        _ => t,
    };

    // ---------- unions & intersections ----------

    /// <summary>Steps the checker has spent on conditions, a measure of its work that does not depend on the machine.</summary>
    internal long ConditionSteps { get; set; }

    /// <summary>Alias instances cached by the instantiations now under way, to be forgotten if one does not finish.</summary>
    internal List<(AliasCache Cache, string Key)> AddedInstances { get; } = [];

    internal int InstanceNesting { get; set; }

    /// <summary>Set by a test to be called at every point where a check can be cancelled.</summary>
    internal Action? PollProbe { get; set; }

    /// <summary>The union of the types, normalized.</summary>
    public TypeSymbol Union(IEnumerable<TypeSymbol> types)
    {
        CheckCancellation.Poll();
        var flat = new List<TypeSymbol>();
        bool unknown = false, any = false, error = false;
        void Add(TypeSymbol t)
        {
            DeepSource.Check();
            CheckCancellation.Poll();
            switch (t.Kind)
            {
                case TypeKind.Union when t.IsUnfilled: flat.Add(t); return;
                case TypeKind.Union: foreach (var m in t.Types) { Add(m); } return;
                case TypeKind.Never: return;
                case TypeKind.Any: any = true; error |= t.IsError; return;
                case TypeKind.Unknown: unknown = true; return;
                case TypeKind.Enum when t.Types.Count > 0: flat.Add(t); return;
            }

            flat.Add(t);
        }

        foreach (var t in types)
        {
            Add(t);
        }

        if (any)
        {
            return error ? Error : Any;
        }

        if (unknown)
        {
            return Unknown;
        }

        // dedupe: a fresh and a regular literal are the same member; keep the first seen
        var seen = new HashSet<int>();
        var members = new List<TypeSymbol>();
        foreach (var t in flat)
        {
            if (seen.Add(Regular(t).Id))
            {
                members.Add(t);
            }
        }

        // drop literals subsumed by their primitive
        bool hasString = members.Any(m => m.Kind == TypeKind.String), hasNumber = members.Any(m => m.Kind == TypeKind.Number), hasBig = members.Any(m => m.Kind == TypeKind.BigInt);
        members.RemoveAll(m => (m.Kind is TypeKind.StringLiteral or TypeKind.TemplateLiteral && hasString) || (m.Kind == TypeKind.NumberLiteral && hasNumber) || (m.Kind == TypeKind.BigIntLiteral && hasBig));

        // a full set of enum members collapses to the enum
        foreach (var g in members.Where(m => m.Kind == TypeKind.EnumMember && m.Target is not null).GroupBy(m => m.Target!).ToList())
        {
            if (g.Select(m => Regular(m).Id).Distinct().Count() == g.Key.Types.Count)
            {
                int first = members.IndexOf(g.First());
                members.RemoveAll(m => m.Kind == TypeKind.EnumMember && ReferenceEquals(m.Target, g.Key));
                members.Insert(Math.Min(first, members.Count), g.Key);
            }
        }

        if (members.Count == 0)
        {
            return Never;
        }

        if (members.Count == 1)
        {
            return members[0];
        }

        members.Sort((a, b) => a.Id.CompareTo(b.Id)); // TS orders union members by type id; keep that so printed types match
        string key = "u:" + string.Join(",", members.Select(m => m.Id));
        if (!TryFind(key, out var u))
        {
            CountListed(members.Count);
            Charge(EntrySize * (long)members.Count);
            u = new TypeSymbol(this, _nextId++, TypeKind.Union) { Types = members, IsGeneric = members.Any(m => m.IsGeneric) };
            Intern(key, u);
        }

        return u;
    }

    /// <summary>An empty stand-in for a recursive alias; <see cref="TypeSymbol.BecomeCopyOf"/> fills it once the alias body exists.</summary>
    internal TypeSymbol NewPlaceholder(string name) => new(this, _nextId++, TypeKind.Union) { DisplayName = name };

    /// <summary>The union of the types, normalized.</summary>
    public TypeSymbol Union(params TypeSymbol[] types) => Union((IEnumerable<TypeSymbol>)types);

    /// <summary>The intersection of the types, normalized.</summary>
    public TypeSymbol Intersection(IEnumerable<TypeSymbol> types)
    {
        DeepSource.Check();
        CheckCancellation.Poll();
        var members = new List<TypeSymbol>();
        void Add(TypeSymbol t)
        {
            DeepSource.Check();
            CheckCancellation.Poll();
            RefuseUnfinished(t);
            if (t.Kind == TypeKind.Intersection)
            {
                foreach (var m in t.Types) { Add(m); }
            }
            else if (t.Kind != TypeKind.Unknown && !members.Contains(t))
            {
                members.Add(t);
            }
        }

        foreach (var t in types)
        {
            Add(t);
        }

        if (members.Any(m => m.Kind == TypeKind.Never))
        {
            return Never;
        }

        if (members.Any(m => m.Kind == TypeKind.Any))
        {
            return members.Any(m => m.IsError) ? Error : Any;
        }

        // two different primitives (or literals) can have no value in common
        var prims = members.Where(m => m.Kind is TypeKind.String or TypeKind.Number or TypeKind.BigInt or TypeKind.Symbol or TypeKind.Null or TypeKind.Undefined or TypeKind.StringLiteral or TypeKind.NumberLiteral or TypeKind.BooleanLiteral or TypeKind.BigIntLiteral or TypeKind.TemplateLiteral).ToList();
        for (int i = 0; i < prims.Count; i++)
        {
            for (int j = i + 1; j < prims.Count; j++)
            {
                if (!(IsAssignable(prims[i], prims[j]) || IsAssignable(prims[j], prims[i])))
                {
                    return Never;
                }
            }
        }

        if (prims.Count > 1)
        {
            // keep the narrowest primitive
            var narrow = prims.First(p => prims.All(q => IsAssignable(p, q)));
            members.RemoveAll(m => prims.Contains(m) && !ReferenceEquals(m, narrow));
        }

        if (members.Count == 0)
        {
            return Unknown;
        }

        if (members.Count == 1)
        {
            return members[0];
        }

        // distribute over unions: (A | B) & C = (A & C) | (B & C)
        var un = members.FirstOrDefault(m => m.Kind == TypeKind.Union && !m.IsUnfilled);
        if (un is not null)
        {
            var rest = members.Where(m => !ReferenceEquals(m, un)).ToList();
            return Union(un.Types.Select(u => Intersection([u, .. rest])));
        }

        string key = "i:" + string.Join(",", members.Select(m => m.Id));
        if (!TryFind(key, out var r))
        {
            CountListed(members.Count);
            Charge(EntrySize * (long)members.Count);
            r = new TypeSymbol(this, _nextId++, TypeKind.Intersection) { Types = members, IsGeneric = members.Any(m => m.IsGeneric) };
            Intern(key, r);
        }

        return r;
    }

    /// <summary>The intersection of the types, normalized.</summary>
    public TypeSymbol Intersection(params TypeSymbol[] types) => Intersection((IEnumerable<TypeSymbol>)types);

    private static TypeSymbol Polled(TypeSymbol t)
    {
        DeepSource.Check();
        CheckCancellation.Poll();
        return t;
    }

    /// <summary>The members of a union or enum, or the type itself.</summary>
    public IReadOnlyList<TypeSymbol> Constituents(TypeSymbol t) => Polled(t).Kind switch
    {
        TypeKind.Union => t.Types.SelectMany(Constituents).ToList(),
        TypeKind.Enum when t.Types.Count > 0 => t.Types,
        _ => [t],
    };

    // ---------- tuples, arrays, promises ----------

    /// <summary>A tuple type.</summary>
    public TypeSymbol Tuple(IReadOnlyList<TypeSymbol> elements, IReadOnlyList<TupleElementInfo>? infos = null, bool isReadonly = false)
    {
        infos ??= elements.Select(_ => new TupleElementInfo(null, false, false)).ToList();
        for (int i = 0; i < elements.Count; i++)
        {
            if (infos[i].IsVariadic && SpreadsNow(elements[i]))
            {
                return SpreadTuple(elements, infos, i, isReadonly);
            }
        }

        string key = "t:" + (isReadonly ? "r" : "") + string.Join(",", elements.Select((e, i) => e.Id + (infos[i].IsVariadic ? "^" : "") + (infos[i].IsOptional ? "?" : "") + (infos[i].IsRest ? "*" : "") + (infos[i].Name is { } n ? "@" + n : "")));
        if (!TryFind(key, out var t))
        {
            CountListed(elements.Count);
            Charge(EntrySize * (long)elements.Count);
            t = new TypeSymbol(this, _nextId++, TypeKind.Tuple) { Types = elements, TupleElements = infos, IsReadonlyTuple = isReadonly, IsGeneric = elements.Any(e => e.IsGeneric) };
            Intern(key, t);
        }

        return t;
    }

    private static bool SpreadsNow(TypeSymbol t) => t.Kind is TypeKind.Tuple or TypeKind.Any or TypeKind.Union or TypeKind.Never || IsArrayReference(t);

    private const int TupleLengthLimit = 1_000;

    private TypeSymbol SpreadTuple(IReadOnlyList<TypeSymbol> elements, IReadOnlyList<TupleElementInfo> infos, int at, bool isReadonly)
    {
        DeepSource.Check();
        var spread = elements[at];
        if (spread.Kind == TypeKind.Never)
        {
            return Never;
        }

        if (spread.Kind == TypeKind.Union)
        {
            if (spread.Types.Count > 100)
            {
                throw new TypeLimitException("TS2590", "Expression produces a union type that is too complex to represent.");
            }

            return Union(spread.Types.Select(m => Tuple(elements.Select((e, i) => i == at ? m : e).ToList(), infos, isReadonly)));
        }

        var es = elements.Take(at).ToList();
        var fs = infos.Take(at).ToList();
        if (spread.Kind == TypeKind.Tuple)
        {
            es.AddRange(spread.Types);
            fs.AddRange(spread.TupleElements);
        }
        else
        {
            es.Add(spread.Kind == TypeKind.Any ? spread : spread.TypeArguments[0]);
            fs.Add(new TupleElementInfo(infos[at].Name, false, true));
        }

        es.AddRange(elements.Skip(at + 1));
        fs.AddRange(infos.Skip(at + 1));
        if (es.Count > TupleLengthLimit)
        {
            throw new TypeLimitException("TS2799", "Type produces a tuple type that is too large to represent.");
        }

        if (es.Count == 1 && fs[0] is { IsRest: true, Name: null })
        {
            return isReadonly ? ReadonlyArrayOf(es[0]) : ArrayOf(es[0]);
        }

        return Tuple(es, fs, isReadonly);
    }

    /// <summary>The type of any element of a tuple.</summary>
    internal TypeSymbol ElementUnion(TypeSymbol tuple) =>
        tuple.TupleElements.Any(e => e.IsVariadic)
            ? Union(tuple.Types.Select((t, i) => tuple.TupleElements[i].IsVariadic ? IndexedAccess(t, Number) : t))
            : Union(tuple.Types);

    private TypeSymbol GlobalOrThrow(string name) => GlobalType(name) ?? throw new InvalidOperationException($"built-in type '{name}' is not available");

    /// <summary><c>T[]</c>.</summary>
    public TypeSymbol ArrayOf(TypeSymbol element) => Reference(GlobalOrThrow("Array"), [element]);

    /// <summary><c>readonly T[]</c>.</summary>
    public TypeSymbol ReadonlyArrayOf(TypeSymbol element) => Reference(GlobalOrThrow("ReadonlyArray"), [element]);

    /// <summary><c>Promise&lt;T&gt;</c>.</summary>
    public TypeSymbol PromiseOf(TypeSymbol t) => Reference(GlobalOrThrow("Promise"), [t]);

    internal static bool IsArrayReference(TypeSymbol t) => t.Target is { Name: "Array" or "ReadonlyArray" } && t.TypeArguments.Count == 1 && t.Target.ModulePath == "lib";

    internal static bool IsReadonlyArrayReference(TypeSymbol t) => t.Target is { Name: "ReadonlyArray" } && t.Target.ModulePath == "lib";

    // ---------- references ----------

    /// <summary>
    /// A distinct type object with the same members and declaration as <paramref name="type"/> (a class or interface instance
    /// type), keeping its generic arguments, so a host can tell one live receiver from another during member lookup.
    /// </summary>
    public TypeSymbol InstanceView(TypeSymbol type)
    {
        ArgumentNullException.ThrowIfNull(type);
        var view = Create(type.Kind);
        view.BecomeCopyOf(type);
        view.Target = type.Declaration;
        return view;
    }

    /// <summary>`Target&lt;args&gt;` for a generic interface or class. A non-generic declaration is returned as is.</summary>
    public TypeSymbol Reference(TypeSymbol target, IReadOnlyList<TypeSymbol> args)
    {
        if (target.TypeParameters.Count == 0 || args.Count == 0)
        {
            return target;
        }

        // identity instantiation (class C<T> referring to itself as C<T>) is the declaration's own "self" reference
        string key = "r:" + target.Id + ":" + string.Join(",", args.Select(a => a.Id));
        if (!TryFind(key, out var r))
        {
            r = new TypeSymbol(this, _nextId++, target.Kind)
            {
                Target = target,
                TypeArguments = args,
                Name = target.Name,
                Span = target.Span,
                Doc = target.Doc,
                ModulePath = target.ModulePath,
                IsAbstract = target.IsAbstract,
                IsGeneric = args.Any(a => a.IsGeneric),
                UsesThisType = target.UsesThisType,
            };
            var mapper = new TypeMapper(target.TypeParameters, args);
            Charge(EntrySize * (long)args.Count);
            r.Mapper = mapper;
            r.Resolver = self => InstantiateInto(self, target, mapper);
            Intern(key, r);
        }

        return r;
    }

    private void InstantiateInto(TypeSymbol self, TypeSymbol origin, TypeMapper mapper)
    {
        origin.Resolve();
        self.OwnMembersRaw = origin.OwnMembersRaw.Select(m => SubstituteMember(m, mapper)).ToList();
        self.CallSigsRaw = origin.CallSigsRaw.Select(s => SubstituteSignature(s, mapper)).ToList();
        self.ConstructSigsRaw = origin.ConstructSigsRaw.Select(s => SubstituteSignature(s, mapper)).ToList();
        self.BaseTypesRaw = origin.BaseTypesRaw.Select(b => Substitute(b, mapper)).ToList();
        self.StringIndexRaw = origin.StringIndexRaw is { } si ? new IndexInfo(si.KeyType, Substitute(si.ValueType, mapper), si.IsReadonly) : null;
        self.NumberIndexRaw = origin.NumberIndexRaw is { } ni ? new IndexInfo(ni.KeyType, Substitute(ni.ValueType, mapper), ni.IsReadonly) : null;
    }

    // ---------- object types ----------

    /// <summary>An anonymous object type, for host-provided values.</summary>
    public TypeSymbol NewObject(IReadOnlyList<MemberSymbol> members, IReadOnlyList<SignatureSymbol> calls, IReadOnlyList<SignatureSymbol> ctors, IndexInfo? stringIndex, IndexInfo? numberIndex, IReadOnlyList<TypeSymbol> outerTypeParams)
    {
        var t = new TypeSymbol(this, _nextId++, TypeKind.Object)
        {
            OwnMembersRaw = members, CallSigsRaw = calls, ConstructSigsRaw = ctors, StringIndexRaw = stringIndex, NumberIndexRaw = numberIndex,
            OuterTypeParameters = outerTypeParams, IsGeneric = outerTypeParams.Count > 0,
        };
        Charge(EntrySize * (long)members.Count);
        return t;
    }

    /// <summary>A function type with one signature.</summary>
    public TypeSymbol FunctionOf(SignatureSymbol sig, IReadOnlyList<TypeSymbol>? outer = null) => NewObject([], [sig], [], null, null, outer ?? []);

    /// <summary>A new type parameter.</summary>
    public TypeSymbol NewTypeParameter(string name, bool isThis = false)
    {
        var t = new TypeSymbol(this, _nextId++, TypeKind.TypeParameter) { Name = name, IsGeneric = true, IsThisType = isThis };
        return t;
    }

    /// <summary><c>keyof T</c>.</summary>
    public TypeSymbol KeyOf(TypeSymbol operand)
    {
        DeepSource.Check();
        RefuseUnfinished(operand);
        var ev = operand.IsUnfilled ? null : EvaluateKeyOf(operand);
        if (ev is not null)
        {
            return ev;
        }

        string key = "k:" + operand.Id;
        if (!TryFind(key, out var t))
        {
            t = new TypeSymbol(this, _nextId++, TypeKind.KeyOf) { Operand = operand, IsGeneric = true };
            Intern(key, t);
        }

        return t;
    }

    // A stand-in still being filled reads as a union with no members. Its members are asked for only by a type that needs them to
    // be what it is, and taking them as they stand would silently make it `never`. A generic one is kept as written instead, and
    // instantiated with the rest later: that is how correct recursive types name themselves while their body is read.
    private static void RefuseUnfinished(TypeSymbol t)
    {
        if (t.IsUnfilled && !t.IsGeneric)
        {
            throw new TypeLimitException("TS2589", "Type instantiation is excessively deep and possibly infinite.");
        }
    }

    /// <summary><c>T[K]</c>.</summary>
    public TypeSymbol IndexedAccess(TypeSymbol obj, TypeSymbol index)
    {
        var ev = EvaluateIndexedAccess(obj, index);
        if (ev is not null)
        {
            return ev;
        }

        string key = "x:" + obj.Id + ":" + index.Id;
        if (!TryFind(key, out var t))
        {
            t = new TypeSymbol(this, _nextId++, TypeKind.IndexedAccess) { Operand = obj, Index = index, IsGeneric = true };
            Intern(key, t);
        }

        return t;
    }

    /// <summary><c>C extends E ? A : B</c>.</summary>
    public TypeSymbol Conditional(TypeSymbol check, TypeSymbol ext, TypeSymbol whenTrue, TypeSymbol whenFalse, bool distributive) =>
        Conditional(check, ext, whenTrue, whenFalse, distributive, []);

    internal TypeSymbol Conditional(TypeSymbol check, TypeSymbol ext, TypeSymbol whenTrue, TypeSymbol whenFalse, bool distributive, IReadOnlyList<TypeSymbol> infer)
    {
        var ev = EvaluateConditional(check, ext, distributive, infer,
            (_, inferred) => inferred is null || inferred.IsEmpty ? whenTrue : Substitute(whenTrue, inferred), () => whenFalse);
        return ev ?? DeferredConditional(check, ext, whenTrue, whenFalse, distributive, infer);
    }

    private TypeSymbol DeferredConditional(TypeSymbol check, TypeSymbol ext, TypeSymbol whenTrue, TypeSymbol whenFalse, bool distributive, IReadOnlyList<TypeSymbol> infer)
    {
        string key = "c:" + check.Id + ":" + ext.Id + ":" + whenTrue.Id + ":" + whenFalse.Id + (distributive ? "d" : "");
        if (!TryFind(key, out var t))
        {
            t = new TypeSymbol(this, _nextId++, TypeKind.Conditional)
            {
                Operand = check, Index = ext, TrueType = whenTrue, FalseType = whenFalse, IsDistributive = distributive, IsGeneric = true, InferParameters = infer,
            };
            Intern(key, t);
        }

        return t;
    }

    /// <summary>A conditional type that stays open after instantiation. Its branches are not built here (see <see cref="TypeSymbol.ConditionalRoot"/>).</summary>
    private TypeSymbol OpenInstantiation(TypeSymbol root, TypeSymbol check, TypeSymbol ext, TypeMapper mapper)
    {
        var key = new StringBuilder("ci:").Append(root.Id).Append(':').Append(check.Id).Append(':').Append(ext.Id);
        bool identity = ReferenceEquals(check, root.Operand) && ReferenceEquals(ext, root.Index);
        for (int i = 0; i < mapper.From.Count; i++)
        {
            if (!ReferenceEquals(mapper.From[i], mapper.To[i]))
            {
                identity = false;
                key.Append(':').Append(mapper.From[i].Id).Append('>').Append(mapper.To[i].Id);
            }
        }

        if (identity)
        {
            return root;
        }

        string k = key.ToString();
        if (!TryFind(k, out var t))
        {
            t = new TypeSymbol(this, _nextId++, TypeKind.Conditional)
            {
                Operand = check, Index = ext, IsDistributive = root.IsDistributive, IsGeneric = true, InferParameters = root.InferParameters,
                ConditionalRoot = root, ConditionalMapper = mapper,
            };
            Intern(k, t);
        }

        return t;
    }

    internal TypeSymbol MappedType(MappedInfo info, IReadOnlyList<TypeSymbol> outer)
    {
        var ev = EvaluateMapped(info, outer);
        if (ev is not null)
        {
            return ev;
        }

        return new TypeSymbol(this, _nextId++, TypeKind.Mapped) { Mapped = info, IsGeneric = true, OuterTypeParameters = outer };
    }

    internal MappedInfo? MappedSource { get; }

    // ---------- members ----------

    internal MemberSymbol SubstituteMember(MemberSymbol m, TypeMapper mapper) => m.Clone(Universe, () => Substitute(m.Type, mapper));

    internal SignatureSymbol SubstituteSignature(SignatureSymbol s, TypeMapper mapper)
    {
        DeepSource.Check();
        var tps = s.TypeParameters;
        if (tps.Count > 0 && !mapper.IsEmpty && tps.Any(tp => (tp.Constraint?.IsGeneric ?? false) || (tp.Default?.IsGeneric ?? false)))
        {
            // the signature's own type parameters mention the outer ones in their constraints: clone them
            var fresh = tps.Select(tp => NewTypeParameter(tp.Name!)).ToList();
            var m2 = mapper;
            for (int i = 0; i < tps.Count; i++)
            {
                m2 = m2.With(tps[i], fresh[i]);
            }

            for (int i = 0; i < tps.Count; i++)
            {
                fresh[i].Constraint = tps[i].Constraint is { } c ? Substitute(c, m2) : null;
                fresh[i].Default = tps[i].Default is { } d ? Substitute(d, m2) : null;
            }

            var original = new SignatureSymbol
            {
                TypeParameters = [], Parameters = s.Parameters, ThisType = s.ThisType, Predicate = s.Predicate, IsMethod = s.IsMethod, IsAsync = s.IsAsync, Doc = s.Doc, Span = s.Span,
            };
            original.Defer(Universe, () => s.ReturnType);
            var inner = SubstituteSignature(original, m2);
            inner.TypeParameters = fresh;
            inner.CircularFallback = s.CircularFallback;
            return inner;
        }

        Charge(SignatureSize + (ParameterSize * (long)s.Parameters.Count));
        var res = new SignatureSymbol
        {
            TypeParameters = s.TypeParameters,
            Parameters = s.Parameters.Select(p => new ParameterSymbol(p.Name, Substitute(p.Type, mapper), p.IsOptional, p.IsRest, p.Description)).ToList(),
            ThisType = s.ThisType is null ? null : Substitute(s.ThisType, mapper),
            Predicate = s.Predicate is null ? null : new TypePredicateInfo { ParameterIndex = s.Predicate.ParameterIndex, IsAsserts = s.Predicate.IsAsserts, Type = s.Predicate.Type is null ? null : Substitute(s.Predicate.Type, mapper) },
            IsMethod = s.IsMethod,
            IsAsync = s.IsAsync,
            Doc = s.Doc,
            Span = s.Span,
            CircularFallback = s.CircularFallback,
        };
        res.Defer(Universe, () => Substitute(s.ReturnType, mapper));
        return res;
    }

    private const int BaseNestingLimit = 250;
    private int _baseNesting;

    /// <summary>Own and inherited members of an object-like type, own first.</summary>
    internal static IReadOnlyDictionary<string, MemberSymbol> AllMembers(TypeSymbol t)
    {
        DeepSource.Check();
        if (t.VisibleMembers is { } ready)
        {
            t.Store.Use(t);
            return ready;
        }

        var universe = t.Store.Universe;
        using var scope = universe.EnterScope();
        if (t.AllMembersCache is { } c)
        {
            return c;
        }

        var dict = new Dictionary<string, MemberSymbol>();
        t.AllMembersCache = dict; // guards against cycles in malformed hierarchies
        // `interface I<T> extends I<T[]>`: each base is a new type, which has a base of its own
        bool instance = t.Target is not null;
        if (instance && t.Store._baseNesting >= BaseNestingLimit)
        {
            t.AllMembersCache = null;
            throw new TypeLimitException("TS2589", "Type instantiation is excessively deep and possibly infinite.");
        }

        t.Store._baseNesting += instance ? 1 : 0;
        bool collected = false;
        try
        {
            CollectMembers(t, dict);
            collected = true;
            t.Store.Charge(EntrySize * (long)dict.Count);
        }
        finally
        {
            t.Store._baseNesting -= instance ? 1 : 0;
            if (!collected)
            {
                t.AllMembersCache = null; // half a list must not pass for the whole one
            }
        }

        t.MembersBuilt();
        return dict;
    }

    private static void CollectMembers(TypeSymbol t, Dictionary<string, MemberSymbol> dict)
    {
        if (t.Kind is TypeKind.Interface or TypeKind.Class or TypeKind.Object)
        {
            foreach (var m in t.OwnMembers)
            {
                dict[m.Name] = m;
            }

            foreach (var b in t.BaseTypes)
            {
                if (b.Kind == TypeKind.Any)
                {
                    continue;
                }

                foreach (var kv in AllMembers(b))
                {
                    dict.TryAdd(kv.Key, kv.Value);
                }
            }
        }
        else if (t.Kind == TypeKind.Enum)
        {
            // the enum type itself has the members of its primitive
        }
    }

    // ---------- type parameters ----------

    /// <summary>What a type parameter is known to be.</summary>
    public TypeSymbol? BaseConstraint(TypeSymbol t, int depth = 0)
    {
        DeepSource.Check();
        if (depth > 8)
        {
            return null;
        }

        switch (t.Kind)
        {
            case TypeKind.TypeParameter:
                return t.Constraint is { } c ? (BaseConstraint(c, depth + 1) ?? c) : null;
            case TypeKind.KeyOf:
                return Union(String, Number, Symbol);
            case TypeKind.IndexedAccess:
                {
                    // one key at a time is not known yet: any key gives what the conditional can give for some key
                    if (t.Operand is { Kind: TypeKind.Mapped, Mapped: { NameType: null, Template.Kind: TypeKind.Conditional } mapped } && t.Index!.IsGeneric)
                    {
                        return BaseConstraint(Substitute(mapped.Template, new TypeMapper([mapped.Parameter], [t.Index!])), depth + 1);
                    }

                    var o = BaseConstraint(t.Operand!, depth + 1) ?? t.Operand!;
                    var i = BaseConstraint(t.Index!, depth + 1) ?? t.Index!;
                    return EvaluateIndexedAccess(o, i) ?? (t.Index!.IsGeneric ? ValuesOf(o) : null);
                }

            case TypeKind.Conditional:
                if (t.IntrinsicName is { } intrinsic)
                {
                    if (IsStringMapping(intrinsic))
                    {
                        return String;
                    }

                    // Parameters<T> and its like are known as far as what T is constrained to says
                    var operand = BaseConstraint(t.Operand!, depth + 1) ?? t.Operand!;
                    // (a function type written under type parameters counts as generic, so its signature is read directly)
                    return operand.Kind is not (TypeKind.TypeParameter or TypeKind.IndexedAccess or TypeKind.Conditional)
                        && intrinsic is "Parameters" or "ReturnType" or "InstanceType" or "ConstructorParameters"
                        && EvaluateIntrinsic(intrinsic, operand) is { IsError: false } known ? known : null;
                }

                return Union(t.TrueType!, t.FalseType!);
        }

        return null;
    }

    /// <summary>What reading an unknown one of the object's own keys can give, or null when it declares none.</summary>
    private TypeSymbol? ValuesOf(TypeSymbol o)
    {
        if (o.Kind is not (TypeKind.Object or TypeKind.Interface or TypeKind.Class))
        {
            return null;
        }

        var values = AllMembers(o).Values.Select(m => m.IsOptional ? Union(m.Type, Undefined) : m.Type).ToList();
        if (o.StringIndex is { } si)
        {
            values.Add(si.ValueType);
        }

        if (o.NumberIndex is { } ni)
        {
            values.Add(ni.ValueType);
        }

        return values.Count == 0 ? null : Union(values);
    }

    /// <summary>Whether the type still depends on a type parameter.</summary>
    public static bool ContainsTypeParameter(TypeSymbol t) => t.IsGeneric;

    // ---------- substitution ----------

    // Instantiating can unfold without end (`type N<T> = N<T[]>[]`) or multiply without end; both end in a diagnostic.
    private const int InstantiationDepthLimit = 500;
    private const int InstantiationCountLimit = 500_000;
    private const int InstantiationsPerCheckLimit = 5_000_000;
    private long _instTotal;

    /// <summary>Most types one check may create before it is stopped, which bounds its memory.</summary>
    private const int TypesPerCheckLimit = 800_000;

    // The count of types does not bound memory by itself: an instance of an alias is kept in its cache under a name, and a union,
    // intersection or tuple holds a list as long as it is wide. Source that unfolds without end grows in one or both of these
    // far beyond what real programs reach, so each has a fixed count of its own.
    private const int AliasInstancesPerCheckLimit = 60_000;
    private const int ListedPerCheckLimit = 2_000_000;

    // None of the counts above bounds what one check keeps: a union of text built by a template, a property of a mapped or generic
    // type and a long literal are each cheap to write and are made a great many times by little source. So what a check makes is
    // also added up, at a rough size in bytes for each thing. It is a count, not a measurement. What an earlier check made and
    // this one finds is added up too (Use), so that neither that nor the garbage collector decides whether source is accepted.
    // It does not include what is proportional to the source, nor short-lived garbage. Real programs keep more the more source
    // they have, so the allowance grows with the source a check reads, up to a ceiling.
    internal const long SizePerCheckLimit = 1_000_000_000;

    // the allowance for source read stops here: any text would raise it, comments included
    internal const long SizePerCheckCeiling = 2_000_000_000;

    // Error messages are kept with the result. The first ones of a check are written whole; past this many characters in all,
    // each is cut short, so that every error is still reported and source full of them does not keep hundreds of megabytes.
    private const long WholeMessagesPerCheck = 20_000_000;
    private const int LongestMessage = 100_000;
    private const int CutMessage = 1_000;

    private long _messageChars;

    /// <summary>The message as a diagnostic keeps it, charged to the check.</summary>
    internal string KeepMessage(string message)
    {
        int longest = _messageChars > WholeMessagesPerCheck ? CutMessage : LongestMessage;
        if (message.Length > longest)
        {
            message = string.Concat(message.AsSpan(0, longest), "...");
        }

        _messageChars += message.Length;
        // two bytes a character, and kept twice: with the result and among those already reported
        Charge((4L * message.Length) + TypeSize);
        return message;
    }

    private const int SizePerSourceChar = 1_500;

    private long _sizeLimit = SizePerCheckLimit;

    /// <summary>Raises the allowance of this check for a module it reads.</summary>
    internal void AllowFor(int sourceLength)
    {
        // a base that the application set above the ceiling stands as set
        long most = Math.Max(Universe.CheckSizeLimit, Universe.CheckSizeCeiling);
        _sizeLimit = Math.Min(most, _sizeLimit + Math.Min(most - _sizeLimit, (long)SizePerSourceChar * sourceLength));
    }

    /// <summary>The number of the check under way; 0 before the first, when the built-in types are made.</summary>
    internal int CheckNumber { get; private set; }

    private readonly Stack<TypeSymbol> _uses = new();

    /// <summary>
    /// A type that an earlier check made was found again: this check is charged for it and for the types it is written from, once,
    /// as if it had made them.
    /// </summary>
    internal void Use(TypeSymbol type)
    {
        // types are read from any thread, without the lock: only the thread that runs this store's check counts
        if (type.ChargedIn == CheckNumber || type.ChargedIn == 0 || !CheckCancellation.Limits(this))
        {
            return;
        }

        _uses.Push(type);
        while (_uses.TryPop(out var t))
        {
            if (t.ChargedIn == CheckNumber || t.ChargedIn == 0)
            {
                continue;
            }

            t.ChargedIn = CheckNumber;
            Charge(SizeOf(t));
            foreach (var part in t.Types)
            {
                _uses.Push(part);
            }

            foreach (var part in t.TypeArguments)
            {
                _uses.Push(part);
            }
        }
    }

    // what making the type and reading its members added up to, from what it holds now
    private static long SizeOf(TypeSymbol t)
    {
        long size = TypeSize + (EntrySize * ((long)t.Types.Count + t.TypeArguments.Count));
        size += t.Value is string text ? 4L * text.Length : 0;
        foreach (var chunk in t.Texts)
        {
            size += 4L * chunk.Length;
        }

        size += t.Origin is null ? 0 : TypeSize;
        size += (MemberSize + EntrySize) * (long)t.OwnMembersRaw.Count;
        foreach (var signature in t.CallSigsRaw)
        {
            size += SignatureSize + (ParameterSize * (long)signature.Parameters.Count);
        }

        return size + (EntrySize * (long)(t.AllMembersCache?.Count ?? 0));
    }

    /// <summary>Rough bytes of a type: the object, and its entry in the table that keeps it single.</summary>
    internal const int TypeSize = 500;

    /// <summary>Rough bytes of a property or method of a type, without its type.</summary>
    internal const int MemberSize = 250;

    /// <summary>Rough bytes of a signature without its parameters.</summary>
    internal const int SignatureSize = 200;

    /// <summary>Rough bytes of one entry of a list of types that is kept, with its part of the list's key.</summary>
    internal const int EntrySize = 30;

    /// <summary>Rough bytes of a parameter.</summary>
    internal const int ParameterSize = 80;

    private long _size;

    /// <summary>The rough bytes added up since the last check began.</summary>
    internal long Size => _size;

    /// <summary>This check has run out of its size: every further step would fail the same way.</summary>
    internal bool Exhausted { get; private set; }

    internal void Charge(long bytes) => _size += bytes;

    /// <summary>Stops a check that has made too much. It is asked where a check can be cancelled, so it can stop at the same places.</summary>
    internal void CheckSize()
    {
        if (_size > _sizeLimit)
        {
            LimitHit = Exhausted = true;
            throw new TypeLimitException("TS2589", "The types of this check are excessively large: they would take too much memory.");
        }
    }

    private int _aliasInstances;
    private long _listed;
    private int _instDepth;
    private int _instCount;
    private int _checkStart = 1;

    // aliases resolved while another alias is being resolved, see ModuleChecker.AliasBody
    internal List<Checking.AliasInfo> CompletedAliases { get; } = [];

    internal int AliasBodyNesting { get; set; }

    // a limit left types that stand for errors among the instances made since the last check began
    internal bool LimitHit { get; set; }

    /// <summary>
    /// A check was cancelled: as after a limit, what it related and instantiated may rest on a type that was only half there,
    /// so none of it is kept for the next check.
    /// </summary>
    internal void Abandon()
    {
        ForgetRelations();
        LimitHit = true;
    }

    internal void BeginCheck()
    {
        (_checkStart, _instTotal, _aliasInstances, _listed, _size) = (_nextId, 0, 0, 0, 0);
        _sizeLimit = Universe.CheckSizeLimit;
        CheckNumber++;
        Exhausted = false;
        _messageChars = 0;
        CheckCancellation.Limit(this);

        // how far a type gets depends on where it was asked from: what a limit touched is worked out afresh
        if (LimitHit)
        {
            foreach (var (cache, key) in AddedInstances)
            {
                cache.Remove(key);
            }

            LimitHit = false;
        }

        AddedInstances.Clear();
    }

    /// <summary>How many types this store has made. It measures work the same way on every machine, which is what tests of cost need.</summary>
    internal int TypesCreated => _nextId;

    /// <summary>
    /// Every instantiation passes here, of a type (<see cref="Substitute"/>) or of an alias, whether asked for by the checker or
    /// by a part of a type that is built when first read. It is where a cancelled check stops and where one that unfolds or
    /// multiplies without end is refused, however much stack the thread has.
    /// </summary>
    internal void CountInstantiation(bool tooDeep)
    {
        DeepSource.Check();
        CheckCancellation.PollInstantiation();
        if (_instDepth == 0 && InstanceNesting == 0)
        {
            _instCount = 0;
        }

        if (tooDeep || ++_instCount > InstantiationCountLimit || ++_instTotal > InstantiationsPerCheckLimit || _nextId - _checkStart > TypesPerCheckLimit
            || _aliasInstances > AliasInstancesPerCheckLimit || _listed > ListedPerCheckLimit)
        {
            throw new TypeLimitException("TS2589", "Type instantiation is excessively deep and possibly infinite.");
        }
    }

    internal void CountAliasInstance() => _aliasInstances++;

    // only what instantiation makes: narrowing a wide union in ordinary code makes long lists too, and is bounded by the source
    private void CountListed(int length)
    {
        if (_instDepth > 0 || InstanceNesting > 0)
        {
            _listed += length;
        }
    }

    internal TypeSymbol Substitute(TypeSymbol t, TypeMapper m)
    {
        DeepSource.Check();
        CheckCancellation.Poll();
        if (m.IsEmpty || !t.IsGeneric)
        {
            return t;
        }

        if (m.Results.TryGetValue(t, out var done))
        {
            return done;
        }

        CountInstantiation(_instDepth >= InstantiationDepthLimit);
        _instDepth++;
        try
        {
            var result = SubstituteCore(t, m);
            if (!result.IsError)
            {
                m.Results[t] = result;
            }

            return result;
        }
        finally
        {
            _instDepth--;
        }
    }

    private TypeSymbol SubstituteCore(TypeSymbol t, TypeMapper m)
    {

        if (t.AliasInstantiate is { } instantiate)
        {
            var mapped = t.AliasArgs!.Select(a => Substitute(a, m)).ToList();
            return mapped.Zip(t.AliasArgs!).All(p => ReferenceEquals(p.First, p.Second)) ? t : instantiate(mapped);
        }

        switch (t.Kind)
        {
            case TypeKind.TypeParameter:
                return m.Get(t) ?? t;
            case TypeKind.Union:
                return Union(t.Types.Select(x => Substitute(x, m)));
            case TypeKind.Intersection:
                return Intersection(t.Types.Select(x => Substitute(x, m)));
            case TypeKind.Tuple:
                return Tuple(t.Types.Select(x => Substitute(x, m)).ToList(), t.TupleElements, t.IsReadonlyTuple);
            case TypeKind.TemplateLiteral:
                return TemplateType(t.Texts, t.Types.Select(x => Substitute(x, m)).ToList());
            case TypeKind.Interface:
            case TypeKind.Class:
                return t.Target is null ? t : Reference(t.Target, t.TypeArguments.Select(a => Substitute(a, m)).ToList());
            case TypeKind.KeyOf:
                return KeyOf(Substitute(t.Operand!, m));
            case TypeKind.IndexedAccess:
                return IndexedAccess(Substitute(t.Operand!, m), Substitute(t.Index!, m));
            case TypeKind.Conditional:
                {
                    if (t.IntrinsicName is { } iname)
                    {
                        return Intrinsic(iname, Substitute(t.Operand!, m));
                    }

                    // distributive: `T extends U ? X : Y` with T := A | B is evaluated per member of the union
                    if (t.IsDistributive && t.Operand!.Kind == TypeKind.TypeParameter && m.Get(t.Operand) is { } bound)
                    {
                        var parts = Constituents(bound);
                        if (bound.Kind == TypeKind.Never)
                        {
                            return Never;
                        }

                        if (parts.Count > 1)
                        {
                            return Union(parts.Select(part => Substitute(t, m.Replace(t.Operand, part))));
                        }
                    }

                    var check = Substitute(t.Operand!, m);
                    var ext = Substitute(t.Index!, m);
                    // an instantiation of an instantiation is the written conditional under both mappings
                    var root = t.ConditionalRoot ?? t;
                    var mapper = t.ConditionalMapper is null ? m : Compose(t.ConditionalMapper, m);
                    return EvaluateConditional(check, ext, t.IsDistributive, t.InferParameters,
                               (_, inferred) => Substitute(root.TrueType!, inferred is null ? mapper : mapper.Then(inferred)), () => Substitute(root.FalseType!, mapper))
                           ?? OpenInstantiation(root, check, ext, mapper);
                }

            case TypeKind.Mapped:
                {
                    var mi = t.Mapped!;
                    // a mapped type over `keyof T` distributes over a union and leaves primitives alone
                    if (mi.NameType is null && mi.Source is { Kind: TypeKind.TypeParameter } over && m.Get(over) is { } bound)
                    {
                        if (bound.Kind == TypeKind.Union)
                        {
                            return Union(bound.Types.Select(part => Substitute(t, m.Replace(over, part))));
                        }

                        if (bound.Kind is TypeKind.String or TypeKind.Number or TypeKind.BigInt or TypeKind.Symbol or TypeKind.Undefined or TypeKind.Null or TypeKind.Never
                            or TypeKind.StringLiteral or TypeKind.NumberLiteral or TypeKind.BooleanLiteral or TypeKind.BigIntLiteral or TypeKind.TemplateLiteral)
                        {
                            return bound;
                        }
                    }

                    var info = new MappedInfo
                    {
                        Parameter = mi.Parameter,
                        Constraint = Substitute(mi.Constraint, m),
                        Universe = Universe,
                        TemplateSource = () => Substitute(mi.Template, m),
                        NameType = mi.NameType is null ? null : Substitute(mi.NameType, m),
                        ReadonlyModifier = mi.ReadonlyModifier,
                        OptionalModifier = mi.OptionalModifier,
                        Source = mi.Source is null ? null : Substitute(mi.Source, m),
                    };
                    return MappedType(info, RemainingOuter(t.OuterTypeParameters, m));
                }

            case TypeKind.Object:
                {
                    if (!m.Mentions(t.OuterTypeParameters))
                    {
                        return t;
                    }

                    var origin = t.Origin ?? t;
                    var mapper = t.Mapper is null ? m : Compose(t.Mapper, m);
                    var r = new TypeSymbol(this, _nextId++, TypeKind.Object)
                    {
                        Origin = origin,
                        Mapper = mapper,
                        OuterTypeParameters = RemainingOuter(t.OuterTypeParameters, m),
                        IsFreshObject = false,
                        InstanceType = t.InstanceType,
                        Doc = t.Doc,
                        Span = t.Span,
                    };
                    // one of these keeps a mapping and, once read, members of its own: more than a plain type
                    Charge(TypeSize);
                    r.IsGeneric = r.OuterTypeParameters.Count > 0 || mapper.To.Any(x => x.IsGeneric);
                    r.Resolver = self => InstantiateInto(self, origin, mapper);
                    return r;
                }
        }

        return t;
    }

    /// <summary>Outer type parameters left after mapping: the unmapped ones plus the free parameters of what the mapped ones became (a fresh clone of a method's own parameter stays substitutable later).</summary>
    private static List<TypeSymbol> RemainingOuter(IReadOnlyList<TypeSymbol> outer, TypeMapper m)
    {
        var result = outer.Where(o => m.Get(o) is null).ToList();
        foreach (var o in outer)
        {
            if (m.Get(o) is { IsGeneric: true } to)
            {
                FreeTypeParams(to, result, 0);
            }
        }

        return result;
    }

    private static void FreeTypeParams(TypeSymbol t, List<TypeSymbol> into, int depth)
    {
        DeepSource.Check();
        if (depth > 6 || !t.IsGeneric)
        {
            return;
        }

        switch (t.Kind)
        {
            case TypeKind.TypeParameter:
                if (!into.Contains(t))
                {
                    into.Add(t);
                }

                return;
            case TypeKind.Conditional when t.ConditionalMapper is { } open:
                // without building the branches: they can name what the operands name and what the parameters now stand for
                FreeTypeParams(t.Operand!, into, depth + 1);
                FreeTypeParams(t.Index!, into, depth + 1);
                foreach (var x in open.To)
                {
                    FreeTypeParams(x, into, depth + 1);
                }

                return;
            case TypeKind.Object or TypeKind.Mapped:
                foreach (var o in t.OuterTypeParameters)
                {
                    if (!into.Contains(o))
                    {
                        into.Add(o);
                    }
                }

                return;
        }

        foreach (var x in t.Types)
        {
            FreeTypeParams(x, into, depth + 1);
        }

        foreach (var x in t.TypeArguments)
        {
            FreeTypeParams(x, into, depth + 1);
        }

        foreach (var x in new[] { t.Operand, t.Index, t.TrueType, t.FalseType })
        {
            if (x is not null)
            {
                FreeTypeParams(x, into, depth + 1);
            }
        }
    }

    private TypeMapper Compose(TypeMapper first, TypeMapper second)
    {
        var from = new List<TypeSymbol>(first.From);
        var to = first.To.Select(x => Substitute(x, second)).ToList();
        for (int i = 0; i < second.From.Count; i++)
        {
            if (!from.Contains(second.From[i]))
            {
                from.Add(second.From[i]);
                to.Add(second.To[i]);
            }
        }

        Charge(EntrySize * (long)from.Count);
        return new TypeMapper(from, to);
    }

    // ---------- deferred type evaluation ----------

    private TypeSymbol? EvaluateKeyOf(TypeSymbol t)
    {
        DeepSource.Check();
        if (t.Kind == TypeKind.Mapped && t.Mapped is { } mi)
        {
            return mi.NameType is null ? mi.Constraint : null; // keyof { [P in K]: X } is K
        }

        if (t.IsGeneric && (t.Kind is TypeKind.TypeParameter or TypeKind.IndexedAccess or TypeKind.Conditional or TypeKind.Mapped || (t.Kind == TypeKind.Tuple && t.TupleElements.Any(e => e.IsVariadic))))
        {
            return null;
        }

        switch (t.Kind)
        {
            case TypeKind.Any: return Union(String, Number, Symbol);
            case TypeKind.Unknown or TypeKind.Never: return Never;
            case TypeKind.Union:
                {
                    // keyof (A | B) = keyof A & keyof B
                    var parts = t.Types.Select(KeyOf).ToList();
                    return parts.Any(p => p.IsGeneric) ? null : Intersection(parts);
                }

            case TypeKind.Intersection:
                {
                    var parts = t.Types.Select(KeyOf).ToList();
                    return parts.Any(p => p.IsGeneric) ? null : Union(parts);
                }

            case TypeKind.String or TypeKind.StringLiteral or TypeKind.TemplateLiteral or TypeKind.Number or TypeKind.NumberLiteral or TypeKind.BooleanLiteral or TypeKind.BigInt or TypeKind.Symbol:
                return KeyOf(ApparentOrSelf(t));
            case TypeKind.Interface or TypeKind.Class or TypeKind.Object or TypeKind.Tuple or TypeKind.Enum or TypeKind.NonPrimitive:
                {
                    if (t.Kind == TypeKind.NonPrimitive)
                    {
                        return Never;
                    }

                    if (t.IsGeneric && t.Kind == TypeKind.Object && t.Origin is null)
                    {
                        // members may mention type parameters but their names are known
                    }

                    var keys = new List<TypeSymbol>();
                    foreach (var m in AllMembersOf(t).Values)
                    {
                        if (!m.IsPrivateName && m.Access == AccessLevel.Public && !m.Name.StartsWith("@@", StringComparison.Ordinal))
                        {
                            keys.Add(Literal(m.Name));
                        }
                    }

                    if (t.StringIndex is not null)
                    {
                        keys.Add(String);
                        keys.Add(Number);
                    }
                    else if (t.NumberIndex is not null || IsArrayReference(t) || t.Kind == TypeKind.Tuple)
                    {
                        keys.Add(Number);
                    }

                    return Union(keys);
                }
        }

        return null;
    }

    private TypeSymbol ApparentOrSelf(TypeSymbol t) => Apparent(t) ?? t;

    private TypeSymbol? EvaluateIndexedAccess(TypeSymbol obj, TypeSymbol index)
    {
        DeepSource.Check();
        // a conditional template answers for one key at a time: with many keys, or keys not yet known, it cannot be filled in for all of them at once
        if (obj.Kind == TypeKind.Mapped && obj.Mapped is { NameType: null } mapped && !(mapped.Template.Kind == TypeKind.Conditional && (index.IsGeneric || index.Kind == TypeKind.Union))
            && (ReferenceEquals(index, mapped.Constraint) || IsAssignable(index, mapped.Constraint)))
        {
            var value = Substitute(mapped.Template, new TypeMapper([mapped.Parameter], [index]));
            return mapped.OptionalModifier is "?" or "+?" ? Union(value, Undefined) : value;
        }

        if (obj.Kind == TypeKind.Any)
        {
            return obj.IsError ? Error : Any;
        }

        if (index.Kind == TypeKind.Union)
        {
            var parts = new List<TypeSymbol>();
            foreach (var i in index.Types)
            {
                var r = EvaluateIndexedAccess(obj, i);
                if (r is null)
                {
                    return null;
                }

                parts.Add(r);
            }

            return Union(parts);
        }

        if (obj.Kind == TypeKind.Union)
        {
            var parts = new List<TypeSymbol>();
            foreach (var o in obj.Types)
            {
                var r = EvaluateIndexedAccess(o, index);
                if (r is null)
                {
                    return null;
                }

                parts.Add(r);
            }

            return Union(parts);
        }

        if (index.IsGeneric || obj.Kind is TypeKind.TypeParameter or TypeKind.IndexedAccess or TypeKind.KeyOf or TypeKind.Conditional or TypeKind.Mapped || (obj.IsGeneric && obj.Kind is TypeKind.Intersection))
        {
            return null;
        }

        if (obj.Kind == TypeKind.Tuple)
        {
            if (index.Kind == TypeKind.StringLiteral && double.TryParse((string)index.Value!, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out double sd))
            {
                index = Literal(sd);
            }

            if (index.Kind == TypeKind.NumberLiteral && (double)index.Value! is var d && d >= 0 && d < obj.Types.Count && d == Math.Floor(d))
            {
                var e = obj.Types[(int)d];
                return obj.TupleElements[(int)d].IsOptional ? Union(e, Undefined) : e;
            }

            if (index.Kind is TypeKind.Number or TypeKind.NumberLiteral)
            {
                return ElementUnion(obj);
            }
        }

        // a tuple of known shape has a known length
        if (obj.Kind == TypeKind.Tuple && index is { Kind: TypeKind.StringLiteral, Value: "length" } && !obj.TupleElements.Any(e => e.IsRest || e.IsVariadic))
        {
            int least = obj.TupleElements.Count(e => !e.IsOptional);
            return Union(Enumerable.Range(least, obj.Types.Count - least + 1).Select(n => Literal((double)n)));
        }

        if (obj.Kind == TypeKind.Intersection && index.Kind is TypeKind.String or TypeKind.Number)
        {
            var values = obj.Types.Select(o => EvaluateIndexedAccess(o, index)).OfType<TypeSymbol>().ToList();
            return values.Count == 0 ? null : Intersection(values);
        }

        if (index.Kind is TypeKind.StringLiteral)
        {
            var p = FindProperty(obj, (string)index.Value!);
            return p is null ? null : (p.IsOptional ? Union(p.Type, Undefined) : p.Type);
        }

        if (index.Kind is TypeKind.NumberLiteral or TypeKind.Number)
        {
            if (IsArrayReference(obj))
            {
                return obj.TypeArguments[0];
            }

            var ap = ApparentOrSelf(obj);
            if (ap.NumberIndex is { } ni)
            {
                return ni.ValueType;
            }

            if (ap.StringIndex is { } si)
            {
                return si.ValueType;
            }

            if (index.Kind == TypeKind.NumberLiteral)
            {
                var p = FindProperty(obj, NumberText.Of((double)index.Value!));
                return p?.Type;
            }

            return null;
        }

        if (index.Kind is TypeKind.String or TypeKind.TemplateLiteral)
        {
            var ap = ApparentOrSelf(obj);
            return ap.StringIndex?.ValueType;
        }

        return null;
    }

    /// <summary>The result of a conditional type, or null while its operands are generic. Only the branch taken is built.</summary>
    private TypeSymbol? EvaluateConditional(TypeSymbol check, TypeSymbol ext, bool distributive, IReadOnlyList<TypeSymbol> infer,
        Func<TypeSymbol, TypeMapper?, TypeSymbol> whenTrue, Func<TypeSymbol> whenFalse)
    {
        DeepSource.Check();
        if (check.Kind == TypeKind.Never && distributive)
        {
            return Never;
        }

        // a method read off an interface carries only the interface's `this`, which leaves nothing to wait for
        bool waits = check.IsGeneric && !(check.Kind == TypeKind.Object && check.OuterTypeParameters.Count > 0 && check.OuterTypeParameters.All(p => p.IsThisType));
        if (waits || (ext.IsGeneric && MentionsOtherThan(ext, infer)))
        {
            return null;
        }

        if (check.Kind == TypeKind.Union && distributive)
        {
            // the check type became a union after substitution (`Exclude<keyof T, K>`): decide per member; a branch that is the
            // whole checked type stands for the member being tested
            var parts = new List<TypeSymbol>();
            foreach (var c in check.Types)
            {
                var part = EvaluateConditional(c, ext, false, infer, whenTrue, whenFalse)!;
                parts.Add(ReferenceEquals(part, check) ? c : part);
            }

            return Union(parts);
        }

        TypeMapper? inferred = null;
        var target = ext;
        if (infer.Count > 0)
        {
            var ctx = new InferenceContext(infer);
            InferFrom(check, ext, ctx);
            var to = new List<TypeSymbol>();
            for (int i = 0; i < infer.Count; i++)
            {
                // several places give a union, several parameters of functions an intersection
                to.Add(ctx.Candidates[i].Count > 0 ? Union(ctx.Candidates[i])
                    : ctx.Contra[i].Count > 0 ? Intersection(ctx.Contra[i])
                    : infer[i].Constraint ?? Unknown);
            }

            inferred = new TypeMapper(infer, to);
            target = Substitute(ext, inferred);
            for (int i = 0; i < infer.Count; i++)
            {
                if (infer[i].Constraint is { } bound && !IsAssignable(to[i], Substitute(bound, inferred)))
                {
                    return whenFalse();
                }
            }
        }

        if (check.Kind == TypeKind.Any && ext.Kind is not (TypeKind.Any or TypeKind.Unknown))
        {
            return Union(whenTrue(check, inferred), whenFalse());
        }

        return IsAssignable(check, target) ? whenTrue(check, inferred) : whenFalse();
    }

    /// <summary>Whether a generic type depends on a type parameter that is not in <paramref name="own"/>.</summary>
    private static bool MentionsOtherThan(TypeSymbol t, IReadOnlyList<TypeSymbol> own)
    {
        if (own.Count == 0)
        {
            return true;
        }

        var found = new List<TypeSymbol>();
        FreeTypeParams(t, found, 0);
        return found.Any(p => !own.Contains(p));
    }

    /// <summary>The names of the public properties a type declares, in declaration order.</summary>
    private static List<string> DeclaredNames(TypeSymbol t)
    {
        var parts = t.Kind == TypeKind.Intersection ? t.Types : [t];
        return parts.Where(p => p.Kind is TypeKind.Object or TypeKind.Interface or TypeKind.Class)
            .SelectMany(p => AllMembers(p).Values)
            .Where(m => !m.IsPrivateName && m.Access == AccessLevel.Public && !m.Name.StartsWith("@@", StringComparison.Ordinal))
            .Select(m => m.Name).Distinct().ToList();
    }

    private TypeSymbol? EvaluateMapped(MappedInfo info, IReadOnlyList<TypeSymbol> outer)
    {
        var constraint = info.Constraint;
        if (constraint.IsGeneric)
        {
            return null;
        }

        // the properties to carry over are not all known yet
        if (info.Source is { IsGeneric: true, Kind: TypeKind.Intersection })
        {
            return null;
        }

        var keys = Constituents(constraint);
        bool remap = info.NameType is not null;

        // `keyof` a type with an index signature is just `string`, but mapping over that type keeps its declared properties too
        if (info.Source is { Kind: TypeKind.Object or TypeKind.Interface or TypeKind.Class or TypeKind.Intersection } over
            && keys.Any(k => k.Kind == TypeKind.String))
        {
            keys = [.. DeclaredNames(over).Select(n => Literal(n)), .. keys];
        }

        // homomorphic over an array or tuple: map the elements
        if (!remap && info.Source is { } src && !src.IsGeneric)
        {
            if (IsArrayReference(src))
            {
                var elem = Substitute(info.Template, new TypeMapper([info.Parameter], [Number]));
                bool ro = info.ReadonlyModifier is "readonly" or "+readonly" || (info.ReadonlyModifier is null && IsReadonlyArrayReference(src));
                return ro ? ReadonlyArrayOf(elem) : ArrayOf(elem);
            }

            if (src.Kind == TypeKind.Tuple)
            {
                var elems = new List<TypeSymbol>();
                var infos = new List<TupleElementInfo>();
                for (int i = 0; i < src.Types.Count; i++)
                {
                    elems.Add(Substitute(info.Template, new TypeMapper([info.Parameter], [Literal(i.ToString(System.Globalization.CultureInfo.InvariantCulture))])));
                    var e = src.TupleElements[i];
                    infos.Add(info.OptionalModifier switch { "?" or "+?" => e with { IsOptional = true }, "-?" => e with { IsOptional = false }, _ => e });
                }

                return Tuple(elems, infos, info.ReadonlyModifier is "readonly" or "+readonly" || (info.ReadonlyModifier is null && src.IsReadonlyTuple));
            }
        }

        var named = new Dictionary<string, (TypeSymbol Key, List<TypeSymbol> From)>();
        var order = new List<string>();
        var stringKeys = new List<TypeSymbol>();
        var numberKeys = new List<TypeSymbol>();
        bool AddName(TypeSymbol name, TypeSymbol key)
        {
            DeepSource.Check();
            switch (name.Kind)
            {
                case TypeKind.StringLiteral or TypeKind.NumberLiteral or TypeKind.EnumMember:
                    {
                        string? text = LiteralText(name);
                        if (text is null)
                        {
                            return false;
                        }

                        if (!named.TryGetValue(text, out var entry))
                        {
                            named[text] = entry = (key, []);
                            order.Add(text);
                        }

                        entry.From.Add(key);
                        return true;
                    }

                case TypeKind.String or TypeKind.TemplateLiteral: stringKeys.Add(key); return true;
                case TypeKind.Number: numberKeys.Add(key); return true;
                case TypeKind.Symbol or TypeKind.Never: return true;
                case TypeKind.Intersection:
                    {
                        // `string & {}` is any string; a branded literal keeps its name
                        var literal = name.Types.FirstOrDefault(x => x.IsLiteral);
                        var basic = literal ?? name.Types.FirstOrDefault(x => x.Kind is TypeKind.String or TypeKind.Number or TypeKind.TemplateLiteral);
                        return basic is not null && AddName(basic, key);
                    }

                default: return false;
            }
        }

        foreach (var k in keys)
        {
            if (!remap)
            {
                if (!AddName(k, k))
                {
                    return null;
                }

                continue;
            }

            var name = Substitute(info.NameType!, new TypeMapper([info.Parameter], [k]));
            if (name.IsGeneric)
            {
                return null;
            }

            foreach (var n in Constituents(name))
            {
                if (!AddName(n, k))
                {
                    return null;
                }
            }
        }

        // a type mapped over another's keys lists them in the order that one declares them
        if (info.Source is { IsGeneric: false, Kind: TypeKind.Object or TypeKind.Interface or TypeKind.Class } shape)
        {
            var declared = AllMembers(shape).Keys.Select((k, i) => (k, i)).ToDictionary(x => x.k, x => x.i);
            order = order.OrderBy(n => LiteralText(named[n].Key) is { } k && declared.TryGetValue(k, out int i) ? i : int.MaxValue).ToList();
        }

        bool readonlyIndex = info.ReadonlyModifier is "readonly" or "+readonly";
        var members = new List<MemberSymbol>();
        foreach (var name in order)
        {
            var (key, from) = named[name];
            // modifiers come from the property the key was read from, under its old name
            var srcProp = info.Source is { } s2 && (!s2.IsGeneric || s2.Kind is TypeKind.Object or TypeKind.Interface or TypeKind.Class or TypeKind.Intersection) && LiteralText(key) is { } old ? FindProperty(s2, old) : null;
            var tmpl = info.Template;
            bool optional = info.OptionalModifier switch { "?" or "+?" => true, "-?" => false, _ => srcProp?.IsOptional ?? false };
            bool isReadonly = info.ReadonlyModifier switch { "readonly" or "+readonly" => true, "-readonly" => false, _ => srcProp?.IsReadonly ?? false };
            var member = new MemberSymbol(Universe, name, () =>
            {
                var ty = from.Count == 1
                    ? Substitute(tmpl, new TypeMapper([info.Parameter], [from[0]]))
                    : Union(from.Select(f => Substitute(tmpl, new TypeMapper([info.Parameter], [f]))));
                if (info.OptionalModifier is "-?" && ty.Kind == TypeKind.Union)
                {
                    ty = Union(ty.Types.Where(x => x.Kind != TypeKind.Undefined));
                }

                return ty;
            })
            {
                IsOptional = optional,
                IsReadonly = isReadonly,
                Kind = MemberKind.Property,
                Doc = srcProp?.Doc ?? DocInfo.Empty,
                Span = srcProp?.Span ?? default,
                Owner = srcProp?.Owner,
                Access = srcProp?.Access ?? AccessLevel.Public,
                OnCircular = () => Error,
            };
            members.Add(member);
        }

        IndexInfo? Index(TypeSymbol keyType, List<TypeSymbol> from) => from.Count == 0
            ? null
            : new IndexInfo(keyType, Union(from.Select(f => Substitute(info.Template, new TypeMapper([info.Parameter], [f])))), readonlyIndex);

        return NewObject(members, [], [], Index(String, stringKeys), Index(Number, numberKeys), outer);
    }

    // ---------- property lookup ----------

    /// <summary>Members visible on an object-like type including its inherited ones.</summary>
    internal IReadOnlyDictionary<string, MemberSymbol> AllMembersOf(TypeSymbol t)
    {
        var a = Apparent(t) ?? t;
        return AllMembers(a);
    }

    /// <summary>Object type that supplies members for a value of type <paramref name="t"/> (primitives use their global interface).</summary>
    public TypeSymbol? Apparent(TypeSymbol t)
    {
        DeepSource.Check();
        switch (t.Kind)
        {
            case TypeKind.String or TypeKind.StringLiteral or TypeKind.TemplateLiteral: return GlobalType("String");
            case TypeKind.Number or TypeKind.NumberLiteral: return GlobalType("Number");
            case TypeKind.BooleanLiteral: return GlobalType("Boolean");
            case TypeKind.BigInt or TypeKind.BigIntLiteral: return GlobalType("BigInt");
            case TypeKind.Symbol: return GlobalType("Symbol");
            case TypeKind.EnumMember: return t.Value is string ? GlobalType("String") : GlobalType("Number");
            case TypeKind.Enum: return t.Types.Count > 0 && t.Types[0].Value is string ? GlobalType("String") : GlobalType("Number");
            case TypeKind.Union when ReferenceEquals(t, Boolean): return GlobalType("Boolean");
            case TypeKind.Tuple:
                {
                    var el = ElementUnion(t);
                    return t.IsReadonlyTuple ? ReadonlyArrayOf(el) : ArrayOf(el);
                }

            case TypeKind.TypeParameter: return t.Constraint is { } c ? Apparent(c) ?? c : EmptyObject;
            case TypeKind.KeyOf: return GlobalType("String");
            case TypeKind.IndexedAccess or TypeKind.Conditional:
                {
                    var bc = BaseConstraint(t);
                    return bc is null ? EmptyObject : Apparent(bc) ?? bc;
                }

            case TypeKind.Unknown or TypeKind.Void or TypeKind.Undefined or TypeKind.Null or TypeKind.Never: return null;
            case TypeKind.NonPrimitive: return EmptyObject;
        }

        return t;
    }

    // type parameters whose constraints name each other through a union lead back here for ever
    private const int PropertyNestingLimit = 100;

    private int _propertyNesting;

    /// <summary>Property of a type (own, inherited, via apparent type, or union/intersection combination); no access checks.</summary>
    public MemberSymbol? FindProperty(TypeSymbol t, string name)
    {
        DeepSource.Check();
        // giving up on one branch is not enough: with several constraints at each step the branches double at every level
        if (_propertyNesting >= PropertyNestingLimit)
        {
            throw new TypeLimitException("TS2589", "Type instantiation is excessively deep and possibly infinite.");
        }

        _propertyNesting++;
        try
        {
            return FindPropertyCore(t, name);
        }
        finally
        {
            _propertyNesting--;
        }
    }

    private MemberSymbol? FindPropertyCore(TypeSymbol t, string name)
    {
        switch (t.Kind)
        {
            case TypeKind.Union:
                {
                    var found = new List<MemberSymbol>();
                    foreach (var m in t.Types)
                    {
                        var p = FindProperty(m, name);
                        if (p is null)
                        {
                            return null;
                        }

                        found.Add(p);
                    }

                    if (found.Count == 1)
                    {
                        return found[0];
                    }

                    var types = found.Select(f => f.IsOptional ? Union(f.Type, Undefined) : f.Type).ToList();
                    return new MemberSymbol(name, Union(types)) { IsReadonly = found.Any(f => f.IsReadonly), IsOptional = false, Kind = MemberKind.Property, Doc = found[0].Doc, Span = found[0].Span, Owner = found[0].Owner, Access = found.Max(f => f.Access) };
                }

            case TypeKind.Intersection:
                {
                    var found = t.Types.Select(m => FindProperty(m, name)).Where(p => p is not null).Select(p => p!).ToList();
                    if (found.Count == 0)
                    {
                        return null;
                    }

                    if (found.Count == 1)
                    {
                        return found[0];
                    }

                    return new MemberSymbol(name, Intersection(found.Select(f => f.Type))) { IsReadonly = found.All(f => f.IsReadonly), IsOptional = found.All(f => f.IsOptional), Kind = MemberKind.Property, Doc = found[0].Doc, Span = found[0].Span, Owner = found[0].Owner };
                }

            case TypeKind.Any:
                return null;
        }

        var ap = Apparent(t);
        if (ap is null)
        {
            return null;
        }

        if (ap.Kind is TypeKind.Union or TypeKind.Intersection)
        {
            return FindProperty(ap, name);
        }

        if (AllMembers(ap).TryGetValue(name, out var mem))
        {
            return mem;
        }

        if (ap.Kind == TypeKind.Tuple)
        {
            return null;
        }

        if (name == "length" && t.Kind == TypeKind.Tuple)
        {
            return null;
        }

        if (ap.StringIndex is { } si)
        {
            return new MemberSymbol(name, si.ValueType) { IsReadonly = si.IsReadonly, Kind = MemberKind.Property };
        }

        if (ap.NumberIndex is { } ni && name.Length > 0 && name.All(char.IsAsciiDigit))
        {
            return new MemberSymbol(name, ni.ValueType) { IsReadonly = ni.IsReadonly, Kind = MemberKind.Property };
        }

        // every object has the members of Object; every callable has those of Function
        if ((ap.CallSignatures.Count > 0 || ap.ConstructSignatures.Count > 0) && GlobalType("Function") is { } fn && !ReferenceEquals(fn, ap) && AllMembers(fn).TryGetValue(name, out var fm))
        {
            return fm;
        }

        if (ap.Kind is TypeKind.Object or TypeKind.Interface or TypeKind.Class && GlobalType("Object") is { } ob && !ReferenceEquals(ob, ap) && AllMembers(ob).TryGetValue(name, out var om))
        {
            return om;
        }

        return null;
    }

    /// <summary>`this`-type instantiation: members declared with `this` types see the receiver.</summary>
    internal TypeSymbol MemberTypeFor(MemberSymbol m, TypeSymbol receiver)
    {
        var ty = m.Type;
        if (m.Owner is { UsesThisType: true } owner && ty.IsGeneric)
        {
            var self = owner.Declaration;
            var thisTp = self.BaseTypesRaw.Count >= 0 ? self.ThisParameter : null;
            if (thisTp is not null)
            {
                return Substitute(ty, new TypeMapper([thisTp], [receiver]));
            }
        }

        return ty;
    }

    // kept on the declaration, so that the two live exactly as long as each other
    internal TypeSymbol ThisParamOf(TypeSymbol decl)
    {
        if (decl.ThisParameter is not { } tp)
        {
            tp = NewTypeParameter("this", isThis: true);
            tp.Constraint = decl;
            decl.ThisParameter = tp;
        }

        return tp;
    }
}
