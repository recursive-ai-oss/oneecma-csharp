using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Syntax;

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
}

internal sealed class IndirectExport
{
    internal string ExportName = "";
    internal string Request = "";
    /// <summary>The imported name, or null for <c>export * as ns</c>.</summary>
    internal string? ImportName;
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

    internal int DfsIndex;
    internal int DfsAncestorIndex;
    internal ModuleRecord? CycleRoot;

    /// <summary>[[AsyncEvaluationOrder]]: 0 while [[AsyncEvaluation]] is false, a positive ticket while the module waits, -1 once done.</summary>
    internal long AsyncOrder;
    internal readonly List<ModuleRecord> AsyncParents = [];
    internal int PendingAsync;

    /// <summary>The promise ExecuteAsyncModule settles when the module body finishes.</summary>
    internal PromiseObject? ExecPromise;

    /// <summary>A synthetic module (a JSON module): one default export, no code.</summary>
    internal bool Synthetic;
    internal string[] SyntheticNames = [];

    /// <summary>The import attributes of each requested module, by request key.</summary>
    internal readonly Dictionary<string, Dictionary<string, string>> RequestAttrs = new(StringComparer.Ordinal);

    /// <summary>16.2.1.6 [[HasTLA]]: the module body contains a top-level await.</summary>
    internal bool HasTla => !Synthetic && Code.IsAsync;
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
internal static class ModuleLoader
{
    // ---- loading ------------------------------------------------------------------------------------

    /// <summary>ParseModule + HostLoadImportedModule for the whole static graph. Throws a SyntaxError for bad source.</summary>
    internal static ModuleRecord Load(Realm realm, HostModule hm, IReadOnlyDictionary<string, string>? attrs = null, bool root = true)
    {
        // 16.2.1.7 HostLoadImportedModule: the module type comes from the `type` import attribute. A module is cached by
        // identity and type, because one file can be imported both as script text and as JSON.
        bool json = false;
        if (attrs is not null && attrs.TryGetValue("type", out string? type))
        {
            if (type != "json")
            {
                JsException te = Errors.Syntax("Import attribute type \"" + type + "\" is not supported");
                te.Report = ErrorReport.ForException(te, "link");
                throw te;
            }

            json = true;
        }

        string cacheKey = json ? hm.Id + "\u0001json" : hm.Id;
        if (realm.Modules.TryGetValue(cacheKey, out ModuleRecord? existing))
        {
            return existing;
        }

        if (json)
        {
            return LoadJson(realm, hm, cacheKey);
        }

        ParseResult pr = JsParser.Parse(hm.Source, new ParseOptions { Goal = ParseGoal.Module, FileName = hm.Id });
        if (pr.HasErrors)
        {
            JsException pe = Errors.Syntax(pr.Diagnostics[0].Headline);
            // A broken dependency surfaces while resolving the importing module's imports, not while parsing it.
            pe.Report = root ? pr.Diagnostics[0] : ErrorReport.ForException(pe, "link");
            throw pe;
        }

        var m = new ModuleRecord { Id = hm.Id, Realm = realm };
        m.Code = Compiler.CompileModule(pr.Program, pr.Source, hm.Id);
        realm.Modules[cacheKey] = m;
        try
        {
            Collect(m, pr.Program);
            foreach (string req in m.RequestOrder.ToArray())
            {
                string spec = SpecifierOf(req);
                HostModule? dep = realm.Agent.Host.ResolveModule(spec, hm.Id, m.RequestAttrs.GetValueOrDefault(req) ?? EmptyAttrs);
                if (dep is null)
                {
                    throw Errors.Make("Error", "Cannot find module '" + spec + "' imported from " + hm.Id);
                }

                m.Requested[req] = Load(realm, dep, m.RequestAttrs.GetValueOrDefault(req), false);
            }
        }
        catch
        {
            realm.Modules.Remove(cacheKey);
            throw;
        }

        return m;
    }

    /// <summary>ParseJSONModule (16.2.1.8): JSON.parse the source and expose the value as the only export, <c>default</c>.</summary>
    private static ModuleRecord LoadJson(Realm realm, HostModule hm, string cacheKey)
    {
        JsValue value;
        try
        {
            value = new JsonParser(hm.Source, false).Parse(out _);
        }
        catch (JsException e)
        {
            e.Report = ErrorReport.ForException(e, "link");
            throw;
        }

        var info = new ScopeInfo { Names = ["default"], Kinds = [ScopeInfo.KVar], Template = [value] };
        var m = new ModuleRecord
        {
            Id = hm.Id,
            Realm = realm,
            Synthetic = true,
            SyntheticNames = ["default"],
            Env = Env.Obtain(null, info),
            Instantiated = true,
            Status = ModuleStatus.Linked,
        };
        m.LocalExports["default"] = "default";
        realm.Modules[cacheKey] = m;
        return m;
    }

