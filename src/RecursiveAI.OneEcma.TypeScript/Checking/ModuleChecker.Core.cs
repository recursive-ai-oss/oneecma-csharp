using RecursiveAI.OneEcma.TypeScript.Syntax;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Checking;

/// <summary>Everything the checker needs to know about the code being checked besides the file itself.</summary>
internal sealed record Ctx
{
    public Scope Scope { get; init; } = null!;

    public Flow Flow { get; init; } = Flow.Empty();

    public FnCtx? Fn { get; init; }

    /// <summary>Declarations of the classes whose bodies enclose the code (innermost last).</summary>
    public IReadOnlyList<TypeSymbol> Classes { get; init; } = [];

    /// <summary>Type of `this` (instance side in instance members, static side in static members).</summary>
    public TypeSymbol? This { get; init; }

    public TypeSymbol? SuperInstance { get; init; }

    public TypeSymbol? SuperStatic { get; init; }

    public bool InConstContext { get; init; }
}

internal sealed class FnCtx
{
    public TypeSymbol? DeclaredReturn { get; init; }

    public TypeSymbol? ContextualReturn { get; init; }

    public bool IsAsync { get; init; }

    public bool IsGenerator { get; init; }

    public List<TypeSymbol> Returns { get; } = [];

    public List<TypeSymbol> Yields { get; } = [];

    public bool HasBareReturn { get; set; }

    public bool IsArrow { get; init; }

    /// <summary>A returned expression is being checked and the return type is inferred from it.</summary>
    public bool InReturn { get; set; }

    public bool IsConstructor { get; init; }

    /// <summary>The function this one is written in.</summary>
    public FnCtx? Parent { get; init; }
}

/// <summary>Per-compilation state shared by all modules: the type store, loaded modules and the module host.</summary>
internal sealed class CheckSession
{
    internal CheckSession(TypeUniverse universe, IModuleSources? host, ISymbolProvider? symbols)
    {
        Universe = universe;
        Host = host;
        Symbols = symbols;
    }

    internal TypeUniverse Universe { get; }

    internal TypeStore Store => Universe.Store;

    internal IModuleSources? Host { get; }


    internal ISymbolProvider? Symbols { get; }

    /// <summary>False when the caller only wants modules loaded and bound: imports are followed, no types are checked.</summary>
    internal bool TypeCheck { get; init; } = true;

    internal Dictionary<string, ModuleChecker> Modules { get; } = [];

    /// <summary>Modules loaded by earlier checks of the same REPL, reused as they are (see <see cref="ReplEnvironment"/>).</summary>
    internal Dictionary<string, ModuleChecker>? Shared { get; init; }

    /// <summary>Modules parsed before the session started, by path.</summary>
    internal Dictionary<string, SourceFileNode>? Parsed { get; init; }

    /// <summary>How many deferring type positions (array element, tuple, function, object literal, interface type argument) enclose what is being resolved.</summary>
    internal int DeferDepth { get; set; }

    /// <summary>Nesting of recursive generic alias instantiations in progress (bounds non-regular recursion such as `type N&lt;T&gt; = T | N&lt;T[]&gt;`).</summary>
    internal int InstantiationDepth { get; set; }

    private SourceSpan? _faultSpan;
    private string? _faultPath;

    /// <summary>Exception filter: remembers the innermost statement an exception passed through (the first call wins), so an internal fault can name its line. Always false.</summary>
    internal bool NoteFault(SourceSpan span, string path)
    {
        if (_faultSpan is null)
        {
            _faultSpan = span;
            _faultPath = path;
        }

        return false;
    }

    internal (SourceSpan Span, string? Path) TakeFault()
    {
        var r = (_faultSpan ?? default, _faultPath);
        _faultSpan = null;
        _faultPath = null;
        return r;
    }

    /// <summary>Class declaration to its accepted base class instance type, across modules; lets a cyclic `extends` be refused (TS2506) instead of looping.</summary>
    internal Dictionary<TypeSymbol, TypeSymbol> ClassBases { get; } = [];

    /// <summary>
    /// A limit, the stack or a fault stopped part of this check. What it made may be half there, so none of it is kept for later
    /// checks: they answer as a new universe would.
    /// </summary>
    internal bool Refused { get; set; }

    /// <summary>The check has run out of its size. That is reported once, and nothing more is checked.</summary>
    internal bool Stopped { get; set; }

    internal void MarkUnreached()
    {
        if (Stopped)
        {
            foreach (var m in Modules.Values.Where(m => !m.Finished && !m.IsUntyped && !m.IsLib))
            {
                m.NotReached();
            }
        }
    }

    /// <summary>Loads (parses and binds) a module once; null when the host has no such file.</summary>
    internal ModuleChecker? Load(string path)
    {
        if (Modules.TryGetValue(path, out var m))
        {
            return m;
        }

        if (Shared is not null && Shared.TryGetValue(path, out var shared))
        {
            Modules[path] = shared;
            return shared;
        }

        if (Host is null || !Host.TryGetSource(path, out string text))
        {
            return null;
        }

        var file = Parsed is not null && Parsed.TryGetValue(path, out var ready) && ready.File.Text == text
            ? ready
            : Parser.Parse(path, text, Universe.Extension);
        Universe.Saw(file);
        m = new ModuleChecker(this, file, path, isLib: false, isCell: false) { IsUntyped = TypeScriptPaths.IsJavaScript(path) };
        Modules[path] = m;
        m.Bind(Universe.IsBrowserModule(path) ? Universe.DomScope : null);
        return m;
    }

    internal ModuleChecker? LoadFrom(string fromPath, string specifier)
    {
        var loaded = Host is not null && Host.TryResolve(fromPath, specifier, out string resolved) ? Load(resolved) : null;
        return loaded ?? FindAmbientModule(specifier);
    }

