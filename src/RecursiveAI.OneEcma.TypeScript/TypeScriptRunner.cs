using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Text;
using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Lowering;
using RecursiveAI.OneEcma.TypeScript.Syntax;
using RecursiveAI.OneEcma.TypeScript.Types;
using Report = RecursiveAI.OneEcma.Diagnostics.Diagnostic;
using ReportSeverity = RecursiveAI.OneEcma.Diagnostics.Severity;
using Statement = RecursiveAI.OneEcma.TypeScript.Syntax.Statement;
using TsParser = RecursiveAI.OneEcma.TypeScript.Syntax.Parser;
using ImportDeclaration = RecursiveAI.OneEcma.TypeScript.Syntax.ImportDeclaration;

namespace RecursiveAI.OneEcma.TypeScript;

/// <summary>What a <see cref="TypeScriptRunner"/> does about type errors. Source that does not parse never runs in any mode.</summary>
public enum TypeCheckMode
{
    /// <summary>Type errors are reported as warnings and the program still runs.</summary>
    Report,

    /// <summary>Any type error stops the run before anything executes: only checked code runs.</summary>
    Require,

    /// <summary>
    /// Types are not checked: faster to start, runtime reports cannot cite types, and an extension's class rules and instrumentation, which
    /// need checked classes, do not apply.
    /// </summary>
    Skip,
}

/// <summary>Settings of a <see cref="TypeScriptRunner"/>.</summary>
public sealed class TypeScriptRunnerOptions
{
    /// <summary>What to do about type errors. Default <see cref="TypeCheckMode.Report"/>.</summary>
    public TypeCheckMode TypeCheck { get; set; }

    /// <summary>
    /// Whether <c>private</c>, <c>protected</c> and <c>readonly</c> also hold at run time for values the checker could not type. TypeScript does
    /// not do this, so the default is off.
    /// </summary>
    public bool EnforceAccess { get; set; }

    /// <summary>Where imported modules come from. Without it, imports go to the engine host's own module loading.</summary>
    public IModuleSources? Modules { get; set; }

    /// <summary>The type universe to check in, to share one between runners. Default: a new one, built when first needed.</summary>
    public TypeUniverse? Universe { get; set; }

    /// <summary>What the host adds to TypeScript; used when <see cref="Universe"/> is not given.</summary>
    public TypeScriptExtension? Extension { get; set; }

    /// <summary>
    /// Sets up the engine the runner creates: limits, mode, globals (<see cref="ScriptEngineOptions.Configure"/>) and the host. With
    /// <see cref="Modules"/>, a host given here must derive from <see cref="TypeScriptModuleHost"/>.
    /// </summary>
    public Action<ScriptEngineOptions>? ConfigureEngine { get; set; }

    /// <summary>Receives the type errors of code that is about to run (in <see cref="TypeCheckMode.Report"/> mode, as warnings).</summary>
    public Action<IReadOnlyList<Report>>? OnDiagnostics { get; set; }
}

/// <summary>
/// An engine host that loads the modules of a <see cref="TypeScriptRunner"/>. Derive from it to supply a clock, randomness or anything else a
/// <see cref="DefaultHost"/> supplies. One instance serves one runner.
/// </summary>
public class TypeScriptModuleHost : DefaultHost
{
    internal TypeScriptRunner? Runner { get; set; }

    /// <inheritdoc/>
    public override void HostLoadImportedModule(ModuleLoadRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (Runner is { } runner && request.Attributes.Count == 0 && runner.Load(request))
        {
            return;
        }

        base.HostLoadImportedModule(request);
    }
}

/// <summary>TypeScript that was not run: it does not parse, or <see cref="TypeCheckMode.Require"/> found type errors.</summary>
public sealed class TypeScriptException : Exception
{
    internal TypeScriptException(IReadOnlyList<Report> diagnostics)
        : base(Describe(diagnostics)) => Diagnostics = diagnostics;

    /// <summary>Every report, errors and warnings.</summary>
    public IReadOnlyList<Report> Diagnostics { get; }

    private static string Describe(IReadOnlyList<Report> diagnostics)
    {
        Report? first = diagnostics.FirstOrDefault(d => d.Severity == ReportSeverity.Error);
        return first is null ? "the TypeScript was not run" : $"{first.Source.Name}:{first.Position.Line}:{first.Position.Column}: {first.Headline}";
    }
}

