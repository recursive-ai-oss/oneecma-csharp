using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Syntax;
using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma;

internal enum ModuleStatus : byte
{
    Loaded,
    Linked,
    Evaluating,

    /// <summary>evaluating-async (16.2.1.5): the module body or a dependency is still waiting on top-level await.</summary>
    EvaluatingAsync,

    /// <summary>evaluated (16.2.1.5): finished, with <see cref="ModuleRecord.HasError"/> telling whether it threw.</summary>
    Evaluated,
}

internal sealed class ImportEntry
{
    internal string Request = "";
    /// <summary>The exported name imported, or null for a namespace import.</summary>
    internal string? ImportName;
    internal string Local = "";

    /// <summary>Where the imported name is written (the whole specifier for a namespace import), for reports.</summary>
    internal Span NameSpan;
}

internal sealed class IndirectExport
{
    internal string ExportName = "";
    internal string Request = "";
    /// <summary>The imported name, or null for <c>export * as ns</c>.</summary>
    internal string? ImportName;
    internal Span NameSpan;
}

/// <summary>One entry of ModuleRequests (16.2.1.3): a specifier with its import attributes, and where it was written.</summary>
internal sealed class ModuleRequest
{
    internal string Specifier = "";
    internal Dictionary<string, string> Attributes = new(StringComparer.Ordinal);
    internal Span Span;
}

/// <summary>A Source Text Module Record (16.2.1.6).</summary>
internal sealed class ModuleRecord
{
    internal string Id = "";
    internal Realm Realm = null!;
    internal FunctionCode Code = null!;
    internal Frame? Frame;
    internal Env? Env;
    internal ModuleStatus Status;

    private ScriptFunction.Parts? _functionParts;

    /// <summary>The parts shared by the functions of this module that have nothing but their module.</summary>
    internal ScriptFunction.Parts FunctionParts => _functionParts ??= new ScriptFunction.Parts { Module = this, Shared = true };

    /// <summary>The host has forgotten the module: it keeps working for what holds it, and an import of its id loads it again.</summary>
    internal bool Forgotten;
    internal JsValue Error;
    internal readonly Dictionary<string, ModuleRecord> Requested = new(StringComparer.Ordinal);
    internal readonly List<string> RequestOrder = [];
    internal readonly List<ImportEntry> Imports = [];
    internal readonly Dictionary<string, string> LocalExports = new(StringComparer.Ordinal);
    internal readonly List<IndirectExport> IndirectExports = [];
    internal readonly List<string> StarExports = [];
    internal ModuleNamespace? Namespace;
    internal JsObject? Meta;
    /// <summary>[[TopLevelCapability]]'s promise: set when this module is the root of an Evaluate call.</summary>
    internal PromiseObject? EvalPromise;
    internal bool Instantiated;

    /// <summary>[[EvaluationError]] is set: <see cref="Error"/> holds the thrown value.</summary>
    internal bool HasError;

    /// <summary>Where <see cref="Error"/> was thrown.</summary>
    internal ThrowPoint ErrorFrom;

    internal int DfsIndex;
    internal int DfsAncestorIndex;
    internal ModuleRecord? CycleRoot;

    /// <summary>[[AsyncEvaluationOrder]]: 0 while [[AsyncEvaluation]] is false, a positive ticket while the module waits, -1 once done.</summary>
    internal long AsyncOrder;
    internal readonly List<ModuleRecord> AsyncParents = [];
    internal int PendingAsync;

    /// <summary>The promise ExecuteAsyncModule settles when the module body finishes.</summary>
    internal PromiseObject? ExecPromise;

    /// <summary>The host's job context for a module that runs when what it imports has finished.</summary>
    internal object? JobContext;

    /// <summary>16.2.1.6 [[HasTLA]]: the module body contains a top-level await.</summary>
    internal bool HasTla => !IsSynthetic && Code.IsAsync;

    /// <summary>The module's source, null for a synthetic module; reports about its imports point into it.</summary>
    internal Text.SourceText? Source;

    /// <summary>True for a Synthetic Module Record (JSON, CSS, host-made): no code, its exports are fixed values.</summary>
    internal bool IsSynthetic;

    /// <summary>The binding names of a synthetic module, in slot order.</summary>
    internal string[]? SyntheticNames;

    /// <summary>The module requests by key (<see cref="ModuleLoader.RequestKey"/>), in the order <see cref="RequestOrder"/> lists them.</summary>
    internal readonly Dictionary<string, ModuleRequest> Requests = new(StringComparer.Ordinal);

    /// <summary>Requests to the host that have not finished, with what to do when they do (so two graphs asking for one import ask the host once).</summary>
    internal Dictionary<string, List<Action<ModuleRecord?, JsValue>>>? Inflight;
}

/// <summary>The module namespace exotic object (10.4.6).</summary>
internal sealed class ModuleNamespace : JsObject
{
    private readonly ModuleRecord _module;
    private readonly string[] _names;
    private readonly Dictionary<string, ImportRef> _refs;