    /// <summary>Names declared by <c>declare global</c> and <c>export as namespace</c>, visible to every module of this check.</summary>
    internal Dictionary<string, Sym> Globals { get; } = [];

    private readonly Dictionary<Scope, Scope> _globalScopes = [];

    internal Scope GlobalsOver(Scope parent)
    {
        if (!_globalScopes.TryGetValue(parent, out var scope))
        {
            _globalScopes[parent] = scope = new Scope(parent, symbols: Globals);
        }

        return scope;
    }

    private readonly Dictionary<string, ModuleChecker> _ambientModules = [];

    internal ModuleChecker AmbientModule(string name)
    {
        if (!_ambientModules.TryGetValue(name, out var module))
        {
            var file = Parser.Parse(name, "", Universe.Extension);
            _ambientModules[name] = module = new ModuleChecker(this, file, name, isLib: false, isCell: false);
        }

        return module;
    }

    private ModuleChecker? FindAmbientModule(string specifier)
    {
        if (_ambientModules.TryGetValue(specifier, out var exact))
        {
            return exact;
        }

        // `declare module "*.css"`
        foreach (var (pattern, module) in _ambientModules)
        {
            int star = pattern.IndexOf('*', StringComparison.Ordinal);
            if (star >= 0 && specifier.Length >= pattern.Length - 1
                && specifier.StartsWith(pattern[..star], StringComparison.Ordinal) && specifier.EndsWith(pattern[(star + 1)..], StringComparison.Ordinal))
            {
                return module;
            }
        }

        return null;
    }
}

internal sealed partial class ModuleChecker
{
    private readonly List<TypeScriptDiagnostic> _diags = [];
    private readonly HashSet<string> _diagKeys = [];
    private Ctx _ctx = null!;
    private int _speculative;
    private int _specErrors;
    private bool _bound;

    public ModuleChecker(CheckSession session, SourceFileNode file, string path, bool isLib, bool isCell)
    {
        Session = session;
        File = file;
        Path = path;
        IsLib = isLib;
        IsCell = isCell;
    }

    public CheckSession Session { get; }

    public TypeStore Store => Session.Store;

    public SourceFileNode File { get; }

    public string Path { get; }

    public bool IsLib { get; }

    public bool IsCell { get; }

    public Scope ModuleScope { get; private set; } = null!;

    public IReadOnlyList<TypeScriptDiagnostic> Diagnostics => _diags;

    public Dictionary<string, Sym> ExportMap { get; private set; } = [];

    private readonly List<Func<ModuleChecker?>> _starExports = [];

    /// <summary>Ordered top-level declarations a cell adds to the REPL.</summary>
    public List<(string Name, Sym Sym)> TopLevelDeclared { get; } = [];

    // ---------- diagnostics ----------

    /// <summary>
    /// Turns an exception the checker could not avoid (a self-referential declaration it did not foresee, nesting past the stack) into an error diagnostic,
    /// so a cell or bundle that trips it fails with a message instead of taking the host down.
    /// </summary>
    private bool _sealed;

    // Types resolve lazily, so reading a result can still run into an error the check did not. A result that was handed out
    // as clean must stay clean: its diagnostics are fixed once the check has returned.
    internal void Seal() => _sealed = true;

    /// <summary>The check of the whole module ran to its end.</summary>
    internal bool Finished { get; set; }

    /// <summary>
    /// The check stopped before it got through this module, having run out of its size. What it did not look at has no types,
    /// so the module counts as not checked and is never lowered.
    /// </summary>
    internal bool Unchecked { get; private set; }

    /// <summary>
    /// A limit, the stack or a fault ended the check of this module early. Type errors need not stop a run, but what rests on
    /// the types (access rules, what a host adds) may be missing for the rest of it.
    /// </summary>
    internal bool Aborted { get; private set; }

    internal void NotReached()
    {
        Unchecked = true;
        // source that does not parse says so, whether or not it was checked
        _diags.InsertRange(0, File.Diagnostics.Where(d => !_diags.Contains(d)).ToList());
    }

    internal void ReportInternal(Exception e)
    {
        _speculative = 0;
        Session.Refused = true;
        Session.Stopped |= Store.Exhausted;
        Store.ForgetRelations();
        var (span, where) = Session.TakeFault();
        // a fault met while checking another module's statement carries that module's line: say which file
        string at = where is not null && where != Path ? $" (in {where})" : "";
        Aborted = true;
        if (where is not null && Session.Modules.TryGetValue(where, out var met))
        {
            met.Aborted = true;
        }

        if (e is InsufficientExecutionStackException)
        {
            Err(TypeScriptDiagnosticCodes.TooDeepToCheck, "The code is nested too deeply, or a declaration refers to itself, for the typechecker to follow." + at, span);
        }
        else if (e is RelationBudgetException)
        {
            Err(TypeScriptDiagnosticCodes.TypesTooComplex, $"These types are too large or too alike to compare: {e.Message}. Give the value a simpler or explicit type (an annotation or a narrower cast) so the typechecker does not need to relate them.{at}", span);
        }
        else if (e is TypeLimitException limit && Store.Exhausted)
        {
            // the one report of a check that stopped: no comment directive takes it away
            _diags.Add(new TypeScriptDiagnostic(limit.Code, Store.KeepMessage(limit.Message + at), span));
        }
        else if (e is TypeLimitException limit2)
        {
            // a limit met in one of this module's own aliases is reported at the alias; one from elsewhere at the statement that asked
            Err(limit2.Code, limit2.Message + at, limit2.DeclaredIn == this ? limit2.DeclaredAt : span);
        }
        else
        {
            Err(TypeScriptDiagnosticCodes.InternalCheckerError, $"Internal typechecker error ({e.GetType().Name}): {e.Message}. A declaration probably refers to itself.{at}", span);
        }
    }