/// <summary>What running or checking TypeScript produced.</summary>
public sealed class TypeScriptResult
{
    internal TypeScriptResult(JsValue value, IReadOnlyList<Report> diagnostics, IReadOnlyDictionary<string, CheckedModule> modules, IReadOnlyList<CellDeclaration> declarations)
    {
        Value = value;
        Diagnostics = diagnostics;
        Modules = modules;
        Declarations = declarations;
    }

    /// <summary>
    /// A script's final value, a body's <c>return</c> value or a module's namespace object; undefined after a check.
    /// </summary>
    public JsValue Value { get; }

    /// <summary>The type errors found.</summary>
    public IReadOnlyList<Report> Diagnostics { get; }

    /// <summary>False when any report is an error. A run can only have warnings.</summary>
    public bool Success => !Diagnostics.Any(d => d.Severity == ReportSeverity.Error);

    /// <summary>The checked modules by path, with their types. A script or body is in it under its file name.</summary>
    public IReadOnlyDictionary<string, CheckedModule> Modules { get; }

    /// <summary>The top-level declarations of a script.</summary>
    public IReadOnlyList<CellDeclaration> Declarations { get; }
}

/// <summary>
/// Runs TypeScript on an engine of its own: scripts, async bodies and module graphs, type checked first and lowered straight to syntax trees,
/// so reports and stack traces point into the .ts source. It is built from <see cref="ProgramChecker"/>, <see cref="ReplEnvironment"/>,
/// <see cref="TsLowering"/> and <see cref="ScriptEngine"/>, which a host can use directly. Not thread-safe, like the engine.
/// </summary>
/// <remarks>
/// Every run method throws <see cref="TypeScriptException"/> when the source may not run, <see cref="JsException"/> when the script throws
/// (the report cites the type checker where that explains the failure), <see cref="JsLimitException"/> at a resource limit and
/// <see cref="OperationCanceledException"/> when canceled.
/// </remarks>
public sealed class TypeScriptRunner
{
    private const int MaxNotes = 3;

    private readonly TypeScriptRunnerOptions _options;
    private readonly LoweringOptions _lowering;
    private readonly Dictionary<string, CheckedModule> _checked = new(StringComparer.Ordinal);
    private readonly List<(string Path, TypeScriptDiagnostic Diagnostic)> _typeErrors = [];
    private TypeUniverse? _universe;
    private ReplEnvironment? _repl;
    private List<Report> _reports = [];
    private string? _scriptName;
    private CancellationToken _token;

    /// <summary>Creates a runner and its engine.</summary>
    /// <exception cref="ArgumentException">The configured host cannot load the runner's modules, or already serves another runner.</exception>
    public TypeScriptRunner(TypeScriptRunnerOptions? options = null)
    {
        _options = options ?? new TypeScriptRunnerOptions();
        _lowering = new LoweringOptions { EnforceAccess = _options.EnforceAccess, AllowTypeErrors = _options.TypeCheck != TypeCheckMode.Require };
        _universe = _options.Universe;

        var engine = new ScriptEngineOptions();
        _options.ConfigureEngine?.Invoke(engine);
        engine.Host ??= new TypeScriptModuleHost();
        if (engine.Host is TypeScriptModuleHost { Runner: null } host)
        {
            host.Runner = this;
        }
        else if (engine.Host is TypeScriptModuleHost || _options.Modules is not null)
        {
            throw new ArgumentException("With Modules, the engine host must be a TypeScriptModuleHost that no other runner uses.", nameof(options));
        }

        Action<ScriptEngine>? configure = engine.Configure;
        engine.Configure = e =>
        {
            LoweringRuntime.Install(e.MainRealm);
            configure?.Invoke(e);
        };
        Engine = new ScriptEngine(engine);
    }

    /// <summary>The engine the code runs on: define host functions and read values here.</summary>
    public ScriptEngine Engine { get; }

    /// <summary>The type universe, built on first use.</summary>
    public TypeUniverse Universe => _universe ??= new TypeUniverse(_options.Extension);

    private ReplEnvironment Repl => _repl ??= new ReplEnvironment(Universe, _options.Modules);

