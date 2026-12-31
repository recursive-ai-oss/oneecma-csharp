#!/usr/bin/env python3
# Generates src/RecursiveAI.OneEcma/Syntax/Ast.cs from the compact node table below.
# The output is committed; rerun after editing the table:  python3 tools/gen-ast.py
import os
root = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'src', 'RecursiveAI.OneEcma', 'Syntax', 'Ast.cs')

# name : base | doc | fields: (type, name, doc)
N = []
def n(name, base, doc, *fields): N.append((name, base, doc, fields))

E='Expression'; S='Statement'
n('Identifier', E, 'An identifier used as a reference or a binding name.', ('string','Name','The name, with Unicode escapes decoded.'))
n('PrivateIdentifier', 'Node', 'A private name such as <c>#x</c> in a member access, class element key or <c>#x in obj</c>.', ('string','Name','The name without the leading <c>#</c>.'))
n('NumberLiteral', E, 'A numeric literal.', ('double','Value','The value.'))
n('BigIntLiteral', E, 'A BigInt literal.', ('System.Numerics.BigInteger','Value','The value.'))
n('StringLiteral', E, 'A string literal.', ('string','Value','The cooked value.'))
n('BooleanLiteral', E, 'A <c>true</c> or <c>false</c> literal.', ('bool','Value','The value.'))
n('NullLiteral', E, 'The <c>null</c> literal.')
n('RegExpLiteral', E, 'A regular expression literal.', ('string','Pattern','The source between the slashes.'), ('string','Flags','The flags.'))
n('TemplateElement', 'Node', 'One literal chunk of a template.', ('string?','Cooked','The template value, or <see langword="null"/> when an escape is invalid (allowed only in tagged templates).'), ('string','Raw','The raw template value with line endings normalised to LF.'), ('bool','Tail','True for the last chunk.'))
n('TemplateLiteral', E, 'A template literal.', ('IReadOnlyList<TemplateElement>','Quasis','The literal chunks; one more than <see cref="Expressions"/>.'), ('IReadOnlyList<Expression>','Expressions','The substitutions.'))
n('TaggedTemplate', E, 'A tagged template call.', ('Expression','Tag','The tag expression.'), ('TemplateLiteral','Quasi','The template.'))
n('ThisExpression', E, 'The <c>this</c> keyword.')
n('SuperExpression', E, 'The <c>super</c> keyword; appears only as a member object or call callee.')
n('ArrayLiteral', E, 'An array literal.', ('IReadOnlyList<Node?>','Elements','Expressions or <see cref="SpreadElement"/>; <see langword="null"/> for a hole.'))
n('ObjectLiteral', E, 'An object literal.', ('IReadOnlyList<Node>','Properties','<see cref="Property"/> and <see cref="SpreadElement"/> nodes.'))
n('Property', 'Node', 'A property of an object literal or object pattern.', ('PropertyKind','PropertyKind','Plain, accessor or method.'), ('Node','Key','An <see cref="Identifier"/> (name), literal, or when <see cref="Computed"/> any expression.'), ('bool','Computed','True for <c>[expr]</c> keys.'), ('Node','Value','The value expression, a <see cref="FunctionNode"/> for methods and accessors, or a pattern in an object pattern.'), ('bool','Shorthand','True for <c>{ a }</c> and <c>{ a = 1 }</c>.'))
n('FunctionNode', E, 'Any function: declaration, expression, arrow, method, accessor or constructor.', ('Identifier?','Id','The name, or <see langword="null"/>.'), ('IReadOnlyList<Node>','Params','Binding patterns: <see cref="Identifier"/>, <see cref="ArrayPattern"/>, <see cref="ObjectPattern"/>, <see cref="AssignmentPattern"/> and a final <see cref="RestElement"/>.'), ('Node','Body','A <see cref="BlockStatement"/>, or an expression for a concise arrow body.'), ('bool','IsAsync','True for <c>async</c> functions.'), ('bool','IsGenerator','True for generators.'), ('bool','IsArrow','True for arrow functions.'), ('FunctionFlavor','Flavor','Where the function appears.'), ('bool','IsStrict','True when the body is strict mode code.'), ('bool','HasSimpleParameterList','True when every parameter is a plain identifier (ECMA-262 15.1.1 IsSimpleParameterList).'), ('Scope','Scope','The function scope: parameters, body-level declarations, flags.'), ('bool','UsesArguments','The body (or a nested arrow) refers to <c>arguments</c>.'), ('bool','UsesThis','The body (or a nested arrow) uses <c>this</c>, <c>super</c> or <c>new.target</c>.'), ('bool','HasDirectEval','The body (or a nested arrow) contains a direct <c>eval</c> call.'))
n('ClassNode', E, 'A class declaration or expression body.', ('Identifier?','Id','The class name, or <see langword="null"/>.'), ('Expression?','SuperClass','The <c>extends</c> expression.'), ('IReadOnlyList<Node>','Members','<see cref="MethodDefinition"/>, <see cref="PropertyDefinition"/> and <see cref="StaticBlock"/> nodes.'), ('Scope','Scope','The class scope: the inner name binding and the private names.'))
n('MethodDefinition', 'Node', 'A method, accessor or constructor in a class.', ('ClassMemberKind','MemberKind','Method, getter, setter or constructor.'), ('Node','Key','The key: identifier, literal, <see cref="PrivateIdentifier"/> or computed expression.'), ('bool','Computed','True for <c>[expr]</c> keys.'), ('bool','IsStatic','True for <c>static</c> members.'), ('FunctionNode','Value','The function.'))
n('PropertyDefinition', 'Node', 'A class field.', ('Node','Key','The key: identifier, literal, <see cref="PrivateIdentifier"/> or computed expression.'), ('bool','Computed','True for <c>[expr]</c> keys.'), ('bool','IsStatic','True for <c>static</c> fields.'), ('Expression?','Value','The initializer, evaluated as the body of a method with <c>this</c> bound to the instance (or the class when static).'), ('Scope?','Scope','The scope the initializer runs in.'))
n('StaticBlock', 'Node', 'A <c>static { }</c> block in a class.', ('IReadOnlyList<Node>','Body','The statements.'), ('Scope','Scope','The block scope; it behaves as a method body.'))
n('UnaryExpression', E, 'A prefix operator expression other than <c>++</c> and <c>--</c>.', ('UnaryOp','Operator','The operator.'), ('Expression','Argument','The operand.'))
n('UpdateExpression', E, 'An increment or decrement.', ('bool','IsIncrement','True for <c>++</c>, false for <c>--</c>.'), ('bool','IsPrefix','True for the prefix form.'), ('Expression','Argument','The operand: an identifier or member expression.'))
n('BinaryExpression', E, 'A binary operator expression (not logical).', ('BinaryOp','Operator','The operator.'), ('Node','Left','The left operand; a <see cref="PrivateIdentifier"/> for <c>#x in obj</c>.'), ('Expression','Right','The right operand.'))
n('LogicalExpression', E, 'A short-circuit expression.', ('LogicalOp','Operator','The operator.'), ('Expression','Left','The left operand.'), ('Expression','Right','The right operand.'))
n('AssignmentExpression', E, 'An assignment.', ('AssignOp','Operator','The operator.'), ('Node','Left','The target: identifier, member expression, or for <c>=</c> an <see cref="ArrayPattern"/> or <see cref="ObjectPattern"/>.'), ('Expression','Right','The assigned value.'))
n('ConditionalExpression', E, 'The <c>?:</c> operator.', ('Expression','Test','The condition.'), ('Expression','Consequent','The value when true.'), ('Expression','Alternate','The value when false.'))
n('CallExpression', E, 'A function call.', ('Expression','Callee','The callee; a <see cref="SuperExpression"/> for <c>super(...)</c>.'), ('IReadOnlyList<Node>','Arguments','Expressions and <see cref="SpreadElement"/> nodes.'), ('bool','IsOptional','True for <c>?.(</c>.'), ('bool','IsDirectEvalCandidate','True for a call whose callee is the plain identifier <c>eval</c> (a direct eval when it resolves to the intrinsic).'))
n('NewExpression', E, 'A <c>new</c> expression.', ('Expression','Callee','The constructor expression.'), ('IReadOnlyList<Node>','Arguments','Expressions and <see cref="SpreadElement"/> nodes.'))
n('MemberExpression', E, 'A property access.', ('Expression','Object','The object; a <see cref="SuperExpression"/> for <c>super.x</c>.'), ('Node','Property','An <see cref="Identifier"/> (the name), a <see cref="PrivateIdentifier"/>, or when <see cref="Computed"/> any expression.'), ('bool','Computed','True for <c>a[b]</c>.'), ('bool','IsOptional','True for <c>?.</c>.'))
n('ChainExpression', E, 'The extent of an optional chain: short-circuiting ends here.', ('Expression','Expression','The chain, whose members and calls may be optional.'))
n('SequenceExpression', E, 'A comma expression.', ('IReadOnlyList<Expression>','Expressions','Two or more expressions.'))
n('SpreadElement', 'Node', 'A <c>...x</c> in an array literal, call arguments or object literal.', ('Expression','Argument','The spread operand.'))
n('YieldExpression', E, 'A <c>yield</c> expression.', ('Expression?','Argument','The operand, or <see langword="null"/>.'), ('bool','IsDelegate','True for <c>yield*</c>.'))
n('AwaitExpression', E, 'An <c>await</c> expression.', ('Expression','Argument','The operand.'))
n('MetaProperty', E, '<c>new.target</c> or <c>import.meta</c>.', ('string','Meta','<c>new</c> or <c>import</c>.'), ('string','Property','<c>target</c> or <c>meta</c>.'))
n('ImportCall', E, 'A dynamic <c>import(...)</c>.', ('Expression','Source','The specifier.'), ('Expression?','Options','The second argument, or <see langword="null"/>.'))
n('ErrorExpression', E, 'A placeholder the recovering parser puts where an expression was expected but not found.')
n('ArrayPattern', 'Node', 'An array destructuring pattern.', ('IReadOnlyList<Node?>','Elements','Patterns, <see cref="AssignmentPattern"/> for defaults, a final <see cref="RestElement"/>; <see langword="null"/> for an elision.'))
n('ObjectPattern', 'Node', 'An object destructuring pattern.', ('IReadOnlyList<Node>','Properties','<see cref="Property"/> nodes and a final <see cref="RestElement"/>.'))
n('AssignmentPattern', 'Node', 'A pattern with a default value.', ('Node','Left','The pattern.'), ('Expression','Right','The default.'))
n('RestElement', 'Node', 'A rest parameter or rest element.', ('Node','Argument','The pattern collecting the rest.'))
n('VariableDeclaration', S, 'A <c>var</c>, <c>let</c>, <c>const</c>, <c>using</c> or <c>await using</c> declaration.', ('VarKind','DeclarationKind','The keyword.'), ('IReadOnlyList<VariableDeclarator>','Declarations','The declarators.'))
n('VariableDeclarator', 'Node', 'One binding of a declaration.', ('Node','Id','The binding pattern.'), ('Expression?','Init','The initializer.'))
n('ExpressionStatement', S, 'An expression used as a statement.', ('Expression','Expression','The expression.'), ('string?','Directive','For a directive prologue entry, its raw text between the quotes; otherwise <see langword="null"/>.'))
n('BlockStatement', S, 'A <c>{ }</c> block or function body.', ('IReadOnlyList<Node>','Body','The statements.'), ('Scope?','Scope','The block scope; null for a function body (the function scope holds its declarations).'))
n('EmptyStatement', S, 'A lone <c>;</c>.')
n('IfStatement', S, 'An <c>if</c> statement.', ('Expression','Test','The condition.'), ('Node','Consequent','The statement run when true.'), ('Node?','Alternate','The <c>else</c> statement.'))
n('ForStatement', S, 'A <c>for(;;)</c> loop.', ('Node?','Init','A declaration or expression.'), ('Expression?','Test','The condition.'), ('Expression?','Update','The update expression.'), ('Node','Body','The body.'), ('Scope?','Scope','The loop scope when the init is a lexical declaration.'))
n('ForInStatement', S, 'A <c>for-in</c> loop.', ('Node','Left','A declaration or assignment target.'), ('Expression','Right','The object expression.'), ('Node','Body','The body.'), ('Scope?','Scope','The loop scope when the left side is a lexical declaration.'))
n('ForOfStatement', S, 'A <c>for-of</c> or <c>for await-of</c> loop.', ('Node','Left','A declaration or assignment target.'), ('Expression','Right','The iterable expression.'), ('Node','Body','The body.'), ('bool','IsAwait','True for <c>for await</c>.'), ('Scope?','Scope','The loop scope when the left side is a lexical declaration.'))
n('WhileStatement', S, 'A <c>while</c> loop.', ('Expression','Test','The condition.'), ('Node','Body','The body.'))
n('DoWhileStatement', S, 'A <c>do-while</c> loop.', ('Node','Body','The body.'), ('Expression','Test','The condition.'))
n('ReturnStatement', S, 'A <c>return</c> statement.', ('Expression?','Argument','The value.'))
n('BreakStatement', S, 'A <c>break</c> statement.', ('Identifier?','Label','The target label.'))
n('ContinueStatement', S, 'A <c>continue</c> statement.', ('Identifier?','Label','The target label.'))
n('ThrowStatement', S, 'A <c>throw</c> statement.', ('Expression','Argument','The thrown value.'))
n('TryStatement', S, 'A <c>try</c> statement.', ('BlockStatement','Block','The protected block.'), ('CatchClause?','Handler','The <c>catch</c> clause.'), ('BlockStatement?','Finalizer','The <c>finally</c> block.'))
n('CatchClause', 'Node', 'A <c>catch</c> clause.', ('Node?','Param','The binding pattern, or <see langword="null"/> for <c>catch { }</c>.'), ('BlockStatement','Body','The block.'), ('Scope','Scope','The scope holding the parameter bindings.'))
n('SwitchStatement', S, 'A <c>switch</c> statement.', ('Expression','Discriminant','The switched value.'), ('IReadOnlyList<SwitchCase>','Cases','The clauses.'), ('Scope','Scope','The scope of the case block.'))
n('SwitchCase', 'Node', 'A <c>case</c> or <c>default</c> clause.', ('Expression?','Test','The case value; null for <c>default</c>.'), ('IReadOnlyList<Node>','Consequent','The statements.'))
n('LabeledStatement', S, 'A labelled statement.', ('Identifier','Label','The label.'), ('Node','Body','The statement.'))
n('WithStatement', S, 'A <c>with</c> statement.', ('Expression','Object','The object.'), ('Node','Body','The body.'))
n('DebuggerStatement', S, 'A <c>debugger</c> statement.')
n('FunctionDeclaration', S, 'A function declaration.', ('FunctionNode','Function','The function.'), ('bool','IsAnnexBHoisted','True when the declaration is in a block of sloppy code and also creates a function-level <c>var</c> binding (ECMA-262 B.3.2.1).'))
n('ClassDeclaration', S, 'A class declaration.', ('ClassNode','Class','The class.'))
n('ErrorStatement', S, 'A placeholder for source the recovering parser skipped.')
n('ImportDeclaration', S, 'An <c>import</c> declaration.', ('IReadOnlyList<ImportSpecifier>','Specifiers','The imported bindings; empty for <c>import "m"</c>.'), ('StringLiteral','Source','The module specifier.'), ('IReadOnlyList<ImportAttribute>','Attributes','The <c>with</c> attributes.'))
n('ImportSpecifier', 'Node', 'One imported binding.', ('ImportSpecifierKind','SpecifierKind','Named, default or namespace.'), ('Node?','Imported','For a named import the exported name (<see cref="Identifier"/> or <see cref="StringLiteral"/>); otherwise null.'), ('Identifier','Local','The local binding.'))
n('ImportAttribute', 'Node', 'A <c>with { key: "value" }</c> entry.', ('Node','Key','An <see cref="Identifier"/> or <see cref="StringLiteral"/>.'), ('StringLiteral','Value','The value.'))
n('ExportNamedDeclaration', S, 'An <c>export</c> of a declaration or a list of names.', ('Node?','Declaration','The exported declaration, or null for an export list.'), ('IReadOnlyList<ExportSpecifier>','Specifiers','The listed names.'), ('StringLiteral?','Source','The module re-exported from.'), ('IReadOnlyList<ImportAttribute>','Attributes','The <c>with</c> attributes.'))
n('ExportSpecifier', 'Node', 'One name in an export list.', ('Node','Local','The local (or, with a source, the imported) name: <see cref="Identifier"/> or <see cref="StringLiteral"/>.'), ('Node','Exported','The exported name: <see cref="Identifier"/> or <see cref="StringLiteral"/>.'))
n('ExportDefaultDeclaration', S, 'An <c>export default</c>.', ('Node','Declaration','A <see cref="FunctionDeclaration"/>, <see cref="ClassDeclaration"/> or an expression.'))
n('ExportAllDeclaration', S, 'An <c>export * from</c>.', ('Node?','Exported','The namespace name for <c>export * as x</c>; otherwise null.'), ('StringLiteral','Source','The module.'), ('IReadOnlyList<ImportAttribute>','Attributes','The <c>with</c> attributes.'))
n('Program', 'Node', 'A parsed script, module or eval body.', ('IReadOnlyList<Node>','Body','The statements, including directives as <see cref="ExpressionStatement"/>.'), ('bool','IsModule','True for module code.'), ('bool','IsStrict','True when the code is strict mode code.'), ('Scope','Scope','The global, module or eval scope.'))

