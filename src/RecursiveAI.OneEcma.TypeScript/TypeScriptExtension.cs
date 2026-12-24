using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Syntax;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript;

/// <summary>APIs a host can provide beyond the language, for <see cref="TypeScriptExtension.HostApis"/>.</summary>
[Flags]
public enum HostApiSet
{
    /// <summary>Only the language.</summary>
    None = 0,

    /// <summary><c>console</c>.</summary>
    Console = 1,

    /// <summary><c>setTimeout</c>, <c>setInterval</c>, their clear functions and <c>queueMicrotask</c>.</summary>
    Timers = 2,

    /// <summary><c>structuredClone</c>.</summary>
    StructuredClone = 4,

    /// <summary>
    /// The web APIs server and shared code uses: events and abort signals, URLs, encoding, blobs and form data, streams,
    /// <c>fetch</c> with its request, response and header types, <c>crypto</c>, <c>performance</c>, message channels and WebSocket.
    /// </summary>
    Web = 8,

    /// <summary>Every set.</summary>
    All = Console | Timers | StructuredClone | Web,
}

/// <summary>
/// What a host adds to plain TypeScript: its own declarations, checking rules, documentation markers, rejected syntax, owned
/// fields and class instrumentation. Override what you need; every default leaves plain TypeScript, where the markers, owned
/// fields and instrumentation do not exist. Give diagnostics of your own a prefix of your own, not <c>TS</c> or <c>OETS</c>. Pass one instance to <see cref="TypeUniverse"/>,
/// which checking and lowering then read it from. Members are called while checking and lowering, so they must be fast, must not
/// throw, and must answer the same way every time for the same input.
/// </summary>
public class TypeScriptExtension
{
    /// <summary>The extension that adds nothing.</summary>
    public static TypeScriptExtension None { get; } = new();

    /// <summary>
    /// The APIs outside the language that the realm provides, so that every module and cell sees their declarations. The engine has
    /// none of its own: name what the host installs, because declaring something the realm does not have hides a real error. The
    /// default is <see cref="HostApiSet.None"/>. Browser modules see every set.
    /// </summary>
    public virtual HostApiSet HostApis => HostApiSet.None;

    /// <summary>
    /// Ambient declarations every module and cell sees, appended to the built-in library (their declarations report
    /// <c>lib</c> as their module path). Null adds nothing. A universe throws <see cref="InvalidOperationException"/> if they do not parse.
    /// </summary>
    public virtual string? GlobalDeclarations => null;

    /// <summary>
    /// Whether the module at <paramref name="path"/> runs in a browser, and so also sees the DOM declarations and
    /// <see cref="BrowserDeclarations"/>. The default is false for every path.
    /// </summary>
    public virtual bool IsBrowserModule(string path) => false;

    /// <summary>Ambient declarations only browser modules see, appended to the built-in DOM declarations. Null adds nothing.</summary>
    public virtual string? BrowserDeclarations => null;

    /// <summary>
    /// Decorator and JSDoc tag names that link a declaration to further documentation (for example <c>topic</c> for
    /// <c>@topic(Billing)</c>). Each use becomes a <see cref="DocLink"/> in <see cref="DocInfo.Links"/>, and the decorator is
    /// metadata only: it is not applied at run time.
    /// </summary>
    public virtual IReadOnlyCollection<string> LinkMarkers => [];

    /// <summary>
    /// Decorator and JSDoc tag names that mark a member as transient: it sets <see cref="DocInfo.IsTransient"/>, which leaves the
    /// member out of JSON Schema. The decorator is metadata only: it is not applied at run time.
    /// </summary>
    public virtual IReadOnlyCollection<string> TransientMarkers => [];

    /// <summary>
    /// Rejects a piece of syntax. Return a diagnostic to report at the construct, or null to leave it to the front-end. This is
    /// asked whether or not the front-end supports the feature, so a rejection keeps holding when support is added.
    /// Parsing takes no lock, so sessions that share a universe may call this from several threads at once. It is asked on the
    /// thread that called for the parse (or on the checker's, which holds the universe's scope), so it may enter that scope.
    /// </summary>
    /// <param name="feature">The feature the parser met.</param>
    /// <param name="construct">The construct as the front-end names it in its own messages.</param>
    /// <param name="span">Where it is.</param>
    public virtual ExtensionDiagnostic? RejectFeature(LanguageFeature feature, string construct, SourceSpan span) => null;

    /// <summary>
    /// Checks one class declaration or expression beyond what TypeScript requires. Report through <paramref name="context"/>.
    /// It is called while the class is type-checked, on the thread that called for the check or on a helper thread for deeply
    /// nested source, either of which holds the universe's scope, so it may enter that scope. A check that is skipped does not
    /// call it. A class inside a function body can also be checked when a later read first works out that function's return type,
    /// even if checking was skipped; it is then called on the reading thread, scope held.
    /// </summary>
    public virtual void CheckClass(ClassCheckContext context)
    {
    }