    public void Err(string code, string message, SourceSpan span)
    {
        if (_speculative > 0)
        {
            _specErrors++;
            return;
        }

        if (IsSilenced(span))
        {
            return;
        }

        if (!_sealed)
        {
            message = Store.KeepMessage(message);
        }

        string key = code + ":" + span.Start + ":" + message;
        if (!_diagKeys.Add(key))
        {
            return;
        }

        if (!_sealed)
        {
            _diags.Add(new TypeScriptDiagnostic(code, message, span));
        }
    }

    public void Err(string code, string message, Node node) => Err(code, message, node.Span);

    /// <summary>Capability the checker cannot type soundly: fail loudly instead of guessing.</summary>
    private TypeSymbol Unsupported(string what, Node node)
    {
        Err(TypeScriptDiagnosticCodes.NotSupported, $"{what} is not supported by the type checker (line {node.Span.Line}).", node);
        return Store.Error;
    }

    private TypeSymbol? WrittenSignature(VariableDeclarator d, Ctx ctx)
    {
        if (d.Name is not Identifier || d.Type is not null || d.Initializer is not IFunctionLike function)
        {
            return null;
        }

        var (tps, parameters, returns) = function switch
        {
            ArrowFunction a => (a.TypeParameters, a.Parameters, a.ReturnType),
            FunctionExpression f when !f.IsGenerator => (f.TypeParameters, f.Parameters, f.ReturnType),
            _ => (null, null, null),
        };
        if (returns is null || tps is null || parameters is null || parameters.Any(p => p.Type is null && p.Initializer is not LiteralExpression))
        {
            return null;
        }

        bool isAsync = function is ArrowFunction { IsAsync: true } or FunctionExpression { IsAsync: true };
        return Run(ctx with { Flow = _ctx.Flow }, () => Store.FunctionOf(GetFn(d.Initializer, tps, parameters, returns, isAsync, false, DocInfo.Empty, false, cache: false).Sig, _ctx.Scope.TypeParamsInScope));
    }

    public void ReportCircular(Sym s)
    {
        if (s.Kind == SymKind.Variable && !FeedsOwnType(s.DeclaringFunction))
        {
            return;
        }

        Err("TS7022", $"'{s.Name}' implicitly has type 'any' because it does not have a type annotation and is referenced directly or indirectly in its own initializer.", s.Span);
    }

    /// <summary>
    /// Whether a use, here, of a variable declared in <paramref name="declaring"/> can bear on the variable's own type. Inside a
    /// function body written in its initializer it does only when returned, and not at all when a function around the use
    /// says what it returns: that body is not read to learn the variable's type.
    /// </summary>
    private bool FeedsOwnType(FnCtx? declaring)
    {
        var fn = _ctx.Fn;
        if (fn is null || ReferenceEquals(fn, declaring))
        {
            return true;
        }

        if (!fn.InReturn)
        {
            return false;
        }

        for (var outer = fn.Parent; outer is not null && !ReferenceEquals(outer, declaring); outer = outer.Parent)
        {
            CheckCancellation.Poll();
            if (outer.DeclaredReturn is not null)
            {
                return false;
            }
        }

        return true;
    }

    private T Speculate<T>(Func<T> f)
    {
        _speculative++;
        try
        {
            return f();
        }
        finally
        {
            _speculative--;
        }
    }

    private bool Speculating => _speculative > 0;

    // ---------- context ----------

    // whether others can reach what this module resolves: then a cancelled check must not leave it half done
    private bool IsShared => _sealed || IsLib;

    private T Run<T>(Ctx ctx, Func<T> f)
    {
        // every deferred piece of work comes through here, and one such piece asks for the next
        DeepSource.Check();
        using var hold = IsShared ? CheckCancellation.HoldShared() : default(CheckCancellation.HoldScope?);
        var saved = _ctx;
        _ctx = ctx;
        try
        {
            return f();
        }
        finally
        {
            _ctx = saved;
        }
    }

    private Scope CurrentScope => _ctx.Scope;

    private T InScope<T>(Scope scope, Func<T> f) => Run(_ctx with { Scope = scope }, f);

    private Scope NewScope(bool isFunction = false) => new(_ctx.Scope, isFunction);

    // ---------- module binding ----------

    /// <summary>Creates symbols for the file's top-level declarations and exports (no bodies are checked).</summary>
    public void Bind(Scope? parent = null)
    {
        if (_bound)
        {
            return;
        }

        _bound = true;
        if (!IsLib)
        {
            Store.AllowFor(File.File.Text.Length);
        }

        var outer = parent ?? (IsLib ? null : Session.Universe.GlobalScope);
        ModuleScope = new Scope(IsLib || IsCell || outer is null ? outer : Session.GlobalsOver(outer), isFunction: true);
        _ctx = new Ctx { Scope = ModuleScope, Flow = Flow.Empty(), This = IsLib ? null : Store.Undefined };
        HoistVars(File.Statements, ModuleScope);
        BindStatements(File.Statements, ModuleScope, topLevel: true);
        if (!IsCell && !IsLib && IsGlobalDeclarationFile)
        {
            foreach (var (name, sym) in ModuleScope.Symbols)
            {
                Session.Globals.TryAdd(name, sym);
            }
        }
    }