    internal ModuleNamespace(ModuleRecord module, string[] names, Dictionary<string, ImportRef> refs)
        : base((JsObject?)null)
    {
        _module = module;
        _names = names;
        _refs = refs;
        OverridesGet = true;
        OverridesSet = true;
        Extensible = false;
        DefineDirect(new PropertyKey(WellKnown.ToStringTag), JsValue.FromString("Module"), PropFlags.None);
    }

    internal override string ClassName => "Module";

    internal override bool IsPlainStorage => false;

    internal override bool SetPrototypeOf(JsObject? p) => p is null;

    internal override bool IsExtensibleOp() => false;

    internal override bool PreventExtensions() => true;

    private bool TryRead(string name, out JsValue v)
    {
        if (!_refs.TryGetValue(name, out ImportRef? r))
        {
            v = default;
            return false;
        }

        // A report lists a namespace among a frame's locals. Throwing for an export not yet initialized would build another error, and
        // that error's locals would list the namespace again, without end. To a report such an export is not there.
        if (Agent.CurrentOrNull is { Diagnosing: true } && ModuleLoader.IsUninitialized(r))
        {
            v = default;
            return false;
        }

        v = ModuleLoader.ReadRef(r, name);
        return true;
    }

    internal override bool GetOwnProperty(PropertyKey key, out PropertyDescriptor desc)
    {
        if (key.IsSymbol)
        {
            return base.GetOwnProperty(key, out desc);
        }

        if (!TryRead(key.String!, out JsValue v))
        {
            desc = default;
            return false;
        }

        desc = PropertyDescriptor.Data(v, PropFlags.Writable | PropFlags.Enumerable);
        return true;
    }

    internal override bool DefineOwnProperty(PropertyKey key, in PropertyDescriptor desc)
    {
        if (key.IsSymbol)
        {
            return base.DefineOwnProperty(key, desc);
        }

        if (!TryRead(key.String!, out JsValue v))
        {
            return false;
        }

        if ((desc.HasConfigurable && desc.Configurable) || (desc.HasEnumerable && !desc.Enumerable) || desc.IsAccessor || (desc.HasWritable && !desc.Writable))
        {
            return false;
        }

        return !desc.HasValue || Ops.SameValue(desc.Value, v);
    }

    internal override bool HasProperty(PropertyKey key) => key.IsSymbol ? base.HasProperty(key) : _refs.ContainsKey(key.String!);

    internal override bool TryGetOwn(PropertyKey key, JsValue receiver, out JsValue value)
    {
        if (key.IsSymbol)
        {
            return base.TryGetOwn(key, receiver, out value);
        }

        return TryRead(key.String!, out value);
    }

    internal override JsValue Get(PropertyKey key, JsValue receiver)
    {
        if (key.IsSymbol)
        {
            return base.Get(key, receiver);
        }

        return TryRead(key.String!, out JsValue v) ? v : default;
    }

    internal override bool Set(PropertyKey key, JsValue value, JsValue receiver) => false;

    internal override bool Delete(PropertyKey key)
    {
        if (key.IsSymbol)
        {
            return base.Delete(key);
        }

        return !_refs.ContainsKey(key.String!);
    }

    internal override void OwnKeys(List<PropertyKey> keys)
    {
        foreach (string n in _names)
        {
            keys.Add(new PropertyKey(n));
        }

        base.OwnKeys(keys);
    }
}

/// <summary>Loading, linking and evaluating modules (16.2.1.5).</summary>
internal static partial class ModuleLoader
{
    // ---- loading ------------------------------------------------------------------------------------

    private static string NameOf(Node n) => n is Identifier id ? id.Name : ((StringLiteral)n).Value;

    /// <summary>The key of a module request: the specifier, then the attributes sorted by name. Two requests are the same module request when their keys are equal (16.2.1.3 ModuleRequest Record equality).</summary>
    internal static string RequestKey(string specifier, Dictionary<string, string> attributes)
    {
        if (attributes.Count == 0)
        {
            return specifier;
        }

        var keys = new List<string>(attributes.Keys);
        keys.Sort(StringComparer.Ordinal);
        var sb = new System.Text.StringBuilder(specifier);
        foreach (string k in keys)
        {
            sb.Append('\0').Append(k).Append('\0').Append(attributes[k]);
        }

        return sb.ToString();
    }

    private static string KeyOf(StringLiteral source, IReadOnlyList<ImportAttribute> attributes)
    {
        var attrs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (ImportAttribute a in attributes)
        {
            attrs[NameOf(a.Key)] = a.Value.Value;
        }

        return RequestKey(source.Value, attrs);
    }

