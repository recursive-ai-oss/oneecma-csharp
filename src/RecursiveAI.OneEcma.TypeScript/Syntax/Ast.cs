namespace RecursiveAI.OneEcma.TypeScript.Syntax;

// Typed AST for everyday TypeScript. Every node has a SourceSpan; type annotations are TypeNode children;
// declarations and members carry JSDoc, decorators and modifiers. The type checker and lowering read this tree.

[Flags]
public enum Modifiers
{
    None = 0,
    Public = 1,
    Private = 2,
    Protected = 4,
    Readonly = 8,
    Static = 16,
    Abstract = 32,
    Override = 64,
    Declare = 128,
    Export = 256,
    Default = 512,
    Async = 1024,
    Const = 2048,
    Accessor = 4096,
    AccessMask = Public | Private | Protected,
}

public abstract class Node
{
    public SourceSpan Span { get; internal set; }
}

public abstract class Expression : Node;

public abstract class Statement : Node;

public abstract class TypeNode : Node;

/// <summary>Statement-level declaration: carries the JSDoc that precedes it, decorators and modifiers (export/default/declare/abstract/const).</summary>
public abstract class Declaration : Statement
{
    public JsDocComment? JsDoc { get; internal set; }

    public IReadOnlyList<Decorator> Decorators { get; internal set; } = [];

    public Modifiers Modifiers { get; internal set; }

    public bool IsExported => (Modifiers & Modifiers.Export) != 0;

    public bool IsAmbient => (Modifiers & Modifiers.Declare) != 0;
}

/// <summary>Class/type/object member or parameter.</summary>
public abstract class MemberNode : Node
{
    public JsDocComment? JsDoc { get; internal set; }

    public IReadOnlyList<Decorator> Decorators { get; internal set; } = [];

    public Modifiers Modifiers { get; internal set; }

    /// <summary>Declared access: Public, Private or Protected; Public when none written.</summary>
    public Modifiers Access => (Modifiers & Modifiers.AccessMask) is var a && a != 0 ? a : Modifiers.Public;

    public bool IsStatic => (Modifiers & Modifiers.Static) != 0;

    public bool IsReadonly => (Modifiers & Modifiers.Readonly) != 0;
}

// ---------- docs & decorators ----------

public sealed record JsDocTag(string Name, string? TypeText, string? ParamName, string Text, SourceSpan Span);

public sealed class JsDocComment
{
    public SourceSpan Span { get; internal set; }

    /// <summary>Text before the first tag, with comment decoration removed.</summary>
    public string Summary { get; internal set; } = "";

    public IReadOnlyList<JsDocTag> Tags { get; internal set; } = [];

    public JsDocTag? Tag(string name) => Tags.FirstOrDefault(t => t.Name == name);
}

public sealed class Decorator : Node
{
    public Expression Expression { get; internal set; } = null!;

    /// <summary>The dotted name of the decorator: `sealed` for @sealed, `topic` for @topic(X), `a.b` for member decorators.</summary>
    public string? Name { get; internal set; }

    /// <summary>Call arguments when written as @name(args); empty otherwise.</summary>
    public IReadOnlyList<Expression> Arguments { get; internal set; } = [];

    public bool IsCall { get; internal set; }
}

// ---------- program ----------

public sealed class SourceFileNode : Node
{
    public SourceFile File { get; internal set; } = null!;

    public IReadOnlyList<Statement> Statements { get; internal set; } = [];

    public IReadOnlyList<Diagnostic> Diagnostics { get; internal set; } = [];

    /// <summary>Names used in value positions (expressions, heritage, decorators, export specifiers). The printer uses it to elide imports used only as types.</summary>
    public IReadOnlySet<string> ValueReferences { get; internal set; } = new HashSet<string>();

    public bool HasErrors => Diagnostics.Any(d => d.Severity == Severity.Error);

    public bool IsModule => Statements.Any(s => s is ImportDeclaration or ExportNamedDeclaration or ExportAllDeclaration or ExportDefaultExpression or ExportAssignment || (s is Declaration d && d.IsExported));
}

// ---------- names, binding ----------

public sealed class Identifier : Expression
{
    public string Name { get; internal set; } = "";
}

public sealed class PrivateIdentifier : Expression
{
    public string Name { get; internal set; } = ""; // without '#'
}

public sealed class ComputedPropertyName : Expression
{
    public Expression Expression { get; internal set; } = null!;
}