    private void BindStatements(IEnumerable<Statement> statements, Scope scope, bool topLevel)
    {
        DeepSource.Check();
        var list = statements.ToList();
        scope.Statements = list;
        scope.Expandos = null;
        var funcGroups = new Dictionary<string, List<FunctionDeclaration>>();
        foreach (var s in list)
        {
            // the lib binds once for every check, so only a module of this one may stop half way
            if (!IsLib)
            {
                CheckCancellation.Poll();
            }

            if (s is FunctionDeclaration { Name: { } fname } fd)
            {
                if (!funcGroups.TryGetValue(fname.Name, out var g))
                {
                    funcGroups[fname.Name] = g = [];
                }

                g.Add(fd);
            }
        }

        var boundFuncs = new HashSet<string>();
        foreach (var s in list)
        {
            if (s is not NamespaceDeclaration)
            {
                BindStatement(s, scope, topLevel, funcGroups, boundFuncs);
            }
        }

        // after the rest, so that a namespace finds the class, function or enum it merges with
        foreach (var s in list)
        {
            if (s is NamespaceDeclaration n)
            {
                BindNamespaceDeclaration(n, scope, topLevel);
            }
        }
    }

    /// <summary>An existing symbol that holds only the other facet (a `const Foo` next to an `interface Foo`), so both share one name.</summary>
    private static Sym? MergeTarget(Scope scope, string name, bool addingType) =>
        scope.Symbols.TryGetValue(name, out var e) && ((addingType && e.HasValue && !e.HasType) || (!addingType && e.HasType && !e.HasValue)) ? e : null;

    private Sym Declare(Scope scope, string name, SymKind kind, Node decl, bool allowMerge = false, bool isVar = false)
    {
        if (kind is SymKind.Variable or SymKind.Function && MergeTarget(scope, name, false) is { } mv)
        {
            return mv;
        }

        if (scope.Symbols.TryGetValue(name, out var existing) && !allowMerge)
        {
            bool bothVars = isVar && existing.Keyword == "var";
            if (!bothVars && !(existing.HasType && !existing.HasValue && kind is SymKind.Variable or SymKind.Function) && !(existing.HasValue && !existing.HasType && kind is SymKind.Interface or SymKind.TypeAlias))
            {
                Err("TS2300", $"Duplicate identifier '{name}'.", decl.Span);
            }
        }

        var sym = new Sym(name, kind, this) { Decl = decl, Span = NameSpan(decl) };
        scope.Symbols[name] = sym;
        return sym;
    }

    private static SourceSpan NameSpan(Node decl) => decl switch
    {
        ClassDeclaration { Name: { } n } => n.Span,
        FunctionDeclaration { Name: { } n } => n.Span,
        InterfaceDeclaration i => i.Name.Span,
        TypeAliasDeclaration t => t.Name.Span,
        EnumDeclaration e => e.Name.Span,
        VariableDeclarator { Name: { } n } => n.Span,
        _ => decl.Span,
    };

    private void BindStatement(Statement s, Scope scope, bool topLevel, Dictionary<string, List<FunctionDeclaration>> funcGroups, HashSet<string> boundFuncs)
    {
        DeepSource.Check();
        switch (s)
        {
            case ImportDeclaration imp:
                BindImport(imp, scope);
                break;
            case VariableStatement vs when vs.List.Kind != VariableKind.Var || vs.IsAmbient && false:
                BindVariableList(vs.List, scope, vs, topLevel);
                break;
            case VariableStatement vs2 when vs2.List.Kind == VariableKind.Var:
                // `var` was hoisted to the function scope; export registration still happens here
                if (vs2.IsExported)
                {
                    foreach (var d in vs2.List.Declarations)
                    {
                        foreach (var n in PatternNames(d.Name))
                        {
                            ExportLocal(n, n, scope);
                        }
                    }
                }

                break;
            case FunctionDeclaration fd:
                if (fd.Name is null)
                {
                    if (fd.IsExported)
                    {
                        var dsym = new Sym("default", SymKind.Function, this) { Decl = fd, Span = fd.Span, HasValue = true, Doc = DocOf(fd) };
                        dsym.ValueThunk = FunctionValueThunk([fd], dsym);
                        ExportMap["default"] = dsym;
                    }

                    break;
                }

                if (boundFuncs.Add(fd.Name.Name))
                {
                    var group = funcGroups[fd.Name.Name];
                    var sym = Declare(scope, fd.Name.Name, SymKind.Function, fd);
                    sym.HasValue = true;
                    sym.Doc = DocOf(group.FirstOrDefault(g => g.JsDoc is not null) ?? fd);
                    sym.ValueThunk = FunctionValueThunk(group, sym);
                    if (topLevel)
                    {
                        TopLevelDeclared.Add((fd.Name.Name, sym));
                    }

                    if (group.Any(g => g.IsExported))
                    {
                        ExportMap[group.Any(g => (g.Modifiers & Modifiers.Default) != 0) ? "default" : fd.Name.Name] = sym;
                    }
                }

                break;
            case ClassDeclaration cd:
                BindClass(cd, scope, topLevel);
                break;
            case InterfaceDeclaration id:
                BindInterface(id, scope, topLevel);
                break;
            case TypeAliasDeclaration ta:
                {
                    var sym = MergeTarget(scope, ta.Name.Name, true) ?? Declare(scope, ta.Name.Name, SymKind.TypeAlias, ta);
                    sym.HasType = true;
                    sym.Doc = DocOf(ta);
                    var alias = new AliasInfo(ta.Name.Name, ta, scope, this);
                    sym.Alias = alias;
                    sym.TypeThunk = () => AliasDeclaredType(alias);
                    if (topLevel)
                    {
                        TopLevelDeclared.Add((ta.Name.Name, sym));
                    }

                    if (ta.IsExported)
                    {
                        ExportMap[ta.Name.Name] = sym;
                    }

                    break;
                }

            case EnumDeclaration ed:
                BindEnum(ed, scope, topLevel);
                break;
            case ImportAliasDeclaration ia:
                BindImportAlias(ia, scope);
                break;
            case ExportAssignment xa:
                BindExportAssignment(xa, scope);
                break;
            case NamespaceExportDeclaration nx:
                BindNamespaceExport(nx);
                break;
            case ExportNamedDeclaration en:
                BindExportNamed(en, scope);
                break;
            case ExportAllDeclaration ea:
                {
                    var spec = ea.Source;
                    if (ea.Alias is null)
                    {
                        _starExports.Add(() => Session.LoadFrom(Path, spec));
                    }
                    else
                    {
                        string name = ea.Alias is Identifier ai ? ai.Name : ((LiteralExpression)ea.Alias).Value;
                        var sym = new Sym(name, SymKind.Import, this) { Decl = ea, Span = ea.Span, HasValue = true };
                        sym.NamespaceThunk = () => ModuleNamespaceType(Session.LoadFrom(Path, spec));
                        sym.ValueThunk = () => Store.Error;
                        sym.NamespaceModule = () => Session.LoadFrom(Path, spec);
                        ExportMap[name] = sym;
                    }

                    break;
                }

            case ExportDefaultExpression ede:
                {
                    var sym = new Sym("default", SymKind.Variable, this) { Decl = ede, Span = ede.Span, HasValue = true, IsConst = true };
                    var ctx = _ctx with { Scope = scope };
                    sym.ValueThunk = () => Run(ctx with { Flow = Flow.Empty() }, () => Store.Widen(CheckExpr(ede.Expression, null)));
                    ExportMap["default"] = sym;
                    break;
                }

            case Block or IfStatement or ForStatement or ForInStatement or ForOfStatement or WhileStatement or DoWhileStatement or TryStatement or SwitchStatement or LabeledStatement:
                break;
        }
    }

