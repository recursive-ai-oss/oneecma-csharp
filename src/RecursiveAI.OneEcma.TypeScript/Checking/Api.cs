using RecursiveAI.OneEcma.TypeScript.Syntax;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Checking;

/// <summary>Resolves types only the host knows at check time, for example of objects loaded from its database.</summary>
/// <remarks>
/// It is asked while a cell or program is checked, on the thread that called for the check or on a helper thread for deeply
/// nested source. It can be asked again when a later first read of a type has a function body left to infer, on the reading thread. In each
/// case that thread holds the universe's scope, so the provider may enter it. Checks in one universe take turns, but a provider
/// shared between universes may be called from several threads at once.
/// </remarks>
public interface ISymbolProvider
{
    /// <summary>Type of a global the checked code does not declare, or null.</summary>
    TypeSymbol? ResolveGlobal(string name);

    /// <summary>
    /// The concrete type of member <paramref name="memberName"/> of a value of type <paramref name="owner"/>, or null to use the
    /// declared one. <paramref name="declared"/> is the declared member, or null when the type has none of that name.
    /// </summary>
    TypeSymbol? ResolveMember(TypeSymbol owner, string memberName, MemberSymbol? declared);

    /// <summary>
    /// Whether <c>x["name"]</c> on a value of this class or interface is checked exactly like <c>x.name</c>: a missing name is an
    /// error (unless there is a string index signature) and declared access applies. Names <see cref="ResolveMember"/> answers for
    /// are checked that way regardless.
    /// </summary>
    bool TreatsKeysAsMembers(TypeSymbol owner) => false;
}

/// <summary>
/// Where imported modules come from: files, a database, or anything else that has source text by path. A program check
/// reads the modules it imports before it locks the universe, so a host shared between threads must allow that.
/// </summary>
public interface IModuleSources
{
    /// <summary>Resolves an import <c>specifier</c> written in the module at <c>fromPath</c> to a module path.</summary>
    bool TryResolve(string fromPath, string specifier, out string resolvedPath);

    /// <summary>Gets the source text of the module at a resolved path.</summary>
    bool TryGetSource(string path, out string text);
}

/// <summary>
/// Module host over an in-memory map of path to source text. A relative specifier resolves against the importing module's path; the
/// files tried are those of <see cref="TypeScriptPaths.Candidates"/>, then the extra extensions.
/// </summary>
public sealed class InMemoryModuleSources : IModuleSources
{
    private readonly IReadOnlyDictionary<string, string> _files;

    private readonly string[] _extraExtensions;

    /// <summary>Creates a host over <paramref name="files"/> (path to source). A relative import may also resolve by adding one of <paramref name="extraExtensions"/>.</summary>
    public InMemoryModuleSources(IReadOnlyDictionary<string, string> files, params string[] extraExtensions)
    {
        _files = files;
        _extraExtensions = extraExtensions;
    }

    /// <summary>Gets the source text stored under <paramref name="path"/>.</summary>
    public bool TryGetSource(string path, out string text) => _files.TryGetValue(path, out text!);

    /// <summary>Resolves a specifier against the stored paths.</summary>
    public bool TryResolve(string fromPath, string specifier, out string resolvedPath)
    {
        string basePath = specifier;
        if (specifier.StartsWith('.'))
        {
            string dir = fromPath.Contains('/', StringComparison.Ordinal) ? fromPath[..fromPath.LastIndexOf('/')] : "";
            var parts = new List<string>(dir.Length == 0 ? [] : dir.Split('/'));
            foreach (var seg in specifier.Split('/'))
            {
                if (seg is "." or "")
                {
                    continue;
                }

                if (seg == "..")
                {
                    if (parts.Count > 0)
                    {
                        parts.RemoveAt(parts.Count - 1);
                    }
                }
                else
                {
                    parts.Add(seg);
                }
            }

            basePath = string.Join("/", parts);
        }

        foreach (var c in TypeScriptPaths.Candidates(fromPath, basePath).Concat(_extraExtensions.Select(x => TypeScriptPaths.WithoutJavaScriptExtension(basePath) + x)))
        {
            if (_files.ContainsKey(c))
            {
                resolvedPath = c;
                return true;
            }
        }

        resolvedPath = "";
        return false;
    }
}

/// <summary>A diagnostic and the module it is in.</summary>
/// <param name="Path">Module path.</param>
/// <param name="Diagnostic">The diagnostic.</param>
public sealed record FileDiagnostic(string Path, TypeScriptDiagnostic Diagnostic)
{
    /// <summary>The path, position, code and message on one line.</summary>
    public override string ToString() => $"{Path}:{Diagnostic}";
}

/// <summary>
/// The built-in lib and the shared type store. Create one and reuse it for every check. Checks in one universe take turns, and
/// its types may be read from any thread (see <see cref="EnterScope"/>).
/// </summary>
public sealed class TypeUniverse
{
    private long _checkSizeLimit = TypeStore.SizePerCheckLimit;

    private long _checkSizeCeiling = TypeStore.SizePerCheckCeiling;