/// <summary>Left.Right in a type reference or typeof query.</summary>
public sealed class QualifiedName : Expression
{
    public Expression Left { get; internal set; } = null!; // Identifier or QualifiedName

    public Identifier Right { get; internal set; } = null!;

    public string FullName => (Left is QualifiedName q ? q.FullName : ((Identifier)Left).Name) + "." + Right.Name;
}

public sealed class ObjectBindingPattern : Expression
{
    public IReadOnlyList<BindingElement> Elements { get; internal set; } = [];
}

public sealed class ArrayBindingPattern : Expression
{
    public IReadOnlyList<BindingElement?> Elements { get; internal set; } = []; // null = hole
}

/// <summary>Element of a binding pattern. For object patterns PropertyName is the key (null for shorthand `{a}`); Name is the bound target.</summary>
public sealed class BindingElement : Node
{
    public Node? PropertyName { get; internal set; }

    public Expression Name { get; internal set; } = null!; // Identifier | ObjectBindingPattern | ArrayBindingPattern

    public Expression? Initializer { get; internal set; }

    public bool IsRest { get; internal set; }
}

public sealed class Parameter : MemberNode
{
    public Expression Name { get; internal set; } = null!; // Identifier (may be `this`) | binding pattern

    public bool IsOptional { get; internal set; }

    public bool IsRest { get; internal set; }

    public TypeNode? Type { get; internal set; }

    public Expression? Initializer { get; internal set; }

    /// <summary>Constructor parameter property: has an access modifier or readonly.</summary>
    public bool IsParameterProperty => (Modifiers & (Modifiers.AccessMask | Modifiers.Readonly)) != 0;
}

public sealed class TypeParameter : Node
{
    public Identifier Name { get; internal set; } = null!;

    public TypeNode? Constraint { get; internal set; }

    public TypeNode? Default { get; internal set; }

    public bool IsConst { get; internal set; }

    public string? Variance { get; internal set; } // "in" | "out" | "in out"
}

// ---------- expressions ----------

public enum LiteralKind { Null, True, False, Number, BigInt, String, Regex }

public sealed class LiteralExpression : Expression
{
    public LiteralKind Kind { get; internal set; }

    public string Raw { get; internal set; } = "";

    /// <summary>Cooked string value for strings; raw text otherwise.</summary>
    public string Value { get; internal set; } = "";

    public double Number { get; internal set; }
}

public sealed class TemplateElement
{
    public string? Cooked { get; internal set; } // null when the chunk has an invalid escape (tagged templates only)

    public string Raw { get; internal set; } = "";
}

public sealed class TemplateExpression : Expression
{
    public IReadOnlyList<TemplateElement> Quasis { get; internal set; } = [];

    public IReadOnlyList<Expression> Expressions { get; internal set; } = [];
}

public sealed class TaggedTemplateExpression : Expression
{
    public Expression Tag { get; internal set; } = null!;

    public IReadOnlyList<TypeNode> TypeArguments { get; internal set; } = [];

    public TemplateExpression Template { get; internal set; } = null!;
}

public sealed class ArrayLiteral : Expression
{
    public IReadOnlyList<Expression?> Elements { get; internal set; } = []; // null = hole
}

public sealed class ObjectLiteral : Expression
{
    public IReadOnlyList<Node> Properties { get; internal set; } = []; // PropertyAssignment | ShorthandProperty | SpreadElement | MethodDeclaration | AccessorDeclaration
}

public sealed class PropertyAssignment : MemberNode
{
    public Node Name { get; internal set; } = null!;

    public Expression Value { get; internal set; } = null!;
}

public sealed class ShorthandProperty : Node
{
    public Identifier Name { get; internal set; } = null!;

    /// <summary>`{ a = 1 }` is only valid as an assignment pattern.</summary>
    public Expression? Initializer { get; internal set; }
}

public sealed class SpreadElement : Expression
{
    public Expression Expression { get; internal set; } = null!;
}

public interface IFunctionLike
{
    IReadOnlyList<TypeParameter> TypeParameters { get; }

    IReadOnlyList<Parameter> Parameters { get; }

    TypeNode? ReturnType { get; }

    bool IsAsync { get; }
}

public sealed class FunctionExpression : Expression, IFunctionLike
{
    public Identifier? Name { get; internal set; }

    public IReadOnlyList<TypeParameter> TypeParameters { get; internal set; } = [];

    public IReadOnlyList<Parameter> Parameters { get; internal set; } = [];