HOSTDATA = {
    'FunctionNode': 'An opaque value the host attached when it built the function (null for parsed code); <c>JsRealm.TryGetHostData</c> reads it from the function values this node creates. A class constructor reports the value of its class instead.',
    'ClassNode': 'An opaque value the host attached when it built the class (null for parsed code); <c>JsRealm.TryGetHostData</c> reads it from the class constructor.',
    'PropertyDefinition': 'An opaque value the host attached when it built the field (null for parsed code); <c>JsRealm.TryGetClassMembers</c> reports it with the field.',
}

# Node (statement) is a Node too; Statement/Expression are abstract bases.
out = []
w = out.append
w('// <auto-generated>Generated by tools/gen-ast.py. Edit the table there and regenerate.</auto-generated>')
w('#nullable enable\nnamespace RecursiveAI.OneEcma.Syntax;\n')
w('/// <summary>Every kind of syntax node; the <see cref="Node.Kind"/> of each class.</summary>')
w('public enum NodeKind\n{')
for name, *_ in N:
    w(f'    /// <summary><see cref="{name}"/>.</summary>\n    {name},')
w('}\n')
# Node classes the parser reuses when it discards a function body. Not reused: the program, which is no part of a body, and the
# nodes made only after an error, when no body is dropped. Nothing may remember a reused node by identity past its body.
POOLED = {x[0] for x in N} - {'Program', 'ErrorExpression', 'ErrorStatement'}

