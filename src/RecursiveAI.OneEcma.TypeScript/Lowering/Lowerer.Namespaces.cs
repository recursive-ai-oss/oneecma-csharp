using RecursiveAI.OneEcma.Text;
using RecursiveAI.OneEcma.TypeScript.Syntax;
using Es = RecursiveAI.OneEcma.Syntax;
using F = RecursiveAI.OneEcma.Syntax.SyntaxFactory;

namespace RecursiveAI.OneEcma.TypeScript.Lowering;

// Namespaces, import aliases and `export =`. A namespace lowers to the object pattern TypeScript documents:
// `var A; (function (A) { ... })(A || (A = {}));`, its exports becoming properties of `A`.
internal sealed partial class Lowerer
{
    /// <summary>The namespace whose body is being lowered.</summary>
    private NamespaceDeclaration? _namespace;

    /// <summary>Namespace blocks that have to declare the variable holding their object.</summary>
    private readonly HashSet<Declaration> _declaring = [];
    private readonly HashSet<EnumDeclaration> _mergedEnums = [];
    private readonly Dictionary<EnumDeclaration, List<string>> _enumParts = [];

    private static bool Runs(NamespaceDeclaration n) => !n.IsAmbient && n.IsInstantiated && n.Name is not null && n.Body is not null;

    /// <summary>
    /// Picks, for each namespace name in a statement list that no class or function declares, the statement that declares the
    /// variable. An enum of the same name shares the object, so either may be that statement.
    /// </summary>
    private void PlanNamespaces(IReadOnlyList<Statement> statements)
    {
        var namespaces = statements.OfType<NamespaceDeclaration>().Where(Runs).Select(n => n.Name!.Name).ToHashSet();
        // an enum written in parts shares one object the same way, and a part may name the members of another
        var parts = statements.OfType<EnumDeclaration>().Where(e => !e.IsAmbient).GroupBy(e => e.Name.Name).Where(g => g.Count() > 1).ToList();
        foreach (var group in parts)
        {
            var all = group.SelectMany(e => e.Members).Select(m => EnumKey(m.Name)).ToList();
            foreach (var part in group)
            {
                _enumParts[part] = all;
            }
        }

        namespaces.UnionWith(parts.Select(g => g.Key));
        if (namespaces.Count == 0)
        {
            return;
        }

        var declared = statements.Select(x => x switch
        {
            ClassDeclaration { IsAmbient: false, Name: { } c } => c.Name,
            FunctionDeclaration { IsAmbient: false, Body: not null, Name: { } f } => f.Name,
            _ => "",
        }).ToHashSet();
        foreach (var s in statements)
        {
            string? name = s switch
            {
                NamespaceDeclaration n when Runs(n) => n.Name!.Name,
                EnumDeclaration { IsAmbient: false } e when namespaces.Contains(e.Name.Name) => e.Name.Name,
                _ => null,
            };
            if (s is EnumDeclaration merged && name is not null)
            {
                _mergedEnums.Add(merged);
            }

            if (name is not null && declared.Add(name))
            {
                _declaring.Add((Declaration)s);
            }
        }
    }

    private void LowerNamespace(NamespaceDeclaration n, List<Es.Node> into, bool topLevel)
    {
        var span = Sp(n);
        string name = n.Name!.Name;
        var outer = _namespace;
        Es.Identifier Id(string text) => F.Identifier(text, span);
        if (_declaring.Contains(n))
        {
            DeclareShared(n, n.Name, into, topLevel);
        }

        var body = new List<Es.Node>();
        _namespace = n;
        try
        {
            PlanNamespaces(n.Body!);
            foreach (var s in n.Body!)
            {
                LowerStatement(s, body, topLevel: false);
                if (s is Declaration { IsExported: true } d && !IsErased(s))
                {
                    switch (d)
                    {
                        case FunctionDeclaration { Name: { } f }:
                            body.Add(ExportToNamespace(f, Sp(d)));
                            break;
                        case ClassDeclaration { Name: { } c }:
                            body.Add(ExportToNamespace(c, Sp(d)));
                            break;
                        case EnumDeclaration e:
                            body.Add(ExportToNamespace(e.Name, Sp(d)));
                            break;
                    }
                }
            }
        }
        finally
        {
            _namespace = outer;
        }

        var function = F.Function(null, [Id(n.ObjectName)], F.BlockStatement(body, span), false, false, false, span, parenthesized: true);
        Es.Expression argument;
        if (outer is not null && n.IsExported)
        {
            // `B = A.B || (A.B = {})`
            Es.Expression Property() => F.MemberExpression(Id(outer.ObjectName), Id(name), false, false, span);
            var create = F.AssignmentExpression(Es.AssignOp.Assign, Property(), F.ObjectLiteral([], span), span, true);
            argument = F.AssignmentExpression(Es.AssignOp.Assign, Id(name), F.LogicalExpression(Es.LogicalOp.Or, Property(), create, span), span);
        }
        else
        {
            argument = SharedObject(name, span);
        }

        into.Add(F.ExpressionStatement(F.CallExpression(function, [argument], false, span), null, span));
    }