    /// <summary>
    /// The most that the allowance for source read can raise <see cref="CheckSizeLimit"/> to: 2,000,000,000 by default. A
    /// <see cref="CheckSizeLimit"/> set above it applies as set. Set it before a check, not during one.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive.</exception>
    public long CheckSizeCeiling
    {
        get => _checkSizeCeiling;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _checkSizeCeiling = value;
        }
    }

    /// <summary>
    /// About how many bytes of types, members, texts and error messages one check may make before it stops with <c>TS2589</c>:
    /// 1,000,000,000 by default, plus 1,500 for each character of the source the check reads, up to <see cref="CheckSizeCeiling"/>. It is added up from what is made,
    /// not measured, so it does not depend on the machine. It is not a bound on the memory of the process:
    /// short-lived objects and what a universe keeps from earlier checks come on top. Set it before a check, not during one.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive.</exception>
    public long CheckSizeLimit
    {
        get => _checkSizeLimit;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _checkSizeLimit = value;
        }
    }

    /// <summary>Parses and binds the built-in library plus the declarations of <paramref name="extension"/> (null for plain TypeScript).</summary>
    public TypeUniverse(TypeScriptExtension? extension = null)
    {
        Extension = extension ?? TypeScriptExtension.None;
        Store = new TypeStore(this);
        var session = new CheckSession(this, null, null);
        // a part the host adds to must be parsed with its additions, so that the two declarations merge
        string added = HostLibSource.For(Extension.AskHostApis()) + "\n" + Extension.AskGlobalDeclarations();
        var eager = LibSource.LazyParts.Where(part => part.Names.Any(name => Extension.AskGlobalDeclarations()?.Contains("interface " + name, StringComparison.Ordinal) == true)).ToList();
        var file = Parser.Parse("lib", LibSource.Text + string.Concat(eager.Select(part => part.Source)) + added);
        if (file.Diagnostics.Count > 0)
        {
            throw new InvalidOperationException("built-in lib does not parse: " + string.Join("; ", file.Diagnostics));
        }

        Lib = new ModuleChecker(session, file, "lib", isLib: true, isCell: false);
        Lib.Bind();
        GlobalScope = Lib.ModuleScope;
        DeclareNamespace("Intl", "lib.intl", LibSource.Intl);
        DeclareNamespace("Temporal", "lib.temporal", LibSource.Temporal);
        foreach (var part in LibSource.LazyParts.Except(eager))
        {
            DeclareLazily(part);
        }
        // taken now, before a host adds globals of its own; marker decorators are not values a script can use
        // the lazy parts' values are the names that have a constructor type, and Atomics; asking their symbols would parse them
        BuiltInValueNames = GlobalScope.Symbols.Where(pair => pair.Value.ForwardThunk is null && pair.Value.HasValueFacet).Select(pair => pair.Key)
            .Concat(LibSource.LazyParts.Except(eager).SelectMany(part => part.Names.Where(name => name == "Atomics" || part.Names.Contains(name + "Constructor"))))
            .Where(name => !Extension.AskLinkMarkers().Contains(name) && !Extension.AskTransientMarkers().Contains(name))
            .Order(StringComparer.Ordinal).ToArray();
        Store.GlobalType = name => GlobalScope.LookupType(name)?.GetDeclaredType();
    }

    /// <summary>A part of the library in a module of its own, parsed and bound on first use.</summary>
    private Lazy<ModuleChecker> LibModule(string path, string source) => new(() =>
    {
        // part of the library every check shares: the first to need it reads all of it, cancelled or not
        using var hold = CheckCancellation.Hold();
        var file = Parser.Parse(path, source);
        if (file.Diagnostics.Count > 0)
        {
            throw new InvalidOperationException($"built-in {path} does not parse: " + string.Join("; ", file.Diagnostics));
        }

        var checker = new ModuleChecker(new CheckSession(this, null, null), file, path, isLib: true, isCell: false);
        checker.Bind(GlobalScope);
        return checker;
    }, LazyThreadSafetyMode.PublicationOnly);

    /// <summary>A library namespace, seen as a module's exports are by <c>import * as name</c>.</summary>
    private void DeclareNamespace(string name, string path, string source)
    {
        var module = LibModule(path, source);
        GlobalScope.Symbols[name] = new Sym(name, SymKind.Global, null)
        {
            HasValue = true, IsConst = true, IsReadonlyBinding = true,
            NamespaceThunk = () => Lib.ModuleNamespaceType(module.Value),
            NamespaceModule = () => module.Value,
        };
    }

    /// <summary>Global names that stand for the declarations of a part parsed when one of them is first looked up.</summary>
    private void DeclareLazily(LibSource.Part part)
    {
        var module = LibModule("lib", part.Source);
        foreach (var name in part.Names)
        {
            GlobalScope.Symbols[name] = new Sym(name, SymKind.Global, null) { ForwardThunk = () => module.Value.ModuleScope.Symbols[name] };
        }
    }

    /// <summary>What the host adds to plain TypeScript.</summary>
    public TypeScriptExtension Extension { get; }

    /// <summary>
    /// Names of the values the built-in library declares, the extension's global declarations included (but not its marker
    /// decorators, DOM declarations or globals added with <see cref="DefineGlobal"/>), in ordinal order.
    /// </summary>
    public IReadOnlyList<string> BuiltInValueNames { get; }

    internal TypeStore Store { get; }

    private readonly Lock _gate = new();

    private int _depth;

    // How many times the lock has been let go. A part of a symbol built on first read is stamped with the number of the hold that
    // built it, and may be read without the lock once that hold has ended: nothing half built is ever visible to another thread.
    private long _ended;

    // set on a helper thread that works for a thread which holds the lock and waits for it
    [ThreadStatic]
    private static TypeUniverse? t_lent;

    private bool IsHeld => _gate.IsHeldByCurrentThread || t_lent == this;

    /// <summary>
    /// Enters the universe's lock until the result is disposed: <c>using (universe.EnterScope()) { ... }</c>. It is reentrant, and
    /// it belongs to the thread, so it cannot be held across an <c>await</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Types may be read from any thread without the scope, also while other threads check in the universe: <see cref="TypeSymbol"/>,
    /// <see cref="MemberSymbol"/> and <see cref="SignatureSymbol"/>, <see cref="TypePrinter"/>, JSON Schema generation,
    /// <see cref="CheckedModule"/> and <see cref="CellResult"/>. Parts of a type are built when first read; that first read takes
    /// the lock, so it waits while another thread holds it, and a read of a part that is already built takes no lock.
    /// Hold the scope to keep other threads from checking or declaring between several reads, for example between two looks at
    /// the bindings of a <see cref="ReplEnvironment"/>. The calls on one <see cref="ReplEnvironment"/> or one script runner must
    /// still not overlap, except the reads of its bindings.
    /// </para>
    /// <para>
    /// Do not hold the scope around a check or a lowering: it then stays on your thread, with only that thread's stack for deeply
    /// nested source.
    /// </para>
    /// <para>
    /// A callback (extension, module host, symbol provider, call site resolver) may enter the scope and read types. It arrives
    /// either on the thread that made the call (a first read included) or on a helper thread that already holds the scope. It must
    /// not wait for another thread that reads or checks in the universe. Locks of the host's own do not follow to the helper
    /// thread, so a callback must not take one that is held around a call into this package or around a first read of a type.
    /// </para>
    /// </remarks>
    public UniverseScope EnterScope()
    {
        Enter();
        return new UniverseScope(this);
    }

    /// <summary>The scope of a symbol that may belong to no universe: a host made it, with nothing left to build.</summary>
    internal static UniverseScope EnterScopeOfAny(TypeUniverse? universe) => universe is null ? default : universe.EnterScope();

    private void Enter()
    {
        if (t_lent != this)
        {
            _gate.Enter();
        }

        _depth++;
    }

    internal void Exit()
    {
        if (!IsHeld)
        {
            throw new SynchronizationLockException("The universe's scope was left by a thread that does not hold it.");
        }

        if (--_depth == 0)
        {
            Store.EndHold();
            Volatile.Write(ref _ended, _ended + 1);
        }

        if (t_lent != this)
        {
            _gate.Exit();
        }
    }

    /// <summary>The stamp of a part that is not built.</summary>
    internal const long NotBuilt = long.MaxValue;

    /// <summary>The stamp for a part being built now. Call with the lock held.</summary>
    internal long Hold => _ended + 1;

    /// <summary>Whether a part with this stamp may be read without the lock.</summary>
    internal bool Visible(long stamp) => stamp <= Volatile.Read(ref _ended);

    /// <summary>
    /// <see cref="DeepSource.Retry"/> for work that takes this lock: a caller that holds it lends it to the large thread, which
    /// would otherwise wait for the caller forever.
    /// </summary>
    internal T Retry<T>(Func<T> work)
    {
        try
        {
            return work();
        }
        catch (InsufficientExecutionStackException) when (DeepSource.CanSwitch)
        {
            if (!IsHeld)
            {
                return DeepSource.Run(work);
            }

            return DeepSource.Run(() =>
            {
                t_lent = this;
                try
                {
                    return work();
                }
                finally
                {
                    t_lent = null;
                }
            });
        }
    }

    /// <summary>The <c>any</c> type.</summary>
    public TypeSymbol Any => Store.Any;

    /// <summary>The <c>unknown</c> type.</summary>
    public TypeSymbol Unknown => Store.Unknown;

    /// <summary>The <c>never</c> type.</summary>
    public TypeSymbol Never => Store.Never;

    /// <summary>The <c>void</c> type.</summary>
    public TypeSymbol Void => Store.Void;

    /// <summary>The <c>undefined</c> type.</summary>
    public TypeSymbol Undefined => Store.Undefined;

    /// <summary>The <c>null</c> type.</summary>
    public TypeSymbol Null => Store.Null;

    /// <summary>The <c>string</c> type, not the interface <c>String</c> that <see cref="GlobalType"/> gives.</summary>
    public TypeSymbol String => Store.String;

    /// <summary>The <c>number</c> type, not the interface <c>Number</c> that <see cref="GlobalType"/> gives.</summary>
    public TypeSymbol Number => Store.Number;

    /// <summary>The <c>boolean</c> type, which is the union <c>false | true</c>.</summary>
    public TypeSymbol Boolean => Store.Boolean;

    /// <summary>The <c>bigint</c> type.</summary>
    public TypeSymbol BigInt => Store.BigInt;

    /// <summary>The <c>symbol</c> type.</summary>
    public TypeSymbol Symbol => Store.Symbol;

    /// <summary>The <c>object</c> type.</summary>
    public TypeSymbol NonPrimitive => Store.NonPrimitive;


    /// <summary>
    /// The property <paramref name="name"/> of <paramref name="type"/>: its own, inherited, of its apparent type (a string's
    /// <c>length</c>) or combined from the parts of a union or intersection. Access rules are not applied. Null when there is none.
    /// </summary>
    public MemberSymbol? FindProperty(TypeSymbol type, string name)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(name);
        using var scope = EnterScope();
        return Store.FindProperty(type, name);
    }

    /// <summary>
    /// A distinct type object with the same members and declaration as <paramref name="type"/> (a class or interface instance
    /// type), keeping its generic arguments, so a host can tell one live receiver from another during member lookup.
    /// </summary>
    public TypeSymbol InstanceView(TypeSymbol type)
    {
        ArgumentNullException.ThrowIfNull(type);
        using var scope = EnterScope();
        return Store.InstanceView(type);
    }

    // set once deeply nested source has been seen: any later check can reach its types
    private volatile bool _needsLargeStack;

    internal void Saw(SourceFileNode file) => _needsLargeStack |= file.NeedsLargeStack;

    /// <summary>
    /// Runs <paramref name="work"/> holding the lock, on a thread with a large stack when the source or this one calls for it. The
    /// switch comes before the lock is taken, since the lock belongs to a thread; a caller that already holds it stays put.
    /// </summary>
    internal T Locked<T>(Func<T> work, bool deep = false)
    {
        if (DeepSource.CanSwitch && !IsHeld && (deep || _needsLargeStack || !DeepSource.HasRoom()))
        {
            return DeepSource.Run(() =>
            {
                using var scope = EnterScope();
                return work();
            });
        }

        using var held = EnterScope();
        return work();
    }

    internal ModuleChecker Lib { get; }

    internal Scope GlobalScope { get; }

    private Scope? _domScope;

    /// <summary>Scope of the ambient browser declarations, a child of the global scope; only browser modules bind against it.</summary>
    internal Scope DomScope
    {
        get
        {
            if (_domScope is null)
            {
                var file = Parser.Parse("lib.dom", HostLibSource.For(HostApiSet.All & ~Extension.AskHostApis()) + DomLibSource.Text + "\n" + Extension.AskBrowserDeclarations());
                if (file.Diagnostics.Count > 0) throw new InvalidOperationException("built-in DOM lib does not parse: " + string.Join("; ", file.Diagnostics));
                var dom = new ModuleChecker(new CheckSession(this, null, null), file, "lib.dom", isLib: true, isCell: false);
                dom.Bind(GlobalScope);
                _domScope = dom.ModuleScope;
            }

            return _domScope;
        }
    }

    /// <summary>True for a module that runs in a browser and so sees the DOM declarations.</summary>
    internal bool IsBrowserModule(string path) => Extension.AskIsBrowserModule(path);

    /// <summary>Adds a host global visible to every module and cell (for example `print`).</summary>
    public void DefineGlobal(string name, TypeSymbol type, bool isConst = true)
    {
        using var scope = EnterScope();
        var sym = new Sym(name, SymKind.Global, null) { HasValue = true, IsConst = isConst };
        sym.SetValueType(type);
        GlobalScope.Symbols[name] = sym;
    }

    /// <summary>The declared type of a global interface or class by name (`Array`, `Promise`, ...).</summary>
    public TypeSymbol? GlobalType(string name)
    {
        using var scope = EnterScope();
        return Store.GlobalType(name);
    }
}

