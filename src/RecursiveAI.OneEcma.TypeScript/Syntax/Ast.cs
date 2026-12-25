using System.Diagnostics.CodeAnalysis;

namespace RecursiveAI.OneEcma.TypeScript.Syntax;

// Typed AST for everyday TypeScript. Every node has a SourceSpan; type annotations are TypeNode children;
// declarations and members carry JSDoc, decorators and modifiers. The type checker and lowering read this tree.

/// <summary>Declaration and member modifiers, as written.</summary>
[Flags]
[Experimental("OETS_SYNTAX")]
public enum Modifiers
{
    /// <summary>No modifier.</summary>
    None = 0,
    /// <summary><c>public</c></summary>
    Public = 1,
    /// <summary><c>private</c></summary>
    Private = 2,
    /// <summary><c>protected</c></summary>
    Protected = 4,
    /// <summary><c>readonly</c></summary>
    Readonly = 8,
    /// <summary><c>static</c></summary>
    Static = 16,
    /// <summary><c>abstract</c></summary>
    Abstract = 32,
    /// <summary><c>override</c></summary>
    Override = 64,
    /// <summary><c>declare</c></summary>
    Declare = 128,
    /// <summary><c>export</c></summary>
    Export = 256,
    /// <summary><c>default</c></summary>
    Default = 512,
    /// <summary><c>async</c></summary>
    Async = 1024,
    /// <summary><c>const</c></summary>
    Const = 2048,
    /// <summary><c>accessor</c></summary>
    Accessor = 4096,
    /// <summary>The three access modifiers.</summary>
    AccessMask = Public | Private | Protected,
}

/// <summary>A node of the TypeScript syntax tree.</summary>
[Experimental("OETS_SYNTAX")]
public abstract class Node
{
    /// <summary>Where it is in the source.</summary>
    public SourceSpan Span { get; internal set; }
}

/// <summary>A node in expression position.</summary>
[Experimental("OETS_SYNTAX")]
public abstract class Expression : Node;

/// <summary>A node in statement position.</summary>
[Experimental("OETS_SYNTAX")]
public abstract class Statement : Node;

/// <summary>A type written in source.</summary>
[Experimental("OETS_SYNTAX")]
public abstract class TypeNode : Node;

/// <summary>Statement-level declaration: carries the JSDoc that precedes it, decorators and modifiers (export/default/declare/abstract/const).</summary>
[Experimental("OETS_SYNTAX")]
public abstract class Declaration : Statement
{
    /// <summary>The doc comment, if any.</summary>
    public JsDocComment? JsDoc { get; internal set; }

    /// <summary>Decorators, in source order.</summary>
    public IReadOnlyList<Decorator> Decorators { get; internal set; } = [];

    /// <summary>The modifiers as written.</summary>
    public Modifiers Modifiers { get; internal set; }

    /// <summary>Whether it is exported.</summary>
    public bool IsExported => (Modifiers & Modifiers.Export) != 0;

    /// <summary>Whether it is written with <c>declare</c>.</summary>
    public bool IsAmbient => (Modifiers & Modifiers.Declare) != 0;
}

/// <summary>Class/type/object member or parameter.</summary>
[Experimental("OETS_SYNTAX")]
public abstract class MemberNode : Node
{
    /// <summary>The doc comment, if any.</summary>
    public JsDocComment? JsDoc { get; internal set; }

    /// <summary>Decorators, in source order.</summary>
    public IReadOnlyList<Decorator> Decorators { get; internal set; } = [];

    /// <summary>The modifiers as written.</summary>
    public Modifiers Modifiers { get; internal set; }

    /// <summary>Declared access: Public, Private or Protected; Public when none written.</summary>
    public Modifiers Access => (Modifiers & Modifiers.AccessMask) is var a && a != 0 ? a : Modifiers.Public;

    /// <summary>Whether it is <c>static</c>.</summary>
    public bool IsStatic => (Modifiers & Modifiers.Static) != 0;

    /// <summary>Whether it is <c>readonly</c>.</summary>
    public bool IsReadonly => (Modifiers & Modifiers.Readonly) != 0;
}

// ---------- docs & decorators ----------

/// <summary>One <c>@tag</c> of a doc comment.</summary>
/// <param name="Name">The tag name, without <c>@</c>.</param>
/// <param name="TypeText">The <c>{type}</c>, if written.</param>
/// <param name="ParamName">The parameter a <c>@param</c> names.</param>
/// <param name="Text">The text of the tag.</param>
/// <param name="Span">Where it is.</param>
[Experimental("OETS_SYNTAX")]
public sealed record JsDocTag(string Name, string? TypeText, string? ParamName, string Text, SourceSpan Span);

/// <summary>A <c>/** */</c> comment attached to a declaration or member.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class JsDocComment
{
    /// <summary>Where it is in the source.</summary>
    public SourceSpan Span { get; internal set; }

    /// <summary>Text before the first tag, with comment decoration removed.</summary>
    public string Summary { get; internal set; } = "";

    /// <summary>The tags, in order.</summary>
    public IReadOnlyList<JsDocTag> Tags { get; internal set; } = [];

    /// <summary>The tag.</summary>
    public JsDocTag? Tag(string name) => Tags.FirstOrDefault(t => t.Name == name);
}

/// <summary><c>@expression</c> on a class, member or parameter.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class Decorator : Node
{
    /// <summary>The inner expression.</summary>
    public Expression Expression { get; internal set; } = null!;

    /// <summary>The dotted name of the decorator: `sealed` for @sealed, `topic` for @topic(X), `a.b` for member decorators.</summary>
    public string? Name { get; internal set; }

    /// <summary>Call arguments when written as @name(args); empty otherwise.</summary>
    public IReadOnlyList<Expression> Arguments { get; internal set; } = [];

    /// <summary>Whether it is written with arguments.</summary>
    public bool IsCall { get; internal set; }
}

// ---------- program ----------

