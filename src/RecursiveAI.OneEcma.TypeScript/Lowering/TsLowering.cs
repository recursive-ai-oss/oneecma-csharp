using RecursiveAI.OneEcma.Text;
using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Syntax;
using Es = RecursiveAI.OneEcma.Syntax;

namespace RecursiveAI.OneEcma.TypeScript.Lowering;

/// <summary>
/// Decides, for a call in a cell, whether the host wants its call site: returns a site id the host keeps the types for, or null. Lowering then wraps the callee
/// in <c>__s(site, callee)</c>, so a host function such as `ask&lt;T&gt;()` learns its type arguments from the checker without any source text being rewritten.
/// </summary>
public delegate int? CallSiteResolver(CheckedModule module, CallExpression call);

/// <summary>How a guarded member is used (the last argument of the access guard; omitted for a read).</summary>
public static class AccessMode
{
    /// <summary>The member is read.</summary>
    public const int Read = 0;
    /// <summary>The member is assigned.</summary>
    public const int Write = 1;
    /// <summary>The member is deleted.</summary>
    public const int Delete = 2;
}

/// <summary>
/// Marks a host object whose shape the script may not change: <c>delete</c> and assignments that would add or replace a property are
/// refused by the access guard, so only the host writes its fields. The members word the TypeError.
/// </summary>
public interface IFixedShape
{
    /// <summary>The message for a refused <c>delete</c> of property <paramref name="name"/>.</summary>
    string DeleteRefused(string name) => $"Cannot delete '{name}': the fields of this object cannot be removed.";

    /// <summary>The message for a refused write that would add or replace property <paramref name="name"/>.</summary>
    string WriteRefused(string name) => $"Cannot add or replace '{name}': only the declared fields of this object can be assigned.";
}

/// <summary>How <see cref="TsLowering"/> treats what the checker found.</summary>
public sealed record LoweringOptions
{
    /// <summary>
    /// Whether <c>private</c>, <c>protected</c> and <c>readonly</c> also hold at run time for values the checker could not type (the default).
    /// TypeScript itself does not enforce them; turn this off for plain TypeScript.
    /// </summary>
    public bool AccessGuards { get; init; } = true;

    /// <summary>
    /// Whether a module or cell with type errors is lowered, as running TypeScript by erasing its types would. Source that does not parse, uses
    /// syntax that lowering has no meaning for, or is refused by the extension is never lowered. Off by default.
    /// </summary>
    public bool AllowTypeErrors { get; init; }

    /// <summary>The default: access guards, checked code only.</summary>
    public static LoweringOptions Default { get; } = new();
}

/// <summary>A lowered tree and the original .ts text its spans point into (no JavaScript text exists on this path).</summary>
public sealed record LoweredProgram(Es.Program Program, SourceText Source);

/// <summary>A checked TypeScript construct that lowering has no mapping for. Checked code never reaches this; it means checker and lowering disagree.</summary>
public sealed class LoweringException(string message) : InvalidOperationException(message);

/// <summary>
/// Lowers a typechecked cell or module straight into OneEcma syntax trees: the typed AST becomes
/// <c>SyntaxFactory</c> nodes in memory. Types are erased from the tree; the symbols travel as <c>HostData</c> on functions
/// (<see cref="Types.SignatureSymbol"/>), classes (<see cref="Types.TypeSymbol"/>) and fields (<see cref="Types.MemberSymbol"/>),
/// and every node keeps its .ts span, so errors and stacks report .ts lines.
/// </summary>
public static class TsLowering
{
    /// <summary>Name of the realm global that enforces TS <c>private</c>/<c>protected</c> on values the checker could not type.</summary>
    public const string AccessGuardName = "__tsAccess";

    /// <summary>Name of the realm global that guards a computed key: <c>obj[__tsKey(obj, key, class, mode)]</c> evaluates the key once and returns it.</summary>
    public const string KeyGuardName = "__tsKey";

    /// <summary>Name of the host function that carries a call site to a host call (see <see cref="CallSiteResolver"/>).</summary>
    public const string SiteWrapperName = "__s";

    /// <summary>Name of the realm global that applies user decorators.</summary>
    public const string DecorateName = "__tsDecorate";

    /// <summary>Name of the realm global that runs a decorated field's initial value through its decorators.</summary>
    public const string DecoratedFieldName = "__tsField";

    /// <summary>With host-stored fields: name of the method a class gets for its field initializers.</summary>
    public const string FieldInitMethodName = "__tsInit";

    /// <summary>With host-stored fields: <c>f(this, name, thunk)</c>, called by the init method once per field.</summary>
    public const string FieldInitName = "__tsFieldInit";