/// <summary>Holds a <see cref="TypeUniverse"/>'s lock until disposed. See <see cref="TypeUniverse.EnterScope"/>.</summary>
public readonly ref struct UniverseScope
{
    private readonly TypeUniverse? _universe;

    internal UniverseScope(TypeUniverse universe) => _universe = universe;

    /// <summary>Leaves the lock. Call once, on the thread that entered it.</summary>
    /// <exception cref="SynchronizationLockException">This thread does not hold the lock.</exception>
    public void Dispose() => _universe?.Exit();
}

/// <summary>A top-level declaration a cell adds.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Keyword"><c>const</c>, <c>let</c>, <c>function</c>, <c>class</c>, <c>interface</c>, <c>type</c> or <c>enum</c>.</param>
/// <param name="Type">Its type.</param>
/// <param name="IsTypeOnly">Whether it exists only for the type checker.</param>
/// <param name="Doc">Its documentation.</param>
/// <param name="Span">Where it is declared.</param>
public sealed record CellDeclaration(string Name, string Keyword, TypeSymbol Type, bool IsTypeOnly, DocInfo Doc, SourceSpan Span);

/// <summary>A parsed and checked file: the AST plus everything lowering needs from the checker.</summary>
public sealed class CheckedModule
{
    internal CheckedModule(ModuleChecker m) => Checker = m;