    /// <summary>Adds the request of an import or re-export to the module's ModuleRequests and returns its key.</summary>
    private static string Register(ModuleRecord m, StringLiteral source, IReadOnlyList<ImportAttribute> attributes)
    {
        var attrs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (ImportAttribute a in attributes)
        {
            attrs[NameOf(a.Key)] = a.Value.Value;
        }

        string key = RequestKey(source.Value, attrs);
        if (!m.Requests.ContainsKey(key))
        {
            m.Requests[key] = new ModuleRequest { Specifier = source.Value, Attributes = attrs, Span = source.Span };
            m.RequestOrder.Add(key);
        }

        return key;
    }

    private static void Collect(ModuleRecord m, Syntax.Program program)
    {
        // Local bindings that are imports: re-exporting one is an indirect export (16.2.1.6.2 ParseModule step).
        var importLocals = new Dictionary<string, ImportEntry>(StringComparer.Ordinal);
        foreach (Node st in program.Body)
        {
            if (st is ImportDeclaration imp)
            {
                string spec = KeyOf(imp.Source, imp.Attributes);
                foreach (ImportSpecifier s in imp.Specifiers)
                {
                    var e = new ImportEntry
                    {
                        Request = spec,
                        NameSpan = (s.Imported ?? (Node)s).Span,
                        Local = s.Local.Name,
                        ImportName = s.SpecifierKind switch
                        {
                            ImportSpecifierKind.Namespace => null,
                            ImportSpecifierKind.Default => "default",
                            _ => NameOf(s.Imported!),
                        },
                    };
                    m.Imports.Add(e);
                    importLocals[e.Local] = e;
                }
            }
        }

        foreach (Node st in program.Body)
        {
            switch (st)
            {
                case ImportDeclaration imp:
                    // Requested modules are recorded in source order across imports and re-exports (16.2.1.3 ModuleRequests).
                    Register(m, imp.Source, imp.Attributes);
                    break;
                case ExportAllDeclaration ea:
                    string eaKey = Register(m, ea.Source, ea.Attributes);
                    if (ea.Exported is null)
                    {
                        m.StarExports.Add(eaKey);
                    }
                    else
                    {
                        m.IndirectExports.Add(new IndirectExport { ExportName = NameOf(ea.Exported), Request = eaKey, ImportName = null, NameSpan = ea.Exported.Span });
                    }

                    break;
                case ExportNamedDeclaration en:
                    if (en.Source is not null)
                    {
                        string enKey = Register(m, en.Source, en.Attributes);
                        foreach (ExportSpecifier sp in en.Specifiers)
                        {
                            m.IndirectExports.Add(new IndirectExport { ExportName = NameOf(sp.Exported), Request = enKey, ImportName = NameOf(sp.Local), NameSpan = sp.Local.Span });
                        }
                    }
                    else if (en.Declaration is not null)
                    {
                        foreach (string n in DeclaredNames(en.Declaration))
                        {
                            m.LocalExports[n] = n;
                        }
                    }
                    else
                    {
                        foreach (ExportSpecifier sp in en.Specifiers)
                        {
                            string local = NameOf(sp.Local);
                            string exported = NameOf(sp.Exported);
                            if (importLocals.TryGetValue(local, out ImportEntry? ie))
                            {
                                m.IndirectExports.Add(new IndirectExport { ExportName = exported, Request = ie.Request, ImportName = ie.ImportName, NameSpan = sp.Local.Span });
                            }
                            else
                            {
                                m.LocalExports[exported] = local;
                            }
                        }
                    }

                    break;
                case ExportDefaultDeclaration ed:
                    switch (ed.Declaration)
                    {
                        case FunctionDeclaration { Function.Id: { } fid }:
                            m.LocalExports["default"] = fid.Name;
                            break;
                        case ClassDeclaration { Class.Id: { } cid }:
                            m.LocalExports["default"] = cid.Name;
                            break;
                        default:
                            m.LocalExports["default"] = "*default*";
                            break;
                    }

                    break;
            }
        }
    }

    private static IEnumerable<string> DeclaredNames(Node decl)
    {
        switch (decl)
        {
            case FunctionDeclaration fd:
                yield return fd.Function.Id!.Name;
                break;
            case ClassDeclaration cd:
                yield return cd.Class.Id!.Name;
                break;
            case VariableDeclaration vd:
                foreach (VariableDeclarator d in vd.Declarations)
                {
                    foreach (string n in PatternNames(d.Id))
                    {
                        yield return n;
                    }
                }

                break;
        }
    }

    private static IEnumerable<string> PatternNames(Node p)
    {
        var bound = new List<Identifier>();
        ParameterRules.CollectBound(p, bound);
        return bound.Select(id => id.Name);
    }

    // ---- linking ------------------------------------------------------------------------------------