    public TypeNode? ReturnType { get; internal set; }

    public Block Body { get; internal set; } = null!;

    public bool IsAsync { get; internal set; }

    public bool IsGenerator { get; internal set; }
}

public sealed class ArrowFunction : Expression, IFunctionLike
{
    public IReadOnlyList<TypeParameter> TypeParameters { get; internal set; } = [];

    public IReadOnlyList<Parameter> Parameters { get; internal set; } = [];

    public TypeNode? ReturnType { get; internal set; }

    public Node Body { get; internal set; } = null!; // Block | Expression

    public bool IsAsync { get; internal set; }
}

public interface IClassLike
{
    Identifier? Name { get; }

    IReadOnlyList<TypeParameter> TypeParameters { get; }

    HeritageClause? Extends { get; }

    IReadOnlyList<TypeReferenceType> Implements { get; }

    IReadOnlyList<Node> Members { get; }

    IReadOnlyList<Decorator> Decorators { get; }
}

/// <summary>`extends Base&lt;T&gt;`: the base is an arbitrary expression.</summary>
public sealed class HeritageClause : Node
{
    public Expression Expression { get; internal set; } = null!;

    public IReadOnlyList<TypeNode> TypeArguments { get; internal set; } = [];
}

public sealed class ClassExpression : Expression, IClassLike
{
    public Identifier? Name { get; internal set; }

    public IReadOnlyList<TypeParameter> TypeParameters { get; internal set; } = [];

    public HeritageClause? Extends { get; internal set; }

    public IReadOnlyList<TypeReferenceType> Implements { get; internal set; } = [];

    public IReadOnlyList<Node> Members { get; internal set; } = [];

    public IReadOnlyList<Decorator> Decorators { get; internal set; } = [];
}

public sealed class UnaryExpression : Expression
{
    public string Operator { get; internal set; } = ""; // ! ~ + - typeof void delete

    public Expression Operand { get; internal set; } = null!;
}

public sealed class UpdateExpression : Expression
{
    public string Operator { get; internal set; } = ""; // ++ --

    public bool IsPrefix { get; internal set; }

    public Expression Operand { get; internal set; } = null!;
}

public sealed class BinaryExpression : Expression
{
    public string Operator { get; internal set; } = ""; // includes && || ?? in instanceof

    public Expression Left { get; internal set; } = null!;

    public Expression Right { get; internal set; } = null!;
}

public sealed class AssignmentExpression : Expression
{
    public string Operator { get; internal set; } = ""; // = += &&= ...

    public Expression Left { get; internal set; } = null!; // target; ObjectLiteral/ArrayLiteral act as patterns

    public Expression Right { get; internal set; } = null!;
}

public sealed class ConditionalExpression : Expression
{
    public Expression Test { get; internal set; } = null!;

    public Expression Consequent { get; internal set; } = null!;

    public Expression Alternate { get; internal set; } = null!;
}

public sealed class CallExpression : Expression
{
    public Expression Callee { get; internal set; } = null!;

    public IReadOnlyList<TypeNode> TypeArguments { get; internal set; } = [];

    public IReadOnlyList<Expression> Arguments { get; internal set; } = [];

    /// <summary>Written `f?.()`.</summary>
    public bool IsOptional { get; internal set; }
}

public sealed class NewExpression : Expression
{
    public Expression Callee { get; internal set; } = null!;

    public IReadOnlyList<TypeNode> TypeArguments { get; internal set; } = [];

    public IReadOnlyList<Expression> Arguments { get; internal set; } = [];

    public bool HasArguments { get; internal set; }
}

public sealed class MemberExpression : Expression
{
    public Expression Object { get; internal set; } = null!;

    public Expression Property { get; internal set; } = null!; // Identifier | PrivateIdentifier

    /// <summary>Written `a?.b`.</summary>
    public bool IsOptional { get; internal set; }
}

public sealed class ElementAccessExpression : Expression
{
    public Expression Object { get; internal set; } = null!;

    public Expression Index { get; internal set; } = null!;

    public bool IsOptional { get; internal set; }
}

public sealed class SequenceExpression : Expression
{
    public IReadOnlyList<Expression> Expressions { get; internal set; } = [];
}

public sealed class YieldExpression : Expression
{
    public Expression? Argument { get; internal set; }

    public bool IsDelegate { get; internal set; }
}

public sealed class AwaitExpression : Expression
{
    public Expression Argument { get; internal set; } = null!;
}

