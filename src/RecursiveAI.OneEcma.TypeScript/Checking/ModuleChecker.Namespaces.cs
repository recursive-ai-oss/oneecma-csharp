using RecursiveAI.OneEcma.TypeScript.Syntax;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Checking;

/// <summary>What the blocks of one namespace share: a scope holding everything they export.</summary>
internal sealed class NamespaceInfo(Scope exports)
{
    public Scope ExportScope { get; } = exports;

    public Dictionary<string, Sym> Exports => ExportScope.Symbols;

    /// <summary>Whether the namespace object has been given to the symbol it merges with.</summary>
    public bool Attached { get; set; }
}

/// <summary>Namespaces, module blocks, <c>declare global</c>, import aliases, <c>export =</c> and <c>export as namespace</c>.</summary>
internal sealed partial class ModuleChecker
{
    private readonly Dictionary<NamespaceDeclaration, Scope> _blocks = [];
    private Sym? _moduleSym;

    /// <summary>A shorthand <c>declare module "name";</c>: every name imported from it is <c>any</c>.</summary>
    internal bool AllowsAnyExport { get; set; }

    private const string ExportEquals = "export=";

    private bool IsModuleFile => File.Statements.Any(s => s is ImportDeclaration or ExportNamedDeclaration or ExportAllDeclaration or ExportDefaultExpression or ExportAssignment or NamespaceExportDeclaration || s is Declaration { IsExported: true });

    /// <summary>A declaration file that is not a module describes globals, which only declarations can safely share between modules.</summary>
    private bool IsGlobalDeclarationFile => !IsModuleFile && SourceFileNode.IsDeclarationPath(Path);

    internal bool HasExportAssignment => ExportMap.ContainsKey(ExportEquals);

    // ---------- binding ----------

    private void BindNamespaceDeclaration(NamespaceDeclaration n, Scope scope, bool topLevel)
    {
        if (n.IsGlobalAugmentation)
        {
            BindGlobalAugmentation(n, scope);
            return;
        }

        if (n.ModuleName is { } quoted)
        {
            BindAmbientModule(n, quoted.Value, scope);
            return;
        }

        string name = n.Name!.Name;
        if (!scope.Symbols.TryGetValue(name, out var sym))
        {
            sym = new Sym(name, SymKind.Namespace, this) { Decl = n, Span = n.Name.Span, Doc = DocOf(n), IsReadonlyBinding = true };
            scope.Symbols[name] = sym;
        }
        else if (n.IsInstantiated && sym.Keyword is not null)
        {
            Err("TS2300", $"Duplicate identifier '{name}'.", n.Name.Span);
        }

        sym.Namespace ??= new NamespaceInfo(new Scope(scope));
        var info = sym.Namespace;
        var block = new Scope(info.ExportScope, isFunction: true);
        _blocks[n] = block;
        var body = n.Body ?? [];

        // a later block sees what earlier ones exported, so that interfaces and nested namespaces merge
        foreach (var s in body)
        {
            if (s is Declaration d && IsNamespaceExport(n, d))
            {
                foreach (var declared in DeclaredNamesOf(d))
                {
                    if (info.Exports.TryGetValue(declared, out var earlier))
                    {
                        block.Symbols[declared] = earlier;
                    }
                }
            }
        }

        BindBlock(body, block);
        foreach (var s in body)
        {
            if (s is Declaration d && IsNamespaceExport(n, d))
            {
                foreach (var declared in DeclaredNamesOf(d))
                {
                    if (block.Symbols.TryGetValue(declared, out var exported))
                    {
                        info.Exports[declared] = exported;
                    }
                }
            }
        }

        AttachNamespace(n, sym, info);
        if (topLevel)
        {
            TopLevelDeclared.Add((name, sym));
        }

        if (n.IsExported)
        {
            ExportMap[name] = sym;
        }
    }

    private static bool IsNamespaceExport(NamespaceDeclaration n, Declaration d) => d.IsExported || n.IsAmbient || d.IsAmbient;