    private void DeclareShared(Declaration d, Identifier name, List<Es.Node> into, bool topLevel)
    {
        var span = Sp(d);
        var variable = F.VariableDeclaration(topLevel ? Es.VarKind.Var : Es.VarKind.Let, [F.VariableDeclarator(F.Identifier(name.Name, Sp(name)), null, span)], span);
        into.Add(d.IsExported && !_cell && topLevel ? F.ExportNamedDeclaration(variable, [], null, [], span) : variable);
    }

    /// <summary><c>A || (A = {})</c></summary>
    private static Es.LogicalExpression SharedObject(string name, Span span) => F.LogicalExpression(
        Es.LogicalOp.Or,
        F.Identifier(name, span),
        F.AssignmentExpression(Es.AssignOp.Assign, F.Identifier(name, span), F.ObjectLiteral([], span), span, true),
        span);

    private Es.ExpressionStatement ExportToNamespace(Identifier name, Span span) => F.ExpressionStatement(
        F.AssignmentExpression(Es.AssignOp.Assign, F.MemberExpression(F.Identifier(_namespace!.ObjectName, span), F.Identifier(name.Name, span), false, false, span), F.Identifier(name.Name, span), span),
        null,
        span);

    /// <summary><c>export const a = 1</c> in a namespace assigns the property; without a value there is nothing to do.</summary>
    private void LowerNamespaceVariables(VariableStatement vs, List<Es.Node> into)
    {
        foreach (var d in vs.List.Declarations)
        {
            if (d.Initializer is not null)
            {
                var value = GuardDestructure(d.Name, d.Initializer, Lower(d.Initializer))!;
                into.Add(F.ExpressionStatement(F.AssignmentExpression(Es.AssignOp.Assign, BindingTarget(d.Name), value, Sp(d)), null, Sp(d)));
            }
        }
    }

    private bool KeepsAlias(ImportAliasDeclaration a) => !a.IsAmbient && a.HasRuntimeValue && (a.IsExported || _cell || _file.ValueReferences.Contains(a.Name.Name));

    private void LowerImportAlias(ImportAliasDeclaration a, List<Es.Node> into, bool topLevel)
    {
        var span = Sp(a);
        Es.Expression value;
        if (a.ModuleSpecifier is { } specifier)
        {
            string source = ResolveSpecifier(specifier.Value);
            bool assigned = _m.UsesExportAssignment(specifier.Value);
            if (!_cell)
            {
                var local = F.Identifier(a.Name.Name, Sp(a.Name));
                var imported = F.ImportSpecifier(assigned ? Es.ImportSpecifierKind.Default : Es.ImportSpecifierKind.Namespace, null, local, span);
                into.Add(F.ImportDeclaration([imported], F.StringLiteral(source, span), [], span));
                if (a.IsExported)
                {
                    var spec = F.ExportSpecifier(F.Identifier(a.Name.Name, span), F.Identifier(a.Name.Name, span), span);
                    into.Add(F.ExportNamedDeclaration(null, [spec], null, [], span));
                }

                return;
            }

            value = F.AwaitExpression(F.ImportCall(F.StringLiteral(source, span), null, span), span);
            if (assigned)
            {
                value = F.MemberExpression(value, F.Identifier("default", span), false, false, span);
            }
        }
        else
        {
            value = EntityName(a.Reference!);
        }

        if (_namespace is not null && a.IsExported)
        {
            into.Add(F.ExpressionStatement(F.AssignmentExpression(Es.AssignOp.Assign, Lower(a.Name), value, span), null, span));
            return;
        }

        var kind = _cell && topLevel ? Es.VarKind.Var : Es.VarKind.Const;
        var declaration = F.VariableDeclaration(kind, [F.VariableDeclarator(F.Identifier(a.Name.Name, Sp(a.Name)), value, span)], span);
        into.Add(a.IsExported && !_cell ? F.ExportNamedDeclaration(declaration, [], null, [], span) : declaration);
    }

    private Es.Expression EntityName(Expression reference)
    {
        DeepSource.Check();
        return reference is QualifiedName q
            ? F.MemberExpression(EntityName(q.Left), F.Identifier(q.Right.Name, Sp(q.Right)), false, false, Sp(q))
            : Lower(reference);
    }
}
