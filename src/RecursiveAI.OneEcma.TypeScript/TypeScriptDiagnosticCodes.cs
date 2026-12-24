namespace RecursiveAI.OneEcma.TypeScript;

/// <summary>
/// The codes of the diagnostics this front-end has of its own, as opposed to the <c>TS</c> codes it shares with the TypeScript
/// compiler. Each has one meaning, and a code is never given another one, so a host can act on it without reading the message.
/// A host's extension should use a prefix of its own.
/// </summary>
public static class TypeScriptDiagnosticCodes
{
    /// <summary>Source nests further than the parser follows. Nothing after that point was read.</summary>
    public const string TooDeeplyNested = "OETS0001";

    /// <summary>Source could be read so many ways that parsing it was given up. Nothing after that point was read.</summary>
    public const string TooAmbiguousToParse = "OETS0002";

    /// <summary>A statement nests too deeply, or a declaration refers to itself in a way the type checker cannot follow.</summary>
    public const string TooDeepToCheck = "OETS0003";

    /// <summary>Comparing two types took more steps than the type checker allows.</summary>
    public const string TypesTooComplex = "OETS0004";

    /// <summary>The type checker failed: a defect in it, not in the source.</summary>
    public const string InternalCheckerError = "OETS0005";

    /// <summary>A construct the type checker cannot type.</summary>
    public const string NotSupported = "OETS0006";

    /// <summary>A construct lowering has no mapping for (<see cref="Lowering.LoweringException"/>): a defect in this package.</summary>
    public const string CannotLower = "OETS0007";

    /// <summary>Source nests further than lowering follows (<see cref="Lowering.LoweringException"/>).</summary>
    public const string TooDeepToLower = "OETS0008";
}