    /// <summary>
    /// Runs a script and waits for it. <c>await</c> works at the top level, and its declarations stay visible to later scripts of this runner.
    /// </summary>
    /// <param name="source">The TypeScript.</param>
    /// <param name="fileName">The name reports use; relative imports resolve against it.</param>
    /// <param name="cancellationToken">Cancels checking and running.</param>
    public TypeScriptResult RunScript(string source, string fileName = "script.ts", CancellationToken cancellationToken = default) =>
        RunCell(source, fileName, body: false, cancellationToken);

    /// <summary>
    /// Runs the text as the body of an async function and waits for it: <c>return</c> gives the value, and declarations are local to the call.
    /// </summary>
    /// <param name="source">The TypeScript.</param>
    /// <param name="fileName">The name reports use; relative imports resolve against it.</param>
    /// <param name="cancellationToken">Cancels checking and running.</param>
    public TypeScriptResult RunAsyncBody(string source, string fileName = "body.ts", CancellationToken cancellationToken = default) =>
        RunCell(source, fileName, body: true, cancellationToken);

    /// <summary>
    /// Loads a module and everything it imports, checks the graph, and evaluates it. TypeScript and JavaScript modules can import each other.
    /// </summary>
    /// <param name="path">The entry module, as <see cref="TypeScriptRunnerOptions.Modules"/> names it.</param>
    /// <param name="cancellationToken">Cancels checking and running.</param>
    /// <exception cref="InvalidOperationException">The runner has no <see cref="TypeScriptRunnerOptions.Modules"/>.</exception>
    public TypeScriptResult RunModule(string path, CancellationToken cancellationToken = default)
    {
        string entry = PrepareModule(path, cancellationToken);
        try
        {
            JsValue value = Engine.EvaluateModule(entry, cancellationToken);
            return Result(value, []);
        }
        catch (JsException e)
        {
            Explain(e);
            throw;
        }
    }

    /// <summary>Like <see cref="RunModule"/>, without blocking the thread while host tasks run.</summary>
    /// <param name="path">The entry module.</param>
    /// <param name="cancellationToken">Cancels checking and running.</param>
    public async Task<TypeScriptResult> RunModuleAsync(string path, CancellationToken cancellationToken = default)
    {
        string entry = PrepareModule(path, cancellationToken);
        try
        {
            JsValue value = await Engine.EvaluateModuleAsync(entry, cancellationToken).ConfigureAwait(false);
            return Result(value, []);
        }
        catch (JsException e)
        {
            Explain(e);
            throw;
        }
    }

    /// <summary>Type checks a module graph without running anything. Every finding is an error here, whatever <see cref="TypeScriptRunnerOptions.TypeCheck"/> says.</summary>
    /// <param name="path">The entry module.</param>
    /// <param name="cancellationToken">Cancels checking.</param>
    /// <exception cref="InvalidOperationException">The runner has no <see cref="TypeScriptRunnerOptions.Modules"/>.</exception>
    public TypeScriptResult Check(string path, CancellationToken cancellationToken = default)
    {
        IModuleSources modules = RequireModules();
        ProgramResult program = ProgramChecker.Check(Universe, modules, [Entry(modules, path)], cancellationToken: cancellationToken);
        var reports = new List<Report>();
        var sources = new Dictionary<string, SourceText>(StringComparer.Ordinal);
        foreach (FileDiagnostic d in program.Diagnostics)
        {
            bool syntax = program.Modules.TryGetValue(d.Path, out CheckedModule? m) && m.File.Diagnostics.Contains(d.Diagnostic);
            if (!sources.TryGetValue(d.Path, out SourceText? source))
            {
                sources[d.Path] = source = new SourceText(m?.File.File.Text ?? "", d.Path);
            }

            reports.Add(Convert(source, d.Diagnostic, syntax, ReportSeverity.Error));
        }

        // JavaScript modules are not type checked, but one that does not parse would stop a run
        foreach (var (file, m) in program.Modules)
        {
            if (TypeScriptPaths.IsJavaScript(file))
            {
                reports.AddRange(ScriptEngine.Check(m.File.File.Text, new RecursiveAI.OneEcma.Syntax.ParseOptions { Goal = RecursiveAI.OneEcma.Syntax.ParseGoal.Module, FileName = file }, cancellationToken));
            }
        }

        return new TypeScriptResult(JsValue.Undefined, reports, program.Modules, []);
    }