    /// <summary>Link (16.2.1.5.1): instantiate every environment in the graph, then bind imports.</summary>
    internal static void Link(ModuleRecord root)
    {
        var order = new List<ModuleRecord>();
        Visit(root, order, new HashSet<ModuleRecord>());
        foreach (ModuleRecord m in order)
        {
            if (!m.Instantiated)
            {
                Instantiate(m);
            }
        }

        foreach (ModuleRecord m in order)
        {
            if (m.Status == ModuleStatus.Loaded)
            {
                BindImports(m);
                m.Status = ModuleStatus.Linked;
            }
        }
    }

    private static void Visit(ModuleRecord m, List<ModuleRecord> order, HashSet<ModuleRecord> seen)
    {
        // Post-order over the static dependency graph, iterative: module graphs can be deep.
        var stack = new Stack<(ModuleRecord M, int Next)>();
        if (!seen.Add(m))
        {
            return;
        }

        stack.Push((m, 0));
        while (stack.Count > 0)
        {
            (ModuleRecord cur, int i) = stack.Pop();
            if (i < cur.RequestOrder.Count)
            {
                stack.Push((cur, i + 1));
                ModuleRecord dep = cur.Requested[cur.RequestOrder[i]];
                if (seen.Add(dep))
                {
                    stack.Push((dep, 0));
                }
            }
            else
            {
                order.Add(cur);
            }
        }
    }

    private static void Instantiate(ModuleRecord m)
    {
        // InitializeEnvironment's first half: run the prologue (scope creation and function hoisting) up to GenStart.
        Agent ag = m.Realm.Agent;
        var f = new Frame(m.Code, m.Realm) { Env = null, This = default, Owner = m };
        m.Frame = f;
        Vm.RunEntry(ag, f);
        m.Env = f.Env;
        m.Instantiated = true;
    }

    private static int SlotOf(ModuleRecord m, string name)
    {
        string[] names = m.SyntheticNames ?? m.Code.FuncScope!.Names;
        for (int i = 0; i < names.Length; i++)
        {
            if (names[i] == name)
            {
                return i;
            }
        }

        return -1;
    }

    private static void BindImports(ModuleRecord m)
    {
        // 16.2.1.6.4 InitializeEnvironment step: every indirect export must resolve to exactly one binding.
        foreach (IndirectExport ie in m.IndirectExports)
        {
            ImportRef? res = ResolveExport(m, ie.ExportName, []);
            if (res is null || ReferenceEquals(res, Ambiguous))
            {
                throw MissingExport(m, ie.Request, ie.ImportName ?? ie.ExportName, ie.NameSpan, res is not null);
            }
        }

        foreach (ImportEntry ie in m.Imports)
        {
            ModuleRecord target = m.Requested[ie.Request];
            ImportRef r;
            if (ie.ImportName is null)
            {
                r = new ImportRef { NsModule = target };
            }
            else
            {
                ImportRef? res = ResolveExport(target, ie.ImportName, []);
                if (res is null || ReferenceEquals(res, Ambiguous))
                {
                    throw MissingExport(m, ie.Request, ie.ImportName, ie.NameSpan, res is not null);
                }

                r = res;
            }

            int slot = SlotOf(m, ie.Local);
            m.Env!.Slots[slot] = new JsValue(r, 0);
        }
    }

    /// <summary>The SyntaxError of an import that names an export the module does not have (or has twice through star exports), with the exports that do exist.</summary>
    private static JsException MissingExport(ModuleRecord m, string requestKey, string name, Span nameSpan, bool ambiguous)
    {
        ModuleRequest rq = m.Requests[requestKey];
        string message = ambiguous
            ? "The requested module '" + rq.Specifier + "' contains conflicting star exports for name '" + name + "'"
            : "The requested module '" + rq.Specifier + "' does not provide an export named '" + name + "'";
        JsException e = Errors.Syntax(message);
        if (m.Source is not { } src)
        {
            return e;
        }

        var d = new Diagnostic("SyntaxError", "link", message, src, nameSpan);
        var names = new HashSet<string>(StringComparer.Ordinal);
        GetExportedNames(m.Requested[requestKey], names);
        var sorted = new List<string>(names);
        sorted.Sort(StringComparer.Ordinal);
        d.PrimaryLabel = ambiguous ? "`" + name + "` is exported more than once by `" + rq.Specifier + "`" : "`" + name + "` is not exported by `" + rq.Specifier + "`";
        d.SecondaryLabels.Add(new Label(rq.Span, "this module exports: " + (sorted.Count == 0 ? "nothing" : string.Join(", ", sorted))));
        if (!ambiguous)
        {
            sorted.Remove("default");
            if (JsMarshal.Nearest(name, sorted) is { } near)
            {
                d.Help.Add("did you mean `" + near + "`?");
            }
            else if (names.Contains("default") && name != "default")
            {
                d.Help.Add("the module has a default export: `import " + name + " from '" + rq.Specifier + "'`");
            }
            else if (name == "default" && sorted.Count > 0)
            {
                d.Help.Add("the module has no default export; import a name instead: `import { " + sorted[0] + " } from '" + rq.Specifier + "'`");
            }
        }

        ((JsError)e.Value.Ref!).Preset = d;
        e.Report = d;
        return e;
    }