    private static IEnumerable<string> DeclaredNamesOf(Declaration d) => d switch
    {
        VariableStatement v => v.List.Declarations.SelectMany(x => PatternNames(x.Name)).Select(i => i.Name),
        FunctionDeclaration { Name: { } f } => [f.Name],
        ClassDeclaration { Name: { } c } => [c.Name],
        InterfaceDeclaration i => [i.Name.Name],
        TypeAliasDeclaration t => [t.Name.Name],
        EnumDeclaration e => [e.Name.Name],
        NamespaceDeclaration { Name: { } m } => [m.Name],
        ImportAliasDeclaration a => [a.Name.Name],
        _ => [],
    };

    /// <summary>Binds the statements of a block in its own scope, keeping their exports out of the file's.</summary>
    private Dictionary<string, Sym> BindBlock(IReadOnlyList<Statement> body, Scope block)
    {
        DeepSource.Check();
        var fileExports = ExportMap;
        ExportMap = [];
        try
        {
            Run(_ctx with { Scope = block, Flow = Flow.Empty(), Fn = null }, () =>
            {
                HoistVars(body, block);
                BindStatements(body, block, topLevel: false);
                return 0;
            });
            return ExportMap;
        }
        finally
        {
            ExportMap = fileExports;
        }
    }

    /// <summary>Gives the namespace's symbol its value: an object of its own, or members on the function, class or enum it merges with.</summary>
    private void AttachNamespace(NamespaceDeclaration n, Sym sym, NamespaceInfo info)
    {
        if (info.Attached)
        {
            return;
        }

        if (sym.Kind == SymKind.Function && sym.ValueThunk is { } function)
        {
            sym.ValueThunk = () =>
            {
                var f = function();
                return Store.NewObject(NamespaceMembers(info, []), f.CallSignatures, f.ConstructSignatures, null, null, f.OuterTypeParameters);
            };
        }
        else if (sym.Kind == SymKind.Enum && sym.ValueThunk is { } enumeration)
        {
            sym.ValueThunk = () =>
            {
                var t = enumeration();
                if (!t.IsError)
                {
                    t.OwnMembersRaw = [.. t.OwnMembersRaw, .. NamespaceMembers(info, t.OwnMembersRaw)];
                }

                return t;
            };
        }
        else if (sym.Kind == SymKind.Class)
        {
            // the class adds the members when it resolves its static side
        }
        else if (n.IsInstantiated && !sym.HasValue)
        {
            sym.HasValue = true;
            sym.ValueThunk = () => Store.NewObject(NamespaceMembers(info, []), [], [], null, null, []);
        }
        else
        {
            return;
        }

        info.Attached = true;
    }

    private List<MemberSymbol> NamespaceMembers(NamespaceInfo info, IReadOnlyList<MemberSymbol> taken)
    {
        var members = new List<MemberSymbol>();
        foreach (var (name, sym) in info.Exports)
        {
            if (sym.HasValueFacet && !taken.Any(m => m.Name == name))
            {
                var s = sym;
                members.Add(new MemberSymbol(Session.Universe, name, () => s.GetValueType() ?? Store.Error) { IsReadonly = s.Resolved().IsConst, Kind = MemberKind.Property, Doc = s.Doc, Span = s.Span });
            }
        }

        return members;
    }

    private void BindGlobalAugmentation(NamespaceDeclaration n, Scope scope)
    {
        var block = new Scope(scope, isFunction: true);
        _blocks[n] = block;
        var body = n.Body ?? [];
        BindBlock(body, block);
        var globals = Session.Globals;
        foreach (var (name, sym) in block.Symbols)
        {
            // adding members to a built-in interface is not supported: replacing it would lose the members it has
            if (sym.HasValueFacet || scope.Parent?.LookupType(name) is null)
            {
                globals.TryAdd(name, sym);
            }
        }
    }