    /// <summary>Type checks a script, seeing the declarations of the scripts run before it, without running it.</summary>
    /// <param name="source">The TypeScript.</param>
    /// <param name="fileName">The name reports use.</param>
    /// <param name="cancellationToken">Cancels checking.</param>
    public TypeScriptResult CheckScript(string source, string fileName = "script.ts", CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        CellResult cell = Repl.CheckCell(source, fileName, cancellationToken);
        var text = new SourceText(source, fileName);
        var reports = cell.Diagnostics.Select(d => Convert(text, d, cell.Module.File.Diagnostics.Contains(d), ReportSeverity.Error)).ToList();
        return new TypeScriptResult(JsValue.Undefined, reports, new Dictionary<string, CheckedModule> { [fileName] = cell.Module }, cell.Declarations);
    }

    // ---------- running ----------

    private void Begin(string? scriptName, CancellationToken token)
    {
        _reports = [];
        _scriptName = scriptName;
        _token = token;
    }

    private TypeScriptResult Result(JsValue value, IReadOnlyList<CellDeclaration> declarations) =>
        new(value, _reports, new Dictionary<string, CheckedModule>(_checked, StringComparer.Ordinal), declarations);

    private void Tell(IReadOnlyList<Report> diagnostics)
    {
        try
        {
            _options.OnDiagnostics?.Invoke(diagnostics);
        }
        catch (Exception e) when (TypeScriptFaults.Host(e, nameof(TypeScriptRunnerOptions.OnDiagnostics)))
        {
            throw; // the filter declines: never reached
        }
    }

    private IModuleSources RequireModules() =>
        HostModuleSources.Of(_options.Modules) ?? throw new InvalidOperationException("Set TypeScriptRunnerOptions.Modules to load modules.");

    private static string Entry(IModuleSources modules, string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return !modules.TryGetSource(path, out _) && modules.TryResolve("", path, out string resolved) ? resolved : path;
    }

    private string PrepareModule(string path, CancellationToken token)
    {
        IModuleSources modules = RequireModules();
        string entry = Entry(modules, path);
        Begin(null, token);

        // A JavaScript entry is left to the engine; the TypeScript it reaches is checked as it loads.
        if (!TypeScriptPaths.IsJavaScript(entry))
        {
            CheckGraph([entry]);
        }

        return entry;
    }

    private TypeScriptResult RunCell(string source, string fileName, bool body, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(fileName);
        Begin(fileName, token);
        var text = new SourceText(source, fileName);
        bool typeCheck = _options.TypeCheck != TypeCheckMode.Skip;

        // Imported modules are checked first and shared with the script, so their errors are known before anything runs.
        if (_options.Modules is { } modules)
        {
            var imports = new List<string>();
            foreach (Statement s in TsParser.Parse(fileName, source, Universe.Extension).Statements)
            {
                string? specifier = s switch
                {
                    ImportDeclaration { IsTypeOnly: false } i => i.Source,
                    _ => null,
                };
                if (specifier is not null && modules.TryResolve(fileName, specifier, out string resolved) && !TypeScriptPaths.IsJavaScript(resolved)
                    && !(_checked.TryGetValue(resolved, out CheckedModule? done) && modules.TryGetSource(resolved, out string now) && done.File.File.Text == now))
                {
                    imports.Add(resolved);
                }
            }

            if (imports.Count > 0)
            {
                Repl.AddCheckedModules(CheckGraph(imports));
            }
        }

        CellResult cell = Repl.CheckCell(source, fileName, typeCheck, allowReturn: body, keepWithErrors: _options.TypeCheck != TypeCheckMode.Require, token);
        _checked[fileName] = cell.Module;
        _typeErrors.RemoveAll(e => e.Path == fileName);
        var found = cell.Diagnostics.Select(d => (fileName, d, cell.Module.File.Diagnostics.Contains(d))).ToList();
        Gate(found.Select(f => (f.fileName, text, f.d, f.Item3)), cell.Module.Checker.Session.Stopped);
        Refuse(cell.Module, text);

        LoweredProgram lowered = Lower(() => TsLowering.LowerCell(cell, _lowering), text);
        try
        {
            JsValue promise = body
                ? Engine.EvaluateAsyncBody(lowered.Program, lowered.Source, token)
                : Engine.EvaluateCell(lowered.Program, lowered.Source, token);
            return Result(Engine.Await(promise, token), cell.Declarations);
        }
        catch (JsException e)
        {
            Explain(e);
            throw;
        }
        finally
        {
            if (!body)
            {
                // `var` and function bindings exist even when the script threw part-way, so later scripts may name them.
                Repl.CommitAnyway(cell);
            }
        }
    }