    private static readonly ImportRef Ambiguous = new();

    /// <summary>
    /// ResolveExport (16.2.1.6.3). Returns null when not found and <see cref="Ambiguous"/> when conflicting. A loop: how long a chain
    /// of re-exports is comes from the module graph.
    /// </summary>
    internal static ImportRef? ResolveExport(ModuleRecord m, string name, HashSet<(ModuleRecord, string)> resolveSet)
    {
        // The modules whose "export *" requests are being tried, each with the name asked of it and what was found so far.
        Stack<(ModuleRecord Module, string Name, int Next, ImportRef? Star)>? stars = null;
        while (true)
        {
            m.Realm.Agent.Tick();
            ImportRef? result = null;
            if (resolveSet.Add((m, name))) // else: a circular import request
            {
                if (m.LocalExports.TryGetValue(name, out string? local))
                {
                    result = new ImportRef { Env = m.Env, Slot = SlotOf(m, local), Name = local };
                }
                else if (FindIndirect(m, name) is { } ie)
                {
                    ModuleRecord imported = m.Requested[ie.Request];
                    if (ie.ImportName is not null)
                    {
                        m = imported;
                        name = ie.ImportName;
                        continue;
                    }

                    result = new ImportRef { NsModule = imported };
                }
                else if (name != "default" && m.StarExports.Count > 0)
                {
                    (stars ??= new()).Push((m, name, 1, null));
                    m = m.Requested[m.StarExports[0]];
                    continue;
                }
            }

            // Hand the result to the module that asked, until one of them has another "export *" to try.
            while (true)
            {
                if (stars is null || stars.Count == 0 || ReferenceEquals(result, Ambiguous))
                {
                    return result;
                }

                (ModuleRecord from, string asked, int next, ImportRef? star) = stars.Pop();
                if (result is not null)
                {
                    if (star is null)
                    {
                        star = result;
                    }
                    else if (!SameBinding(star, result))
                    {
                        return Ambiguous;
                    }
                }

                if (next < from.StarExports.Count)
                {
                    stars.Push((from, asked, next + 1, star));
                    m = from.Requested[from.StarExports[next]];
                    name = asked;
                    break;
                }

                result = star;
            }
        }
    }

    private static IndirectExport? FindIndirect(ModuleRecord m, string name)
    {
        foreach (IndirectExport ie in m.IndirectExports)
        {
            if (ie.ExportName == name)
            {
                return ie;
            }
        }

        return null;
    }

    private static bool SameBinding(ImportRef a, ImportRef b) =>
        a.NsModule is not null || b.NsModule is not null ? ReferenceEquals(a.NsModule, b.NsModule) : ReferenceEquals(a.Env, b.Env) && a.Slot == b.Slot;

    // GetExportedNames (16.2.1.6.2), as a loop. "default" is not passed on by "export *".
    private static void GetExportedNames(ModuleRecord root, HashSet<string> names)
    {
        var visited = new HashSet<ModuleRecord> { root };
        var pending = new Stack<ModuleRecord>();
        pending.Push(root);
        while (pending.TryPop(out ModuleRecord? m))
        {
            m.Realm.Agent.Tick();
            foreach (string n in m.LocalExports.Keys)
            {
                if (n != "default" || ReferenceEquals(m, root))
                {
                    names.Add(n);
                }
            }

            foreach (IndirectExport ie in m.IndirectExports)
            {
                if (ie.ExportName != "default" || ReferenceEquals(m, root))
                {
                    names.Add(ie.ExportName);
                }
            }

            foreach (string req in m.StarExports)
            {
                ModuleRecord from = m.Requested[req];
                if (visited.Add(from))
                {
                    pending.Push(from);
                }
            }
        }
    }

    internal static ModuleNamespace GetNamespace(ModuleRecord m)
    {
        if (m.Namespace is not null)
        {
            return m.Namespace;
        }

        var all = new HashSet<string>(StringComparer.Ordinal);
        GetExportedNames(m, all);
        var refs = new Dictionary<string, ImportRef>(StringComparer.Ordinal);
        var names = new List<string>();
        foreach (string n in all)
        {
            ImportRef? r = ResolveExport(m, n, []);
            if (r is not null && !ReferenceEquals(r, Ambiguous))
            {
                refs[n] = r;
                names.Add(n);
            }
        }

        names.Sort(StringComparer.Ordinal);
        m.Namespace = new ModuleNamespace(m, [.. names], refs);
        return m.Namespace;
    }

    // ---- reading imports ------------------------------------------------------------------------------

    internal static JsValue ReadImport(JsValue slot, string name)
    {
        if (slot.Ref is ImportRef r)
        {
            return ReadRef(r, name);
        }

        return slot;
    }