    private void BindAmbientModule(NamespaceDeclaration n, string name, Scope scope)
    {
        bool augmentation = IsModuleFile;
        // a module file's `declare module "m"` adds to m; when m cannot be found it adds nothing, and importing m says so
        var target = augmentation ? Session.LoadFrom(Path, name) : Session.AmbientModule(name);
        if (target is null)
        {
            var unused = new Scope(scope, isFunction: true);
            _blocks[n] = unused;
            BindBlock(n.Body ?? [], unused);
            return;
        }

        if (n.Body is null)
        {
            target.AllowsAnyExport = true;
            return;
        }

        var block = new Scope(scope, isFunction: true);
        _blocks[n] = block;
        var explicitExports = BindBlock(n.Body, block);
        bool assigned = explicitExports.ContainsKey(ExportEquals);
        foreach (var (exported, sym) in explicitExports)
        {
            target.ExportMap.TryAdd(exported, sym);
        }

        foreach (var s in n.Body)
        {
            if (s is Declaration d && !assigned)
            {
                foreach (var declared in DeclaredNamesOf(d))
                {
                    if (block.Symbols.TryGetValue(declared, out var sym) && (d is not ImportAliasDeclaration || d.IsExported))
                    {
                        target.ExportMap.TryAdd(declared, sym);
                    }
                }
            }
        }
    }

    // ---------- export = / import = ----------

    private void BindExportAssignment(ExportAssignment ea, Scope scope)
    {
        Sym sym;
        if (EntityParts(ea.Expression) is { } parts)
        {
            sym = Forward(ExportEquals, ea.Span, () => ResolveEntity(parts, scope));
        }
        else
        {
            sym = new Sym(ExportEquals, SymKind.Variable, this) { Decl = ea, Span = ea.Span, HasValue = true, IsConst = true };
            var ctx = _ctx with { Scope = scope };
            sym.ValueThunk = () => Run(ctx with { Flow = Flow.Empty() }, () => Store.Widen(CheckExpr(ea.Expression, null)));
        }

        ExportMap[ExportEquals] = sym;
    }

    private Sym Forward(string name, SourceSpan span, Func<Sym?> target)
    {
        var sym = new Sym(name, SymKind.Import, this) { Span = span, HasValue = true, HasType = true, IsReadonlyBinding = true };
        sym.ValueThunk = () => Store.Error;
        sym.TypeThunk = () => Store.Error;
        sym.ForwardThunk = target;
        return sym;
    }

    private static string[]? EntityParts(Expression e)
    {
        var parts = new List<string>();
        while (true)
        {
            switch (e)
            {
                case Identifier id:
                    parts.Add(id.Name);
                    parts.Reverse();
                    return [.. parts];
                case QualifiedName q:
                    parts.Add(q.Right.Name);
                    e = q.Left;
                    break;
                case MemberExpression { Property: Identifier p, IsOptional: false } m:
                    parts.Add(p.Name);
                    e = m.Object;
                    break;
                default:
                    return null;
            }
        }
    }

    /// <summary>The symbol a dotted name leads to, through namespaces and module objects.</summary>
    private static Sym? ResolveEntity(string[] parts, Scope scope)
    {
        var sym = scope.LookupAny(parts[0]);
        for (int i = 1; i < parts.Length && sym is not null; i++)
        {
            sym = MemberOfNamespace(sym.Resolved(), parts[i]);
        }

        return sym;
    }

    private static Sym? MemberOfNamespace(Sym container, string name) =>
        container.Namespace?.Exports.GetValueOrDefault(name) ?? container.NamespaceModule?.Invoke()?.ResolveExport(name);

    private void BindImportAlias(ImportAliasDeclaration a, Scope scope)
    {
        Sym sym;
        if (a.ModuleSpecifier is { } specifier)
        {
            sym = Forward(a.Name.Name, a.Name.Span, () => Session.LoadFrom(Path, specifier.Value)?.ModuleObject());
        }
        else
        {
            var parts = a.Reference is null ? null : EntityParts(a.Reference);
            sym = Forward(a.Name.Name, a.Name.Span, () => parts is null ? null : ResolveEntity(parts, scope));
        }

        sym.Decl = a;
        sym.IsTypeOnly = a.IsTypeOnly;
        sym.IsConst = true;
        scope.Symbols[a.Name.Name] = sym;
        if (ReferenceEquals(scope, ModuleScope))
        {
            TopLevelDeclared.Add((a.Name.Name, sym));
        }
        if (a.IsExported)
        {
            ExportMap[a.Name.Name] = sym;
        }
    }