for name, base, doc, fields in N:
    w(f'/// <summary>{doc}</summary>')
    params = ', '.join(['int start', 'int end'] + [f'{t} @{f[0].lower()+f[1:]}' for t, f, d in fields])
    w(f'public sealed class {name} : {base}\n{{')
    w(f'    internal {name}({params})\n        : base(start, end)\n    {{')
    for t, f, d in fields:
        w(f'        {f} = @{f[0].lower()+f[1:]};')
    w('    }\n')
    if name in POOLED:
        w(f'    /// <summary>Makes a discarded node over, as the constructor would; only <see cref="NodePool"/> may call it.</summary>')
        w(f'    internal void Reset({params})\n    {{\n        ResetSpan(start, end);')
        for t, f, d in fields:
            w(f'        {f} = @{f[0].lower()+f[1:]};')
        if name in HOSTDATA:
            w('        HostData = null;')
        if name == 'FunctionNode':
            w('        Lazy = null;')
            w('        SelfNameUnused = false;')
        w('    }\n')
    w(f'    /// <inheritdoc/>\n    public override NodeKind Kind => NodeKind.{name};')
    for t, f, d in fields:
        w(f'\n    /// <summary>{d}</summary>\n    public {t} {f} {{ get; {"internal set; " if f == "IsAnnexBHoisted" else "private set; " if name in POOLED else ""}}}')
    if name in HOSTDATA:
        w('\n    /// <summary>' + HOSTDATA[name] + '</summary>\n    public object? HostData { get; internal set; }')
    if name == 'FunctionNode':
        w('\n    /// <summary>Set when the parser left the body out, to be parsed again at the first call.</summary>\n    internal LazyBody? Lazy { get; set; }')
        w('\n    /// <summary>Set by the parser for a named function expression that never says its own name; false when nothing has looked.</summary>\n    internal bool SelfNameUnused { get; set; }')
    w('}\n')