public sealed class ThisExpression : Expression;

public sealed class SuperExpression : Expression;

public sealed class MetaProperty : Expression
{
    public string Meta { get; internal set; } = ""; // new | import

    public string Property { get; internal set; } = ""; // target | meta
}

public sealed class ImportCall : Expression
{
    public Expression Argument { get; internal set; } = null!;

    public Expression? Options { get; internal set; }
}

public sealed class ParenthesizedExpression : Expression
{
    public Expression Expression { get; internal set; } = null!;
}

public sealed class AsExpression : Expression
{
    public Expression Expression { get; internal set; } = null!;

    public TypeNode Type { get; internal set; } = null!; // `as const` is a TypeReferenceType named const
}

public sealed class SatisfiesExpression : Expression
{
    public Expression Expression { get; internal set; } = null!;

    public TypeNode Type { get; internal set; } = null!;
}

public sealed class NonNullExpression : Expression
{
    public Expression Expression { get; internal set; } = null!;
}

/// <summary>`&lt;T&gt;expr` (legal in .ts).</summary>
public sealed class TypeAssertionExpression : Expression
{
    public TypeNode Type { get; internal set; } = null!;

    public Expression Expression { get; internal set; } = null!;
}

/// <summary>`f&lt;T&gt;` without a call (instantiation expression).</summary>
public sealed class InstantiationExpression : Expression
{
    public Expression Expression { get; internal set; } = null!;

    public IReadOnlyList<TypeNode> TypeArguments { get; internal set; } = [];
}

/// <summary>Placeholder produced after a syntax error so the tree stays well-formed.</summary>
public sealed class ErrorExpression : Expression;

// ---------- types ----------

public sealed class KeywordType : TypeNode
{
    public string Keyword { get; internal set; } = ""; // any unknown never void string number boolean bigint symbol object undefined null this intrinsic
}

public sealed class TypeReferenceType : TypeNode
{
    public Expression Name { get; internal set; } = null!; // Identifier | QualifiedName

    public IReadOnlyList<TypeNode> TypeArguments { get; internal set; } = [];

    public string NameText => Name is QualifiedName q ? q.FullName : ((Identifier)Name).Name;
}

public sealed class LiteralType : TypeNode
{
    public Expression Literal { get; internal set; } = null!; // LiteralExpression or UnaryExpression(-, number)
}

public sealed class ArrayType : TypeNode
{
    public TypeNode ElementType { get; internal set; } = null!;
}

public sealed class TupleElement : Node
{
    public Identifier? Label { get; internal set; }

    public TypeNode Type { get; internal set; } = null!;

    public bool IsOptional { get; internal set; }

    public bool IsRest { get; internal set; }
}

public sealed class TupleType : TypeNode
{
    public IReadOnlyList<TupleElement> Elements { get; internal set; } = [];
}

public sealed class UnionType : TypeNode
{
    public IReadOnlyList<TypeNode> Types { get; internal set; } = [];
}

public sealed class IntersectionType : TypeNode
{
    public IReadOnlyList<TypeNode> Types { get; internal set; } = [];
}

public sealed class ParenthesizedType : TypeNode
{
    public TypeNode Type { get; internal set; } = null!;
}

public sealed class FunctionType : TypeNode
{
    public IReadOnlyList<TypeParameter> TypeParameters { get; internal set; } = [];

    public IReadOnlyList<Parameter> Parameters { get; internal set; } = [];

    public TypeNode ReturnType { get; internal set; } = null!;

    public bool IsConstructor { get; internal set; }

    public bool IsAbstract { get; internal set; }
}

public sealed class TypeLiteral : TypeNode
{
    public IReadOnlyList<MemberNode> Members { get; internal set; } = [];
}

public sealed class TypeQuery : TypeNode
{
    public Expression Name { get; internal set; } = null!;

    public IReadOnlyList<TypeNode> TypeArguments { get; internal set; } = [];
}

public sealed class TypeOperator : TypeNode
{
    public string Operator { get; internal set; } = ""; // keyof unique readonly

    public TypeNode Type { get; internal set; } = null!;
}

public sealed class IndexedAccessType : TypeNode
{
    public TypeNode ObjectType { get; internal set; } = null!;

    public TypeNode IndexType { get; internal set; } = null!;
}

public sealed class ConditionalType : TypeNode
{
    public TypeNode CheckType { get; internal set; } = null!;

