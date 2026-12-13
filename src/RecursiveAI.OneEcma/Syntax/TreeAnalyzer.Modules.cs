using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma.Syntax;

internal sealed partial class TreeAnalyzer
{
    private bool AtModuleTopLevel(StmtCtx ctx) => _module && ctx == StmtCtx.List && _scope.Kind == ScopeKind.Module;

    private static bool IsWellFormedString(string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            if (char.IsHighSurrogate(s[i]))
            {
                if (i + 1 >= s.Length || !char.IsLowSurrogate(s[i + 1]))
                {
                    return false;
                }

                i++;
            }
            else if (char.IsLowSurrogate(s[i]))
            {
                return false;
            }
        }

        return true;
    }

    private Node VisitModuleItem(Node n, StmtCtx ctx)
    {
        switch (n)
        {
            case ImportDeclaration imp:
                VisitImport(imp, ctx);
                return imp;
            case ExportNamedDeclaration en:
                return VisitExportNamed(en, ctx);
            case ExportDefaultDeclaration ed:
                return VisitExportDefault(ed, ctx);
            case ExportAllDeclaration ea:
                VisitExportAll(ea, ctx);
                return ea;
            default:
                Invalid(n, "a " + n.Kind + " is not a module item");
                return n;
        }
    }

    // ---- import ----------------------------------------------------------------------------

    private void VisitImport(ImportDeclaration imp, StmtCtx ctx)
    {
        if (!_module)
        {
            Report("import-outside-module", Messages.ImportOutsideModule, imp.Start, imp.Start + 6);
        }
        else if (!AtModuleTopLevel(ctx))
        {
            Report("unexpected-token", UnexpectedTokenMessage("import"), imp.Start, imp.Start + 6);
        }

        foreach (ImportSpecifier spec in imp.Specifiers)
        {
            if (spec.Imported is StringLiteral sl && !IsWellFormedString(sl.Value))
            {
                Report("ill-formed-string", Messages.IllFormedExportName, sl.Start, sl.End);
            }

            CheckBindingIdentifier(spec.Local);
            ScopeRules.DeclareLexical(_scope, spec.Local.Name, BindingKind.Import, spec.Local.Span, this);
        }

        CheckAttributes(imp.Attributes);
    }

    // Import attributes: `with { type: "json" }` (ECMA-262 16.2.2).
    private void CheckAttributes(IReadOnlyList<ImportAttribute> attrs)
    {
        if (attrs.Count == 0)
        {
            return;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (ImportAttribute a in attrs)
        {
            string text = a.Key is Identifier id ? id.Name : ((StringLiteral)a.Key).Value;
            if (!seen.Add(text))
            {
                Report("duplicate-attribute", Messages.Format(Messages.ImportAttributeDuplicate, text), a.Key.Start, a.Key.End);
            }
        }
    }

    // ---- export ----------------------------------------------------------------------------

    private void AddExportedName(string name, Span span)
    {
        if (!(_exportedNames ??= new(StringComparer.Ordinal)).TryAdd(name, span))
        {
            Diagnostic? d = Report("duplicate-export", Messages.Format(Messages.DuplicateExport, name), span.Start, span.End);
            d?.SecondaryLabels.Add(new Label(_exportedNames![name], "first exported here"));
        }
    }

    private void CheckModuleExportName(Node name)
    {
        if (name is StringLiteral sl && !IsWellFormedString(sl.Value))
        {
            Report("ill-formed-string", Messages.IllFormedExportName, sl.Start, sl.End);
        }
    }

    private static string ModuleNameText(Node n) => n is Identifier id ? id.Name : ((StringLiteral)n).Value;

    /// <summary>`export` outside the top level of a module is an unexpected token (the parser then reads what follows as an ordinary statement).</summary>
    private void CheckExportPosition(Node n, StmtCtx ctx)
    {
        if (!AtModuleTopLevel(ctx))
        {
            Report("unexpected-token", UnexpectedTokenMessage("export"), n.Start, n.Start + 6);
        }
    }

    private ExportNamedDeclaration VisitExportNamed(ExportNamedDeclaration en, StmtCtx ctx)
    {
        CheckExportPosition(en, ctx);
        if (en.Declaration is { } decl)
        {
            Node newDecl = VisitStmt(decl, StmtCtx.List);
            switch (newDecl)
            {
                case VariableDeclaration vd:
                    var ids = new List<Identifier>();
                    foreach (VariableDeclarator d in vd.Declarations)
                    {
                        ParameterRules.CollectBound(d.Id, ids);
                    }

                    foreach (Identifier id in ids)
                    {
                        AddExportedName(id.Name, id.Span);
                    }

                    break;
                case FunctionDeclaration { Function.Id: { } fid }:
                    AddExportedName(fid.Name, fid.Span);
                    break;
                case ClassDeclaration { Class.Id: { } cid }:
                    AddExportedName(cid.Name, cid.Span);
                    break;
                default:
                    Invalid(decl, "an exported declaration is a var, let, const, function or class declaration");
                    break;
            }

            return ReferenceEquals(newDecl, decl) ? en : new ExportNamedDeclaration(en.Start, en.End, newDecl, en.Specifiers, en.Source, en.Attributes);
        }

        foreach (ExportSpecifier s in en.Specifiers)
        {
            CheckModuleExportName(s.Local);
            if (!ReferenceEquals(s.Exported, s.Local))
            {
                CheckModuleExportName(s.Exported);
            }
        }

        if (en.Source is not null)
        {
            CheckAttributes(en.Attributes);
        }
        else
        {
            // Without `from` the local names are references to this module's bindings (16.2.3.1).
            foreach (ExportSpecifier s in en.Specifiers)
            {
                if (s.Local is StringLiteral sl)
                {
                    Report("unexpected-token", Messages.UnexpectedString, sl.Start, sl.End);
                }
                else if (s.Local is Identifier lid && !CheckReservedWord(lid))
                {
                    CheckIdentifierReference(lid);
                    (_exportedLocals ??= []).Add((lid.Name, lid.Span));
                }
            }
        }

        foreach (ExportSpecifier s in en.Specifiers)
        {
            AddExportedName(ModuleNameText(s.Exported), s.Exported.Span);
        }

        return en;
    }

    private void VisitExportAll(ExportAllDeclaration ea, StmtCtx ctx)
    {
        CheckExportPosition(ea, ctx);
        if (ea.Exported is { } exported)
        {
            CheckModuleExportName(exported);
            AddExportedName(ModuleNameText(exported), exported.Span);
        }

        CheckAttributes(ea.Attributes);
    }

    private ExportDefaultDeclaration VisitExportDefault(ExportDefaultDeclaration ed, StmtCtx ctx)
    {
        CheckExportPosition(ed, ctx);
        int kw = SkipTrivia(ed.Start + 6, ed.End);
        AddExportedName("default", new Span(kw, kw + 7));
        Node decl;
        switch (ed.Declaration)
        {
            case FunctionDeclaration fd:
                decl = VisitDeclaredFunction(fd, allowAnonymous: true);
                break;
            case ClassDeclaration cd:
                {
                    ClassNode c = VisitClass(cd.Class, declaration: true, allowAnonymous: true);
                    decl = new ClassDeclaration(cd.Start, cd.End, c);
                    break;
                }

            case Expression e:
                decl = VisitExpr(e);
                break;
            default:
                Invalid(ed.Declaration, "a " + ed.Declaration.Kind + " cannot be exported as the default");
                decl = ed.Declaration;
                break;
        }

        return ReferenceEquals(decl, ed.Declaration) ? ed : new ExportDefaultDeclaration(ed.Start, ed.End, decl);
    }

    private void CheckExports()
    {
        foreach (var (name, span) in _exportedLocals ?? [])
        {
            if (_scope.Lookup(name) is null)
            {
                Report("undefined-export", Messages.Format(Messages.UndefinedExport, name), span.Start, span.End);
            }
        }
    }
}