open(root, 'w').write('\n'.join(out))


# ---------------------------------------------------------------------------------------------------------------------
# Second output: the public factory, the shape helpers the validator uses, and the test-side copier.
# ---------------------------------------------------------------------------------------------------------------------
root_dir = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..')
node_names = {x[0] for x in N}
NODE_T = node_names | {'Node', 'Expression', 'Statement'}
ENUMS = {'PropertyKind', 'UnaryOp', 'BinaryOp', 'LogicalOp', 'AssignOp', 'VarKind', 'ClassMemberKind', 'ImportSpecifierKind', 'FunctionFlavor'}
VALUE_T = {'bool', 'double', 'System.Numerics.BigInteger'} | ENUMS
NO_FACTORY = {'ErrorExpression', 'ErrorStatement'}
# Fields the analysis fills in; a factory never takes them (the engine derives them when it validates a tree).
ANALYSIS = {('FunctionNode', x) for x in ['Flavor', 'IsStrict', 'HasSimpleParameterList', 'Scope', 'UsesArguments', 'UsesThis', 'HasDirectEval']}
ANALYSIS |= {(k, 'Scope') for k in ['ClassNode', 'PropertyDefinition', 'StaticBlock', 'BlockStatement', 'ForStatement', 'ForInStatement', 'ForOfStatement', 'CatchClause', 'SwitchStatement', 'Program']}
ANALYSIS |= {('Program', 'IsStrict'), ('CallExpression', 'IsDirectEvalCandidate'), ('FunctionDeclaration', 'IsAnnexBHoisted')}
DEFAULTS = {
    ('FunctionNode', 'Flavor'): '@isArrow ? FunctionFlavor.Arrow : FunctionFlavor.Normal',
    ('FunctionNode', 'IsStrict'): 'false',
    ('FunctionNode', 'HasSimpleParameterList'): 'AllIdentifiers(paramsFrozen)',
    ('FunctionNode', 'Scope'): 'new Scope(ScopeKind.Function, null, span.Start)',
    ('FunctionNode', 'UsesArguments'): 'false',
    ('FunctionNode', 'UsesThis'): 'false',
    ('FunctionNode', 'HasDirectEval'): 'false',
    ('ClassNode', 'Scope'): 'new Scope(ScopeKind.Class, null, span.Start)',
    ('PropertyDefinition', 'Scope'): 'null',
    ('StaticBlock', 'Scope'): 'new Scope(ScopeKind.ClassStaticBlock, null, span.Start)',
    ('BlockStatement', 'Scope'): 'null',
    ('ForStatement', 'Scope'): 'null',
    ('ForInStatement', 'Scope'): 'null',
    ('ForOfStatement', 'Scope'): 'null',
    ('CatchClause', 'Scope'): 'new Scope(ScopeKind.Catch, null, span.Start)',
    ('SwitchStatement', 'Scope'): 'new Scope(ScopeKind.Switch, null, span.Start)',
    ('Program', 'Scope'): 'new Scope(@isModule ? ScopeKind.Module : ScopeKind.Global, null, span.Start)',
    ('Program', 'IsStrict'): '@isModule',
    ('CallExpression', 'IsDirectEvalCandidate'): '@callee is global::RecursiveAI.OneEcma.Syntax.Identifier { Name: "eval", IsParenthesized: false }',
    ('FunctionDeclaration', 'IsAnnexBHoisted'): 'false',
}


