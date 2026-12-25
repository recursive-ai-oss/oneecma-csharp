using RecursiveAI.OneEcma.Text;
using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Syntax;
using Es = RecursiveAI.OneEcma.Syntax;

namespace RecursiveAI.OneEcma.TypeScript.Lowering;

/// <summary>How <see cref="TsLowering"/> treats what the checker found.</summary>
public sealed record LoweringOptions
{
    /// <summary>Where the module's import specifiers resolve. Without it they are kept as written.</summary>
    public IModuleSources? Modules { get; init; }

    /// <summary>Which calls of a cell the host wants the call site of. Modules are not asked.</summary>
    public CallSiteResolver? CallSites { get; init; }

    /// <summary>
    /// Whether <c>private</c>, <c>protected</c> and <c>readonly</c> also hold at run time for values the checker could not type.
    /// TypeScript does not do this. There is no default: say which of the two the program needs, and turn it on for code that is
    /// not trusted with members it was not given.
    /// </summary>
    public required bool EnforceAccess { get; init; }

    /// <summary>
    /// Whether a module or cell with type errors is lowered, as running TypeScript by erasing its types would. Source that does not parse, uses
    /// syntax that lowering has no meaning for, or is refused by the extension is never lowered. Off by default.
    /// </summary>
    public bool AllowTypeErrors { get; init; }
}

/// <summary>A lowered tree and the original .ts text its spans point into (no JavaScript text exists on this path).</summary>
public sealed record LoweredProgram(Es.Program Program, SourceText Source);

/// <summary>
/// Source that passed the checks but cannot be lowered: it, or the code it lowers to, nests further than lowering and the engine follow
/// (<see cref="TypeScriptDiagnosticCodes.TooDeepToLower"/>), which checked code can, or it holds a construct lowering has no
/// mapping for (<see cref="TypeScriptDiagnosticCodes.CannotLower"/>), which after a type check means checker and lowering disagree.
/// </summary>
public sealed class LoweringException : InvalidOperationException
{
    internal LoweringException(string code, string message, SourceSpan span)
        : base(message)
    {
        Code = code;
        Span = span;
    }

    /// <summary>One of the constants of <see cref="TypeScriptDiagnosticCodes"/>.</summary>
    public string Code { get; }

    /// <summary>
    /// Where in the .ts source lowering stopped. For source that nests too deeply it is the innermost statement, expression or
    /// pattern lowering had reached.
    /// </summary>
    public SourceSpan Span { get; }
}

/// <summary>
/// Lowers a typechecked cell or module straight into OneEcma syntax trees: the typed AST becomes
/// <c>SyntaxFactory</c> nodes in memory. Types are erased from the tree; the symbols travel as <c>HostData</c> on functions
/// (<see cref="Types.SignatureSymbol"/>), classes (<see cref="Types.TypeSymbol"/>) and fields (<see cref="Types.MemberSymbol"/>),
/// and every node keeps its .ts span, so errors and stacks report .ts lines.
/// </summary>
public static class TsLowering
{
    /// <summary>
    /// Lowers a successfully checked cell. Top-level declarations become global <c>var</c>s so later cells can rebind them.
    /// </summary>
    /// <exception cref="InvalidOperationException">The cell has errors the options do not allow.</exception>
    /// <exception cref="LoweringException">The cell nests too deeply, or holds a construct with no mapping.</exception>
    public static LoweredProgram LowerCell(CellResult cell, LoweringOptions options)
    {
        ArgumentNullException.ThrowIfNull(cell);
        ArgumentNullException.ThrowIfNull(options);
        if (!CanLower(cell.Module, options))
        {
            throw new InvalidOperationException("only a cell that typechecked is lowered");
        }

        return Run(cell.Module, isCell: true, options);
    }

    /// <summary>Lowers a successfully checked module (a real ES module: exports, imports, strict).</summary>
    /// <exception cref="InvalidOperationException">The module has errors the options do not allow.</exception>
    /// <exception cref="LoweringException">The module nests too deeply, or holds a construct with no mapping.</exception>
    public static LoweredProgram LowerModule(CheckedModule module, LoweringOptions options)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(options);
        if (!CanLower(module, options))
        {
            throw new InvalidOperationException("only a module that typechecked is lowered");
        }

        return Run(module, isCell: false, options);
    }

    // Type errors may be allowed; a check that did not get through the module may not stand for one. Access rules and what a
    // host's extension adds rest on the types, so a check that ended early for any reason is not enough for those either.
    internal static bool CanLower(CheckedModule module, LoweringOptions options)
    {
        var checker = module.Checker;
        if (checker.Unchecked || (checker.Aborted && (options.EnforceAccess || checker.Session.Universe.Extension != TypeScriptExtension.None)))
        {
            return false;
        }

        return options.AllowTypeErrors ? !module.File.Diagnostics.Any(PreventsRunning) : module.Success;
    }

    /// <summary>
    /// Whether a parser diagnostic means the program cannot run as written: every error does. The code is never consulted, because a
    /// host's rejection of a feature carries whatever code the host chose.
    /// </summary>
    internal static bool PreventsRunning(TypeScriptDiagnostic d) => d.Severity == Severity.Error;

    private static LoweredProgram Run(CheckedModule module, bool isCell, LoweringOptions options)
    {
        try
        {
            return Lower(module, isCell, options);
        }
        catch (Exception e) when (TypeScriptFaults.IsOrMissingKey(e))
        {
            throw TypeScriptFaults.Wrap(e);
        }
    }

    private static LoweredProgram Lower(CheckedModule module, bool isCell, LoweringOptions options)
    {
        LoweredProgram lowered = module.Checker.Session.Universe.Locked(() =>
        {
            var file = module.File.File;
            var source = new SourceText(file.Text, file.Path);
            var lowerer = new Lowerer(module, isCell, options);
            try
            {
                var program = lowerer.LowerProgram();
                return new LoweredProgram(program, source);
            }
            catch (InsufficientExecutionStackException)
            {
                throw new LoweringException(TypeScriptDiagnosticCodes.TooDeepToLower, DeepSource.Message, lowerer.Reached);
            }
            catch (Types.TypeLimitException e)
            {
                // lowering reads types, parts of which are only worked out then
                throw new LoweringException(e.Code, e.Message, lowerer.Reached);
            }
        });
        RejectWhatTheEngineFindsTooDeep(module.File, lowered, isCell);
        return lowered;
    }

    // The engine has a nesting limit of its own, and lowered code can be several levels deeper than its source (a guarded access
    // is a call around the member), so the engine is asked. Only a tree that is tall as written can come near the limit.
    private static void RejectWhatTheEngineFindsTooDeep(SourceFileNode file, LoweredProgram lowered, bool isCell)
    {
        if (!file.NeedsLargeStack)
        {
            return;
        }

        var goal = isCell ? Es.ParseGoal.AsyncFunctionBody : Es.ParseGoal.Module;
        if (ScriptEngine.Check(lowered.Program, lowered.Source, goal).FirstOrDefault(d => d.Code == "depth-limit") is { PrimarySpan: var at })
        {
            var (line, column) = file.File.PositionOf(at.Start);
            throw new LoweringException(TypeScriptDiagnosticCodes.TooDeepToLower, DeepSource.Message, new SourceSpan(at.Start, at.End, line, column));
        }
    }
}