    internal ModuleChecker Checker { get; }

    /// <summary>The module path.</summary>
    public string Path => Checker.Path;

    /// <summary>The syntax tree.</summary>
    public SourceFileNode File => Checker.File;

    /// <summary>Syntax and type errors of this module.</summary>
    public IReadOnlyList<TypeScriptDiagnostic> Diagnostics => Checker.Diagnostics;

    /// <summary>
    /// Whether there is no error; only then can it be lowered. False too for a module that the check did not get through because
    /// it had run out of its size (<see cref="TypeUniverse.CheckSizeLimit"/>), though it may have no diagnostic of its own.
    /// </summary>
    public bool Success => !Checker.Unchecked && !Checker.Diagnostics.Any(d => d.Severity == Severity.Error);

    /// <summary>
    /// The static type of an expression of this module, or null for a node the checker did not type. A
    /// <see cref="Lowering.CallSiteResolver"/> may ask. It takes the universe's lock.
    /// </summary>
    public TypeSymbol? TypeOf(Node expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        using var scope = Checker.Session.Universe.EnterScope();
        return Checker.ExprTypes.GetValueOrDefault(expression);
    }

    internal IReadOnlyDictionary<Node, TypeSymbol> ExprTypes => Checker.ExprTypes;

    /// <summary>Signature of a function, method, constructor, accessor or arrow node (types, parameters, JSDoc, inferred return).</summary>
    public SignatureSymbol? SignatureOf(Node fnNode)
    {
        using var scope = Checker.Session.Universe.EnterScope();
        return Checker.SignatureOf(fnNode);
    }

    /// <summary>Class declaration/expression to its runtime type.</summary>
    public TypeSymbol? ClassOf(Node classNode)
    {
        using var scope = Checker.Session.Universe.EnterScope();
        return Checker.ClassOf(classNode);
    }

    /// <summary>The type an interface declaration names.</summary>
    public TypeSymbol? InterfaceOf(InterfaceDeclaration node)
    {
        using var scope = Checker.Session.Universe.EnterScope();
        return Checker.TypeOfTopLevel(node.Name.Name);
    }

    /// <summary>The type an enum declaration names.</summary>
    public TypeSymbol? EnumOf(EnumDeclaration node)
    {
        using var scope = Checker.Session.Universe.EnterScope();
        return Checker.TypeOfTopLevel(node.Name.Name);
    }

    /// <summary>Exported names to their value types.</summary>
    public IReadOnlyDictionary<string, TypeSymbol> ExportedValues
    {
        get
        {
            using var scope = Checker.Session.Universe.EnterScope();
            return Checker.ExportedValues();
        }
    }

    /// <summary>Exported names to their types.</summary>
    public IReadOnlyDictionary<string, TypeSymbol> ExportedTypes
    {
        get
        {
            using var scope = Checker.Session.Universe.EnterScope();
            return Checker.ExportedTypes();
        }
    }

    /// <summary>Type declared by name at the top level of the file (class instance type, interface, alias, enum).</summary>
    public TypeSymbol? DeclaredType(string name)
    {
        using var scope = Checker.Session.Universe.EnterScope();
        return Checker.TypeOfTopLevel(name);
    }

    /// <summary>Type of a top-level value by name.</summary>
    public TypeSymbol? ValueType(string name)
    {
        using var scope = Checker.Session.Universe.EnterScope();
        return Checker.ValueOfTopLevel(name);
    }

    /// <summary>Whether the module imported as <paramref name="specifier"/> assigns its exports with <c>export =</c>.</summary>
    internal bool UsesExportAssignment(string specifier) => Checker.Session.LoadFrom(Checker.Path, specifier)?.HasExportAssignment == true;
}

/// <summary>What checking one REPL cell produced.</summary>
public sealed class CellResult
{
    internal CellResult(CheckedModule module, IReadOnlyList<CellDeclaration> declarations, TypeSymbol? resultType, ModuleChecker checker)
    {
        Module = module;
        Declarations = declarations;
        ResultType = resultType;
        Checker = checker;
    }

    internal ModuleChecker Checker { get; }

    /// <summary>The checked cell.</summary>
    public CheckedModule Module { get; }

    /// <summary>Errors found before anything ran.</summary>
    public IReadOnlyList<TypeScriptDiagnostic> Diagnostics => Module.Diagnostics;

    /// <summary>False when the cell has any error; then it must not run.</summary>
    public bool Success => Module.Success;

    /// <summary>Top-level let/const/var/function/class/interface/type/enum declarations the cell adds (empty when it fails).</summary>
    public IReadOnlyList<CellDeclaration> Declarations { get; }

    /// <summary>Type of the final expression statement, if the cell ends with one.</summary>
    public TypeSymbol? ResultType { get; }
}

/// <summary>Symbol environment of a REPL: host globals plus the declarations of earlier cells.</summary>
public sealed class ReplEnvironment
{
    private readonly TypeUniverse _universe;
    private readonly IModuleSources? _host;
    private ISymbolProvider? _symbols;
    private readonly Scope _scope;

    // type names reachable from the bindings, rebuilt before every check; a child of the globals, so the cell and its predecessors shadow them
    private readonly Scope _reachable;
    private int _cellCounter;

    /// <summary>
    /// Modules already loaded for this REPL, shared by every cell's check, so a class imported by two cells (or imported and also reached through the symbol provider)
    /// is one type: classes are nominal once they have a private member. Dropped whenever a module's text changes.
    /// </summary>
    private readonly Dictionary<string, ModuleChecker> _modules = [];

    /// <summary>Creates an empty REPL scope over <paramref name="universe"/>. <paramref name="modules"/> resolves imports and <paramref name="symbols"/> supplies types only the host knows.</summary>
    public ReplEnvironment(TypeUniverse universe, IModuleSources? modules = null, ISymbolProvider? symbols = null)
    {
        _universe = universe;
        _host = HostModuleSources.Of(modules);
        _symbols = HostSymbolProvider.Of(symbols);
        _reachable = new Scope(universe.GlobalScope);
        _scope = new Scope(_reachable, isFunction: true);
    }