def elem(t):
    t = t.strip()
    if t.startswith('IReadOnlyList<'):
        return t[len('IReadOnlyList<'):-1], True
    return t, False


def is_node_t(t):
    e, _ = elem(t)
    return e.rstrip('?') in NODE_T


def cam(f):
    return f[0].lower() + f[1:]


KW = {'object','class','default','event','params','base','operator','checked','string','namespace'}


def cv(f):
    c = cam(f)
    return '@' + c if c in KW else c


def fname(name):
    return {'FunctionNode': 'Function', 'ClassNode': 'Class'}.get(name, name)


def keep(name, f):
    return (name, f[1]) not in ANALYSIS and f[0] not in ('Scope', 'Scope?')


import re


def paramdoc(d):
    return re.sub(r'<see cref="(\w+)"/>', lambda m: m.group(0) if m.group(1) in NODE_T or m.group(1) in ENUMS else '<c>' + m.group(1) + '</c>', d)


def lower_first(s):
    return s[0].lower() + s[1:]


fac = []
fw = fac.append
fw('// <auto-generated>Generated by tools/gen-ast.py. Edit the table there and regenerate.</auto-generated>')
fw('#nullable enable\nusing System.Collections.ObjectModel;\nusing RecursiveAI.OneEcma.Text;\n\nnamespace RecursiveAI.OneEcma.Syntax;\n')
fw('''/// <summary>
/// Builds syntax trees in memory, for a host with its own front end that has no JavaScript text to parse. Every method takes syntactic inputs only:
/// the node's parts, its literal values and its <see cref="Span"/> (UTF-16 offsets into the original text the host names when it compiles the tree).
/// What a parser would work out (scopes, strictness, whether a function uses <c>arguments</c> or <c>this</c>, where a function appears) is never an
/// input: the engine derives it when it validates the tree. Strict mode is written the way source writes it, as a <c>"use strict"</c> directive
/// (an <see cref="ExpressionStatement"/> with a <c>directive</c> text) at the start of a program or function body.
/// Built nodes are immutable. A node may appear once in one tree; build it again to use it twice. Nodes a parser produces only to recover from an
/// error (<c>ErrorExpression</c>, <c>ErrorStatement</c>) cannot be built.
/// </summary>
public static class SyntaxFactory
{
    private static IReadOnlyList<T> Freeze<T>(IEnumerable<T> items, string name, bool allowNull)
    {
        ArgumentNullException.ThrowIfNull(items, name);
        T[] array = items.ToArray();
        if (!allowNull)
        {
            foreach (T item in array)
            {
                if (item is null)
                {
                    throw new ArgumentException("A list element is null.", name);
                }
            }
        }

        return new ReadOnlyCollection<T>(array);
    }

    private static bool AllIdentifiers(IReadOnlyList<Node> parameters)
    {
        foreach (Node p in parameters)
        {
            if (p is not global::RecursiveAI.OneEcma.Syntax.Identifier)
            {
                return false;
            }
        }

        return true;
    }
''')
for name, base, doc, fields in N:
    if name in NO_FACTORY:
        continue
    ps = []
    docs = []
    for f in fields:
        if not keep(name, f):
            continue
        t, fn, d = f
        e, islist = elem(t)
        pt = f'IEnumerable<{e}>' if islist else t
        ps.append(f'{pt} @{cam(fn)}')
        docs.append(f'    /// <param name="{cam(fn)}">{paramdoc(d)}</param>')
    ps.append('Span span')
    docs.append("    /// <param name=\"span\">The node's range in the original text: UTF-16 offsets, start at most end.</param>")
    if base == E:
        ps.append('bool parenthesized = false')
        docs.append('    /// <param name="parenthesized">True when the source wrote the expression inside parentheses (this matters for <c>(a) = 1</c>, <c>(eval)(x)</c> and <c>(a, b) =&gt; x</c>).</param>')
    if name in HOSTDATA:
        ps.append('object? hostData = null')
        docs.append('    /// <param name="hostData">An opaque value the host can read back at run time from the values this node creates.</param>')
    fw('    /// <summary>Creates a node of kind <see cref="NodeKind.' + name + '"/>: ' + doc[0].lower() + doc[1:] + '</summary>')
    for dl in docs:
        fw(dl)
    fw('    /// <returns>The new node.</returns>')
    fw('    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>')
    fw(f'    public static {name} {fname(name)}({", ".join(ps)})\n    {{')
    args = ['span.Start', 'span.End']
    for t, fn, d in fields:
        key = (name, fn)
        if key in DEFAULTS:
            args.append(DEFAULTS[key])
            continue
        e, islist = elem(t)
        v = f'@{cam(fn)}'
        if islist:
            fw(f'        IReadOnlyList<{e}> {cam(fn)}Frozen = Freeze({v}, nameof({v}), {"true" if e.endswith("?") else "false"});')
            args.append(f'{cam(fn)}Frozen')
        else:
            if not t.endswith('?') and t not in VALUE_T:
                fw(f'        ArgumentNullException.ThrowIfNull({v});')
            args.append(v)
    ctor = f'new {name}({", ".join(args)})'
    props = []
    if base == E:
        props.append('IsParenthesized = parenthesized')
    if name in HOSTDATA:
        props.append('HostData = hostData')
    if props:
        fw(f'        return {ctor} {{ {", ".join(props)} }};')
    else:
        fw(f'        return {ctor};')
    fw('    }\n')