    internal static bool IsUninitialized(ImportRef r)
    {
        while (r.NsModule is null)
        {
            JsValue v = r.Env!.Slots[r.Slot];
            if (v.Ref is not ImportRef inner)
            {
                return v.IsTdz;
            }

            r = inner;
        }

        return false;
    }

    internal static JsValue ReadRef(ImportRef r, string name)
    {
        if (r.NsModule is not null)
        {
            return JsValue.FromObject(GetNamespace(r.NsModule));
        }

        JsValue v = r.Env!.Slots[r.Slot];
        if (v.IsTdz)
        {
            throw Errors.Reference("Cannot access '" + (r.Name.Length > 0 ? r.Name : name) + "' before initialization");
        }

        return v.Ref is ImportRef inner ? ReadRef(inner, name) : v;
    }

    // ---- evaluation (16.2.1.5.3) ------------------------------------------------------------------------

    /// <summary>
    /// Evaluate (16.2.1.5.3.1): runs the graph, giving each module with a top-level await its own asynchronous execution while
    /// siblings that do not depend on it keep going. Returns the promise of the module's whole graph.
    /// </summary>
    internal static PromiseObject Evaluate(ModuleRecord root)
    {
        ModuleRecord module = root;
        if (module.Status is ModuleStatus.EvaluatingAsync or ModuleStatus.Evaluated && module.CycleRoot is not null)
        {
            module = module.CycleRoot;
        }

        if (module.EvalPromise is not null)
        {
            return module.EvalPromise;
        }

        var promise = Promises.NewPromise(module.Realm);
        module.EvalPromise = promise;
        var stack = new List<ModuleRecord>();
        try
        {
            InnerEvaluate(module, stack, 0);
        }
        catch (JsException e)
        {
            foreach (ModuleRecord m in stack)
            {
                m.Status = ModuleStatus.Evaluated;
                m.HasError = true;
                m.Error = e.Value;
                m.ErrorFrom = e.Site;
            }

            Promises.Reject(promise, e.Value, e.Site);
            return promise;
        }

        // Also a module that awaited as part of an earlier graph and has finished since: its AsyncOrder stays set.
        if (module.Status == ModuleStatus.Evaluated)
        {
            Promises.ResolveWith(promise, default);
        }

        return promise;
    }

    /// <summary>InnerModuleEvaluation (16.2.1.5.3.2), with the path through the import graph kept here and not on the host stack.</summary>
    private static int InnerEvaluate(ModuleRecord root, List<ModuleRecord> stack, int index)
    {
        if (!StartEvaluating(root, stack, ref index))
        {
            return index;
        }

        var path = new Stack<(ModuleRecord Module, int Next)>();
        path.Push((root, 0));
        while (path.TryPop(out (ModuleRecord Module, int Next) at))
        {
            (ModuleRecord module, int next) = at;
            if (next > 0)
            {
                Evaluated(module, module.Requested[module.RequestOrder[next - 1]]);
            }

            if (next < module.RequestOrder.Count)
            {
                path.Push((module, next + 1));
                ModuleRecord required = module.Requested[module.RequestOrder[next]];
                if (StartEvaluating(required, stack, ref index))
                {
                    path.Push((required, 0));
                }

                continue;
            }

            FinishEvaluating(module, stack);
        }

        return index;
    }

    // Steps 1-10: false when there is nothing to do for this module.
    private static bool StartEvaluating(ModuleRecord module, List<ModuleRecord> stack, ref int index)
    {
        if (module.Status is ModuleStatus.EvaluatingAsync or ModuleStatus.Evaluated)
        {
            return module.HasError ? throw new JsException(module.Error) { Site = module.ErrorFrom } : false;
        }

        if (module.Status == ModuleStatus.Evaluating)
        {
            return false;
        }

        module.Status = ModuleStatus.Evaluating;
        module.DfsIndex = index;
        module.DfsAncestorIndex = index;
        module.PendingAsync = 0;
        index++;
        stack.Add(module);
        return true;
    }

    // Steps 11.c onwards, for one requested module once it has been visited.
    private static void Evaluated(ModuleRecord module, ModuleRecord required)
    {
        if (required.Status == ModuleStatus.Evaluating)
        {
            module.DfsAncestorIndex = Math.Min(module.DfsAncestorIndex, required.DfsAncestorIndex);
        }
        else
        {
            required = required.CycleRoot ?? required;
            if (required.HasError)
            {
                throw new JsException(required.Error) { Site = required.ErrorFrom };
            }
        }

        if (required.AsyncOrder > 0)
        {
            if (module.PendingAsync == 0)
            {
                // The module now runs from a job, when what it imports has finished: the work is set up by whoever is importing it now.
                module.JobContext = module.Realm.Agent.CaptureJobContext();
            }

            module.PendingAsync++;
            required.AsyncParents.Add(module);
        }
    }