    public TypeNode ExtendsType { get; internal set; } = null!;

    public TypeNode TrueType { get; internal set; } = null!;

    public TypeNode FalseType { get; internal set; } = null!;
}

/// <summary>`infer U`. Always accompanied by an out-of-scope diagnostic (TS9003).</summary>
public sealed class InferType : TypeNode
{
    public TypeParameter TypeParameter { get; internal set; } = null!;
}

/// <summary>`{ [K in keyof T]?: V }`. A key-remapping `as` clause is out of scope (TS9004).</summary>
public sealed class MappedType : TypeNode
{
    public string? ReadonlyModifier { get; internal set; } // "readonly" | "+readonly" | "-readonly"

    public TypeParameter Parameter { get; internal set; } = null!; // K in <Constraint>

    public TypeNode? NameType { get; internal set; }

    public string? OptionalModifier { get; internal set; } // "?" | "+?" | "-?"

    public TypeNode? Type { get; internal set; }
}

/// <summary>`${A}-${B}` type. Always accompanied by an out-of-scope diagnostic (TS9005).</summary>
public sealed class TemplateLiteralType : TypeNode
{
    public IReadOnlyList<string> Texts { get; internal set; } = [];

    public IReadOnlyList<TypeNode> Types { get; internal set; } = [];
}

public sealed class TypePredicate : TypeNode
{
    public bool IsAsserts { get; internal set; }

    public Identifier ParameterName { get; internal set; } = null!; // may be `this`

    public TypeNode? Type { get; internal set; }
}

public sealed class ImportType : TypeNode
{
    public string Argument { get; internal set; } = "";

    public Expression? Qualifier { get; internal set; }

    public IReadOnlyList<TypeNode> TypeArguments { get; internal set; } = [];
}

public sealed class ErrorType : TypeNode;

// ---------- type members (interfaces / type literals) ----------

public sealed class PropertySignature : MemberNode
{
    public Node Name { get; internal set; } = null!;

    public bool IsOptional { get; internal set; }

    public TypeNode? Type { get; internal set; }
}

public enum MethodKind { Method, Get, Set }

public sealed class MethodSignature : MemberNode, IFunctionLike
{
    public Node Name { get; internal set; } = null!;

    public MethodKind Kind { get; internal set; }

    public bool IsOptional { get; internal set; }

    public IReadOnlyList<TypeParameter> TypeParameters { get; internal set; } = [];

    public IReadOnlyList<Parameter> Parameters { get; internal set; } = [];

    public TypeNode? ReturnType { get; internal set; }

    public bool IsAsync => false;
}

public sealed class CallSignature : MemberNode
{
    public bool IsConstruct { get; internal set; }

    public IReadOnlyList<TypeParameter> TypeParameters { get; internal set; } = [];

    public IReadOnlyList<Parameter> Parameters { get; internal set; } = [];

    public TypeNode? ReturnType { get; internal set; }
}

public sealed class IndexSignature : MemberNode
{
    public IReadOnlyList<Parameter> Parameters { get; internal set; } = [];

    public TypeNode? Type { get; internal set; }
}

// ---------- class members ----------

public sealed class PropertyDeclaration : MemberNode
{
    public Node Name { get; internal set; } = null!; // Identifier | LiteralExpression | ComputedPropertyName | PrivateIdentifier

    public bool IsOptional { get; internal set; }

    public bool IsDefinite { get; internal set; } // x!: T

    public TypeNode? Type { get; internal set; }

    public Expression? Initializer { get; internal set; }

    public bool IsAccessor => (Modifiers & Modifiers.Accessor) != 0;
}

/// <summary>Class method or object-literal method. Body is null for overload signatures and abstract members.</summary>
public sealed class MethodDeclaration : MemberNode, IFunctionLike
{
    public Node Name { get; internal set; } = null!;

    public bool IsOptional { get; internal set; }

    public IReadOnlyList<TypeParameter> TypeParameters { get; internal set; } = [];

    public IReadOnlyList<Parameter> Parameters { get; internal set; } = [];

    public TypeNode? ReturnType { get; internal set; }

    public Block? Body { get; internal set; }

    public bool IsAsync => (Modifiers & Modifiers.Async) != 0;

    public bool IsGenerator { get; internal set; }
}

public sealed class AccessorDeclaration : MemberNode, IFunctionLike
{
    public Node Name { get; internal set; } = null!;

    public bool IsGetter { get; internal set; }