    /// <summary>
    /// With activations: <c>f(this)</c> starts an activation and returns the token the other functions take. For a method that
    /// is not private or protected and has a fixed name it is <c>f(this, name)</c>.
    /// </summary>
    public const string EnterName = "__tsEnter";

    /// <summary>With activations: <c>f(token)</c> ends it; it runs however the body is left.</summary>
    public const string LeaveName = "__tsLeave";

    /// <summary>
    /// With activations: <c>f(token, value)</c> sees the value of every <c>return</c> (and of an arrow's expression body) and
    /// must return it unchanged. A <c>finally</c> can override an earlier return, so the value that counts is the last one seen
    /// when <see cref="LeaveName"/> runs.
    /// </summary>
    public const string ReturnName = "__tsReturn";

    /// <summary>
    /// With activations: <c>f(token)</c> says an error is escaping a method that <see cref="EnterName"/> was given a name for,
    /// after the method's own <c>catch</c> and <c>finally</c>. It is not given the error, which is rethrown as it is.
    /// </summary>
    public const string ThrowName = "__tsThrow";

    /// <summary>With activations: <c>f(token)</c> at the start of a <c>catch</c> or <c>finally</c> block, which a rejected await reaches without resuming.</summary>
    public const string ReenterName = "__tsReenter";

    /// <summary>With activations: <c>f(token, value)</c> suspends before <c>await</c> or <c>yield</c> and returns the value.</summary>
    public const string SuspendName = "__tsSuspend";

    /// <summary>With activations: <c>f(token, value)</c> resumes after <c>await</c> or <c>yield</c> and returns the value.</summary>
    public const string ResumeName = "__tsResume";

    /// <summary>With activations: <c>f(token, iterable, isAsync)</c> wraps the source of <c>yield*</c> or <c>for await</c> so each step suspends and resumes.</summary>
    public const string IterateName = "__tsIterate";

    /// <summary>Lowers a successfully checked cell. Top-level declarations become global <c>var</c>s so later cells can rebind them.</summary>
    public static LoweredProgram LowerCell(CellResult cell, IModuleHost? modules = null, CallSiteResolver? sites = null) =>
        LowerCell(cell, modules, sites, LoweringOptions.Default);

    /// <summary>Lowers a cell as <paramref name="options"/> say.</summary>
    /// <exception cref="InvalidOperationException">The cell has errors the options do not allow.</exception>
    public static LoweredProgram LowerCell(CellResult cell, IModuleHost? modules, CallSiteResolver? sites, LoweringOptions options)
    {
        ArgumentNullException.ThrowIfNull(cell);
        ArgumentNullException.ThrowIfNull(options);
        if (!CanLower(cell.Module, options))
        {
            throw new InvalidOperationException("only a cell that typechecked is lowered");
        }

        return Run(cell.Module, isCell: true, modules, sites, options);
    }

    /// <summary>Lowers a successfully checked module (a real ES module: exports, imports, strict).</summary>
    public static LoweredProgram LowerModule(CheckedModule module, IModuleHost? modules = null) => LowerModule(module, modules, LoweringOptions.Default);

    /// <summary>Lowers a module as <paramref name="options"/> say.</summary>
    /// <exception cref="InvalidOperationException">The module has errors the options do not allow.</exception>
    public static LoweredProgram LowerModule(CheckedModule module, IModuleHost? modules, LoweringOptions options)
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(options);
        if (!CanLower(module, options))
        {
            throw new InvalidOperationException("only a module that typechecked is lowered");
        }

        return Run(module, isCell: false, modules, null, options);
    }

    private static bool CanLower(CheckedModule module, LoweringOptions options) =>
        options.AllowTypeErrors ? !module.File.Diagnostics.Any(PreventsRunning) : module.Success;

    /// <summary>
    /// Whether a parser diagnostic means the program cannot run as written. The exceptions are unsupported constructs that only exist in types
    /// (<c>declare global</c>, <c>infer</c>, key remapping, template literal types).
    /// </summary>
    internal static bool PreventsRunning(Syntax.Diagnostic d) => d.Severity == Syntax.Severity.Error && d.Code is not ("TS9002" or "TS9003" or "TS9004" or "TS9005");

    private static LoweredProgram Run(CheckedModule module, bool isCell, IModuleHost? modules, CallSiteResolver? sites, LoweringOptions options)
    {
        return module.Checker.Session.Universe.Locked(() =>
        {
            var file = module.File.File;
            var source = new SourceText(file.Text, file.Path);
            try
            {
                var program = new Lowerer(module, isCell, modules, sites, options).LowerProgram();
                return new LoweredProgram(program, source);
            }
            catch (InsufficientExecutionStackException)
            {
                throw new LoweringException(DeepSource.Message);
            }
        });
    }
}
