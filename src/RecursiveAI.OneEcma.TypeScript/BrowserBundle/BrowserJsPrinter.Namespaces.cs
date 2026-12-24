using RecursiveAI.OneEcma.TypeScript.Syntax;

namespace RecursiveAI.OneEcma.TypeScript.BrowserBundle;

/// <content>Namespaces, import aliases and <c>export =</c>.</content>
public static partial class BrowserJsPrinter
{
    private sealed partial class Printer
    {
        private NamespaceDeclaration? _namespace;
        private readonly HashSet<Declaration> _declaring = [];
        private readonly HashSet<EnumDeclaration> _mergedEnums = [];
        private readonly Dictionary<EnumDeclaration, List<string>> _enumParts = [];

        private static bool Runs(NamespaceDeclaration n) => !n.IsAmbient && n.IsInstantiated && n.Name is not null && n.Body is not null;

        private bool KeepsAlias(ImportAliasDeclaration a) => !a.IsAmbient && a.HasRuntimeValue && (a.IsExported || _file.ValueReferences.Contains(a.Name.Name));

        /// <summary>Whether to write <c>export</c>: inside a namespace an export is a property instead.</summary>
        private bool Exports(Declaration d) => d.IsExported && _namespace is null;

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

        private void DeclareShared(Declaration d, string name)
        {
            W($"{(Exports(d) ? "export " : "")}{(_namespace is null ? "var" : "let")} {name};");
            NL();
        }

        private void PNamespace(NamespaceDeclaration n)
        {
            string name = n.Name!.Name;
            var outer = _namespace;
            if (_declaring.Contains(n))
            {
                DeclareShared(n, name);
            }

            W($"(function ({n.ObjectName}) {{");
            NL();
            _indent++;
            _namespace = n;
            PlanNamespaces(n.Body!);
            foreach (var s in n.Body!)
            {
                PStmt(s);
                if (s is Declaration { IsExported: true } d && !IsErased(s))
                {
                    string? exported = d switch
                    {
                        FunctionDeclaration f => f.Name?.Name,
                        ClassDeclaration c => c.Name?.Name,
                        EnumDeclaration e => e.Name.Name,
                        _ => null,
                    };
                    if (exported is not null)
                    {
                        W($"{n.ObjectName}.{exported} = {exported};");
                        NL();
                    }
                }
            }

            _namespace = outer;
            _indent--;
            W(outer is not null && n.IsExported
                ? $"}})({name} = {outer.ObjectName}.{name} || ({outer.ObjectName}.{name} = {{}}));"
                : $"}})({name} || ({name} = {{}}));");
            NL();
        }

        private void PNamespaceVariables(VariableStatement vs)
        {
            foreach (var d in vs.List.Declarations)
            {
                if (d.Initializer is not null)
                {
                    bool wrap = d.Name is ObjectBindingPattern;
                    W(wrap ? ";(" : "");
                    PBinding(d.Name);
                    W(" = ");
                    PExpr(d.Initializer);
                    W(wrap ? ");" : ";");
                    NL();
                }
            }
        }

        private void PImportAlias(ImportAliasDeclaration a)
        {
            string name = a.Name.Name;
            string export = Exports(a) ? "export " : "";
            if (a.ModuleSpecifier is { } specifier)
            {
                // whether the module assigns `export =` is not known here: its default export stands for that value
                W($"import * as __tsModule_{name} from {specifier.Raw};");
                NL();
                W($"{export}const {name} = __tsModule_{name}.default ?? __tsModule_{name};");
            }
            else
            {
                if (_namespace is not null && a.IsExported)
                {
                    W($"{_namespace.ObjectName}.{name} = ");
                }
                else
                {
                    W($"{export}const {name} = ");
                }

                PEntity(a.Reference!);
                W(";");
            }

            NL();
        }

        private void PEntity(Expression reference)
        {
            DeepSource.Check();
            if (reference is QualifiedName q)
            {
                PEntity(q.Left);
                W("." + q.Right.Name);
            }
            else
            {
                PExpr(reference);
            }
        }

        private static string Read(Identifier id) => id.NamespaceQualifier is { } space ? space.ObjectName + "." + id.Name : id.Name;
    }
}