    public IReadOnlyList<Parameter> Parameters { get; internal set; } = [];

    public TypeNode? ReturnType { get; internal set; } // getter return type or nothing

    public Block? Body { get; internal set; }

    public IReadOnlyList<TypeParameter> TypeParameters => [];

    public bool IsAsync => false;
}

public sealed class ConstructorDeclaration : MemberNode, IFunctionLike
{
    public IReadOnlyList<Parameter> Parameters { get; internal set; } = [];

    public Block? Body { get; internal set; }

    public IReadOnlyList<TypeParameter> TypeParameters => [];

    public TypeNode? ReturnType => null;

    public bool IsAsync => false;
}

public sealed class StaticBlock : MemberNode
{
    public Block Body { get; internal set; } = null!;
}

public sealed class SemicolonClassElement : Node;

// ---------- statements ----------

public sealed class Block : Statement
{
    public IReadOnlyList<Statement> Statements { get; internal set; } = [];
}

public sealed class EmptyStatement : Statement;

public sealed class ExpressionStatement : Statement
{
    public Expression Expression { get; internal set; } = null!;
}

public sealed class VariableDeclarator : Node
{
    public Expression Name { get; internal set; } = null!; // Identifier | binding pattern

    public bool IsDefinite { get; internal set; }

    public TypeNode? Type { get; internal set; }

    public Expression? Initializer { get; internal set; }
}

public enum VariableKind { Var, Let, Const }

public sealed class VariableDeclarationList : Node
{
    public VariableKind Kind { get; internal set; }

    public IReadOnlyList<VariableDeclarator> Declarations { get; internal set; } = [];
}

public sealed class VariableStatement : Declaration
{
    public VariableDeclarationList List { get; internal set; } = null!;
}

public sealed class FunctionDeclaration : Declaration, IFunctionLike
{
    public Identifier? Name { get; internal set; } // null for `export default function () {}`

    public IReadOnlyList<TypeParameter> TypeParameters { get; internal set; } = [];

    public IReadOnlyList<Parameter> Parameters { get; internal set; } = [];

    public TypeNode? ReturnType { get; internal set; }

    public Block? Body { get; internal set; } // null for overloads and `declare function`

    public bool IsAsync => (Modifiers & Modifiers.Async) != 0;

    public bool IsGenerator { get; internal set; }
}

public sealed class ClassDeclaration : Declaration, IClassLike
{
    public Identifier? Name { get; internal set; }

    public IReadOnlyList<TypeParameter> TypeParameters { get; internal set; } = [];

    public HeritageClause? Extends { get; internal set; }

    public IReadOnlyList<TypeReferenceType> Implements { get; internal set; } = [];

    public IReadOnlyList<Node> Members { get; internal set; } = [];

    public bool IsAbstract => (Modifiers & Modifiers.Abstract) != 0;
}

public sealed class InterfaceDeclaration : Declaration
{
    public Identifier Name { get; internal set; } = null!;

    public IReadOnlyList<TypeParameter> TypeParameters { get; internal set; } = [];

    public IReadOnlyList<TypeReferenceType> Extends { get; internal set; } = [];

    public IReadOnlyList<MemberNode> Members { get; internal set; } = [];
}

public sealed class TypeAliasDeclaration : Declaration
{
    public Identifier Name { get; internal set; } = null!;

    public IReadOnlyList<TypeParameter> TypeParameters { get; internal set; } = [];

    public TypeNode Type { get; internal set; } = null!;
}

public sealed class EnumMember : Node
{
    public JsDocComment? JsDoc { get; internal set; }

    public Node Name { get; internal set; } = null!; // Identifier | string literal

    public Expression? Initializer { get; internal set; }
}

public sealed class EnumDeclaration : Declaration
{
    public Identifier Name { get; internal set; } = null!;

    public IReadOnlyList<EnumMember> Members { get; internal set; } = [];

    public bool IsConst => (Modifiers & Modifiers.Const) != 0;
}

/// <summary>namespace / module / declare global: rejected with a diagnostic; kept so the tree is complete.</summary>
public sealed class UnsupportedDeclaration : Declaration
{
    public string Construct { get; internal set; } = "";
}

public sealed class IfStatement : Statement
{
    public Expression Test { get; internal set; } = null!;

    public Statement Consequent { get; internal set; } = null!;

    public Statement? Alternate { get; internal set; }
}