    /// <summary>What <c>import x = require(...)</c> names: the <c>export =</c> value, or else the module's namespace.</summary>
    internal Sym? ModuleObject()
    {
        if (ExportMap.ContainsKey(ExportEquals))
        {
            return ResolveExport(ExportEquals);
        }

        if (_moduleSym is null)
        {
            _moduleSym = new Sym(Path, SymKind.Import, this) { HasValue = true, IsReadonlyBinding = true, NamespaceModule = () => this };
            _moduleSym.ValueThunk = () => Store.Error;
            _moduleSym.NamespaceThunk = () => ModuleNamespaceType(this);
        }

        return _moduleSym;
    }

    /// <summary>A name looked up in a module that uses <c>export =</c>: the default export, or a member of the assigned value.</summary>
    private Sym? ExportOfAssignment(string name)
    {
        if (ResolveExport(ExportEquals) is not { } assigned)
        {
            return null;
        }

        if (name == "default")
        {
            return assigned;
        }

        if (MemberOfNamespace(assigned, name) is { } member)
        {
            return member.Resolved();
        }

        if (assigned.GetValueType() is not { } type || (!type.IsError && type.Kind != TypeKind.Any && Store.FindProperty(type, name) is null))
        {
            return null;
        }

        var sym = new Sym(name, SymKind.Variable, this) { HasValue = true, IsConst = true };
        sym.ValueThunk = () => type.IsError || type.Kind == TypeKind.Any ? type : Store.FindProperty(type, name)!.Type;
        return sym;
    }

    private void BindNamespaceExport(NamespaceExportDeclaration d)
    {
        var sym = Forward(d.Name.Name, d.Name.Span, ModuleObject);
        sym.Decl = d;
        Session.Globals.TryAdd(d.Name.Name, sym);
    }

    // ---------- checking ----------

    private void CheckNamespace(NamespaceDeclaration n)
    {
        if (!_blocks.TryGetValue(n, out var block) || n.Body is null)
        {
            return;
        }

        var ctx = new Ctx { Scope = block, Flow = Flow.Empty(), This = Store.Undefined };
        Run(ctx, () =>
        {
            CheckStatements(n.Body);
            return 0;
        });
    }

    private void CheckImportAlias(ImportAliasDeclaration a)
    {
        if (a.ModuleSpecifier is { } specifier)
        {
            if (Session.LoadFrom(Path, specifier.Value) is null)
            {
                Err("TS2307", $"Cannot find module '{specifier.Value}' or its corresponding type declarations.", specifier);
            }

            return;
        }

        if (a.Reference is null || EntityParts(a.Reference) is not { } parts)
        {
            return;
        }

        var sym = CurrentScope.LookupAny(parts[0]);
        if (sym is null)
        {
            Err("TS2503", $"Cannot find namespace '{parts[0]}'.", a.Reference);
            return;
        }

        for (int i = 1; i < parts.Length; i++)
        {
            var next = MemberOfNamespace(sym.Resolved(), parts[i]);
            if (next is null)
            {
                Err("TS2694", $"Namespace '{parts[i - 1]}' has no exported member '{parts[i]}'.", a.Reference);
                return;
            }

            sym = next;
        }
    }

    // ---------- type-only imports ----------

    private static bool IsImportedAsTypeOnly(Sym sym) => sym.IsTypeOnly && sym.Kind == SymKind.Import;

    // ---------- using ----------

    private void CheckDisposable(VariableDeclarator d, TypeSymbol type, bool isAsync)
    {
        foreach (var part in Store.Constituents(type))
        {
            if (part.IsError || part.Kind is TypeKind.Any or TypeKind.Null or TypeKind.Undefined or TypeKind.Never || part.IsGeneric
                || Store.FindProperty(part, "@@dispose") is not null || (isAsync && Store.FindProperty(part, "@@asyncDispose") is not null))
            {
                continue;
            }

            Err(isAsync ? "TS2851" : "TS2850",
                isAsync
                    ? "The initializer of an 'await using' declaration must be either an object with a '[Symbol.asyncDispose]()' or '[Symbol.dispose]()' method, or be 'null' or 'undefined'."
                    : "The initializer of a 'using' declaration must be either an object with a '[Symbol.dispose]()' method, or be 'null' or 'undefined'.",
                d.Initializer!.Span);
            return;
        }
    }
}