    /// <summary>Replaces the provider that cells resolve host types through.</summary>
    public void SetSymbolProvider(ISymbolProvider? symbols) => _symbols = HostSymbolProvider.Of(symbols);

    /// <summary>
    /// Makes cells import from the modules <paramref name="checkedModules"/> already checked instead of checking their own copy, so a
    /// class reached by import and one reached through the symbol provider are the same type. Replaces the modules held so far;
    /// null only drops them. <see cref="AddCheckedModules"/> keeps them.
    /// </summary>
    /// <exception cref="ArgumentException">The result was checked in another <see cref="TypeUniverse"/>.</exception>
    public void UseCheckedModules(ProgramResult? checkedModules)
    {
        if (checkedModules is not null)
        {
            RequireSameUniverse(checkedModules);
        }

        using (_universe.EnterScope())
        {
            _modules.Clear();
            if (checkedModules is null)
            {
                return;
            }

            foreach (var (path, module) in checkedModules.Modules)
            {
                if (!module.Checker.Session.Refused)
                {
                    _modules[path] = module.Checker;
                }
            }
        }
    }

    /// <summary>
    /// Adds modules of <paramref name="checkedModules"/> to those this environment holds, so that later cells check against the same
    /// types. A module already held is kept. A module of the result is left out, for a later cell to check again against what is
    /// held, when it has syntax errors, or when something it imports (directly or not) is held as another copy, is left out, or is
    /// not part of the result. Two results checked apart therefore never give a cell two copies of a class or enum they share.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Type errors do not keep a module out: <see cref="ProgramResult.Diagnostics"/> says what they are, and a cell that imports
    /// from such a module is checked against its types as declared. Every held module is dropped by the next cell check that finds
    /// the module host's source of one of them changed. An environment without a module host cannot import them.
    /// </para>
    /// <para>
    /// Check the result with the same <see cref="ISymbolProvider"/> as this environment uses: that is not verified, and types the
    /// provider resolved stay as they were. Types read from <paramref name="checkedModules"/> itself still belong to its own copy of a
    /// module that was left out, which matters to a symbol provider that hands them to cells. It takes the universe's lock,
    /// so other sessions may be using the universe; calls on one environment must not overlap.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException">The result was checked in another <see cref="TypeUniverse"/>.</exception>
    public void AddCheckedModules(ProgramResult checkedModules)
    {
        ArgumentNullException.ThrowIfNull(checkedModules);
        RequireSameUniverse(checkedModules);
        using (_universe.EnterScope())
        {
            var incoming = checkedModules.Modules;
            var importers = new Dictionary<string, List<string>>();
            var leftOut = new HashSet<string>();
            foreach (var (path, module) in incoming)
            {
                var checker = module.Checker;
                if (checker.File.HasErrors || checker.Session.Refused || (_modules.TryGetValue(path, out var held) && held != checker))
                {
                    leftOut.Add(path);
                }

                foreach (string specifier in ImportedSpecifiers(checker.File))
                {
                    if (checker.Session.Host is not { } host || !host.TryResolve(path, specifier, out string target))
                    {
                        continue;
                    }

                    if (incoming.ContainsKey(target))
                    {
                        if (!importers.TryGetValue(target, out var list))
                        {
                            importers[target] = list = [];
                        }

                        list.Add(path);
                    }
                    else if (host.TryGetSource(target, out _))
                    {
                        // loaded later, it would be a copy of its own
                        leftOut.Add(path);
                    }
                }
            }

            var pending = new Stack<string>(leftOut);
            while (pending.TryPop(out string? path))
            {
                foreach (string importer in importers.GetValueOrDefault(path) ?? [])
                {
                    if (leftOut.Add(importer))
                    {
                        pending.Push(importer);
                    }
                }
            }

            foreach (var (path, module) in incoming)
            {
                if (!leftOut.Contains(path))
                {
                    _modules.TryAdd(path, module.Checker);
                }
            }
        }
    }

    private void RequireSameUniverse(ProgramResult checkedModules)
    {
        if (!ReferenceEquals(checkedModules.Universe, _universe))
        {
            // the two number their types independently, so mixing them would give wrong answers without any sign of it
            throw new ArgumentException("the modules were checked in another TypeUniverse than this environment's", nameof(checkedModules));
        }
    }

    // every place in a file that names another module, the ones inside types and function bodies included
    private static IEnumerable<string> ImportedSpecifiers(SourceFileNode file)
    {
        var pending = new Stack<Node>();
        pending.Push(file);
        while (pending.TryPop(out var node))
        {
            string? specifier = node switch
            {
                ImportDeclaration n => n.Source,
                ExportNamedDeclaration n => n.Source,
                ExportAllDeclaration n => n.Source,
                ImportAliasDeclaration n => n.ModuleSpecifier?.Value as string,
                NamespaceDeclaration n => n.ModuleName?.Value as string,
                ImportType n => n.Argument,
                ImportCall { Argument: LiteralExpression { Kind: LiteralKind.String } literal } => literal.Value as string,
                _ => null,
            };
            if (specifier is not null)
            {
                yield return specifier;
            }

            SyntaxWalk.ForEachChild(node, pending.Push);
        }
    }

    /// <summary>Binds a host value in the REPL scope.</summary>
    public void DefineGlobal(string name, TypeSymbol type, bool isConst = true, DocInfo? doc = null)
    {
        using var scope = _universe.EnterScope();
        var sym = new Sym(name, SymKind.Global, null) { HasValue = true, IsConst = isConst, Doc = doc ?? DocInfo.Empty };
        sym.SetValueType(type);
        _scope.Symbols[name] = sym;
    }

    /// <summary>Whether <paramref name="name"/> is bound in the REPL scope as a constant.</summary>
    public bool IsConstant(string name)
    {
        using (_universe.EnterScope())
        {
            return _scope.Symbols.TryGetValue(name, out var symbol) && symbol.IsConst;
        }
    }