    private static LoweredProgram Lower(Func<LoweredProgram> lower, SourceText source)
    {
        try
        {
            return lower();
        }
        catch (LoweringException e)
        {
            throw new TypeScriptException([new Report("SyntaxError", e.Code, e.Message, source, new Span(e.Span.Start, e.Span.End))]);
        }
        catch (ArgumentException e)
        {
            throw new TypeScriptException([new Report("SyntaxError", "lowering", e.Message, source, new Span(0, 0))]);
        }
    }

    // ---------- checking ----------

    private ProgramResult CheckGraph(IReadOnlyList<string> entries)
    {
        IModuleSources modules = RequireModules();
        ProgramResult program = ProgramChecker.Check(Universe, modules, entries, null, _options.TypeCheck != TypeCheckMode.Skip, _token);
        var found = new List<(string, SourceText, TypeScriptDiagnostic, bool)>();
        var sources = new Dictionary<string, SourceText>(StringComparer.Ordinal);
        foreach (var (path, module) in program.Modules)
        {
            // what a stopped check left is not kept: the next import checks again
            if (!TypeScriptPaths.IsJavaScript(path) && !program.Stopped)
            {
                _checked[path] = module;
                _typeErrors.RemoveAll(e => e.Path == path);
            }
        }

        foreach (FileDiagnostic d in program.Diagnostics)
        {
            CheckedModule? m = program.Modules.GetValueOrDefault(d.Path);
            if (!sources.TryGetValue(d.Path, out SourceText? source))
            {
                sources[d.Path] = source = new SourceText(m?.File.File.Text ?? "", d.Path);
            }

            // A missing entry stops the run like a syntax error does; declaration files never run.
            bool syntax = m is null || (!TypeScriptPaths.IsDeclarationFile(d.Path) && m.File.Diagnostics.Contains(d.Diagnostic));
            found.Add((d.Path, source, d.Diagnostic, syntax));
        }

        Gate(found, program.Stopped);
        return program;
    }

    /// <summary>
    /// Throws when what was found forbids running; otherwise keeps and passes on the warnings. A check that stopped for its size
    /// (<paramref name="stopped"/>) always forbids it: modules it did not get to would run without what the types ask for.
    /// </summary>
    private void Gate(IEnumerable<(string Path, SourceText Source, TypeScriptDiagnostic Diagnostic, bool Syntax)> found, bool stopped)
    {
        bool require = _options.TypeCheck == TypeCheckMode.Require;
        bool blocked = false;
        var reports = new List<Report>();
        foreach (var (path, source, d, syntax) in found)
        {
            bool stops = d.Severity == Severity.Error && ((syntax && TsLowering.PreventsRunning(d)) || require || stopped);
            blocked |= stops;
            reports.Add(Convert(source, d, syntax, stops ? ReportSeverity.Error : ReportSeverity.Warning));
            _typeErrors.Add((path, d));
        }

        // a module can be checked again when it is imported later; say each thing once
        List<Report> fresh = reports.Where(r => !_reports.Any(k => k.Code == r.Code && k.Source.Name == r.Source.Name && k.PrimarySpan == r.PrimarySpan)).ToList();
        _reports.AddRange(fresh);
        if (blocked)
        {
            throw new TypeScriptException(reports);
        }

        if (fresh.Count > 0)
        {
            Tell(fresh);
        }
    }

    /// <summary>Says why a module that passed the gate still may not be lowered, as a report rather than a fault.</summary>
    private void Refuse(CheckedModule module, SourceText source)
    {
        if (TsLowering.CanLower(module, _lowering))
        {
            return;
        }

        var reports = module.Diagnostics.Where(d => d.Severity == Severity.Error)
            .Select(d => Convert(source, d, module.File.Diagnostics.Contains(d), ReportSeverity.Error)).ToList();
        if (reports.Count == 0)
        {
            reports.Add(new Report("TS2589", "TS2589", "The check of this module ended early, so it cannot run.", source, new Span(0, 0)));
        }

        throw new TypeScriptException(reports);
    }

