using System.Globalization;
using RecursiveAI.OneEcma.TypeScript.Syntax;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Checking;

/// <summary>Property names written as <c>[expression]</c>.</summary>
internal sealed partial class ModuleChecker
{
    private const string DynamicNamePrefix = "@@dynamic:";

    private static bool IsDynamicName(string name) => name.StartsWith(DynamicNamePrefix, StringComparison.Ordinal);

    /// <summary>
    /// The name a property is declared or looked up under. A computed name the compiler cannot know gets a name of its own that no reference can spell, so
    /// the member's body is still checked.
    /// </summary>
    private string? PropertyKeyName(Node name)
    {
        if (name is not ComputedPropertyName computed)
        {
            return LiteralKeyName(name);
        }

        return ConstantKeyName(computed.Expression) ?? DynamicNamePrefix + computed.Span.Start.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>The name an index expression always produces: a literal, a well-known or <c>const</c> symbol, or a value of a literal type.</summary>
    private string? ConstantKeyName(Expression e)
    {
        DeepSource.Check();
        switch (Unparen(e))
        {
            case MemberExpression { Object: Identifier { Name: "Symbol" }, Property: Identifier well }:
                return "@@" + well.Name;
            case TemplateExpression { Expressions.Count: 0 } template:
                return template.Quasis.Count > 0 ? template.Quasis[0].Cooked : "";
            case Identifier id when CurrentScope.LookupValue(id.Name)?.Resolved() is { IsConst: true } constant && IsSymbolConstant(constant):
                return "@@symbol:" + constant.Id.ToString(CultureInfo.InvariantCulture);
            case Identifier or MemberExpression or LiteralExpression:
                var type = Speculate(() => CheckExpr(e, null));
                return type.Kind switch
                {
                    TypeKind.StringLiteral => (string)type.Value!,
                    TypeKind.NumberLiteral => NumberText.Of((double)type.Value!),
                    TypeKind.EnumMember when type.Value is string text => text,
                    TypeKind.EnumMember when type.Value is double number => NumberText.Of(number),
                    _ => null,
                };
            default:
                return null;
        }
    }

    private static bool IsSymbolConstant(Sym sym) =>
        sym.Decl is VariableDeclarator { Type: TypeOperator { Operator: "unique" } }
            or VariableDeclarator { Initializer: CallExpression { Callee: Identifier { Name: "Symbol" } or MemberExpression { Object: Identifier { Name: "Symbol" } } } };

    private static string? LiteralKeyName(Node name) => name switch
    {
        Identifier i => i.Name,
        LiteralExpression { Kind: LiteralKind.String } s => s.Value,
        LiteralExpression { Kind: LiteralKind.Number } n => n.Raw,
        PrivateIdentifier p => "#" + p.Name,
        _ => null,
    };
}