    /// <summary>The key of a module request: the specifier, plus its import attributes when it has any (two requests differ by either).</summary>
    private static string RequestKey(string spec, IReadOnlyList<ImportAttribute> attrs, out Dictionary<string, string> map)
    {
        map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (ImportAttribute a in attrs)
        {
            map[NameOf(a.Key)] = a.Value.Value;
        }

        if (map.Count == 0)
        {
            return spec;
        }

        var parts = new List<string>();
        foreach (KeyValuePair<string, string> kv in map)
        {
            parts.Add(kv.Key + "=" + kv.Value);
        }

        parts.Sort(StringComparer.Ordinal);
        return spec + "\u0001" + string.Join(";", parts);
    }

    private static string SpecifierOf(string requestKey)
    {
        int i = requestKey.IndexOf('\u0001', StringComparison.Ordinal);
        return i < 0 ? requestKey : requestKey[..i];
    }

    private static readonly Dictionary<string, string> EmptyAttrs = new();

    private static string NameOf(Node n) => n is Identifier id ? id.Name : ((StringLiteral)n).Value;

    private static string Request(ModuleRecord m, string spec, IReadOnlyList<ImportAttribute> attrs)
    {
        string key = RequestKey(spec, attrs, out Dictionary<string, string> map);
        if (!m.Requested.ContainsKey(key) && !m.RequestOrder.Contains(key))
        {
            m.RequestOrder.Add(key);
            m.RequestAttrs[key] = map;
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
                string spec = RequestKey(imp.Source.Value, imp.Attributes, out _);
                foreach (ImportSpecifier s in imp.Specifiers)
                {
                    var e = new ImportEntry
                    {
                        Request = spec,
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
                    Request(m, imp.Source.Value, imp.Attributes);
                    break;
                case ExportAllDeclaration ea:
                    string allKey = Request(m, ea.Source.Value, ea.Attributes);
                    if (ea.Exported is null)
                    {
                        m.StarExports.Add(allKey);
                    }
                    else
                    {
                        m.IndirectExports.Add(new IndirectExport { ExportName = NameOf(ea.Exported), Request = allKey, ImportName = null });
                    }

                    break;
                case ExportNamedDeclaration en:
                    if (en.Source is not null)
                    {
                        string fromKey = Request(m, en.Source.Value, en.Attributes);
                        foreach (ExportSpecifier sp in en.Specifiers)
                        {
                            m.IndirectExports.Add(new IndirectExport { ExportName = NameOf(sp.Exported), Request = fromKey, ImportName = NameOf(sp.Local) });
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
                                m.IndirectExports.Add(new IndirectExport { ExportName = exported, Request = ie.Request, ImportName = ie.ImportName });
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
        switch (p)
        {
            case Identifier id:
                yield return id.Name;
                break;
            case AssignmentPattern ap:
                foreach (string n in PatternNames(ap.Left))
                {
                    yield return n;
                }

                break;
            case RestElement re:
                foreach (string n in PatternNames(re.Argument))
                {
                    yield return n;
                }

                break;
            case ArrayPattern arr:
                foreach (Node? e in arr.Elements)
                {
                    if (e is not null)
                    {
                        foreach (string n in PatternNames(e))
                        {
                            yield return n;
                        }
                    }
                }

                break;
            case ObjectPattern op:
                foreach (Node prop in op.Properties)
                {
                    Node target = prop is Property pn ? pn.Value : prop;
                    foreach (string n in PatternNames(target))
                    {
                        yield return n;
                    }
                }

                break;
        }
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
        string[] names = m.Synthetic ? m.SyntheticNames : m.Code.FuncScope!.Names;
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
                throw LinkError("The requested module '" + SpecifierOf(ie.Request) + "' does not provide an export named '" + (ie.ImportName ?? ie.ExportName) + "'");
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
                if (res is null)
                {
                    throw LinkError("The requested module '" + SpecifierOf(ie.Request) + "' does not provide an export named '" + ie.ImportName + "'");
                }

                if (ReferenceEquals(res, Ambiguous))
                {
                    throw LinkError("The requested module '" + SpecifierOf(ie.Request) + "' contains conflicting star exports for name '" + ie.ImportName + "'");
                }

                r = res;
            }

            int slot = SlotOf(m, ie.Local);
            m.Env!.Slots[slot] = new JsValue(r, 0);
        }
    }

    private static readonly ImportRef Ambiguous = new();

    private static JsException LinkError(string message)
    {
        JsException e = Errors.Syntax(message);
        e.Report = ErrorReport.ForException(e, "link");
        return e;
    }

    /// <summary>ResolveExport (16.2.1.6.3). Returns null when not found and <see cref="Ambiguous"/> when conflicting.</summary>
    internal static ImportRef? ResolveExport(ModuleRecord m, string name, List<(ModuleRecord, string)> resolveSet)
    {
        foreach ((ModuleRecord rm, string rn) in resolveSet)
        {
            if (ReferenceEquals(rm, m) && rn == name)
            {
                return null; // circular import request
            }
        }

        resolveSet.Add((m, name));
        if (m.LocalExports.TryGetValue(name, out string? local))
        {
            return new ImportRef { Env = m.Env, Slot = SlotOf(m, local), Name = local };
        }

        foreach (IndirectExport ie in m.IndirectExports)
        {
            if (ie.ExportName == name)
            {
                ModuleRecord imported = m.Requested[ie.Request];
                if (ie.ImportName is null)
                {
                    return new ImportRef { NsModule = imported };
                }

                return ResolveExport(imported, ie.ImportName, resolveSet);
            }
        }

        if (name == "default")
        {
            return null;
        }

        ImportRef? star = null;
        foreach (string req in m.StarExports)
        {
            ImportRef? res = ResolveExport(m.Requested[req], name, resolveSet);
            if (ReferenceEquals(res, Ambiguous))
            {
                return res;
            }

            if (res is not null)
            {
                if (star is null)
                {
                    star = res;
                }
                else if (!SameBinding(star, res))
                {
                    return Ambiguous;
                }
            }
        }

        return star;
    }

    private static bool SameBinding(ImportRef a, ImportRef b) =>
        a.NsModule is not null || b.NsModule is not null ? ReferenceEquals(a.NsModule, b.NsModule) : ReferenceEquals(a.Env, b.Env) && a.Slot == b.Slot;

    private static void GetExportedNames(ModuleRecord m, HashSet<string> names, HashSet<ModuleRecord> visited)
    {
        if (!visited.Add(m))
        {
            return;
        }

        foreach (string n in m.LocalExports.Keys)
        {
            names.Add(n);
        }

        foreach (IndirectExport ie in m.IndirectExports)
        {
            names.Add(ie.ExportName);
        }

        foreach (string req in m.StarExports)
        {
            var sub = new HashSet<string>(StringComparer.Ordinal);
            GetExportedNames(m.Requested[req], sub, visited);
            foreach (string n in sub)
            {
                if (n != "default")
                {
                    names.Add(n);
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
        GetExportedNames(m, all, []);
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
            }

            Promises.Reject(promise, e.Value);
            return promise;
        }

        if (module.AsyncOrder == 0)
        {
            Promises.ResolveWith(promise, default);
        }

        return promise;
    }

    /// <summary>InnerModuleEvaluation (16.2.1.5.3.2). Recursion follows the import graph, so it is bounded by the stack check.</summary>
    private static int InnerEvaluate(ModuleRecord module, List<ModuleRecord> stack, int index)
    {
        if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            throw Errors.Range("Maximum call stack size exceeded");
        }

        if (module.Status is ModuleStatus.EvaluatingAsync or ModuleStatus.Evaluated)
        {
            return module.HasError ? throw new JsException(module.Error) : index;
        }

        if (module.Status == ModuleStatus.Evaluating)
        {
            return index;
        }

        Agent ag = module.Realm.Agent;
        module.Status = ModuleStatus.Evaluating;
        module.DfsIndex = index;
        module.DfsAncestorIndex = index;
        module.PendingAsync = 0;
        index++;
        stack.Add(module);
        foreach (string req in module.RequestOrder)
        {
            ModuleRecord required = module.Requested[req];
            index = InnerEvaluate(required, stack, index);
            if (required.Status == ModuleStatus.Evaluating)
            {
                module.DfsAncestorIndex = Math.Min(module.DfsAncestorIndex, required.DfsAncestorIndex);
            }
            else
            {
                required = required.CycleRoot ?? required;
                if (required.HasError)
                {
                    throw new JsException(required.Error);
                }
            }

            if (required.AsyncOrder > 0)
            {
                module.PendingAsync++;
                required.AsyncParents.Add(module);
            }
        }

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

        return index;
    }

    /// <summary>Module.ExecuteModule without a capability: runs the body to completion; a throw leaves as a <see cref="JsException"/>.</summary>
    private static void ExecuteSync(ModuleRecord m)
    {
        if (m.Synthetic)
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
        Promises.ThenNative(p, _ => AsyncFulfilled(m), err => AsyncRejected(m, err));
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
            Promises.Reject(m.ExecPromise!, e.Value);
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
        execList.Sort(static (a, b) => a.AsyncOrder.CompareTo(b.AsyncOrder));
        foreach (ModuleRecord m in execList)
        {
            if (m.Status == ModuleStatus.Evaluated)
            {
                continue;
            }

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
                AsyncRejected(m, e.Value);
                continue;
            }

            m.AsyncOrder = -1;
            m.Status = ModuleStatus.Evaluated;
            if (m.EvalPromise is not null)
            {
                Promises.ResolveWith(m.EvalPromise, default);
            }
        }
    }

    /// <summary>GatherAvailableAncestors (16.2.1.5.3.5).</summary>
    private static void GatherAvailableAncestors(ModuleRecord module, List<ModuleRecord> execList)
    {
        foreach (ModuleRecord m in module.AsyncParents)
        {
            ModuleRecord cycleRoot = m.CycleRoot ?? m;
            if (!execList.Contains(m) && !cycleRoot.HasError)
            {
                m.PendingAsync--;
                if (m.PendingAsync == 0)
                {
                    execList.Add(m);
                    if (!m.HasTla)
                    {
                        GatherAvailableAncestors(m, execList);
                    }
                }
            }
        }
    }

    /// <summary>AsyncModuleExecutionRejected (16.2.1.5.3.6).</summary>
    private static void AsyncRejected(ModuleRecord module, JsValue error)
    {
        if (module.Status == ModuleStatus.Evaluated)
        {
            return;
        }

        module.HasError = true;
        module.Error = error;
        module.Status = ModuleStatus.Evaluated;
        module.AsyncOrder = -1;
        foreach (ModuleRecord m in module.AsyncParents)
        {
            AsyncRejected(m, error);
        }

        if (module.EvalPromise is not null)
        {
            Promises.Reject(module.EvalPromise, error);
        }
    }

    // ---- import(), import.meta -----------------------------------------------------------------------

    internal static JsObject ImportMeta(Frame f)
    {
        ModuleRecord m = f.Func?.Module ?? (ModuleRecord)f.Owner!;
        if (m.Meta is null)
        {
            m.Meta = new JsObject((JsObject?)null);
            m.Realm.Agent.Host.InitializeImportMeta(m.Id, m.Meta);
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
            HostModule? hm = realm.Agent.Host.ResolveModule(spec, referrer?.Id, attrs);
            if (hm is null)
            {
                throw Errors.Make("Error", "Cannot find module '" + spec + "'" + (referrer is null ? "" : " imported from " + referrer.Id));
            }

            ModuleRecord m = Load(realm, hm, attrs);
            Link(m);
            PromiseObject ev = Evaluate(m);
            Promises.ThenNative(ev, _ => Promises.ResolveWith(promise, JsValue.FromObject(GetNamespace(m))), err => Promises.Reject(promise, err));
        }
        catch (JsException e)
        {
            Promises.Reject(promise, e.Value);
        }

        return JsValue.FromObject(promise);
    }
}

/// <summary>Runs classic scripts in a realm (16.1.6 ScriptEvaluation).</summary>
internal static class ScriptRunner
{
    internal static JsValue RunScript(Realm r, string source, string name)
    {
        ParseResult pr = JsParser.Parse(source, new ParseOptions { FileName = name });
        if (pr.HasErrors)
        {
            throw Errors.Syntax(pr.Diagnostics[0].Headline);
        }

        FunctionCode code = Compiler.CompileScript(pr.Program, pr.Source);
        var f = new Frame(code, r) { Env = null, This = JsValue.FromObject(r.Global) };
        return Vm.RunEntry(r.Agent, f);
    }
}