    /// <summary>
    /// Whether the properties of <paramref name="cls"/> are written only by code inside that class or a subclass. When true, an
    /// outside write to a property, or through it (<c>x.items[0] = y</c>), is an error from <see cref="OwnedFieldWrite"/>, and
    /// arrays read from outside are read-only views. The default is false.
    /// </summary>
    public virtual bool HasOwnedFields(TypeSymbol cls) => false;

    /// <summary>The error for an outside write to a property of a class for which <see cref="HasOwnedFields"/> is true.</summary>
    /// <param name="member">The property.</param>
    /// <param name="owner">The class that declares it.</param>
    /// <param name="through">True when the write goes through the property to something it holds.</param>
    public virtual ExtensionDiagnostic OwnedFieldWrite(string member, TypeSymbol owner, bool through) => new(
        "TS2540",
        $"Cannot {(through ? "modify" : "assign to")} '{member}' from outside class '{owner?.Declaration.Name}' because it is owned by that class.");

    /// <summary>
    /// How lowering instruments the class <paramref name="cls"/>, or null (the default) to lower it as written. It is asked while
    /// a cell or module is lowered, on the thread that called for the lowering or on a helper thread for deeply nested source,
    /// either of which holds the universe's scope, so it may enter that scope.
    /// </summary>
    public virtual ClassInstrumentation? Instrument(TypeSymbol cls) => null;
}

/// <summary>A diagnostic raised by an extension; the front-end supplies the source position.</summary>
/// <param name="Code">The host's diagnostic code.</param>
/// <param name="Message">The message.</param>
public sealed record ExtensionDiagnostic(string Code, string Message);

/// <summary>Syntax a host can reject through <see cref="TypeScriptExtension.RejectFeature"/>.</summary>
public enum LanguageFeature
{
    /// <summary><c>using x = ...</c></summary>
    UsingDeclaration,

    /// <summary><c>await using x = ...</c></summary>
    AwaitUsingDeclaration,

    /// <summary><c>export = x</c></summary>
    ExportAssignment,

    /// <summary><c>import x = ...</c> and <c>export import x = ...</c></summary>
    ImportAlias,

    /// <summary><c>export as namespace X</c></summary>
    NamespaceExport,

    /// <summary><c>namespace X { }</c></summary>
    Namespace,

    /// <summary><c>module X { }</c></summary>
    ModuleBlock,

    /// <summary><c>declare global { }</c></summary>
    GlobalAugmentation,

    /// <summary><c>infer U</c> in a conditional type</summary>
    InferType,

    /// <summary><c>as</c> clauses in mapped types</summary>
    MappedKeyRemapping,

    /// <summary>Template literal types</summary>
    TemplateLiteralType,

    /// <summary><c>enum</c> declarations</summary>
    Enum,

    /// <summary>Decorators</summary>
    Decorator,

    /// <summary>Constructor parameter properties (<c>constructor(private x: number)</c>)</summary>
    ParameterProperty,
}

/// <summary>One class handed to <see cref="TypeScriptExtension.CheckClass"/>.</summary>
public sealed class ClassCheckContext
{
    private readonly Action<string, string, Node> _report;

    internal ClassCheckContext(IClassLike node, TypeSymbol type, TypeSymbol? baseClass, Action<string, string, Node> report)
    {
        Node = node;
        Type = type;
        BaseClass = baseClass;
        _report = report;
    }

    /// <summary>The class syntax.</summary>
    public IClassLike Node { get; }

    /// <summary>The instance type of the class.</summary>
    public TypeSymbol Type { get; }

    /// <summary>The instance type the class extends, or null.</summary>
    public TypeSymbol? BaseClass { get; }

    /// <summary>Reports an error at <paramref name="at"/>.</summary>
    public void Report(string code, string message, Node at)
    {
        ArgumentNullException.ThrowIfNull(at);
        _report(code, message, at);
    }
}

/// <summary>
/// Changes lowering makes to a class so that host code can follow it at run time. The lowered tree calls realm globals named by
/// the constants in <see cref="Lowering.TsLowering"/>, which the host must define.
/// </summary>
public sealed record ClassInstrumentation
{
    /// <summary>
    /// Run every instance method, setter and arrow function of the class inside an activation the host can follow across
    /// suspensions: entered and left around the body, suspended and resumed around <c>await</c> and <c>yield</c>, re-entered in
    /// <c>catch</c> and <c>finally</c>.
    /// </summary>
    public bool TracksActivations { get; init; }

    /// <summary>
    /// When set, the host stores the class's instance fields: they are not defined as own properties, and each initializer for
    /// which this returns true (given the field, when known, and the initializer) moves into a method named
    /// <see cref="Lowering.LoweringHooks.FieldInitMethodName"/> that hands it to the host as a thunk. It is called during
    /// lowering, on the same thread as <see cref="TypeScriptExtension.Instrument"/> and with the universe's scope held.
    /// </summary>
    public Func<MemberSymbol?, Expression, bool>? HostStoredFields { get; init; }
}