    private static void FinishEvaluating(ModuleRecord module, List<ModuleRecord> stack)
    {
        Agent ag = module.Realm.Agent;
        if (module.PendingAsync > 0 || module.HasTla)
        {
            module.AsyncOrder = ++ag.ModuleAsyncCounter;
            if (module.PendingAsync == 0)
            {
                ExecuteAsync(module);
            }
        }
        else
        {
            ExecuteSync(module);
        }

        if (module.DfsAncestorIndex == module.DfsIndex)
        {
            while (true)
            {
                ModuleRecord done = stack[^1];
                stack.RemoveAt(stack.Count - 1);
                done.Status = done.AsyncOrder == 0 ? ModuleStatus.Evaluated : ModuleStatus.EvaluatingAsync;
                done.CycleRoot = module;
                if (ReferenceEquals(done, module))
                {
                    break;
                }
            }
        }
    }

    /// <summary>Module.ExecuteModule without a capability: runs the body to completion; a throw leaves as a <see cref="JsException"/>.</summary>
    private static void ExecuteSync(ModuleRecord m)
    {
        if (m.IsSynthetic)
        {
            return;
        }

        m.Frame!.State = FrameState.SuspendedStart;
        m.Frame.Mode = ResumeMode.Next;
        Vm.RunEntry(m.Realm.Agent, m.Frame);
    }

    /// <summary>ExecuteAsyncModule (16.2.1.5.3.3): starts the body; its promise settles when the body finishes or throws.</summary>
    private static void ExecuteAsync(ModuleRecord m)
    {
        PromiseObject p = Promises.NewPromise(m.Realm);
        m.ExecPromise = p;
        Promises.ThenNative(p, _ => AsyncFulfilled(m), err => AsyncRejected(m, err, p.RejectedAt));
        m.Frame!.State = FrameState.SuspendedStart;
        m.Frame.Mode = ResumeMode.Next;
        RunAsyncStep(m);
    }

    /// <summary>Runs or resumes an async module body until it awaits again or finishes.</summary>
    private static void RunAsyncStep(ModuleRecord m)
    {
        try
        {
            Vm.RunEntry(m.Realm.Agent, m.Frame!);
        }
        catch (JsException e)
        {
            Promises.Reject(m.ExecPromise!, e.Value, e.Site);
            return;
        }

        if (m.Frame!.State == FrameState.Completed)
        {
            Promises.ResolveWith(m.ExecPromise!, default);
        }
    }

    /// <summary>Called when an awaiting module frame is resumed by a job.</summary>
    internal static void ResumeModule(ModuleRecord m) => RunAsyncStep(m);

    /// <summary>AsyncModuleExecutionFulfilled (16.2.1.5.3.4).</summary>
    private static void AsyncFulfilled(ModuleRecord module)
    {
        if (module.Status == ModuleStatus.Evaluated)
        {
            return;
        }

        module.AsyncOrder = -1;
        module.Status = ModuleStatus.Evaluated;
        if (module.EvalPromise is not null)
        {
            Promises.ResolveWith(module.EvalPromise, default);
        }

        var execList = new List<ModuleRecord>();
        GatherAvailableAncestors(module, execList);
        // The parents have been counted; kept, the list would hold importers the host later forgets.
        module.AsyncParents.Clear();
        execList.Sort(static (a, b) => a.AsyncOrder.CompareTo(b.AsyncOrder));
        foreach (ModuleRecord m in execList)
        {
            if (m.Status == ModuleStatus.Evaluated)
            {
                continue;
            }

            using Agent.JobContextScope context = m.Realm.Agent.EnterJobContext(m.JobContext);
            if (m.HasTla)
            {
                ExecuteAsync(m);
                continue;
            }

            try
            {
                ExecuteSync(m);
            }
            catch (JsException e)
            {
                AsyncRejected(m, e.Value, e.Site);
                continue;
            }

            m.AsyncOrder = -1;
            m.Status = ModuleStatus.Evaluated;
            m.AsyncParents.Clear();
            if (m.EvalPromise is not null)
            {
                Promises.ResolveWith(m.EvalPromise, default);
            }
        }
    }

    /// <summary>GatherAvailableAncestors (16.2.1.5.3.5): depth first over the parents, without recursion.</summary>
    private static void GatherAvailableAncestors(ModuleRecord module, List<ModuleRecord> execList)
    {
        var gathered = new HashSet<ModuleRecord>();
        var path = new Stack<(ModuleRecord Module, int Next)>();
        path.Push((module, 0));
        while (path.TryPop(out (ModuleRecord Module, int Next) at))
        {
            if (at.Next >= at.Module.AsyncParents.Count)
            {
                continue;
            }

            path.Push((at.Module, at.Next + 1));
            ModuleRecord m = at.Module.AsyncParents[at.Next];
            ModuleRecord cycleRoot = m.CycleRoot ?? m;
            if (!gathered.Contains(m) && !cycleRoot.HasError)
            {
                m.PendingAsync--;
                if (m.PendingAsync == 0)
                {
                    gathered.Add(m);
                    execList.Add(m);
                    if (!m.HasTla)
                    {
                        path.Push((m, 0));
                    }
                }
            }
        }
    }