    private static IEnumerable<Identifier> PatternNames(Expression pattern)
    {
        DeepSource.Check();
        switch (pattern)
        {
            case Identifier id:
                yield return id;
                break;
            case ObjectBindingPattern op:
                foreach (var el in op.Elements)
                {
                    foreach (var n in PatternNames(el.Name))
                    {
                        yield return n;
                    }
                }

                break;
            case ArrayBindingPattern ap:
                foreach (var el in ap.Elements)
                {
                    if (el is null)
                    {
                        continue;
                    }

                    foreach (var n in PatternNames(el.Name))
                    {
                        yield return n;
                    }
                }

                break;
        }
    }

    private void ExportLocal(Identifier local, Identifier exported, Scope scope)
    {
        if (scope.Symbols.TryGetValue(local.Name, out var sym))
        {
            ExportMap[exported.Name] = sym;
        }
    }

    // ---------- var hoisting ----------

    private void HoistVars(IEnumerable<Statement> statements, Scope fnScope)
    {
        DeepSource.Check();
        foreach (var s in statements)
        {
            HoistVarsIn(s, fnScope);
        }
    }

    private void HoistVarsIn(Statement s, Scope fnScope)
    {
        DeepSource.Check();
        switch (s)
        {
            case VariableStatement { List.Kind: VariableKind.Var } vs:
                BindVariableList(vs.List, fnScope, vs, ReferenceEquals(fnScope, ModuleScope));
                break;
            case Block b: HoistVars(b.Statements, fnScope); break;
            case IfStatement i:
                HoistVarsIn(i.Consequent, fnScope);
                if (i.Alternate is not null) { HoistVarsIn(i.Alternate, fnScope); }
                break;
            case ForStatement f:
                if (f.Init is VariableDeclarationList { Kind: VariableKind.Var } l) { BindVariableDeclarators(l, fnScope, null, false); }
                HoistVarsIn(f.Body, fnScope);
                break;
            case ForInStatement fi:
                if (fi.Left is VariableDeclarationList { Kind: VariableKind.Var } l2) { BindVariableDeclarators(l2, fnScope, null, false); }
                HoistVarsIn(fi.Body, fnScope);
                break;
            case ForOfStatement fo:
                if (fo.Left is VariableDeclarationList { Kind: VariableKind.Var } l3) { BindVariableDeclarators(l3, fnScope, null, false); }
                HoistVarsIn(fo.Body, fnScope);
                break;
            case WhileStatement w: HoistVarsIn(w.Body, fnScope); break;
            case DoWhileStatement d: HoistVarsIn(d.Body, fnScope); break;
            case LabeledStatement ls: HoistVarsIn(ls.Body, fnScope); break;
            case TryStatement t:
                HoistVars(t.Block.Statements, fnScope);
                if (t.Handler is not null) { HoistVars(t.Handler.Body.Statements, fnScope); }
                if (t.Finalizer is not null) { HoistVars(t.Finalizer.Statements, fnScope); }
                break;
            case SwitchStatement sw:
                foreach (var c in sw.Cases) { HoistVars(c.Consequent, fnScope); }
                break;
        }
    }

    // ---------- variables ----------

    private void BindVariableList(VariableDeclarationList list, Scope scope, VariableStatement? stmt, bool topLevel)
    {
        BindVariableDeclarators(list, scope, stmt, topLevel);
        if (stmt is { IsExported: true })
        {
            foreach (var d in list.Declarations)
            {
                foreach (var n in PatternNames(d.Name))
                {
                    ExportLocal(n, n, scope);
                }
            }
        }
    }

