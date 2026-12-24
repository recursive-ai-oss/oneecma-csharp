using RecursiveAI.OneEcma.TypeScript.Syntax;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Checking;

internal sealed partial class ModuleChecker
{
    /// <summary>
    /// A <c>switch</c> over string or number literals on a name (a string, a number or a union of literals) or on a property
    /// that tells a union's members apart. What each case leaves is looked up instead of filtering the whole union once per
    /// case, which takes time with the square of the cases. The results are those of narrowing by <c>===</c> case by case.
    /// </summary>
    private sealed class LiteralSwitch
    {
        private readonly ModuleChecker _checker;
        private readonly Flow _start;
        private readonly Expression _subject;
        private readonly Expression? _object;

        /// <summary>The members of the discriminant's type, or null for plain <c>string</c> or <c>number</c>.</summary>
        private readonly Dictionary<TypeSymbol, List<TypeSymbol>>? _byLiteral;

        private readonly TypeSymbol _type;

        private LiteralSwitch(ModuleChecker checker, Flow start, Expression subject, Expression? obj, TypeSymbol type, Dictionary<TypeSymbol, List<TypeSymbol>>? byLiteral)
        {
            _checker = checker;
            _start = start;
            _subject = subject;
            _object = obj;
            _type = type;
            _byLiteral = byLiteral;
        }

        private TypeStore Store => _checker.Store;

        private static bool IsLiteral(TypeSymbol t) => t.Kind is TypeKind.StringLiteral or TypeKind.NumberLiteral;

        /// <summary>Null when the switch is of another shape and each case has to be narrowed by itself.</summary>
        public static LiteralSwitch? TryCreate(ModuleChecker checker, SwitchStatement sw, Flow start)
        {
            if (sw.Cases.Any(c => c.Test is not (null or LiteralExpression { Kind: LiteralKind.String or LiteralKind.Number })))
            {
                return null;
            }

            var subject = Unparen(sw.Discriminant);
            var obj = subject is MemberExpression { IsOptional: false, Property: Identifier, Object: Identifier o } ? o : null;
            if ((subject is not Identifier && obj is null) || checker.RefKey(subject) is null
                || checker.AliasSym(obj ?? subject) is { SourceObject: not null })
            {
                return null;
            }

            var store = checker.Store;
            var type = checker.TypeUnder(start, subject);
            if (obj is null)
            {
                if (type.Kind is TypeKind.String or TypeKind.Number)
                {
                    return new(checker, start, subject, null, type, null);
                }

                if (type.Kind != TypeKind.Union || !type.Types.All(IsLiteral))
                {
                    return null;
                }

                var members = new Dictionary<TypeSymbol, List<TypeSymbol>>(ReferenceEqualityComparer.Instance);
                foreach (var t in type.Types)
                {
                    members.TryAdd(store.Regular(t), [t]);
                }

                return new(checker, start, subject, null, type, members);
            }

            var whole = checker.TypeUnder(start, obj);
            if (whole.Kind != TypeKind.Union || type.Kind != TypeKind.Union || !type.Types.All(IsLiteral))
            {
                return null;
            }

            string name = ((Identifier)((MemberExpression)subject).Property).Name;
            var objects = new Dictionary<TypeSymbol, List<TypeSymbol>>(ReferenceEqualityComparer.Instance);
            foreach (var c in store.Constituents(whole))
            {
                if (store.FindProperty(c, name) is not { IsOptional: false } p || !IsLiteral(p.Type))
                {
                    return null;
                }

                var key = store.Regular(p.Type);
                if (!objects.TryGetValue(key, out var list))
                {
                    objects[key] = list = [];
                }

                list.Add(c);
            }

            return new(checker, start, subject, obj, type, objects);
        }

        private TypeSymbol LiteralOf(Expression test) => test is LiteralExpression { Kind: LiteralKind.Number } n
            ? Store.Literal(n.Number)
            : Store.Literal(((LiteralExpression)test).Value);

        /// <summary>Whether the discriminant can be this literal, so that comparing the two is no error.</summary>
        public bool Covers(Expression test)
        {
            var literal = LiteralOf(test);
            return _byLiteral?.ContainsKey(literal) ?? (literal.Kind == TypeKind.StringLiteral) == (_type.Kind == TypeKind.String);
        }

        /// <summary>What holds where one of these cases matched.</summary>
        public Flow Matching(List<Expression> tests)
        {
            var literals = tests.Select(LiteralOf).Distinct().ToList();
            if (_byLiteral is null)
            {
                return _checker.WithNarrowed(_start, _subject, Store.Union(literals));
            }

            var found = literals.Where(_byLiteral.ContainsKey).ToList();
            if (_object is null)
            {
                return _checker.WithNarrowed(_start, _subject, Store.Union(found.Select(l => _byLiteral[l][0])));
            }

            var flow = _checker.WithNarrowed(_start, _subject, Store.Union(found));
            return _checker.WithNarrowed(flow, _object, Store.Union(found.SelectMany(l => _byLiteral[l])));
        }

        /// <summary>What holds where none of these cases matched.</summary>
        public Flow Excluding(List<Expression> tests)
        {
            if (tests.Count == 0)
            {
                return _start.Clone();
            }

            if (_byLiteral is null)
            {
                return _checker.WithNarrowed(_start, _subject, _type);
            }

            var excluded = new HashSet<TypeSymbol>(tests.Select(LiteralOf), ReferenceEqualityComparer.Instance);
            var flow = _checker.WithNarrowed(_start, _subject, Store.Union(_type.Types.Where(t => !excluded.Contains(Store.Regular(t)))));
            return _object is null
                ? flow
                : _checker.WithNarrowed(flow, _object, Store.Union(Store.Constituents(_checker.TypeUnder(_start, _object))
                    .Where(c => !excluded.Contains(Store.Regular(Store.FindProperty(c, ((Identifier)((MemberExpression)_subject).Property).Name)!.Type)))));
        }
    }
}
