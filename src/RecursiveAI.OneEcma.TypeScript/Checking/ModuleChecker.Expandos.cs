using RecursiveAI.OneEcma.TypeScript.Syntax;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Checking;

/// <summary>
/// Properties given to a function by assignment: after <c>function f() {}</c> or <c>const f = () => 0</c>, a statement <c>f.count = 0</c> in the
/// same scope declares <c>count</c> on <c>f</c>.
/// </summary>
internal sealed partial class ModuleChecker
{
    private List<MemberSymbol> ExpandoMembers(string function, Ctx ctx)
    {
        var members = new List<MemberSymbol>();
        if (ctx.Scope.Statements is not { } statements)
        {
            return members;
        }

        ctx.Scope.Expandos ??= Assignments(statements).ToLookup(a => a.Function, a => (a.Property, a.Value), StringComparer.Ordinal);
        foreach (var property in ctx.Scope.Expandos[function].GroupBy(a => a.Property, a => a.Value, StringComparer.Ordinal))
        {
            var values = property.ToList();
            var member = new MemberSymbol(Session.Universe, property.Key,
                () => Run(ctx with { Flow = Flow.Empty() }, () => Store.Union(values.Select(v => Store.Widen(CheckExpr(v, null))).ToList())))
            {
                Kind = MemberKind.Property,
                Span = values[0].Span,
                // `f.next = f.next + 1` asks for itself
                OnCircular = () => Store.Any,
            };
            members.Add(member);
        }

        return members;
    }

    private TypeSymbol WithExpandos(TypeSymbol type, string name, Ctx ctx)
    {
        if (type.Kind != TypeKind.Object || type.CallSignatures.Count == 0 || ExpandoMembers(name, ctx) is not { Count: > 0 } members)
        {
            return type;
        }

        return Store.NewObject(members, type.CallSignatures, type.ConstructSignatures, null, null, ctx.Scope.TypeParamsInScope);
    }

    /// <summary>What a function with properties is while its body, which reads them, is still being checked.</summary>
    private TypeSymbol? ExpandoHolder(string name, Ctx ctx)
    {
        if (ExpandoMembers(name, ctx) is not { Count: > 0 } members)
        {
            return null;
        }

        var rest = new ParameterSymbol("args", Store.ArrayOf(Store.Any), false, true);
        return Store.NewObject(members, [new SignatureSymbol { Parameters = [rest], ReturnType = Store.Any }], [], null, null, ctx.Scope.TypeParamsInScope);
    }

    private static IEnumerable<(string Function, string Property, Expression Value)> Assignments(IReadOnlyList<Statement> statements)
    {
        // a stack, not recursion: blocks nest as deep as the source does
        var pending = new Stack<Node>(statements.Reverse());
        while (pending.TryPop(out var node))
        {
            if (node is ExpressionStatement
                {
                    Expression: AssignmentExpression { Operator: "=", Left: MemberExpression { IsOptional: false, Object: Identifier function, Property: Identifier property } } assignment,
                })
            {
                yield return (function.Name, property.Name, assignment.Right);
            }
            else if (node is Statement and not (FunctionDeclaration or ClassDeclaration or NamespaceDeclaration or ExpressionStatement) || node is SwitchCase or CatchClause)
            {
                var children = new List<Node>();
                SyntaxWalk.ForEachChild(node, children.Add);
                for (int i = children.Count - 1; i >= 0; i--)
                {
                    pending.Push(children[i]);
                }
            }
        }
    }
}