    private void BindVariableDeclarators(VariableDeclarationList list, Scope scope, VariableStatement? stmt, bool topLevel)
    {
        bool ambient = stmt?.IsAmbient == true || IsLib;
        foreach (var d in list.Declarations)
        {
            var ctx = _ctx with { Scope = scope };
            Func<TypeSymbol>? declThunk = null;
            var dnode = d;
            // the flow is the one at the point of the declaration, which the symbol passes in
            var declType = new Guarded<TypeSymbol>(() => Run(ctx with { Flow = _ctx.Flow }, () => DeclaratorType(d, list.Kind, ambient)), () =>
            {
                if (!FeedsOwnType(ctx.Fn))
                {
                    return Store.Error;
                }

                Err("TS7022", $"'{(dnode.Name is Identifier di ? di.Name : "binding")}' implicitly has type 'any' because it does not have a type annotation and is referenced directly or indirectly in its own initializer.", dnode.Name.Span);
                return Store.Error;
            });
            declThunk = () => declType.Value;
            if (list.Kind == VariableKind.Const && d is { Name: Identifier holder, Type: null, Initializer: ArrowFunction or FunctionExpression } && !IsLib)
            {
                declThunk = () => WithExpandos(declType.Value, holder.Name, ctx);
            }

            BindPattern(d.Name, declThunk, scope, list.Kind, stmt, topLevel, d);
            // a declaration file only declares, and an export has to have its type where it is declared
            if (!ambient && stmt?.IsExported != true && !Path.EndsWith(".d.ts", StringComparison.Ordinal) && d.Name is Identifier name && scope.LookupAny(name.Name) is { } sym)
            {
                sym.Auto = AutoKindOf(d, list.Kind);
            }
        }
    }

    private void BindPattern(Expression pattern, Func<TypeSymbol> typeOf, Scope scope, VariableKind kind, VariableStatement? stmt, bool topLevel, VariableDeclarator declarator)
    {
        DeepSource.Check();
        switch (pattern)
        {
            case Identifier id:
                {
                    var sym = Declare(scope, id.Name, SymKind.Variable, declarator, isVar: kind == VariableKind.Var);
                    sym.Span = id.Span;
                    sym.DeclaringFunction = _ctx.Fn;
                    sym.HasValue = true;
                    sym.IsAmbient = stmt?.IsAmbient == true;
                    sym.IsConst = kind is not (VariableKind.Var or VariableKind.Let);
                    sym.Keyword = kind switch { VariableKind.Var => "var", VariableKind.Let => "let", VariableKind.Const => "const", VariableKind.Using => "using", _ => "await using" };
                    sym.Doc = stmt is null ? DocInfo.Empty : DocOf(stmt);
                    var ctx = _ctx with { Scope = scope };
                    sym.ValueThunk = () =>
                    {
                        var flow = sym.DeclFlow ?? Flow.Empty();
                        return Run(ctx with { Flow = flow }, typeOf);
                    };
                    // a read of the name while its initializer is being checked takes the type that is written
                    if (declarator is { Type: { } written, Initializer: CallExpression or NewExpression or ObjectLiteral or ArrowFunction or FunctionExpression } && ReferenceEquals(declarator.Name, id))
                    {
                        sym.WrittenType = () => Run(ctx with { Flow = _ctx.Flow }, () => ResolveType(written));
                    }
                    else if (declarator.Initializer is IFunctionLike && ReferenceEquals(declarator.Name, id))
                    {
                        sym.WrittenType = () => WrittenSignature(declarator, ctx) ?? (sym.IsConst ? ExpandoHolder(id.Name, ctx) : null);
                    }

                    if (topLevel)
                    {
                        TopLevelDeclared.Add((id.Name, sym));
                    }

                    if (declarator.Name is Identifier)
                    {
                        RecordAlias(sym, declarator, null);
                    }

                    break;
                }

            case ObjectBindingPattern op:
                {
                    var used = new List<string>();
                    foreach (var el in op.Elements)
                    {
                        var element = el;
                        if (element.IsRest)
                        {
                            var usedSnapshot = used.ToList();
                            BindPattern(element.Name, () => ObjectRestType(DeepSource.Checked(typeOf)(), usedSnapshot), scope, kind, stmt, topLevel, declarator);
                            continue;
                        }

                        string? key = element.PropertyName switch
                        {
                            null => (element.Name as Identifier)?.Name,
                            Identifier pi => pi.Name,
                            LiteralExpression le => le.Value,
                            _ => null,
                        };
                        if (key is not null)
                        {
                            used.Add(key);
                        }

                        var ctx = _ctx with { Scope = scope };
                        BindPattern(element.Name, () => Run(ctx with { Flow = _ctx.Flow }, () => DestructuredPropertyType(typeOf(), key, element)), scope, kind, stmt, topLevel, declarator);
                        if (ReferenceEquals(pattern, declarator.Name) && element.Initializer is null && element.Name is Identifier bound && key is not null && scope.LookupAny(bound.Name) is { } boundSym)
                        {
                            RecordAlias(boundSym, declarator, key);
                        }
                    }

                    if (ReferenceEquals(pattern, declarator.Name) && kind is VariableKind.Const or VariableKind.Using or VariableKind.AwaitUsing
                        && declarator.Initializer is { } from && (declarator.Type is not null || Unparen(from) is not (Identifier or MemberExpression or ThisExpression)))
                    {
                        var ctx = _ctx with { Scope = scope };
                        TieToSource(op, () => Run(ctx with { Flow = _ctx.Flow }, typeOf), scope);
                    }

                    break;
                }

            case ArrayBindingPattern ap:
                {
                    for (int i = 0; i < ap.Elements.Count; i++)
                    {
                        var element = ap.Elements[i];
                        if (element is null)
                        {
                            continue;
                        }

                        int index = i;
                        var ctx = _ctx with { Scope = scope };
                        BindPattern(element.Name, () => Run(ctx with { Flow = _ctx.Flow }, () => DestructuredElementType(typeOf(), index, element)), scope, kind, stmt, topLevel, declarator);
                    }

                    break;
                }
        }
    }