    /// <summary>
    /// Lets a cell name, in annotations, the classes, interfaces and enums outside the library that its bindings reach through
    /// public members, signatures and type arguments. A name two different types share is left out.
    /// </summary>
    private void BindReachableTypes()
    {
        var found = new Dictionary<string, TypeSymbol?>(StringComparer.Ordinal);
        var best = new Dictionary<int, int>();
        bool stopped = false;

        // This only finds names, and reads types that nothing has asked for yet to do it. One that goes past a limit is
        // left out: a cell that uses it is refused where it does, and every other cell goes on working.
        void Try<T>(Action<T, int> walk, T of, int depth)
        {
            try
            {
                walk(of, depth);
            }
            catch (Exception e) when (e is TypeLimitException or InsufficientExecutionStackException)
            {
                stopped = true;
            }
        }

        void Visit(TypeSymbol? t, int depth)
        {
            DeepSource.Check();
            if (t is null || t.IsError || depth > 4 || (best.TryGetValue(t.Id, out var seen) && seen <= depth))
            {
                return;
            }

            best[t.Id] = depth;
            if (t.InstanceType is { } instance)
            {
                Visit(instance, depth);
                return;
            }

            switch (t.Kind)
            {
                case TypeKind.Union or TypeKind.Intersection or TypeKind.Tuple:
                    foreach (var part in t.Types)
                    {
                        Visit(part, depth);
                    }

                    break;
                case TypeKind.Class or TypeKind.Interface or TypeKind.Enum:
                    var declaration = t.Target ?? t;
                    foreach (var argument in t.TypeArguments)
                    {
                        Visit(argument, depth);
                    }

                    if (declaration.ModulePath is "lib" or "lib.intl" or "lib.temporal" || declaration.Name is not { } name)
                    {
                        break;
                    }

                    if (!found.TryGetValue(name, out var other))
                    {
                        found[name] = declaration;
                    }
                    else if (!ReferenceEquals(other, declaration))
                    {
                        found[name] = null;
                    }

                    if (declaration.Kind != TypeKind.Enum)
                    {
                        foreach (var baseType in declaration.BaseTypes)
                        {
                            Visit(baseType, depth);
                        }

                        Members(declaration, depth);
                    }

                    break;
                case TypeKind.Object:
                    foreach (var signature in t.CallSignatures)
                    {
                        foreach (var parameter in signature.Parameters)
                        {
                            Visit(parameter.Type, depth + 1);
                        }

                        Visit(signature.ReturnType, depth + 1);
                    }

                    Members(t, depth);
                    foreach (var argument in t.TypeArguments)
                    {
                        Visit(argument, depth);
                    }

                    break;
            }
        }

        void Members(TypeSymbol t, int depth)
        {
            foreach (var member in t.Members.Values.Where(m => m.Access == AccessLevel.Public && !m.IsPrivateName))
            {
                Try((m, d) => Visit(m.Type, d), member, depth + 1);
            }
        }

        foreach (var symbol in _scope.Symbols.Values.ToList())
        {
            if (symbol.HasValueFacet)
            {
                Try((s, d) => Visit(s.GetValueType(), d), symbol, 0);
            }
        }

        if (stopped)
        {
            _universe.Store.Abandon();
        }

        _reachable.Symbols.Clear();
        foreach (var (name, declaration) in found)
        {
            if (declaration is null || _universe.GlobalScope.LookupType(name) is not null)
            {
                continue;
            }

            var symbol = new Sym(name, SymKind.Global, null) { HasType = true };
            symbol.SetDeclaredType(declaration);
            _reachable.Symbols[name] = symbol;
        }
    }

    /// <summary>Names currently bound in the REPL scope with their value types (host globals and committed declarations).</summary>
    public IReadOnlyDictionary<string, TypeSymbol> Bindings
    {
        get
        {
            using var scope = _universe.EnterScope();
            return _scope.Symbols.Where(kv => kv.Value.HasValueFacet).ToDictionary(kv => kv.Key, kv => kv.Value.GetValueType() ?? _universe.Store.Error);
        }
    }

    /// <summary>Type-position names (classes, interfaces, aliases, enums) currently bound.</summary>
    public IReadOnlyDictionary<string, TypeSymbol> TypeBindings
    {
        get
        {
            using var scope = _universe.EnterScope();
            return _scope.Symbols.Where(kv => kv.Value.HasTypeFacet && kv.Value.Alias is null).ToDictionary(kv => kv.Key, kv => kv.Value.GetDeclaredType() ?? _universe.Store.Error);
        }
    }

    /// <summary>Typechecks a cell against the current bindings. Nothing runs and nothing is bound until <see cref="Commit(CellResult)"/>.</summary>
    /// <param name="source">The TypeScript.</param>
    /// <param name="name">File name for diagnostics; a numbered <c>cell-N.ts</c> when null.</param>
    /// <param name="cancellationToken">Checked between statements.</param>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    public CellResult CheckCell(string source, string? name = null, CancellationToken cancellationToken = default) =>
        CheckCell(source, name, typeCheck: true, allowReturn: false, keepWithErrors: false, cancellationToken);

    /// <summary>
    /// <see cref="CheckCell(string, string?, CancellationToken)"/> for a runner: without <paramref name="typeCheck"/> the cell is only parsed and
    /// bound; with <paramref name="keepWithErrors"/> a cell that has type errors still lists its declarations.
    /// </summary>
    internal CellResult CheckCell(string source, string? name, bool typeCheck, bool allowReturn, bool keepWithErrors, CancellationToken cancellationToken)
    {
        try
        {
            return ParseAndCheckCell(source, name, typeCheck, allowReturn, keepWithErrors, cancellationToken);
        }
        catch (Exception e) when (TypeScriptFaults.Is(e))
        {
            throw TypeScriptFaults.Wrap(e);
        }
    }

    private CellResult ParseAndCheckCell(string source, string? name, bool typeCheck, bool allowReturn, bool keepWithErrors, CancellationToken cancellationToken)
    {
        // parsed before taking the lock: a slow parse must not hold up the other sessions of the universe
        name ??= $"cell-{Interlocked.Increment(ref _cellCounter)}.ts";
        SourceFileNode file;
        using (CheckCancellation.Enter(_universe.Store.PollProbe, cancellationToken))
        {
            file = Parser.Parse(name, source, _universe.Extension);
        }

        _universe.Saw(file);

        // what a cell imports is read while it is checked, too late to move to another thread
        bool imports = _host is not null && (source.Contains("import", StringComparison.Ordinal) || source.Contains("export", StringComparison.Ordinal));
        return _universe.Locked(() => CheckCellCore(file, name, typeCheck, allowReturn, keepWithErrors, cancellationToken), imports);
    }