/// <summary>A parsed file: its statements and syntax diagnostics.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class SourceFileNode : Node
{
    // `name.d.ts`, `name.d.mts`, `name.d.cts`, and `name.d.css.ts` for a file that is not script
    internal static bool IsDeclarationPath(string path)
    {
        var name = path.AsSpan(path.LastIndexOf('/') + 1);
        return name.EndsWith(".d.mts", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".d.cts", StringComparison.OrdinalIgnoreCase)
            || (name.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) && name.Contains(".d.", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The source file.</summary>
    public SourceFile File { get; internal set; } = null!;

    /// <summary>The statements, in order.</summary>
    public IReadOnlyList<Statement> Statements { get; internal set; } = [];

    // whether walking the tree or its types may want more stack than a caller's thread can be counted on for
    internal bool NeedsLargeStack { get; set; }

    // tokens the parser read, counting those read again
    internal long TokensRead { get; set; }

    /// <summary>Syntax errors, ordered by position.</summary>
    public IReadOnlyList<TypeScriptDiagnostic> Diagnostics { get; internal set; } = [];

    /// <summary>Names used in value positions (expressions, heritage, decorators, export specifiers). The printer uses it to elide imports used only as types.</summary>
    public IReadOnlySet<string> ValueReferences { get; internal set; } = new HashSet<string>();

    /// <summary>Whether any diagnostic is an error.</summary>
    public bool HasErrors => Diagnostics.Any(d => d.Severity == Severity.Error);

    /// <summary>Whether the file imports or exports anything.</summary>
    public bool IsModule => Statements.Any(s => s is ImportDeclaration or ExportNamedDeclaration or ExportAllDeclaration or ExportDefaultExpression or ExportAssignment || (s is Declaration d && d.IsExported));
}

// ---------- names, binding ----------

/// <summary>A name.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class Identifier : Expression
{
    /// <summary>The name.</summary>
    public string Name { get; internal set; } = "";

    // Set when the name refers to an export of an enclosing namespace that has no local binding here: it is then read and
    // written as a property of that namespace object.
    internal NamespaceDeclaration? NamespaceQualifier { get; set; }
}

/// <summary>A <c>#name</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class PrivateIdentifier : Expression
{
    /// <summary>The name.</summary>
    public string Name { get; internal set; } = ""; // without '#'
}

/// <summary><c>[expression]</c> as a property name.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ComputedPropertyName : Expression
{
    /// <summary>The inner expression.</summary>
    public Expression Expression { get; internal set; } = null!;
}

/// <summary>Left.Right in a type reference or typeof query.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class QualifiedName : Expression
{
    /// <summary>The left side.</summary>
    public Expression Left { get; internal set; } = null!; // Identifier or QualifiedName

    /// <summary>The right side.</summary>
    public Identifier Right { get; internal set; } = null!;

    /// <summary>The dotted name.</summary>
    public string FullName
    {
        get
        {
            // a loop: joining each level to the one before would copy a long name once for each of its parts
            var parts = new List<string>();
            Expression at = this;
            while (at is QualifiedName q)
            {
                DeepSource.Check();
                parts.Add(q.Right.Name);
                at = q.Left;
            }

            parts.Add(((Identifier)at).Name);
            parts.Reverse();
            return string.Join('.', parts);
        }
    }
}

/// <summary><c>{ a, b: c }</c> in a binding position.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ObjectBindingPattern : Expression
{
    /// <summary>The elements, in order.</summary>
    public IReadOnlyList<BindingElement> Elements { get; internal set; } = [];
}

/// <summary><c>[a, , b]</c> in a binding position.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ArrayBindingPattern : Expression
{
    /// <summary>The elements, in order.</summary>
    public IReadOnlyList<BindingElement?> Elements { get; internal set; } = []; // null = hole
}

/// <summary>Element of a binding pattern. For object patterns PropertyName is the key (null for shorthand `{a}`); Name is the bound target.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class BindingElement : Node
{
    /// <summary>The key read in an object pattern; null for shorthand.</summary>
    public Node? PropertyName { get; internal set; }

    /// <summary>The name.</summary>
    public Expression Name { get; internal set; } = null!; // Identifier | ObjectBindingPattern | ArrayBindingPattern

    /// <summary>The initial value, if any.</summary>
    public Expression? Initializer { get; internal set; }

    /// <summary>Whether it is a <c>...</c> element.</summary>
    public bool IsRest { get; internal set; }
}

/// <summary>A parameter of a function, method, constructor or signature.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class Parameter : MemberNode
{
    /// <summary>The name.</summary>
    public Expression Name { get; internal set; } = null!; // Identifier (may be `this`) | binding pattern

    /// <summary>Whether it is marked optional.</summary>
    public bool IsOptional { get; internal set; }

    /// <summary>Whether it is a <c>...</c> element.</summary>
    public bool IsRest { get; internal set; }

    /// <summary>The written type, if any.</summary>
    public TypeNode? Type { get; internal set; }

    /// <summary>The initial value, if any.</summary>
    public Expression? Initializer { get; internal set; }

    /// <summary>Constructor parameter property: has an access modifier or readonly.</summary>
    public bool IsParameterProperty => (Modifiers & (Modifiers.AccessMask | Modifiers.Readonly)) != 0;
}

/// <summary>A type parameter of a generic declaration.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class TypeParameter : Node
{
    /// <summary>The name.</summary>
    public Identifier Name { get; internal set; } = null!;

    /// <summary>The <c>extends</c> constraint, if any.</summary>
    public TypeNode? Constraint { get; internal set; }

    /// <summary>The default type, if any.</summary>
    public TypeNode? Default { get; internal set; }

    /// <summary>Whether it is declared <c>const</c>.</summary>
    public bool IsConst { get; internal set; }

    /// <summary><c>in</c>, <c>out</c> or <c>in out</c>, if written.</summary>
    public string? Variance { get; internal set; } // "in" | "out" | "in out"
}

// ---------- expressions ----------

/// <summary>What a literal expression is.</summary>
[Experimental("OETS_SYNTAX")]
public enum LiteralKind
{
    /// <summary><c>null</c></summary>
    Null,

    /// <summary><c>true</c></summary>
    True,

    /// <summary><c>false</c></summary>
    False,

    /// <summary>A number.</summary>
    Number,

    /// <summary>A bigint.</summary>
    BigInt,

    /// <summary>A string.</summary>
    String,

    /// <summary>A regular expression.</summary>
    Regex,
}

/// <summary>A null, boolean, number, bigint, string or regular expression literal.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class LiteralExpression : Expression
{
    /// <summary>Which kind it is.</summary>
    public LiteralKind Kind { get; internal set; }

    /// <summary>The text as written.</summary>
    public string Raw { get; internal set; } = "";

    /// <summary>Cooked string value for strings; raw text otherwise.</summary>
    public string Value { get; internal set; } = "";

    /// <summary>The numeric value of a number literal.</summary>
    public double Number { get; internal set; }
}

/// <summary>One literal chunk of a template.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class TemplateElement
{
    /// <summary>The string value; null when the chunk has an invalid escape.</summary>
    public string? Cooked { get; internal set; } // null when the chunk has an invalid escape (tagged templates only)

    /// <summary>The text as written.</summary>
    public string Raw { get; internal set; } = "";
}

/// <summary>A template literal.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class TemplateExpression : Expression
{
    /// <summary>The literal chunks.</summary>
    public IReadOnlyList<TemplateElement> Quasis { get; internal set; } = [];

    /// <summary>The expressions, in order.</summary>
    public IReadOnlyList<Expression> Expressions { get; internal set; } = [];
}

/// <summary>A template literal with a tag function.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class TaggedTemplateExpression : Expression
{
    /// <summary>The tag.</summary>
    public Expression Tag { get; internal set; } = null!;

    /// <summary>Explicit type arguments, empty when none.</summary>
    public IReadOnlyList<TypeNode> TypeArguments { get; internal set; } = [];

    /// <summary>The template.</summary>
    public TemplateExpression Template { get; internal set; } = null!;
}

/// <summary><c>[a, b]</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ArrayLiteral : Expression
{
    /// <summary>The elements, in order.</summary>
    public IReadOnlyList<Expression?> Elements { get; internal set; } = []; // null = hole
}

/// <summary><c>{ a: 1, b }</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ObjectLiteral : Expression
{
    /// <summary>The properties and members, in source order.</summary>
    public IReadOnlyList<Node> Properties { get; internal set; } = []; // PropertyAssignment | ShorthandProperty | SpreadElement | MethodDeclaration | AccessorDeclaration
}

/// <summary><c>name: value</c> in an object literal.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class PropertyAssignment : MemberNode
{
    /// <summary>The name.</summary>
    public Node Name { get; internal set; } = null!;

    /// <summary>The value.</summary>
    public Expression Value { get; internal set; } = null!;
}

/// <summary><c>name</c> in an object literal.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ShorthandProperty : Node
{
    /// <summary>The name.</summary>
    public Identifier Name { get; internal set; } = null!;

    /// <summary>`{ a = 1 }` is only valid as an assignment pattern.</summary>
    public Expression? Initializer { get; internal set; }
}

/// <summary><c>...expression</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class SpreadElement : Expression
{
    /// <summary>The inner expression.</summary>
    public Expression Expression { get; internal set; } = null!;
}

/// <summary>What functions, methods, accessors and constructors have in common.</summary>
[Experimental("OETS_SYNTAX")]
public interface IFunctionLike
{
    /// <summary>Type parameters, empty when not generic.</summary>
    IReadOnlyList<TypeParameter> TypeParameters { get; }

    /// <summary>The parameters, in order.</summary>
    IReadOnlyList<Parameter> Parameters { get; }

    /// <summary>The written return type, if any.</summary>
    TypeNode? ReturnType { get; }

    /// <summary>Whether it is <c>async</c>.</summary>
    bool IsAsync { get; }
}

/// <summary><c>function</c> used as an expression.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class FunctionExpression : Expression, IFunctionLike
{
    /// <summary>The name.</summary>
    public Identifier? Name { get; internal set; }

    /// <summary>Type parameters, empty when not generic.</summary>
    public IReadOnlyList<TypeParameter> TypeParameters { get; internal set; } = [];

    /// <summary>The parameters, in order.</summary>
    public IReadOnlyList<Parameter> Parameters { get; internal set; } = [];

    /// <summary>The written return type, if any.</summary>
    public TypeNode? ReturnType { get; internal set; }

    /// <summary>The body.</summary>
    public Block Body { get; internal set; } = null!;

    /// <summary>Whether it is <c>async</c>.</summary>
    public bool IsAsync { get; internal set; }

    /// <summary>Whether it is a generator.</summary>
    public bool IsGenerator { get; internal set; }
}

/// <summary><c>(a) =&gt; body</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ArrowFunction : Expression, IFunctionLike
{
    /// <summary>Type parameters, empty when not generic.</summary>
    public IReadOnlyList<TypeParameter> TypeParameters { get; internal set; } = [];

    /// <summary>The parameters, in order.</summary>
    public IReadOnlyList<Parameter> Parameters { get; internal set; } = [];

    /// <summary>The written return type, if any.</summary>
    public TypeNode? ReturnType { get; internal set; }

    /// <summary>The body.</summary>
    public Node Body { get; internal set; } = null!; // Block | Expression

    /// <summary>Whether it is <c>async</c>.</summary>
    public bool IsAsync { get; internal set; }
}

/// <summary>What class declarations and class expressions have in common.</summary>
[Experimental("OETS_SYNTAX")]
public interface IClassLike
{
    /// <summary>The name.</summary>
    Identifier? Name { get; }

    /// <summary>Type parameters, empty when not generic.</summary>
    IReadOnlyList<TypeParameter> TypeParameters { get; }

    /// <summary>The <c>extends</c> clause.</summary>
    HeritageClause? Extends { get; }

    /// <summary>The <c>implements</c> list.</summary>
    IReadOnlyList<TypeReferenceType> Implements { get; }

    /// <summary>The members, in source order.</summary>
    IReadOnlyList<Node> Members { get; }

    /// <summary>Decorators, in source order.</summary>
    IReadOnlyList<Decorator> Decorators { get; }
}

/// <summary>`extends Base&lt;T&gt;`: the base is an arbitrary expression.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class HeritageClause : Node
{
    /// <summary>The inner expression.</summary>
    public Expression Expression { get; internal set; } = null!;

    /// <summary>Explicit type arguments, empty when none.</summary>
    public IReadOnlyList<TypeNode> TypeArguments { get; internal set; } = [];
}

/// <summary><c>class</c> used as an expression.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ClassExpression : Expression, IClassLike
{
    /// <summary>The name.</summary>
    public Identifier? Name { get; internal set; }

    /// <summary>Type parameters, empty when not generic.</summary>
    public IReadOnlyList<TypeParameter> TypeParameters { get; internal set; } = [];

    /// <summary>The <c>extends</c> clause.</summary>
    public HeritageClause? Extends { get; internal set; }

    /// <summary>The <c>implements</c> list.</summary>
    public IReadOnlyList<TypeReferenceType> Implements { get; internal set; } = [];

    /// <summary>The members, in source order.</summary>
    public IReadOnlyList<Node> Members { get; internal set; } = [];

    /// <summary>Decorators, in source order.</summary>
    public IReadOnlyList<Decorator> Decorators { get; internal set; } = [];
}

/// <summary>A prefix operator: <c>! ~ + - typeof void delete</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class UnaryExpression : Expression
{
    /// <summary>The operator as written.</summary>
    public string Operator { get; internal set; } = ""; // ! ~ + - typeof void delete

    /// <summary>The operand.</summary>
    public Expression Operand { get; internal set; } = null!;
}

/// <summary><c>++</c> or <c>--</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class UpdateExpression : Expression
{
    /// <summary>The operator as written.</summary>
    public string Operator { get; internal set; } = ""; // ++ --

    /// <summary>Whether the operator precedes the operand.</summary>
    public bool IsPrefix { get; internal set; }

    /// <summary>The operand.</summary>
    public Expression Operand { get; internal set; } = null!;
}

/// <summary>A binary or logical operator.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class BinaryExpression : Expression
{
    /// <summary>The operator as written.</summary>
    public string Operator { get; internal set; } = ""; // includes && || ?? in instanceof

    /// <summary>The left side.</summary>
    public Expression Left { get; internal set; } = null!;

    /// <summary>The right side.</summary>
    public Expression Right { get; internal set; } = null!;
}

/// <summary><c>=</c> or a compound assignment.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class AssignmentExpression : Expression
{
    /// <summary>The operator as written.</summary>
    public string Operator { get; internal set; } = ""; // = += &&= ...

    /// <summary>The left side.</summary>
    public Expression Left { get; internal set; } = null!; // target; ObjectLiteral/ArrayLiteral act as patterns

    /// <summary>The right side.</summary>
    public Expression Right { get; internal set; } = null!;
}

/// <summary><c>test ? consequent : alternate</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ConditionalExpression : Expression
{
    /// <summary>The condition.</summary>
    public Expression Test { get; internal set; } = null!;

    /// <summary>What applies when the condition holds.</summary>
    public Expression Consequent { get; internal set; } = null!;

    /// <summary>What applies when the condition does not hold, if written.</summary>
    public Expression Alternate { get; internal set; } = null!;
}

/// <summary>A function or method call.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class CallExpression : Expression
{
    /// <summary>What is called.</summary>
    public Expression Callee { get; internal set; } = null!;

    /// <summary>Explicit type arguments, empty when none.</summary>
    public IReadOnlyList<TypeNode> TypeArguments { get; internal set; } = [];

    /// <summary>The arguments, in order.</summary>
    public IReadOnlyList<Expression> Arguments { get; internal set; } = [];

    /// <summary>Written `f?.()`.</summary>
    public bool IsOptional { get; internal set; }
}

/// <summary><c>new C(...)</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class NewExpression : Expression
{
    /// <summary>What is called.</summary>
    public Expression Callee { get; internal set; } = null!;

    /// <summary>Explicit type arguments, empty when none.</summary>
    public IReadOnlyList<TypeNode> TypeArguments { get; internal set; } = [];

    /// <summary>The arguments, in order.</summary>
    public IReadOnlyList<Expression> Arguments { get; internal set; } = [];

    /// <summary>Whether parentheses are written.</summary>
    public bool HasArguments { get; internal set; }
}

/// <summary><c>object.property</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class MemberExpression : Expression
{
    /// <summary>The object being accessed.</summary>
    public Expression Object { get; internal set; } = null!;

    /// <summary>The property.</summary>
    public Expression Property { get; internal set; } = null!; // Identifier | PrivateIdentifier

    /// <summary>Written `a?.b`.</summary>
    public bool IsOptional { get; internal set; }
}

/// <summary><c>object[index]</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ElementAccessExpression : Expression
{
    /// <summary>The object being accessed.</summary>
    public Expression Object { get; internal set; } = null!;

    /// <summary>The index expression.</summary>
    public Expression Index { get; internal set; } = null!;

    /// <summary>Whether it is marked optional.</summary>
    public bool IsOptional { get; internal set; }
}

/// <summary>The comma operator.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class SequenceExpression : Expression
{
    /// <summary>The expressions, in order.</summary>
    public IReadOnlyList<Expression> Expressions { get; internal set; } = [];
}

/// <summary><c>yield</c> or <c>yield*</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class YieldExpression : Expression
{
    /// <summary>The operand.</summary>
    public Expression? Argument { get; internal set; }

    /// <summary>Whether it is <c>yield*</c>.</summary>
    public bool IsDelegate { get; internal set; }
}

/// <summary><c>await argument</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class AwaitExpression : Expression
{
    /// <summary>The operand.</summary>
    public Expression Argument { get; internal set; } = null!;
}

/// <summary><c>this</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ThisExpression : Expression;

/// <summary><c>super</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class SuperExpression : Expression;

/// <summary><c>new.target</c> or <c>import.meta</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class MetaProperty : Expression
{
    /// <summary><c>new</c> or <c>import</c>.</summary>
    public string Meta { get; internal set; } = ""; // new | import

    /// <summary>The property.</summary>
    public string Property { get; internal set; } = ""; // target | meta
}

/// <summary><c>import(...)</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ImportCall : Expression
{
    /// <summary>The operand.</summary>
    public Expression Argument { get; internal set; } = null!;

    /// <summary>The second argument, if any.</summary>
    public Expression? Options { get; internal set; }
}

/// <summary>A parenthesized expression.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ParenthesizedExpression : Expression
{
    /// <summary>The inner expression.</summary>
    public Expression Expression { get; internal set; } = null!;
}

/// <summary><c>expression as Type</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class AsExpression : Expression
{
    /// <summary>The inner expression.</summary>
    public Expression Expression { get; internal set; } = null!;

    /// <summary>The written type, if any.</summary>
    public TypeNode Type { get; internal set; } = null!; // `as const` is a TypeReferenceType named const
}

/// <summary><c>expression satisfies Type</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class SatisfiesExpression : Expression
{
    /// <summary>The inner expression.</summary>
    public Expression Expression { get; internal set; } = null!;

    /// <summary>The written type, if any.</summary>
    public TypeNode Type { get; internal set; } = null!;
}

/// <summary><c>expression!</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class NonNullExpression : Expression
{
    /// <summary>The inner expression.</summary>
    public Expression Expression { get; internal set; } = null!;
}

/// <summary>`&lt;T&gt;expr` (legal in .ts).</summary>
[Experimental("OETS_SYNTAX")]
public sealed class TypeAssertionExpression : Expression
{
    /// <summary>The written type, if any.</summary>
    public TypeNode Type { get; internal set; } = null!;

    /// <summary>The inner expression.</summary>
    public Expression Expression { get; internal set; } = null!;
}

/// <summary>`f&lt;T&gt;` without a call (instantiation expression).</summary>
[Experimental("OETS_SYNTAX")]
public sealed class InstantiationExpression : Expression
{
    /// <summary>The inner expression.</summary>
    public Expression Expression { get; internal set; } = null!;

    /// <summary>Explicit type arguments, empty when none.</summary>
    public IReadOnlyList<TypeNode> TypeArguments { get; internal set; } = [];
}

/// <summary>Placeholder produced after a syntax error so the tree stays well-formed.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ErrorExpression : Expression;

// ---------- types ----------

/// <summary>A keyword type such as <c>string</c> or <c>unknown</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class KeywordType : TypeNode
{
    /// <summary>The keyword.</summary>
    public string Keyword { get; internal set; } = ""; // any unknown never void string number boolean bigint symbol object undefined null this intrinsic
}

/// <summary>A named type with optional type arguments.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class TypeReferenceType : TypeNode
{
    /// <summary>The name.</summary>
    public Expression Name { get; internal set; } = null!; // Identifier | QualifiedName

    /// <summary>Explicit type arguments, empty when none.</summary>
    public IReadOnlyList<TypeNode> TypeArguments { get; internal set; } = [];

    /// <summary>The name as written, dotted when qualified.</summary>
    public string NameText => Name is QualifiedName q ? q.FullName : ((Identifier)Name).Name;
}

/// <summary>A literal used as a type.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class LiteralType : TypeNode
{
    /// <summary>The literal.</summary>
    public Expression Literal { get; internal set; } = null!; // LiteralExpression or UnaryExpression(-, number)
}

/// <summary><c>T[]</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ArrayType : TypeNode
{
    /// <summary>The element type.</summary>
    public TypeNode ElementType { get; internal set; } = null!;
}

/// <summary>One element of a tuple type.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class TupleElement : Node
{
    /// <summary>The label, if any.</summary>
    public Identifier? Label { get; internal set; }

    /// <summary>The written type, if any.</summary>
    public TypeNode Type { get; internal set; } = null!;

    /// <summary>Whether it is marked optional.</summary>
    public bool IsOptional { get; internal set; }

    /// <summary>Whether it is a <c>...</c> element.</summary>
    public bool IsRest { get; internal set; }
}

/// <summary><c>[A, B]</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class TupleType : TypeNode
{
    /// <summary>The elements, in order.</summary>
    public IReadOnlyList<TupleElement> Elements { get; internal set; } = [];
}

/// <summary><c>A | B</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class UnionType : TypeNode
{
    /// <summary>The member types, in order.</summary>
    public IReadOnlyList<TypeNode> Types { get; internal set; } = [];
}

/// <summary><c>A &amp; B</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class IntersectionType : TypeNode
{
    /// <summary>The member types, in order.</summary>
    public IReadOnlyList<TypeNode> Types { get; internal set; } = [];
}

/// <summary>A parenthesized type.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ParenthesizedType : TypeNode
{
    /// <summary>The written type, if any.</summary>
    public TypeNode Type { get; internal set; } = null!;
}

/// <summary>A function or constructor type.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class FunctionType : TypeNode
{
    /// <summary>Type parameters, empty when not generic.</summary>
    public IReadOnlyList<TypeParameter> TypeParameters { get; internal set; } = [];

    /// <summary>The parameters, in order.</summary>
    public IReadOnlyList<Parameter> Parameters { get; internal set; } = [];

    /// <summary>The written return type, if any.</summary>
    public TypeNode ReturnType { get; internal set; } = null!;

    /// <summary>Whether it is a <c>new (...)</c> type.</summary>
    public bool IsConstructor { get; internal set; }

    /// <summary>Whether it is <c>abstract</c>.</summary>
    public bool IsAbstract { get; internal set; }
}

/// <summary><c>{ ... }</c> written as a type.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class TypeLiteral : TypeNode
{
    /// <summary>The members, in source order.</summary>
    public IReadOnlyList<MemberNode> Members { get; internal set; } = [];
}

/// <summary><c>typeof x</c> in a type.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class TypeQuery : TypeNode
{
    /// <summary>The name.</summary>
    public Expression Name { get; internal set; } = null!;

    /// <summary>Explicit type arguments, empty when none.</summary>
    public IReadOnlyList<TypeNode> TypeArguments { get; internal set; } = [];
}

/// <summary><c>keyof</c>, <c>unique</c> or <c>readonly</c> before a type.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class TypeOperator : TypeNode
{
    /// <summary>The operator as written.</summary>
    public string Operator { get; internal set; } = ""; // keyof unique readonly

    /// <summary>The written type, if any.</summary>
    public TypeNode Type { get; internal set; } = null!;
}

/// <summary><c>T[K]</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class IndexedAccessType : TypeNode
{
    /// <summary>The type indexed into.</summary>
    public TypeNode ObjectType { get; internal set; } = null!;

    /// <summary>The index type.</summary>
    public TypeNode IndexType { get; internal set; } = null!;
}

/// <summary><c>C extends E ? A : B</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ConditionalType : TypeNode
{
    /// <summary>The type being checked.</summary>
    public TypeNode CheckType { get; internal set; } = null!;

    /// <summary>The type checked against.</summary>
    public TypeNode ExtendsType { get; internal set; } = null!;

    /// <summary>The type when the check holds.</summary>
    public TypeNode TrueType { get; internal set; } = null!;

    /// <summary>The type when it does not.</summary>
    public TypeNode FalseType { get; internal set; } = null!;
}

/// <summary>`infer U`.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class InferType : TypeNode
{
    /// <summary>The declared type parameter.</summary>
    public TypeParameter TypeParameter { get; internal set; } = null!;
}

/// <summary>`{ [K in keyof T]?: V }`.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class MappedType : TypeNode
{
    /// <summary><c>readonly</c>, <c>+readonly</c> or <c>-readonly</c>, if written.</summary>
    public string? ReadonlyModifier { get; internal set; } // "readonly" | "+readonly" | "-readonly"

    /// <summary>The key variable and its constraint.</summary>
    public TypeParameter Parameter { get; internal set; } = null!; // K in <Constraint>

    /// <summary>The <c>as</c> clause, if any.</summary>
    public TypeNode? NameType { get; internal set; }

    /// <summary><c>?</c>, <c>+?</c> or <c>-?</c>, if written.</summary>
    public string? OptionalModifier { get; internal set; } // "?" | "+?" | "-?"

    /// <summary>The written type, if any.</summary>
    public TypeNode? Type { get; internal set; }
}

/// <summary>`${A}-${B}` type.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class TemplateLiteralType : TypeNode
{
    /// <summary>The literal chunks.</summary>
    public IReadOnlyList<string> Texts { get; internal set; } = [];

    /// <summary>The member types, in order.</summary>
    public IReadOnlyList<TypeNode> Types { get; internal set; } = [];
}

/// <summary><c>x is T</c> or <c>asserts x</c> as a return type.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class TypePredicate : TypeNode
{
    /// <summary>Whether it is an <c>asserts</c> predicate.</summary>
    public bool IsAsserts { get; internal set; }

    /// <summary>The parameter the predicate is about.</summary>
    public Identifier ParameterName { get; internal set; } = null!; // may be `this`

    /// <summary>The written type, if any.</summary>
    public TypeNode? Type { get; internal set; }
}

/// <summary><c>import("m").T</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ImportType : TypeNode
{
    /// <summary>The operand.</summary>
    public string Argument { get; internal set; } = "";

    /// <summary>The name after the import, if any.</summary>
    public Expression? Qualifier { get; internal set; }

    /// <summary>Whether it is written <c>typeof import(...)</c>: the type of the value, not the type the name declares.</summary>
    public bool IsTypeOf { get; internal set; }

    /// <summary>Explicit type arguments, empty when none.</summary>
    public IReadOnlyList<TypeNode> TypeArguments { get; internal set; } = [];
}

/// <summary>Placeholder produced after a syntax error in a type.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ErrorType : TypeNode;

// ---------- type members (interfaces / type literals) ----------

/// <summary>A property of an interface or type literal.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class PropertySignature : MemberNode
{
    /// <summary>The name.</summary>
    public Node Name { get; internal set; } = null!;

    /// <summary>Whether it is marked optional.</summary>
    public bool IsOptional { get; internal set; }

    /// <summary>The written type, if any.</summary>
    public TypeNode? Type { get; internal set; }
}

/// <summary>Whether a method signature is a method, getter or setter.</summary>
[Experimental("OETS_SYNTAX")]
public enum MethodKind
{
    /// <summary>A method.</summary>
    Method,

    /// <summary>A getter.</summary>
    Get,

    /// <summary>A setter.</summary>
    Set,
}

/// <summary>A method of an interface or type literal.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class MethodSignature : MemberNode, IFunctionLike
{
    /// <summary>The name.</summary>
    public Node Name { get; internal set; } = null!;

    /// <summary>Which kind it is.</summary>
    public MethodKind Kind { get; internal set; }

    /// <summary>Whether it is marked optional.</summary>
    public bool IsOptional { get; internal set; }

    /// <summary>Type parameters, empty when not generic.</summary>
    public IReadOnlyList<TypeParameter> TypeParameters { get; internal set; } = [];

    /// <summary>The parameters, in order.</summary>
    public IReadOnlyList<Parameter> Parameters { get; internal set; } = [];

    /// <summary>The written return type, if any.</summary>
    public TypeNode? ReturnType { get; internal set; }

    /// <summary>Whether it is <c>async</c>.</summary>
    public bool IsAsync => false;
}

/// <summary>A call or construct signature.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class CallSignature : MemberNode
{
    /// <summary>Whether it is a construct signature.</summary>
    public bool IsConstruct { get; internal set; }

    /// <summary>Type parameters, empty when not generic.</summary>
    public IReadOnlyList<TypeParameter> TypeParameters { get; internal set; } = [];

    /// <summary>The parameters, in order.</summary>
    public IReadOnlyList<Parameter> Parameters { get; internal set; } = [];

    /// <summary>The written return type, if any.</summary>
    public TypeNode? ReturnType { get; internal set; }
}

/// <summary><c>[key: string]: T</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class IndexSignature : MemberNode
{
    /// <summary>The parameters, in order.</summary>
    public IReadOnlyList<Parameter> Parameters { get; internal set; } = [];

    /// <summary>The written type, if any.</summary>
    public TypeNode? Type { get; internal set; }
}

// ---------- class members ----------

/// <summary>A class field.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class PropertyDeclaration : MemberNode
{
    /// <summary>The name.</summary>
    public Node Name { get; internal set; } = null!; // Identifier | LiteralExpression | ComputedPropertyName | PrivateIdentifier

    /// <summary>Whether it is marked optional.</summary>
    public bool IsOptional { get; internal set; }

    /// <summary>Whether it carries the <c>!</c> definite assignment assertion.</summary>
    public bool IsDefinite { get; internal set; } // x!: T

    /// <summary>The written type, if any.</summary>
    public TypeNode? Type { get; internal set; }

    /// <summary>The initial value, if any.</summary>
    public Expression? Initializer { get; internal set; }

    /// <summary>Whether it is an <c>accessor</c> field.</summary>
    public bool IsAccessor => (Modifiers & Modifiers.Accessor) != 0;
}

/// <summary>Class method or object-literal method. Body is null for overload signatures and abstract members.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class MethodDeclaration : MemberNode, IFunctionLike
{
    /// <summary>The name.</summary>
    public Node Name { get; internal set; } = null!;

    /// <summary>Whether it is marked optional.</summary>
    public bool IsOptional { get; internal set; }

    /// <summary>Type parameters, empty when not generic.</summary>
    public IReadOnlyList<TypeParameter> TypeParameters { get; internal set; } = [];

    /// <summary>The parameters, in order.</summary>
    public IReadOnlyList<Parameter> Parameters { get; internal set; } = [];

    /// <summary>The written return type, if any.</summary>
    public TypeNode? ReturnType { get; internal set; }

    /// <summary>The body.</summary>
    public Block? Body { get; internal set; }

    /// <summary>Whether it is <c>async</c>.</summary>
    public bool IsAsync => (Modifiers & Modifiers.Async) != 0;

    /// <summary>Whether it is a generator.</summary>
    public bool IsGenerator { get; internal set; }
}

/// <summary>A getter or setter with a body, or an abstract one.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class AccessorDeclaration : MemberNode, IFunctionLike
{
    /// <summary>The name.</summary>
    public Node Name { get; internal set; } = null!;

    /// <summary>True for a getter, false for a setter.</summary>
    public bool IsGetter { get; internal set; }

    /// <summary>The parameters, in order.</summary>
    public IReadOnlyList<Parameter> Parameters { get; internal set; } = [];

    /// <summary>The written return type, if any.</summary>
    public TypeNode? ReturnType { get; internal set; } // getter return type or nothing

    /// <summary>The body.</summary>
    public Block? Body { get; internal set; }

    /// <summary>Type parameters, empty when not generic.</summary>
    public IReadOnlyList<TypeParameter> TypeParameters => [];

    /// <summary>Whether it is <c>async</c>.</summary>
    public bool IsAsync => false;
}

/// <summary>A class constructor.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ConstructorDeclaration : MemberNode, IFunctionLike
{
    /// <summary>The parameters, in order.</summary>
    public IReadOnlyList<Parameter> Parameters { get; internal set; } = [];

    /// <summary>The body.</summary>
    public Block? Body { get; internal set; }

    /// <summary>Type parameters, empty when not generic.</summary>
    public IReadOnlyList<TypeParameter> TypeParameters => [];

    /// <summary>The written return type, if any.</summary>
    public TypeNode? ReturnType => null;

    /// <summary>Whether it is <c>async</c>.</summary>
    public bool IsAsync => false;
}

/// <summary>A <c>static { }</c> block.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class StaticBlock : MemberNode
{
    /// <summary>The body.</summary>
    public Block Body { get; internal set; } = null!;
}

/// <summary>A stray <c>;</c> in a class body.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class SemicolonClassElement : Node;

// ---------- statements ----------

/// <summary><c>{ ... }</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class Block : Statement
{
    /// <summary>The statements, in order.</summary>
    public IReadOnlyList<Statement> Statements { get; internal set; } = [];
}

/// <summary><c>;</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class EmptyStatement : Statement;

/// <summary>An expression used as a statement.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ExpressionStatement : Statement
{
    /// <summary>The inner expression.</summary>
    public Expression Expression { get; internal set; } = null!;
}

/// <summary>One <c>name: Type = value</c> of a variable declaration.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class VariableDeclarator : Node
{
    /// <summary>The name.</summary>
    public Expression Name { get; internal set; } = null!; // Identifier | binding pattern

    /// <summary>Whether it carries the <c>!</c> definite assignment assertion.</summary>
    public bool IsDefinite { get; internal set; }

    /// <summary>The written type, if any.</summary>
    public TypeNode? Type { get; internal set; }

    /// <summary>The initial value, if any.</summary>
    public Expression? Initializer { get; internal set; }
}

/// <summary><c>var</c>, <c>let</c>, <c>const</c>, <c>using</c> or <c>await using</c>.</summary>
[Experimental("OETS_SYNTAX")]
public enum VariableKind
{
    /// <summary><c>var</c></summary>
    Var,

    /// <summary><c>let</c></summary>
    Let,

    /// <summary><c>const</c></summary>
    Const,

    /// <summary><c>using</c></summary>
    Using,

    /// <summary><c>await using</c></summary>
    AwaitUsing,
}

/// <summary>A <c>var</c>, <c>let</c> or <c>const</c> with its declarators.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class VariableDeclarationList : Node
{
    /// <summary>Which kind it is.</summary>
    public VariableKind Kind { get; internal set; }

    /// <summary>The declarators, in order.</summary>
    public IReadOnlyList<VariableDeclarator> Declarations { get; internal set; } = [];
}

/// <summary>A variable declaration as a statement.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class VariableStatement : Declaration
{
    /// <summary>The declaration.</summary>
    public VariableDeclarationList List { get; internal set; } = null!;
}

/// <summary>A function declaration.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class FunctionDeclaration : Declaration, IFunctionLike
{
    /// <summary>The name.</summary>
    public Identifier? Name { get; internal set; } // null for `export default function () {}`

    /// <summary>Type parameters, empty when not generic.</summary>
    public IReadOnlyList<TypeParameter> TypeParameters { get; internal set; } = [];

    /// <summary>The parameters, in order.</summary>
    public IReadOnlyList<Parameter> Parameters { get; internal set; } = [];

    /// <summary>The written return type, if any.</summary>
    public TypeNode? ReturnType { get; internal set; }

    /// <summary>The body.</summary>
    public Block? Body { get; internal set; } // null for overloads and `declare function`

    /// <summary>Whether it is <c>async</c>.</summary>
    public bool IsAsync => (Modifiers & Modifiers.Async) != 0;

    /// <summary>Whether it is a generator.</summary>
    public bool IsGenerator { get; internal set; }
}

/// <summary>A class declaration.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ClassDeclaration : Declaration, IClassLike
{
    /// <summary>The name.</summary>
    public Identifier? Name { get; internal set; }

    /// <summary>Type parameters, empty when not generic.</summary>
    public IReadOnlyList<TypeParameter> TypeParameters { get; internal set; } = [];

    /// <summary>The <c>extends</c> clause.</summary>
    public HeritageClause? Extends { get; internal set; }

    /// <summary>The <c>implements</c> list.</summary>
    public IReadOnlyList<TypeReferenceType> Implements { get; internal set; } = [];

    /// <summary>The members, in source order.</summary>
    public IReadOnlyList<Node> Members { get; internal set; } = [];

    /// <summary>Whether it is <c>abstract</c>.</summary>
    public bool IsAbstract => (Modifiers & Modifiers.Abstract) != 0;
}

/// <summary>An interface declaration.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class InterfaceDeclaration : Declaration
{
    /// <summary>The name.</summary>
    public Identifier Name { get; internal set; } = null!;

    /// <summary>Type parameters, empty when not generic.</summary>
    public IReadOnlyList<TypeParameter> TypeParameters { get; internal set; } = [];

    /// <summary>The <c>extends</c> clause.</summary>
    public IReadOnlyList<TypeReferenceType> Extends { get; internal set; } = [];

    /// <summary>The members, in source order.</summary>
    public IReadOnlyList<MemberNode> Members { get; internal set; } = [];
}

/// <summary><c>type Name = ...</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class TypeAliasDeclaration : Declaration
{
    /// <summary>The name.</summary>
    public Identifier Name { get; internal set; } = null!;

    /// <summary>Type parameters, empty when not generic.</summary>
    public IReadOnlyList<TypeParameter> TypeParameters { get; internal set; } = [];

    /// <summary>The written type, if any.</summary>
    public TypeNode Type { get; internal set; } = null!;
}

/// <summary>One member of an enum.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class EnumMember : Node
{
    /// <summary>The doc comment, if any.</summary>
    public JsDocComment? JsDoc { get; internal set; }

    /// <summary>The name.</summary>
    public Node Name { get; internal set; } = null!; // Identifier | string literal

    /// <summary>The initial value, if any.</summary>
    public Expression? Initializer { get; internal set; }
}

/// <summary>An enum declaration.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class EnumDeclaration : Declaration
{
    /// <summary>The name.</summary>
    public Identifier Name { get; internal set; } = null!;

    /// <summary>The members, in source order.</summary>
    public IReadOnlyList<EnumMember> Members { get; internal set; } = [];

    /// <summary>Whether it is declared <c>const</c>.</summary>
    public bool IsConst => (Modifiers & Modifiers.Const) != 0;
}

/// <summary>
/// <c>namespace A { }</c>, <c>module A { }</c>, <c>declare module "name" { }</c> or <c>declare global { }</c>. A dotted name
/// (<c>namespace A.B { }</c>) is read as <c>A</c> holding an exported <c>B</c>.
/// </summary>
[Experimental("OETS_SYNTAX")]
public sealed class NamespaceDeclaration : Declaration
{
    /// <summary>The name, or null for a quoted module name and for <c>declare global</c>.</summary>
    public Identifier? Name { get; internal set; }

    /// <summary>The name of <c>declare module "name"</c>.</summary>
    public LiteralExpression? ModuleName { get; internal set; }

    /// <summary>Whether it is <c>declare global</c>.</summary>
    public bool IsGlobalAugmentation { get; internal set; }

    /// <summary>The statements inside, or null for a shorthand <c>declare module "name";</c>.</summary>
    public IReadOnlyList<Statement>? Body { get; internal set; }

    /// <summary>Whether it holds more than types, so that its name is also a value. An ambient one still emits nothing.</summary>
    public bool IsInstantiated { get; internal set; }

    /// <summary>The name of the object inside the block: the namespace name unless something in the block takes it.</summary>
    internal string ObjectName { get; set; } = "";
}

/// <summary><c>import x = A.B;</c> or <c>import x = require("m");</c>, possibly exported.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ImportAliasDeclaration : Declaration
{
    /// <summary>The local name.</summary>
    public Identifier Name { get; internal set; } = null!;

    /// <summary>The <see cref="Identifier"/> or <see cref="QualifiedName"/> it names; null for the <c>require</c> form.</summary>
    public Expression? Reference { get; internal set; }

    /// <summary>The module of the <c>require</c> form.</summary>
    public LiteralExpression? ModuleSpecifier { get; internal set; }

    /// <summary>Whether it is written <c>import type</c>.</summary>
    public bool IsTypeOnly { get; internal set; }

    /// <summary>Whether the alias names something with a run-time value, so that lowering and printing keep it.</summary>
    public bool HasRuntimeValue { get; internal set; }
}

/// <summary><c>if</c> / <c>else</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class IfStatement : Statement
{
    /// <summary>The condition.</summary>
    public Expression Test { get; internal set; } = null!;

    /// <summary>What applies when the condition holds.</summary>
    public Statement Consequent { get; internal set; } = null!;

    /// <summary>What applies when the condition does not hold, if written.</summary>
    public Statement? Alternate { get; internal set; }
}

/// <summary><c>for (init; test; update)</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ForStatement : Statement
{
    /// <summary>The initialization, if any.</summary>
    public Node? Init { get; internal set; } // VariableDeclarationList | Expression

    /// <summary>The condition.</summary>
    public Expression? Test { get; internal set; }

    /// <summary>The update expression, if any.</summary>
    public Expression? Update { get; internal set; }

    /// <summary>The body.</summary>
    public Statement Body { get; internal set; } = null!;
}

/// <summary><c>for (x in object)</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ForInStatement : Statement
{
    /// <summary>The left side.</summary>
    public Node Left { get; internal set; } = null!; // VariableDeclarationList | Expression

    /// <summary>The right side.</summary>
    public Expression Right { get; internal set; } = null!;

    /// <summary>The body.</summary>
    public Statement Body { get; internal set; } = null!;
}

/// <summary><c>for (x of iterable)</c> and <c>for await</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ForOfStatement : Statement
{
    /// <summary>Whether it is <c>for await</c>.</summary>
    public bool IsAwait { get; internal set; }

    /// <summary>The left side.</summary>
    public Node Left { get; internal set; } = null!;

    /// <summary>The right side.</summary>
    public Expression Right { get; internal set; } = null!;

    /// <summary>The body.</summary>
    public Statement Body { get; internal set; } = null!;
}

/// <summary><c>while</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class WhileStatement : Statement
{
    /// <summary>The condition.</summary>
    public Expression Test { get; internal set; } = null!;

    /// <summary>The body.</summary>
    public Statement Body { get; internal set; } = null!;
}

/// <summary><c>do ... while</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class DoWhileStatement : Statement
{
    /// <summary>The body.</summary>
    public Statement Body { get; internal set; } = null!;

    /// <summary>The condition.</summary>
    public Expression Test { get; internal set; } = null!;
}

/// <summary><c>return</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ReturnStatement : Statement
{
    /// <summary>The operand.</summary>
    public Expression? Argument { get; internal set; }
}

/// <summary><c>break</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class BreakStatement : Statement
{
    /// <summary>The label, if any.</summary>
    public Identifier? Label { get; internal set; }
}

/// <summary><c>continue</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ContinueStatement : Statement
{
    /// <summary>The label, if any.</summary>
    public Identifier? Label { get; internal set; }
}

/// <summary><c>throw</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ThrowStatement : Statement
{
    /// <summary>The operand.</summary>
    public Expression Argument { get; internal set; } = null!;
}

/// <summary>The <c>catch</c> part of a <c>try</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class CatchClause : Node
{
    /// <summary>The caught binding, if any.</summary>
    public Expression? Param { get; internal set; } // Identifier | pattern
    /// <summary>The type annotation of the caught value, if any.</summary>
    public TypeNode? ParamType { get; internal set; }

    /// <summary>The body.</summary>
    public Block Body { get; internal set; } = null!;
}

/// <summary><c>try</c> / <c>catch</c> / <c>finally</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class TryStatement : Statement
{
    /// <summary>The guarded block.</summary>
    public Block Block { get; internal set; } = null!;

    /// <summary>The <c>catch</c> clause, if any.</summary>
    public CatchClause? Handler { get; internal set; }

    /// <summary>The <c>finally</c> block, if any.</summary>
    public Block? Finalizer { get; internal set; }
}

/// <summary>One <c>case</c> or <c>default</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class SwitchCase : Node
{
    /// <summary>The condition.</summary>
    public Expression? Test { get; internal set; } // null = default

    /// <summary>What applies when the condition holds.</summary>
    public IReadOnlyList<Statement> Consequent { get; internal set; } = [];
}

/// <summary><c>switch</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class SwitchStatement : Statement
{
    /// <summary>The value switched on.</summary>
    public Expression Discriminant { get; internal set; } = null!;

    /// <summary>The cases, in order.</summary>
    public IReadOnlyList<SwitchCase> Cases { get; internal set; } = [];
}

/// <summary><c>label: statement</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class LabeledStatement : Statement
{
    /// <summary>The label, if any.</summary>
    public Identifier Label { get; internal set; } = null!;

    /// <summary>The body.</summary>
    public Statement Body { get; internal set; } = null!;
}

/// <summary><c>debugger</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class DebuggerStatement : Statement;

/// <summary><c>with</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class WithStatement : Statement
{
    /// <summary>The object being accessed.</summary>
    public Expression Object { get; internal set; } = null!;

    /// <summary>The body.</summary>
    public Statement Body { get; internal set; } = null!;
}

// ---------- modules ----------

/// <summary>One binding of an import.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ImportSpecifier : Node
{
    /// <summary>The imported identifier; null for default and namespace imports.</summary>
    public Identifier? Imported { get; internal set; } // null for default / namespace
    /// <summary>The exported name being imported, as written.</summary>
    public Node? ImportedName { get; internal set; }   // Identifier or string literal (`import {"a-b" as c}`)

    /// <summary>The local name.</summary>
    public Identifier Local { get; internal set; } = null!;

    /// <summary>Whether it is written with <c>type</c> and so erased.</summary>
    public bool IsTypeOnly { get; internal set; }
}

/// <summary>An <c>import</c> declaration.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ImportDeclaration : Statement
{
    /// <summary>Whether it is written with <c>type</c> and so erased.</summary>
    public bool IsTypeOnly { get; internal set; }

    /// <summary>The default import name, if any.</summary>
    public Identifier? DefaultName { get; internal set; }

    /// <summary>The name of <c>* as name</c>, if any.</summary>
    public Identifier? NamespaceName { get; internal set; }

    /// <summary>The names in braces.</summary>
    public IReadOnlyList<ImportSpecifier> Named { get; internal set; } = [];

    /// <summary>Whether braces are written, even empty.</summary>
    public bool HasNamedClause { get; internal set; }

    /// <summary>The module specifier.</summary>
    public string Source { get; internal set; } = "";

    /// <summary>The module specifier as written, with its quotes.</summary>
    public string SourceRaw { get; internal set; } = "";

    /// <summary>The import attributes as written, if any.</summary>
    public string? AttributesText { get; internal set; }
}

/// <summary>One name of an export list.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ExportSpecifier : Node
{
    /// <summary>The local name.</summary>
    public Node Local { get; internal set; } = null!; // Identifier | string literal

    /// <summary>The name it is exported as, if renamed.</summary>
    public Node? Exported { get; internal set; }

    /// <summary>Whether it is written with <c>type</c> and so erased.</summary>
    public bool IsTypeOnly { get; internal set; }
}

/// <summary><c>export { a, b }</c>, possibly from another module.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ExportNamedDeclaration : Statement
{
    /// <summary>Whether it is written with <c>type</c> and so erased.</summary>
    public bool IsTypeOnly { get; internal set; }

    /// <summary>The exported names.</summary>
    public IReadOnlyList<ExportSpecifier> Specifiers { get; internal set; } = [];

    /// <summary>The module specifier.</summary>
    public string? Source { get; internal set; }

    /// <summary>The module specifier as written, with its quotes.</summary>
    public string? SourceRaw { get; internal set; }
}

/// <summary><c>export * from</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ExportAllDeclaration : Statement
{
    /// <summary>Whether it is written with <c>type</c> and so erased.</summary>
    public bool IsTypeOnly { get; internal set; }

    /// <summary>The name of <c>* as name</c>, if any.</summary>
    public Node? Alias { get; internal set; }

    /// <summary>The module specifier.</summary>
    public string Source { get; internal set; } = "";

    /// <summary>The module specifier as written, with its quotes.</summary>
    public string SourceRaw { get; internal set; } = "";
}

/// <summary><c>export default expression</c>.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ExportDefaultExpression : Statement
{
    /// <summary>The inner expression.</summary>
    public Expression Expression { get; internal set; } = null!;
}

/// <summary>`export = x` / `import x = require()`: CommonJS interop, rejected (TS9006).</summary>
[Experimental("OETS_SYNTAX")]
public sealed class ExportAssignment : Statement
{
    /// <summary>The value of <c>export = value</c>.</summary>
    public Expression Expression { get; internal set; } = null!;
}

/// <summary><c>export as namespace Name;</c>, which names a declaration file's exports as a global.</summary>
[Experimental("OETS_SYNTAX")]
public sealed class NamespaceExportDeclaration : Statement
{
    /// <summary>The global name.</summary>
    public Identifier Name { get; internal set; } = null!;
}
