using System.Diagnostics.CodeAnalysis;

namespace RecursiveAI.OneEcma.TypeScript.Syntax;

/// <summary>Generic traversal of the syntax tree.</summary>
[Experimental("OETS_SYNTAX")]
public static class SyntaxWalk
{
    /// <summary>Calls <paramref name="visit"/> once for each direct child node of <paramref name="node"/>, in declaration order of the node's properties. It does not recurse.</summary>
    public static void ForEachChild(Node node, Action<Node> visit)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(visit);
        switch (node)
        {
            case Decorator n:
                One(n.Expression, visit);
                All(n.Arguments, visit);
                break;
            case SourceFileNode n:
                All(n.Statements, visit);
                break;
            case ComputedPropertyName n:
                One(n.Expression, visit);
                break;
            case QualifiedName n:
                One(n.Left, visit);
                One(n.Right, visit);
                break;
            case ObjectBindingPattern n:
                All(n.Elements, visit);
                break;
            case ArrayBindingPattern n:
                All(n.Elements, visit);
                break;
            case BindingElement n:
                One(n.PropertyName, visit);
                One(n.Name, visit);
                One(n.Initializer, visit);
                break;
            case Parameter n:
                All(n.Decorators, visit);
                One(n.Name, visit);
                One(n.Type, visit);
                One(n.Initializer, visit);
                break;
            case TypeParameter n:
                One(n.Name, visit);
                One(n.Constraint, visit);
                One(n.Default, visit);
                break;
            case TemplateExpression n:
                All(n.Expressions, visit);
                break;
            case TaggedTemplateExpression n:
                One(n.Tag, visit);
                All(n.TypeArguments, visit);
                One(n.Template, visit);
                break;
            case ArrayLiteral n:
                All(n.Elements, visit);
                break;
            case ObjectLiteral n:
                All(n.Properties, visit);
                break;
            case PropertyAssignment n:
                All(n.Decorators, visit);
                One(n.Name, visit);
                One(n.Value, visit);
                break;
            case ShorthandProperty n:
                One(n.Name, visit);
                One(n.Initializer, visit);
                break;
            case SpreadElement n:
                One(n.Expression, visit);
                break;
            case FunctionExpression n:
                One(n.Name, visit);
                All(n.TypeParameters, visit);
                All(n.Parameters, visit);
                One(n.ReturnType, visit);
                One(n.Body, visit);
                break;
            case ArrowFunction n:
                All(n.TypeParameters, visit);
                All(n.Parameters, visit);
                One(n.ReturnType, visit);
                One(n.Body, visit);
                break;
            case HeritageClause n:
                One(n.Expression, visit);
                All(n.TypeArguments, visit);
                break;
            case ClassExpression n:
                One(n.Name, visit);
                All(n.TypeParameters, visit);
                One(n.Extends, visit);
                All(n.Implements, visit);
                All(n.Members, visit);
                All(n.Decorators, visit);
                break;
            case UnaryExpression n:
                One(n.Operand, visit);
                break;
            case UpdateExpression n:
                One(n.Operand, visit);
                break;
            case BinaryExpression n:
                One(n.Left, visit);
                One(n.Right, visit);
                break;
            case AssignmentExpression n:
                One(n.Left, visit);
                One(n.Right, visit);
                break;
            case ConditionalExpression n:
                One(n.Test, visit);
                One(n.Consequent, visit);
                One(n.Alternate, visit);
                break;
            case CallExpression n:
                One(n.Callee, visit);
                All(n.TypeArguments, visit);
                All(n.Arguments, visit);
                break;
            case NewExpression n:
                One(n.Callee, visit);
                All(n.TypeArguments, visit);
                All(n.Arguments, visit);
                break;
            case MemberExpression n:
                One(n.Object, visit);
                One(n.Property, visit);
                break;
            case ElementAccessExpression n:
                One(n.Object, visit);
                One(n.Index, visit);
                break;
            case SequenceExpression n:
                All(n.Expressions, visit);
                break;
            case YieldExpression n:
                One(n.Argument, visit);
                break;
            case AwaitExpression n:
                One(n.Argument, visit);
                break;
            case ImportCall n:
                One(n.Argument, visit);
                One(n.Options, visit);
                break;
            case ParenthesizedExpression n:
                One(n.Expression, visit);
                break;
            case AsExpression n:
                One(n.Expression, visit);
                One(n.Type, visit);
                break;
            case SatisfiesExpression n:
                One(n.Expression, visit);
                One(n.Type, visit);
                break;
            case NonNullExpression n:
                One(n.Expression, visit);
                break;
            case TypeAssertionExpression n:
                One(n.Type, visit);
                One(n.Expression, visit);
                break;
            case InstantiationExpression n:
                One(n.Expression, visit);
                All(n.TypeArguments, visit);
                break;
            case TypeReferenceType n:
                One(n.Name, visit);
                All(n.TypeArguments, visit);
                break;
            case LiteralType n:
                One(n.Literal, visit);
                break;
            case ArrayType n:
                One(n.ElementType, visit);
                break;
            case TupleElement n:
                One(n.Label, visit);
                One(n.Type, visit);
                break;
            case TupleType n:
                All(n.Elements, visit);
                break;
            case UnionType n:
                All(n.Types, visit);
                break;
            case IntersectionType n:
                All(n.Types, visit);
                break;
            case ParenthesizedType n:
                One(n.Type, visit);
                break;
            case FunctionType n:
                All(n.TypeParameters, visit);
                All(n.Parameters, visit);
                One(n.ReturnType, visit);
                break;
            case TypeLiteral n:
                All(n.Members, visit);
                break;
            case TypeQuery n:
                One(n.Name, visit);
                All(n.TypeArguments, visit);
                break;
            case TypeOperator n:
                One(n.Type, visit);
                break;
            case IndexedAccessType n:
                One(n.ObjectType, visit);
                One(n.IndexType, visit);
                break;
            case ConditionalType n:
                One(n.CheckType, visit);
                One(n.ExtendsType, visit);
                One(n.TrueType, visit);
                One(n.FalseType, visit);
                break;
            case InferType n:
                One(n.TypeParameter, visit);
                break;
            case MappedType n:
                One(n.Parameter, visit);
                One(n.NameType, visit);
                One(n.Type, visit);
                break;
            case TemplateLiteralType n:
                All(n.Types, visit);
                break;
            case TypePredicate n:
                One(n.ParameterName, visit);
                One(n.Type, visit);
                break;
            case ImportType n:
                One(n.Qualifier, visit);
                All(n.TypeArguments, visit);
                break;
            case PropertySignature n:
                All(n.Decorators, visit);
                One(n.Name, visit);
                One(n.Type, visit);
                break;
            case MethodSignature n:
                All(n.Decorators, visit);
                One(n.Name, visit);
                All(n.TypeParameters, visit);
                All(n.Parameters, visit);
                One(n.ReturnType, visit);
                break;
            case CallSignature n:
                All(n.Decorators, visit);
                All(n.TypeParameters, visit);
                All(n.Parameters, visit);
                One(n.ReturnType, visit);
                break;
            case IndexSignature n:
                All(n.Decorators, visit);
                All(n.Parameters, visit);
                One(n.Type, visit);
                break;
            case PropertyDeclaration n:
                All(n.Decorators, visit);
                One(n.Name, visit);
                One(n.Type, visit);
                One(n.Initializer, visit);
                break;
            case MethodDeclaration n:
                All(n.Decorators, visit);
                One(n.Name, visit);
                All(n.TypeParameters, visit);
                All(n.Parameters, visit);
                One(n.ReturnType, visit);
                One(n.Body, visit);
                break;
            case AccessorDeclaration n:
                All(n.Decorators, visit);
                One(n.Name, visit);
                All(n.Parameters, visit);
                One(n.ReturnType, visit);
                One(n.Body, visit);
                break;
            case ConstructorDeclaration n:
                All(n.Decorators, visit);
                All(n.Parameters, visit);
                One(n.Body, visit);
                break;
            case StaticBlock n:
                All(n.Decorators, visit);
                One(n.Body, visit);
                break;
            case Block n:
                All(n.Statements, visit);
                break;
            case ExpressionStatement n:
                One(n.Expression, visit);
                break;
            case VariableDeclarator n:
                One(n.Name, visit);
                One(n.Type, visit);
                One(n.Initializer, visit);
                break;
            case VariableDeclarationList n:
                All(n.Declarations, visit);
                break;
            case VariableStatement n:
                All(n.Decorators, visit);
                One(n.List, visit);
                break;
            case FunctionDeclaration n:
                All(n.Decorators, visit);
                One(n.Name, visit);
                All(n.TypeParameters, visit);
                All(n.Parameters, visit);
                One(n.ReturnType, visit);
                One(n.Body, visit);
                break;
            case ClassDeclaration n:
                All(n.Decorators, visit);
                One(n.Name, visit);
                All(n.TypeParameters, visit);
                One(n.Extends, visit);
                All(n.Implements, visit);
                All(n.Members, visit);
                break;
            case InterfaceDeclaration n:
                All(n.Decorators, visit);
                One(n.Name, visit);
                All(n.TypeParameters, visit);
                All(n.Extends, visit);
                All(n.Members, visit);
                break;
            case TypeAliasDeclaration n:
                All(n.Decorators, visit);
                One(n.Name, visit);
                All(n.TypeParameters, visit);
                One(n.Type, visit);
                break;
            case EnumMember n:
                One(n.Name, visit);
                One(n.Initializer, visit);
                break;
            case EnumDeclaration n:
                All(n.Decorators, visit);
                One(n.Name, visit);
                All(n.Members, visit);
                break;
            case NamespaceDeclaration n:
                All(n.Decorators, visit);
                One(n.Name, visit);
                One(n.ModuleName, visit);
                All(n.Body ?? [], visit);
                break;
            case ImportAliasDeclaration n:
                All(n.Decorators, visit);
                One(n.Name, visit);
                One(n.Reference, visit);
                One(n.ModuleSpecifier, visit);
                break;
            case ExportAssignment n:
                One(n.Expression, visit);
                break;
            case NamespaceExportDeclaration n:
                One(n.Name, visit);
                break;
            case IfStatement n:
                One(n.Test, visit);
                One(n.Consequent, visit);
                One(n.Alternate, visit);
                break;
            case ForStatement n:
                One(n.Init, visit);
                One(n.Test, visit);
                One(n.Update, visit);
                One(n.Body, visit);
                break;
            case ForInStatement n:
                One(n.Left, visit);
                One(n.Right, visit);
                One(n.Body, visit);
                break;
            case ForOfStatement n:
                One(n.Left, visit);
                One(n.Right, visit);
                One(n.Body, visit);
                break;
            case WhileStatement n:
                One(n.Test, visit);
                One(n.Body, visit);
                break;
            case DoWhileStatement n:
                One(n.Body, visit);
                One(n.Test, visit);
                break;
            case ReturnStatement n:
                One(n.Argument, visit);
                break;
            case BreakStatement n:
                One(n.Label, visit);
                break;
            case ContinueStatement n:
                One(n.Label, visit);
                break;
            case ThrowStatement n:
                One(n.Argument, visit);
                break;
            case CatchClause n:
                One(n.Param, visit);
                One(n.ParamType, visit);
                One(n.Body, visit);
                break;
            case TryStatement n:
                One(n.Block, visit);
                One(n.Handler, visit);
                One(n.Finalizer, visit);
                break;
            case SwitchCase n:
                One(n.Test, visit);
                All(n.Consequent, visit);
                break;
            case SwitchStatement n:
                One(n.Discriminant, visit);
                All(n.Cases, visit);
                break;
            case LabeledStatement n:
                One(n.Label, visit);
                One(n.Body, visit);
                break;
            case WithStatement n:
                One(n.Object, visit);
                One(n.Body, visit);
                break;
            case ImportSpecifier n:
                One(n.Imported, visit);
                One(n.ImportedName, visit);
                One(n.Local, visit);
                break;
            case ImportDeclaration n:
                One(n.DefaultName, visit);
                One(n.NamespaceName, visit);
                All(n.Named, visit);
                break;
            case ExportSpecifier n:
                One(n.Local, visit);
                One(n.Exported, visit);
                break;
            case ExportNamedDeclaration n:
                All(n.Specifiers, visit);
                break;
            case ExportAllDeclaration n:
                One(n.Alias, visit);
                break;
            case ExportDefaultExpression n:
                One(n.Expression, visit);
                break;
        }
    }

    private static void One(Node? child, Action<Node> visit)
    {
        if (child is not null)
        {
            visit(child);
        }
    }

    private static void All(IReadOnlyList<Node?> children, Action<Node> visit)
    {
        for (int i = 0; i < children.Count; i++)
        {
            One(children[i], visit);
        }
    }
}