    /// <summary>AsyncModuleExecutionRejected (16.2.1.5.3.6): depth first over the parents, without recursion.</summary>
    private static void AsyncRejected(ModuleRecord root, JsValue error, ThrowPoint at)
    {
        var pending = new Stack<ModuleRecord>();
        pending.Push(root);
        while (pending.TryPop(out ModuleRecord? module))
        {
            if (module.Status == ModuleStatus.Evaluated)
            {
                continue;
            }

            module.HasError = true;
            module.Error = error;
            module.ErrorFrom = at;
            module.Status = ModuleStatus.Evaluated;
            module.AsyncOrder = -1;
            // Steps 9-10: the module's own capability settles before its ancestors' do (leaf to root).
            if (module.EvalPromise is not null)
            {
                Promises.Reject(module.EvalPromise, error, at);
            }

            for (int i = module.AsyncParents.Count - 1; i >= 0; i--)
            {
                pending.Push(module.AsyncParents[i]);
            }

            module.AsyncParents.Clear();
        }
    }

    // ---- import(), import.meta -----------------------------------------------------------------------

    internal static JsObject ImportMeta(Frame f)
    {
        ModuleRecord m = f.Func?.Module ?? (ModuleRecord)f.Owner!;
        if (m.Meta is null)
        {
            // 13.3.12.1: the host's properties first (HostGetImportMetaProperties), then HostFinalizeImportMeta.
            m.Meta = new JsObject((JsObject?)null);
            IJsHost host = m.Realm.Agent.Host;
            foreach (KeyValuePair<string, JsValue> p in host.GetImportMetaProperties(m.Id))
            {
                m.Meta.CreateDataPropertyOrThrow(p.Key, p.Value);
            }

            host.InitializeImportMeta(m.Id, m.Meta);
        }

        return m.Meta;
    }

    /// <summary>EvaluateImportCall (13.3.10.1): returns a promise for the namespace.</summary>
    internal static JsValue DynamicImport(Frame f, JsValue specifier, JsValue options)
    {
        Realm realm = f.Realm;
        var promise = Promises.NewPromise(realm);
        try
        {
            string spec = Ops.ToStr(specifier);
            var attrs = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!options.IsUndefined)
            {
                if (options.Ref is not JsObject oo)
                {
                    throw Errors.Type("The second argument of import() must be an object");
                }

                JsValue with = oo.Get("with");
                if (!with.IsUndefined)
                {
                    if (with.Ref is not JsObject wo)
                    {
                        throw Errors.Type("The 'with' option of import() must be an object");
                    }

                    var keys = new List<PropertyKey>();
                    wo.OwnKeys(keys);
                    foreach (PropertyKey k in keys)
                    {
                        if (k.IsSymbol || !wo.GetOwnProperty(k, out PropertyDescriptor d) || !d.Enumerable)
                        {
                            continue;
                        }

                        JsValue v = wo.Get(k);
                        if (!v.IsString)
                        {
                            throw Errors.Type("Import attribute value must be a string");
                        }

                        attrs[k.String!] = v.AsString;
                    }
                }
            }

            ModuleRecord? referrer = f.Func?.Module ?? f.Owner as ModuleRecord;
            StackFrameInfo here = f.ToInfo();
            var info = referrer is null
                ? new ReferrerInfo(ModuleReferrerKind.Script, null, here.Source.Name, here.Source, here.Span)
                : new ReferrerInfo(ModuleReferrerKind.Module, referrer.Id, referrer.Id, here.Source, here.Span);
            StartImport(realm, referrer, info, new ModuleRequest { Specifier = spec, Attributes = attrs, Span = here.Span }, promise);
        }
        catch (JsException e)
        {
            Promises.Reject(promise, e.Value, e.Site);
        }

        return JsValue.FromObject(promise);
    }
}

/// <summary>Runs classic scripts in a realm (16.1.6 ScriptEvaluation).</summary>
internal static class ScriptRunner
{
    internal static JsValue RunScript(Realm r, string source, string name)
    {
        ParseResult pr = JsParser.Parse(source, new ParseOptions { FileName = name, LazyBodies = true, LazySourceMinLength = r.Agent.TreeThreshold(source.Length) });
        if (pr.HasErrors)
        {
            throw Errors.Syntax(pr.Diagnostics[0].Headline);
        }

        FunctionCode code = Compiler.CompileScript(pr.Program, pr.Source);
        var f = new Frame(code, r) { Env = null, This = JsValue.FromObject(r.GlobalThis) };
        return Vm.RunEntry(r.Agent, f);
    }
}