fw('}')
open(os.path.join(root_dir, 'src', 'RecursiveAI.OneEcma', 'Syntax', 'SyntaxFactory.g.cs'), 'w').write('\n'.join(fac) + '\n')

# NodeShape: child enumeration and scalar comparison, shared by the validator.
sh = []
sw = sh.append
sw('// <auto-generated>Generated by tools/gen-ast.py. Edit the table there and regenerate.</auto-generated>')
sw('#nullable enable\nnamespace RecursiveAI.OneEcma.Syntax;\n')
sw('internal static class NodeShape\n{')
sw('    /// <summary>Appends the child nodes in field order; absent optional children and array holes are null.</summary>')
sw('    internal static void Children(Node node, List<Node?> sink)\n    {\n        switch (node)\n        {')
for name, base, doc, fields in N:
    cs = []
    for t, fn, d in fields:
        if not is_node_t(t):
            continue
        e, islist = elem(t)
        if islist:
            cs.append(f'                foreach ({e} c in n.{fn}.Iter())\n                {{\n                    sink.Add(c);\n                }}\n\n')
        else:
            cs.append(f'                sink.Add(n.{fn});\n')
    if cs:
        sw(f'            case {name} n:\n' + ''.join(cs) + '                break;\n')
sw('        }\n    }\n')
# Rebuild: a node of a kind with no derived fields, made again over new children (the analyzer's copy of a tree).
DERIVED = {'FunctionNode', 'ClassNode', 'PropertyDefinition', 'StaticBlock', 'BlockStatement', 'ForStatement', 'ForInStatement', 'ForOfStatement', 'CatchClause', 'SwitchStatement', 'Program', 'FunctionDeclaration', 'CallExpression'}
sw('    private static T[] Take<T>(IReadOnlyList<Node?> kids, ref int i, int count)\n    {\n        var result = new T[count];\n        for (int j = 0; j < count; j++)\n        {\n            result[j] = kids[i + j] is T t ? t : default!;\n        }\n\n        i += count;\n        return result;\n    }\n')
sw('    /// <summary>Makes a node of the same kind and scalars as <paramref name="node"/> over new children given in the order of <see cref="Children"/>; kinds that carry analysis results are made by the analyzer.</summary>')
sw('    internal static Node Rebuild(Node node, IReadOnlyList<Node?> kids)\n    {\n        int i = 0;\n        switch (node)\n        {')
for name, base, doc, fields in N:
    if name in DERIVED or name in NO_FACTORY:
        continue
    if not any(is_node_t(t) for t, fn, d in fields):
        continue
    lines = []
    args = ['n.Start', 'n.End']
    for t, fn, d in fields:
        if is_node_t(t):
            e, islist = elem(t)
            if islist:
                lines.append(f'                {e}[] {cv(fn)} = Take<{e}>(kids, ref i, n.{fn}.Count);')
                args.append(cv(fn))
            else:
                lines.append(f'                {t} {cv(fn)} = kids[i++] as {t.rstrip("?")}' + ('' if t.endswith('?') else ' ?? throw new InvalidOperationException()') + ';')
                args.append(cv(fn))
        else:
            args.append(f'n.{fn}')
    init = ' { IsParenthesized = n.IsParenthesized }' if base == E else ''
    sw(f'            case {name} n:\n            {{\n' + '\n'.join(lines) + ('\n' if lines else '') + f'                return new {name}({", ".join(args)}){init};\n            }}\n')