    private TypeSymbol ObjectRestType(TypeSymbol parent, List<string> used)
    {
        if (parent.Kind is TypeKind.Any)
        {
            return parent;
        }

        var members = new List<MemberSymbol>();
        foreach (var m in Store.AllMembersOf(parent).Values)
        {
            if (!used.Contains(m.Name) && m.Access == AccessLevel.Public && m.Kind != MemberKind.Method)
            {
                members.Add(m);
            }
        }

        return Store.NewObject(members, [], [], null, null, []);
    }

    private TypeSymbol DestructuredPropertyType(TypeSymbol parent, string? key, BindingElement el)
    {
        TypeSymbol t;
        if (key is null && el.PropertyName is ComputedPropertyName computed)
        {
            CheckKeyExpression(computed);
            key = ConstantKeyName(computed.Expression);
        }

        if (key is null)
        {
            t = parent.Kind == TypeKind.Any || parent.IsError ? parent : Store.Apparent(parent)?.StringIndex?.ValueType ?? Store.Any;
        }
        else if (parent.IsError || parent.Kind == TypeKind.Any)
        {
            t = parent;
        }
        else
        {
            var p = Store.FindProperty(parent, key);
            if (p is null)
            {
                Err("TS2339", $"Property '{key}' does not exist on type '{parent}'.", el.PropertyName?.Span ?? el.Name.Span);
                t = Store.Error;
            }
            else
            {
                t = p.IsOptional ? Store.Union(p.Type, Store.Undefined) : p.Type;
            }
        }

        if (el.Initializer is not null)
        {
            return WithDefault(t, el.Initializer);
        }

        return t;
    }

    private TypeSymbol WithDefault(TypeSymbol declared, Expression initializer)
    {
        var value = CheckExpr(initializer, declared);
        value = PreserveLit(declared) ? Store.Regular(value) : Store.Widen(value);
        var present = RemoveFromUnion(declared, x => x.Kind == TypeKind.Undefined);
        return present.Kind is not (TypeKind.Any or TypeKind.Never) && Store.IsAssignable(value, present) ? present : Store.Union(present, value);
    }

    private TypeSymbol DestructuredElementType(TypeSymbol parent, int index, BindingElement el)
    {
        TypeSymbol t;
        if (parent.IsError || parent.Kind == TypeKind.Any)
        {
            t = parent;
        }
        else if (parent.Kind == TypeKind.Union && UnionElementType(parent, index, el.IsRest, out bool absent) is { } member)
        {
            if (absent)
            {
                Err("TS2339", $"Property '{index}' does not exist on type '{parent}'.", el.Name.Span);
                member = Store.Error;
            }

            t = member;
        }
        else if (parent.Kind == TypeKind.Tuple)
        {
            if (el.IsRest)
            {
                var rest = parent.Types.Skip(index).ToList();
                var infos = parent.TupleElements.Skip(index).ToList();
                t = infos is [{ IsVariadic: true }] ? rest[0] : infos is [{ IsRest: true }] ? Store.ArrayOf(rest[0]) : Store.Tuple(rest, infos);
            }
            else if (index < parent.Types.Count)
            {
                var e = parent.Types[index];
                t = parent.TupleElements[index].IsOptional ? Store.Union(e, Store.Undefined) : (parent.TupleElements[index].IsRest ? e : e);
            }
            else if (parent.TupleElements.Any(x => x.IsRest))
            {
                t = parent.Types[^1];
            }
            else
            {
                Err("TS2493", $"Tuple type '{parent}' of length '{parent.Types.Count}' has no element at index '{index}'.", el.Name.Span);
                t = Store.Error;
            }
        }
        else
        {
            var elem = Store.IterationElementType(parent);
            if (elem is null)
            {
                Err("TS2488", $"Type '{parent}' must have a '[Symbol.iterator]()' method that returns an iterator.", el.Name.Span);
                t = Store.Error;
            }
            else
            {
                t = el.IsRest ? Store.ArrayOf(elem) : elem;
            }
        }

        if (el.Initializer is not null)
        {
            var init = Store.Widen(CheckExpr(el.Initializer, t));
            return Store.Union(RemoveFromUnion(t, x => x.Kind == TypeKind.Undefined), init);
        }

        return t;
    }

    /// <summary>
    /// What the element at <paramref name="index"/> of a union of tuples (and arrays) can be: each member's own, not anything any
    /// member holds anywhere. Null when the union holds no tuple or something that is neither.
    /// </summary>
    private TypeSymbol? UnionElementType(TypeSymbol parent, int index, bool rest, out bool absent)
    {
        absent = false;
        if (!parent.Types.Any(m => m.Kind == TypeKind.Tuple) || !parent.Types.All(m => m.Kind == TypeKind.Tuple || TypeStore.IsArrayReference(m)))
        {
            return null;
        }

        var found = new List<TypeSymbol>();
        bool missing = false;
        foreach (var m in parent.Types)
        {
            CheckCancellation.Poll();
            if (m.Kind != TypeKind.Tuple)
            {
                found.Add(rest ? Store.ArrayOf(m.TypeArguments[0]) : m.TypeArguments[0]);
            }
            else if (rest)
            {
                var types = m.Types.Skip(index).ToList();
                var infos = m.TupleElements.Skip(index).ToList();
                found.Add(infos is [{ IsVariadic: true }] ? types[0] : infos is [{ IsRest: true }] ? Store.ArrayOf(types[0]) : Store.Tuple(types, infos));
            }
            else if (index < m.Types.Count)
            {
                found.Add(m.TupleElements[index].IsOptional ? Store.Union(m.Types[index], Store.Undefined) : m.Types[index]);
            }
            else if (m.TupleElements.Any(x => x.IsRest))
            {
                found.Add(m.Types[^1]);
            }
            else
            {
                missing = true;
            }
        }

        absent = found.Count == 0;
        if (missing)
        {
            found.Add(Store.Undefined);
        }

        return Store.Union(found);
    }

