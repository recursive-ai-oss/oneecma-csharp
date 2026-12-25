using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Lowering;
using RecursiveAI.OneEcma.TypeScript.Syntax;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript;

/// <summary>
/// The exceptions that only a mistake in the code raises leave this package as <see cref="JsInternalException"/>, as the engine's own
/// faults do. The entry points use <see cref="Is"/> as a filter, so what is thrown on purpose passes through untouched. So does what
/// host code throws: every call of it is marked with <see cref="Host"/>, and it keeps its type.
/// </summary>
internal static class TypeScriptFaults
{
    // The engine reads the same key, so a marked exception that passes through it is not taken for one of its faults either.
    private const string HostKey = "OneEcma.Host";

    internal static bool Is(Exception e) => e is NullReferenceException or IndexOutOfRangeException or InvalidCastException && !e.Data.Contains(HostKey);

    internal static bool IsOrMissingKey(Exception e) => Is(e) || (e is KeyNotFoundException && !e.Data.Contains(HostKey));

    internal static JsInternalException Wrap(Exception e) =>
        new("Internal error in the TypeScript package: " + e.GetType().Name + ": " + e.Message, e);

    /// <summary>For an exception filter around a call of host code: records who threw, and declines the exception.</summary>
    internal static bool Host(Exception e, string callback)
    {
        if (e is not (JsException or JsLimitException or JsInternalException or OperationCanceledException or OutOfMemoryException))
        {
            e.Data[HostKey] = callback;
        }

        return false;
    }

    internal static int? AskCallSite(CallSiteResolver sites, CheckedModule module, CallExpression call)
    {
        try
        {
            return sites(module, call);
        }
        catch (Exception e) when (Host(e, nameof(LoweringOptions.CallSites)))
        {
            throw; // the filter declines: never reached
        }
    }

    internal static bool AskHasDefault(Func<MemberSymbol?, Expression, bool> hostStored, MemberSymbol? field, Expression initializer)
    {
        try
        {
            return hostStored(field, initializer);
        }
        catch (Exception e) when (Host(e, nameof(ClassInstrumentation.HostStoredFields)))
        {
            throw; // the filter declines: never reached
        }
    }

    internal static HostApiSet AskHostApis(this TypeScriptExtension x)
    {
        try
        {
            return x.HostApis;
        }
        catch (Exception e) when (Host(e, "HostApis"))
        {
            throw; // the filter declines: never reached
        }
    }

    internal static string? AskGlobalDeclarations(this TypeScriptExtension x)
    {
        try
        {
            return x.GlobalDeclarations;
        }
        catch (Exception e) when (Host(e, "GlobalDeclarations"))
        {
            throw; // the filter declines: never reached
        }
    }

    internal static string? AskBrowserDeclarations(this TypeScriptExtension x)
    {
        try
        {
            return x.BrowserDeclarations;
        }
        catch (Exception e) when (Host(e, "BrowserDeclarations"))
        {
            throw; // the filter declines: never reached
        }
    }

    internal static IReadOnlyCollection<string> AskLinkMarkers(this TypeScriptExtension x)
    {
        try
        {
            return x.LinkMarkers;
        }
        catch (Exception e) when (Host(e, "LinkMarkers"))
        {
            throw; // the filter declines: never reached
        }
    }

    internal static IReadOnlyCollection<string> AskTransientMarkers(this TypeScriptExtension x)
    {
        try
        {
            return x.TransientMarkers;
        }
        catch (Exception e) when (Host(e, "TransientMarkers"))
        {
            throw; // the filter declines: never reached
        }
    }

    internal static bool AskIsBrowserModule(this TypeScriptExtension x, string path)
    {
        try
        {
            return x.IsBrowserModule(path);
        }
        catch (Exception e) when (Host(e, "IsBrowserModule"))
        {
            throw; // the filter declines: never reached
        }
    }

    internal static ExtensionDiagnostic? AskRejectFeature(this TypeScriptExtension x, LanguageFeature feature, string construct, SourceSpan span)
    {
        try
        {
            return x.RejectFeature(feature, construct, span);
        }
        catch (Exception e) when (Host(e, "RejectFeature"))
        {
            throw; // the filter declines: never reached
        }
    }

    internal static void AskCheckClass(this TypeScriptExtension x, ClassCheckContext context)
    {
        try
        {
            x.CheckClass(context);
        }
        catch (Exception e) when (Host(e, "CheckClass"))
        {
            throw; // the filter declines: never reached
        }
    }

    internal static bool AskHasOwnedFields(this TypeScriptExtension x, TypeSymbol cls)
    {
        try
        {
            return x.HasOwnedFields(cls);
        }
        catch (Exception e) when (Host(e, "HasOwnedFields"))
        {
            throw; // the filter declines: never reached
        }
    }

    internal static ExtensionDiagnostic AskOwnedFieldWrite(this TypeScriptExtension x, string member, TypeSymbol owner, bool through)
    {
        try
        {
            return x.OwnedFieldWrite(member, owner, through);
        }
        catch (Exception e) when (Host(e, "OwnedFieldWrite"))
        {
            throw; // the filter declines: never reached
        }
    }

    internal static ClassInstrumentation? AskInstrument(this TypeScriptExtension x, TypeSymbol cls)
    {
        try
        {
            return x.Instrument(cls);
        }
        catch (Exception e) when (Host(e, "Instrument"))
        {
            throw; // the filter declines: never reached
        }
    }
}

/// <summary>The host's module sources, with what they throw marked as the host's.</summary>
internal sealed class HostModuleSources(IModuleSources host) : IModuleSources
{
    internal static IModuleSources? Of(IModuleSources? host) => host is null or HostModuleSources ? host : new HostModuleSources(host);

    public bool TryResolve(string fromPath, string specifier, out string resolvedPath)
    {
        try
        {
            return host.TryResolve(fromPath, specifier, out resolvedPath);
        }
        catch (Exception e) when (TypeScriptFaults.Host(e, "TryResolve"))
        {
            throw; // the filter declines: never reached
        }
    }

    public bool TryGetSource(string path, out string text)
    {
        try
        {
            return host.TryGetSource(path, out text);
        }
        catch (Exception e) when (TypeScriptFaults.Host(e, "TryGetSource"))
        {
            throw; // the filter declines: never reached
        }
    }
}

/// <summary>The host's symbol provider, marked the same way.</summary>
internal sealed class HostSymbolProvider(ISymbolProvider host) : ISymbolProvider
{
    internal static ISymbolProvider? Of(ISymbolProvider? host) => host is null or HostSymbolProvider ? host : new HostSymbolProvider(host);

    public TypeSymbol? ResolveGlobal(string name)
    {
        try
        {
            return host.ResolveGlobal(name);
        }
        catch (Exception e) when (TypeScriptFaults.Host(e, "ResolveGlobal"))
        {
            throw; // the filter declines: never reached
        }
    }

    public TypeSymbol? ResolveMember(TypeSymbol owner, string memberName, MemberSymbol? declared)
    {
        try
        {
            return host.ResolveMember(owner, memberName, declared);
        }
        catch (Exception e) when (TypeScriptFaults.Host(e, "ResolveMember"))
        {
            throw; // the filter declines: never reached
        }
    }

    public bool TreatsKeysAsMembers(TypeSymbol owner)
    {
        try
        {
            return host.TreatsKeysAsMembers(owner);
        }
        catch (Exception e) when (TypeScriptFaults.Host(e, "TreatsKeysAsMembers"))
        {
            throw; // the filter declines: never reached
        }
    }
}