sw('        }\n\n        return node;\n    }\n')
sw('    /// <summary>True when two nodes of the same kind agree in every literal and flag a caller writes (not in what analysis derives).</summary>')
sw('    internal static bool SameScalars(Node a, Node b)\n    {\n        switch (a)\n        {')
for name, base, doc, fields in N:
    cmps = []
    for t, fn, d in fields:
        if is_node_t(t) or t.startswith('Scope') or (name, fn) in ANALYSIS:
            continue
        if t == 'double':
            cmps.append(f'x.{fn}.Equals(y.{fn})')
        else:
            cmps.append(f'x.{fn} == y.{fn}')
    if cmps:
        sw(f'            case {name} x:\n            {{\n                var y = ({name})b;\n                return {" && ".join(cmps)};\n            }}\n')
sw('        }\n\n        return true;\n    }\n}')
open(os.path.join(root_dir, 'src', 'RecursiveAI.OneEcma', 'Syntax', 'NodeShape.g.cs'), 'w').write('\n'.join(sh) + '\n')

# TreeCopier: rebuilds a parsed tree through the public factory only (used by the tests and the test262 runner's --via-factory mode).
cp = []
cw = cp.append
cw('// <auto-generated>Generated by tools/gen-ast.py. Edit the table there and regenerate.</auto-generated>')
cw('#nullable enable\nusing RecursiveAI.OneEcma.Syntax;\nusing RecursiveAI.OneEcma.Text;\n\nnamespace RecursiveAI.OneEcma.Test262;\n')
cw('/// <summary>Rebuilds a tree through <see cref="SyntaxFactory"/>, using only public members of the parsed nodes.</summary>')
cw('public static class TreeCopier\n{')
cw('    /// <summary>Gives a function, class or field a host data value while copying (a test hook); the parsed node has none of its own.</summary>\n    [ThreadStatic]\n    public static Func<Node, object?>? HostDataFor;\n\n    /// <summary>Changes the span of each node while copying (a fuzzing hook); null copies the spans as they are.</summary>\n    [ThreadStatic]\n    public static Func<Node, Span>? SpanFor;\n\n    private static Span SpanOf(Node n) => SpanFor?.Invoke(n) ?? n.Span;\n\n    private static T C<T>(Node n) where T : Node => (T)Copy(n);\n\n    private static T? N<T>(Node? n) where T : Node => n is null ? null : (T)Copy(n);\n\n    private static List<T> L<T>(IEnumerable<Node> xs) where T : Node => xs.Select(x => (T)Copy(x)).ToList();\n\n    private static List<T?> LN<T>(IEnumerable<Node?> xs) where T : Node => xs.Select(x => x is null ? null : (T)Copy(x)).ToList();\n')
cw('    /// <summary>Copies a node and everything below it.</summary>\n    public static Node Copy(Node node)\n    {\n        switch (node)\n        {')
for name, base, doc, fields in N:
    if name in NO_FACTORY:
        cw(f'            case {name}:\n                throw new NotSupportedException("{name} cannot be built");')
        continue
    args = []
    for t, fn, d in fields:
        if (name, fn) in ANALYSIS or t.startswith('Scope'):
            continue
        e, islist = elem(t)
        if islist:
            ee = e.rstrip('?')
            args.append(f'{"LN" if e.endswith("?") else "L"}<{ee}>(n.{fn})')
        elif is_node_t(t):
            tt = t.rstrip('?')
            args.append(f'{"N" if t.endswith("?") else "C"}<{tt}>(n.{fn})')
        else:
            args.append(f'n.{fn}')
    args.append('SpanOf(n)')
    if base == E:
        args.append('parenthesized: n.IsParenthesized')
    if name in HOSTDATA:
        args.append('hostData: HostDataFor?.Invoke(n) ?? n.HostData')
    cw(f'            case {"RecursiveAI.OneEcma.Syntax." + name if name == "Program" else name} n:\n                return SyntaxFactory.{fname(name)}({", ".join(args)});')