    private CellResult CheckCellCore(SourceFileNode file, string name, bool typeCheck, bool allowReturn, bool keepWithErrors, CancellationToken cancellationToken)
    {
        using var cancellation = CheckCancellation.Enter(_universe.Store.PollProbe, cancellationToken);
        if (_host is not null && _modules.Any(kv => _host.TryGetSource(kv.Key, out var now) && now != kv.Value.File.File.Text))
        {
            _modules.Clear();   // a module changed: everything that was checked against the old one goes with it
        }

        BeginCellCheck();
        var session = new CheckSession(_universe, _host, _symbols) { Shared = _modules, TypeCheck = typeCheck };
        var m = new ModuleChecker(session, file, name, isLib: false, isCell: true) { AllowsReturn = allowReturn };
        session.Modules[name] = m;
        var module = new CheckedModule(m);
        var decls = new List<CellDeclaration>();
        TypeSymbol? result = null;
        bool finished = false;
        try
        {
            BindReachableTypes();
            // what was read of earlier cells has had its own allowance; this cell's starts whole
            BeginCellCheck();
            m.Bind(_scope);
            m.CheckFile();
            m.Finished = true;
            if (module.Success || keepWithErrors)
            {
                foreach (var (n, sym) in m.TopLevelDeclared.GroupBy(x => x.Name).Select(g => g.Last()))
                {
                    var d = DescribeDeclaration(n, sym);
                    if (d is not null)
                    {
                        decls.Add(d);
                    }
                }

                if (file.Statements is [.., ExpressionStatement es] && m.ExprTypes.TryGetValue(es.Expression, out var rt))
                {
                    result = rt;
                }
            }

            finished = true;
        }
        catch (Exception e) when (e is InvalidOperationException or NullReferenceException or InsufficientExecutionStackException or KeyNotFoundException or ArgumentException)
        {
            m.ReportInternal(e);
            decls.Clear();
            result = null;
            finished = true;
        }
        finally
        {
            // cancelled: see ModuleChecker.ReportInternal
            if (!finished)
            {
                _universe.Store.Abandon();
            }
        }

        session.MarkUnreached();
        foreach (var checkedModule in session.Modules.Values)
        {
            checkedModule.Seal();
        }

        if (typeCheck && !session.Refused && (module.Success || keepWithErrors))
        {
            foreach (var (path, loaded) in session.Modules)
            {
                if (!ReferenceEquals(loaded, m) && !loaded.File.HasErrors)
                {
                    _modules[path] = loaded;
                }
            }
        }

        return new CellResult(module, decls, result, m);
    }

    private void BeginCellCheck()
    {
        _universe.Store.BeginCheck();
        // a module kept from an earlier cell is not read again, and allows for its source as if it were
        foreach (var kept in _modules.Values)
        {
            _universe.Store.AllowFor(kept.File.File.Text.Length);
        }
    }

    private CellDeclaration? DescribeDeclaration(string name, Sym sym)
    {
        switch (sym.Kind)
        {
            case SymKind.Interface or SymKind.TypeAlias:
                return new CellDeclaration(name, sym.Kind == SymKind.Interface ? "interface" : "type", sym.Kind == SymKind.TypeAlias && sym.Alias is { TypeParameters.Count: > 0 } ? (sym.GetDeclaredType() ?? _universe.Store.Error) : sym.GetDeclaredType() ?? _universe.Store.Error, true, sym.Doc, sym.Span);
            case SymKind.Class:
                return new CellDeclaration(name, "class", sym.GetValueType() ?? _universe.Store.Error, false, sym.Doc, sym.Span);
            case SymKind.Enum:
                return new CellDeclaration(name, "enum", sym.GetValueType() ?? _universe.Store.Error, false, sym.Doc, sym.Span);
            case SymKind.Function:
                return new CellDeclaration(name, "function", sym.GetValueType() ?? _universe.Store.Error, false, sym.Doc, sym.Span);
            default:
                return new CellDeclaration(name, sym.IsConst ? "const" : (sym.Keyword ?? "let"), sym.GetValueType() ?? _universe.Store.Error, false, sym.Doc, sym.Span);
        }
    }

    /// <summary>Makes a successful cell's declarations visible to later cells (call after the cell ran).</summary>
    public void Commit(CellResult result) => Commit(result, null);

    /// <summary>
    /// Commits only the value declarations <paramref name="include"/> accepts (type-only declarations always commit). A cell that threw part-way
    /// commits just the names that really exist at runtime, so the checker never believes in a binding the realm lacks.
    /// </summary>
    public void Commit(CellResult result, Func<string, bool>? include)
    {
        if (!result.Success)
        {
            throw new InvalidOperationException("a cell with errors cannot be committed");
        }

        CommitAnyway(result, include);
    }

    /// <summary>Commits a cell that ran although it has type errors.</summary>
    internal void CommitAnyway(CellResult result, Func<string, bool>? include = null)
    {
        using (_universe.EnterScope())
        {
            bool refused = result.Checker.Session.Refused;
            foreach (var (n, sym) in result.Checker.TopLevelDeclared)
            {
                if (include is null || !sym.HasValueFacet || include(n))
                {
                    _scope.Symbols[n] = refused ? Unknown(n, sym, result.Checker) : sym;
                }
            }
        }
    }

    // the name exists when the cell has run; what the stopped check made of its type does not carry over
    private Sym Unknown(string name, Sym declared, ModuleChecker checker)
    {
        bool value = declared.HasValue || declared.Kind is SymKind.Class or SymKind.Enum or SymKind.Function;
        var sym = new Sym(name, value ? SymKind.Variable : SymKind.TypeAlias, checker) { HasValue = value, HasType = declared.HasType, Span = declared.Span };
        if (value)
        {
            sym.SetValueType(_universe.Store.Any);
        }

        if (declared.HasType)
        {
            sym.SetDeclaredType(_universe.Store.Any);
        }
        return sym;
    }

    /// <summary>
    /// Binds a host value given as data (plain .NET shapes: string, long, double, bool, null, List, Dictionary) with the type
    /// its shape implies, so cells typecheck against it. Rebinding a name replaces the type.
    /// </summary>
    public TypeSymbol DefineData(string name, object? value)
    {
        using (_universe.EnterScope())
        {
            var type = _universe.Retry(() => DataTyper.Infer(_universe.Store, value));
            DefineGlobal(name, type, isConst: false);
            return type;
        }
    }

    /// <summary>Declares host functions/values the realm provides, from ambient TS (`declare function f(x: string): void;`). Nothing runs.</summary>
    public void DeclareHost(string ambientSource)
    {
        var r = CheckCell(ambientSource.Contains("declare ", StringComparison.Ordinal) ? ambientSource : InsertDeclare(ambientSource), "host-decl-" + Interlocked.Increment(ref _hostDecl) + ".ts");
        if (!r.Success)
        {
            throw new ArgumentException("host declaration does not typecheck: " + string.Join("; ", r.Diagnostics));
        }

        Commit(r);
    }