    private static Report Convert(SourceText source, TypeScriptDiagnostic d, bool syntax, ReportSeverity severity)
    {
        int start = Math.Clamp(d.Span.Start, 0, source.Text.Length);
        int end = Math.Clamp(d.Span.End, start, source.Text.Length);
        return new Report(syntax && d.Code != "TS6053" ? "SyntaxError" : d.Code, d.Code, d.Message, source, new Span(start, end), severity);
    }

    // ---------- loading ----------

    /// <summary>Answers the engine's request for a module; false leaves it to the host.</summary>
    internal bool Load(ModuleLoadRequest request)
    {
        if (_options.Modules is not { } modules)
        {
            return false;
        }

        string? from = request.ReferrerId ?? _scriptName;
        string path = request.Specifier;
        if (from is not null || !modules.TryGetSource(path, out _))
        {
            if (!modules.TryResolve(from ?? "", request.Specifier, out path))
            {
                request.NotFound();
                return true;
            }
        }

        // A declaration file only describes the JavaScript beside it.
        if (TypeScriptPaths.IsDeclarationFile(path))
        {
            string stem = path[..path.LastIndexOf(".d.", StringComparison.Ordinal)];
            path = path.EndsWith(".d.mts", StringComparison.Ordinal) ? stem + ".mjs" : stem + ".js";
        }

        if (!modules.TryGetSource(path, out string text))
        {
            request.NotFound();
        }
        else if (TypeScriptPaths.IsJavaScript(path))
        {
            request.Complete(new HostModule(path, text));
        }
        else
        {
            LoadTypeScript(request, path, text);
        }

        return true;
    }

    private void LoadTypeScript(ModuleLoadRequest request, string path, string text)
    {
        LoweredProgram lowered;
        try
        {
            if (!_checked.TryGetValue(path, out CheckedModule? module) || module.File.File.Text != text)
            {
                CheckGraph([path]);
                module = _checked[path];
            }

            var source = new SourceText(text, path);
            Refuse(module, source);
            lowered = Lower(() => TsLowering.LowerModule(module, _lowering), source);
        }
        catch (TypeScriptException e)
        {
            Tell(e.Diagnostics);
            request.Fail("SyntaxError", e.Message);
            return;
        }

        request.Complete(new HostModule(path, lowered.Program, lowered.Source));
    }

    // ---------- runtime errors ----------

    /// <summary>Adds what the checker knows about the failing line to a runtime report.</summary>
    private void Explain(JsException error)
    {
        if (error.Report is not { } report || !_checked.TryGetValue(report.Source.Name, out CheckedModule? module))
        {
            return;
        }

        string path = report.Source.Name;
        int line = report.Position.Line;
        int added = 0;
        foreach (var (at, d) in _typeErrors)
        {
            if (added < MaxNotes && at == path && d.Line == line)
            {
                report.Notes.Add($"the type checker reported {d.Code} on this line: {d.Message}");
                added++;
            }
        }

        if (added == 0 && report.Headline.StartsWith("Cannot read properties of ", StringComparison.Ordinal))
        {
            ExplainReceiver(report, module);
        }
    }

    private static void ExplainReceiver(Report report, CheckedModule module)
    {
        foreach (var (node, _) in module.ExprTypes)
        {
            if (node is not MemberExpression member || member.Property.Span.Start != report.PrimarySpan.Start
                || !module.ExprTypes.TryGetValue(member.Object, out TypeSymbol? type) || type.IsError)
            {
                continue;
            }

            string receiver = module.File.File.Slice(member.Object.Span);
            if (receiver.Length > 40 || receiver.Contains('\n', StringComparison.Ordinal))
            {
                return;
            }

            report.Notes.Add(type.Kind == TypeKind.Any
                ? $"`{receiver}` is typed `any`, so the type checker could not catch this"
                : $"`{receiver}` is declared as `{type}`, but the value at run time does not match: check where it was cast or read from untyped data");
            return;
        }
    }
}