cw('            default:\n                throw new NotSupportedException(node.GetType().Name);\n        }\n    }\n}')
open(os.path.join(root_dir, 'tools', 'OneEcma.Test262', 'TreeCopier.g.cs'), 'w').write('\n'.join(cp) + '\n')


# ---------------------------------------------------------------------------------------------------------------------
# Third output: the parser's node constructors, which reuse the nodes of function bodies it has left out of the tree.
# ---------------------------------------------------------------------------------------------------------------------
pool = ['// <auto-generated>Generated by tools/gen-ast.py. Edit the table there and regenerate.</auto-generated>',
        '#nullable enable\nnamespace RecursiveAI.OneEcma.Syntax;\n', 'internal sealed partial class NodePool\n{']
for name, base, doc, fields in N:
    if name not in POOLED:
        continue
    params = ', '.join(['int start', 'int end'] + [f'{t} @{f[0].lower()+f[1:]}' for t, f, d in fields])
    args = ', '.join(['start', 'end'] + [f'@{f[0].lower()+f[1:]}' for t, f, d in fields])
    shelf = '_' + name[0].lower() + name[1:]
    pool.append(f"""    private Shelf<{name}>? {shelf};

    internal {name} {name}({params})
    {{
        if (Depth == 0)
        {{
            return new {name}({args});
        }}

        Shelf<{name}> shelf = {shelf} ?? Add(out {shelf});
        Note(shelf);
        if (shelf.Take() is {{ }} node)
        {{
            node.Reset({args});
            return node;
        }}

        return shelf.Put(new {name}({args}));
    }}
""")
pool[-1] = pool[-1].rstrip('\n')
pool.append('}')
open(os.path.join(root_dir, 'src', 'RecursiveAI.OneEcma', 'Syntax', 'NodePool.g.cs'), 'w').write('\n'.join(pool) + '\n')