    private TypeSymbol RemoveFromUnion(TypeSymbol t, Func<TypeSymbol, bool> remove) =>
        t.Kind == TypeKind.Union ? Store.Union(t.Types.Where(x => !remove(x))) : (remove(t) ? Store.Never : t);

    /// <summary>The type a declarator gives its binding: annotation, or the (widened) type of the initializer.</summary>
    private TypeSymbol DeclaratorType(VariableDeclarator d, VariableKind kind, bool ambient)
    {
        if (d.Type is not null)
        {
            var declared = ResolveType(d.Type);
            if (d.Initializer is not null)
            {
                var it = CheckExpr(d.Initializer, declared);
                CheckAssignable(it, declared, d.Initializer);
            }

            return declared;
        }

        if (!ambient && d.Name is Identifier declared0 && CurrentScope.LookupAny(declared0.Name)?.Auto is { } auto && auto != AutoKind.None)
        {
            return auto == AutoKind.Array ? Store.ArrayOf(Store.Any) : Store.Any;
        }

        if (d.Initializer is null)
        {
            if (d.Name is not Identifier)
            {
                Err("TS1182", "A destructuring declaration must have an initializer.", d.Name.Span);
                return Store.Error;
            }

            if (!ambient)
            {
                Err("TS7005", $"Variable '{(d.Name as Identifier)?.Name}' implicitly has an 'any' type. Add a type annotation.", d.Name.Span);
            }

            return Store.Error;
        }

        TypeSymbol? ctxType = d.Name is ArrayBindingPattern && d.Initializer is { } given ? BindingPatternContextualType(d.Name, given) : null;
        var t = CheckExpr(d.Initializer, ctxType);
        return kind is not (VariableKind.Var or VariableKind.Let) ? Store.Regular2(t) : Store.Regular2(Store.Widen(t));
    }

    // `const [a, b] = c ? [1, 'x'] : [2, 'y']` reads both arrays as tuples
    private TypeSymbol? BindingPatternContextualType(Expression pattern, Expression initializer) =>
        pattern is ArrayBindingPattern { Elements.Count: > 0 } array && !array.Elements.Any(e => e?.IsRest == true)
        && initializer is ConditionalExpression { Consequent: ArrayLiteral a, Alternate: ArrayLiteral b } && a.Elements.Count >= array.Elements.Count && b.Elements.Count >= array.Elements.Count
        ? Store.Tuple(array.Elements.Select(_ => Store.Unknown).ToList(), array.Elements.Select(e => new TupleElementInfo(null, false, false)).ToList())
        : null;

    // ---------- docs ----------

    private DocInfo DocOf(Declaration d) => BuildDoc(d.JsDoc, d.Decorators);

    private DocInfo BuildDoc(JsDocComment? doc, IReadOnlyList<Decorator> decorators)
    {
        if (doc is null && decorators.Count == 0)
        {
            return DocInfo.Empty;
        }

        var extension = Session.Universe.Extension;
        var links = new List<DocLink>();
        bool transient = false;
        foreach (var tag in doc?.Tags ?? [])
        {
            if (extension.AskLinkMarkers().Contains(tag.Name) && tag.Text.Length > 0)
            {
                links.Add(new DocLink(tag.Name, tag.Text.Split(['\n', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries)[0], tag.Span, null));
            }
            else if (extension.AskTransientMarkers().Contains(tag.Name))
            {
                transient = true;
            }
        }

        foreach (var dec in decorators)
        {
            if (dec.Name is null)
            {
                continue;
            }

            if (extension.AskTransientMarkers().Contains(dec.Name))
            {
                transient = true;
            }
            else if (extension.AskLinkMarkers().Contains(dec.Name))
            {
                foreach (var arg in dec.Arguments)
                {
                    links.Add(LinkFromArgument(dec.Name, arg, dec.Span));
                }
            }
        }

        return new DocInfo { Summary = doc?.Summary ?? "", Tags = doc?.Tags ?? [], Links = links, IsTransient = transient };
    }

    private DocLink LinkFromArgument(string marker, Expression arg, SourceSpan span)
    {
        string name = arg switch
        {
            Identifier i => i.Name,
            MemberExpression m when Parser.DottedName(m) is { } dn => dn,
            LiteralExpression { Kind: LiteralKind.String } l => l.Value,
            _ => arg.GetType().Name,
        };
        string? summary = null;
        if (arg is Identifier id && ModuleScope.LookupValue(id.Name)?.Decl is { } decl)
        {
            summary = decl switch
            {
                ClassDeclaration cd => cd.JsDoc?.Summary,
                VariableDeclarator vd => FindStatementDoc(vd),
                _ => null,
            };
        }

        return new DocLink(marker, name, span, summary);
    }

    private string? FindStatementDoc(VariableDeclarator vd)
    {
        foreach (var s in File.Statements)
        {
            if (s is VariableStatement vs && vs.List.Declarations.Contains(vd))
            {
                return vs.JsDoc?.Summary;
            }
        }

        return null;
    }

    private DocInfo MemberDoc(JsDocComment? doc, IReadOnlyList<Decorator> decorators) => BuildDoc(doc, decorators);
}