public sealed class ForStatement : Statement
{
    public Node? Init { get; internal set; } // VariableDeclarationList | Expression

    public Expression? Test { get; internal set; }

    public Expression? Update { get; internal set; }

    public Statement Body { get; internal set; } = null!;
}

public sealed class ForInStatement : Statement
{
    public Node Left { get; internal set; } = null!; // VariableDeclarationList | Expression

    public Expression Right { get; internal set; } = null!;

    public Statement Body { get; internal set; } = null!;
}

public sealed class ForOfStatement : Statement
{
    public bool IsAwait { get; internal set; }

    public Node Left { get; internal set; } = null!;

    public Expression Right { get; internal set; } = null!;

    public Statement Body { get; internal set; } = null!;
}

public sealed class WhileStatement : Statement
{
    public Expression Test { get; internal set; } = null!;

    public Statement Body { get; internal set; } = null!;
}

public sealed class DoWhileStatement : Statement
{
    public Statement Body { get; internal set; } = null!;

    public Expression Test { get; internal set; } = null!;
}

public sealed class ReturnStatement : Statement
{
    public Expression? Argument { get; internal set; }
}

public sealed class BreakStatement : Statement
{
    public Identifier? Label { get; internal set; }
}

public sealed class ContinueStatement : Statement
{
    public Identifier? Label { get; internal set; }
}

public sealed class ThrowStatement : Statement
{
    public Expression Argument { get; internal set; } = null!;
}

public sealed class CatchClause : Node
{
    public Expression? Param { get; internal set; } // Identifier | pattern
    public TypeNode? ParamType { get; internal set; }

    public Block Body { get; internal set; } = null!;
}

public sealed class TryStatement : Statement
{
    public Block Block { get; internal set; } = null!;

    public CatchClause? Handler { get; internal set; }

    public Block? Finalizer { get; internal set; }
}

public sealed class SwitchCase : Node
{
    public Expression? Test { get; internal set; } // null = default

    public IReadOnlyList<Statement> Consequent { get; internal set; } = [];
}

public sealed class SwitchStatement : Statement
{
    public Expression Discriminant { get; internal set; } = null!;

    public IReadOnlyList<SwitchCase> Cases { get; internal set; } = [];
}

public sealed class LabeledStatement : Statement
{
    public Identifier Label { get; internal set; } = null!;

    public Statement Body { get; internal set; } = null!;
}

public sealed class DebuggerStatement : Statement;

public sealed class WithStatement : Statement
{
    public Expression Object { get; internal set; } = null!;

    public Statement Body { get; internal set; } = null!;
}

// ---------- modules ----------

public sealed class ImportSpecifier : Node
{
    public Identifier? Imported { get; internal set; } // null for default / namespace
    public Node? ImportedName { get; internal set; }   // Identifier or string literal (`import {"a-b" as c}`)

    public Identifier Local { get; internal set; } = null!;

    public bool IsTypeOnly { get; internal set; }
}

public sealed class ImportDeclaration : Statement
{
    public bool IsTypeOnly { get; internal set; }

    public Identifier? DefaultName { get; internal set; }

    public Identifier? NamespaceName { get; internal set; }

    public IReadOnlyList<ImportSpecifier> Named { get; internal set; } = [];

    public bool HasNamedClause { get; internal set; }

    public string Source { get; internal set; } = "";

    public string SourceRaw { get; internal set; } = "";

    public string? AttributesText { get; internal set; }
}

public sealed class ExportSpecifier : Node
{
    public Node Local { get; internal set; } = null!; // Identifier | string literal

    public Node? Exported { get; internal set; }

    public bool IsTypeOnly { get; internal set; }
}

public sealed class ExportNamedDeclaration : Statement
{
    public bool IsTypeOnly { get; internal set; }

    public IReadOnlyList<ExportSpecifier> Specifiers { get; internal set; } = [];

    public string? Source { get; internal set; }

    public string? SourceRaw { get; internal set; }
}

public sealed class ExportAllDeclaration : Statement
{
    public bool IsTypeOnly { get; internal set; }

    public Node? Alias { get; internal set; }

    public string Source { get; internal set; } = "";

    public string SourceRaw { get; internal set; } = "";
}

public sealed class ExportDefaultExpression : Statement
{
    public Expression Expression { get; internal set; } = null!;
}

/// <summary>`export = x` / `import x = require()`: CommonJS interop, rejected (TS9006).</summary>
public sealed class ExportAssignment : Statement;