    /// <summary>
    /// Puts `declare ` before the first token, after any leading whitespace and comments: in front of a JSDoc comment the keyword would end its line and
    /// ASI would make it a statement of its own ("Cannot find name 'declare'").
    /// </summary>
    private static string InsertDeclare(string src)
    {
        int i = 0;
        while (i < src.Length)
        {
            if (char.IsWhiteSpace(src[i]))
            {
                i++;
            }
            else if (src.AsSpan(i).StartsWith("//", StringComparison.Ordinal))
            {
                int nl = src.IndexOf('\n', i);
                i = nl < 0 ? src.Length : nl + 1;
            }
            else if (src.AsSpan(i).StartsWith("/*", StringComparison.Ordinal))
            {
                int end = src.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? src.Length : end + 2;
            }
            else
            {
                break;
            }
        }

        return src[..i] + "declare " + src[i..];
    }

    private int _hostDecl;
}

/// <summary>Result of checking a module graph.</summary>
public sealed class ProgramResult
{
    internal TypeUniverse Universe { get; }

    internal ProgramResult(TypeUniverse universe, IReadOnlyDictionary<string, CheckedModule> modules, IReadOnlyList<FileDiagnostic> diagnostics)
    {
        Universe = universe;
        Modules = modules;
        Diagnostics = diagnostics;
    }

    /// <summary>The check ran out of its size and left modules unchecked: nothing of it may run.</summary>
    internal bool Stopped { get; init; }

    /// <summary>The checked modules by path.</summary>
    public IReadOnlyDictionary<string, CheckedModule> Modules { get; }

    /// <summary>All diagnostics, with their module paths.</summary>
    public IReadOnlyList<FileDiagnostic> Diagnostics { get; }

    /// <summary>False when any file has an error; then none of them should be used.</summary>
    public bool Success => !Diagnostics.Any(d => d.Diagnostic.Severity == Severity.Error);
}

/// <summary>Checks a graph of modules.</summary>
public static class ProgramChecker
{
    /// <summary>Parses, binds and typechecks the entry modules and everything they import.</summary>
    public static ProgramResult Check(TypeUniverse universe, IModuleSources host, IEnumerable<string> entries, ISymbolProvider? symbols = null, CancellationToken cancellationToken = default) =>
        Check(universe, host, entries, symbols, typeCheck: true, cancellationToken);

    /// <summary>As the public overload; without <paramref name="typeCheck"/> the graph is only parsed and bound.</summary>
    internal static ProgramResult Check(TypeUniverse universe, IModuleSources host, IEnumerable<string> entries, ISymbolProvider? symbols, bool typeCheck, CancellationToken cancellationToken)
    {
        try
        {
            return ParseAndCheck(universe, HostModuleSources.Of(host)!, entries, HostSymbolProvider.Of(symbols), typeCheck, cancellationToken);
        }
        catch (Exception e) when (TypeScriptFaults.Is(e))
        {
            throw TypeScriptFaults.Wrap(e);
        }
    }

    private static ProgramResult ParseAndCheck(TypeUniverse universe, IModuleSources host, IEnumerable<string> entries, ISymbolProvider? symbols, bool typeCheck, CancellationToken cancellationToken)
    {
        string[] roots = [.. entries];
        var parsed = ParseImports(universe, host, roots, cancellationToken);
        foreach (var file in parsed.Values)
        {
            universe.Saw(file);
        }

        // the target of an `import()` is only parsed once the checker gets to it
        bool later = parsed.Values.Any(file => file.File.Text.Contains("import(", StringComparison.Ordinal));
        return universe.Locked(() => CheckCore(universe, host, roots, symbols, typeCheck, parsed, cancellationToken), later);
    }

    // parses what the entries import and export from before the lock is taken. A module reached some other way
    // (`import()`), or whose source changes meanwhile, is parsed when the checker gets to it.
    private static Dictionary<string, SourceFileNode> ParseImports(TypeUniverse universe, IModuleSources host, string[] entries, CancellationToken cancellationToken)
    {
        using var cancellation = CheckCancellation.Enter(universe.Store.PollProbe, cancellationToken);
        var parsed = new Dictionary<string, SourceFileNode>();
        var pending = new Queue<string>(entries);
        while (pending.TryDequeue(out var path))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (parsed.ContainsKey(path) || !host.TryGetSource(path, out string text))
            {
                continue;
            }

            var file = Parser.Parse(path, text, universe.Extension);
            parsed[path] = file;
            foreach (var statement in file.Statements)
            {
                string? specifier = statement switch
                {
                    ImportDeclaration import => import.Source,
                    ExportNamedDeclaration export => export.Source,
                    ExportAllDeclaration all => all.Source,
                    _ => null,
                };
                if (specifier is not null && host.TryResolve(path, specifier, out string resolved))
                {
                    pending.Enqueue(resolved);
                }
            }
        }

        return parsed;
    }

    private static ProgramResult CheckCore(TypeUniverse universe, IModuleSources host, string[] entries, ISymbolProvider? symbols, bool typeCheck, Dictionary<string, SourceFileNode> parsed, CancellationToken cancellationToken)
    {
        using var cancellation = CheckCancellation.Enter(universe.Store.PollProbe, cancellationToken);
        universe.Store.BeginCheck();
        var session = new CheckSession(universe, host, symbols) { TypeCheck = typeCheck, Parsed = parsed };
        var diags = new List<FileDiagnostic>();
        foreach (var e in entries)
        {
            if (session.Stopped)
            {
                break;
            }

            try
            {
                if (session.Load(e) is null)
                {
                    diags.Add(new FileDiagnostic(e, new TypeScriptDiagnostic("TS6053", $"File '{e}' not found.", default)));
                }
            }
            catch (TypeLimitException limit)
            {
                // loading binds the module, outside the check of any one file
                session.Stopped = session.Refused = true;
                diags.Add(new FileDiagnostic(e, new TypeScriptDiagnostic(limit.Code, limit.Message, default)));
            }
        }

        var checkedPaths = new HashSet<string>();
        bool progress = true;
        while (progress)
        {
            progress = false;
            foreach (var m in session.Modules.Values.ToList())
            {
                if (!session.Stopped && checkedPaths.Add(m.Path))
                {
                    try
                    {
                        m.CheckFile();
                        m.Finished = true;
                    }
                    catch (Exception e) when (e is InvalidOperationException or NullReferenceException or InsufficientExecutionStackException or KeyNotFoundException or ArgumentException)
                    {
                        m.ReportInternal(e);
                    }

                    progress = true;
                }
            }
        }

        session.MarkUnreached();
        foreach (var m in session.Modules.Values)
        {
            m.Seal();
            foreach (var d in m.Diagnostics)
            {
                diags.Add(new FileDiagnostic(m.Path, d));
            }
        }

        return new ProgramResult(universe, session.Modules.ToDictionary(kv => kv.Key, kv => new CheckedModule(kv.Value)), diags) { Stopped = session.Stopped };
    }
}
