using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Syntax;

namespace RecursiveAI.OneEcma.TypeScript.Lowering;

/// <summary>
/// The names a lowered tree shares with the realm it runs in. Lowered code calls the functions named here as globals; the host
/// defines them (<see cref="LoweringRuntime.Install"/> defines the access guards and the decorator functions). Each signature
/// below is written as JavaScript sees it.
/// </summary>
/// <remarks>
/// Every name lowering makes up, the globals here and its own locals, private fields and parameters alike, starts with
/// <c>__ts</c>. Source that must not reach the hooks has to be refused when it writes such a name; ask <see cref="IsReserved"/>
/// rather than testing for a prefix.
/// </remarks>
public static class LoweringHooks
{
    private const string Prefix = "__ts";

    /// <summary>Whether <paramref name="name"/> is one that lowered code keeps for itself, now or in a later version.</summary>
    public static bool IsReserved(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.StartsWith(Prefix, StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>__tsAccess(receiver, key, callerClass, mode)</c> returns <c>receiver</c>, or throws when the string <c>key</c> names a
    /// member the caller may not use that way. <c>callerClass</c> is the class the access is written in, or undefined;
    /// <c>mode</c> is an <see cref="AccessMode"/> number, left out for a read.
    /// </summary>
    public const string AccessGuardName = "__tsAccess";

    /// <summary>
    /// <c>__tsKey(receiver, key, callerClass, mode)</c> guards a computed key, as in <c>obj[__tsKey(obj, key, ...)]</c>: it does
    /// what <see cref="AccessGuardName"/> does and returns <c>key</c>, so that the key is evaluated once.
    /// </summary>
    public const string KeyGuardName = "__tsKey";

    /// <summary>
    /// <c>__tsSite(site, callee)</c> returns the function to call in place of <c>callee</c>. <c>site</c> is the number
    /// <see cref="LoweringOptions.CallSites"/> gave for the call. The host defines it when it sets that option.
    /// </summary>
    public const string SiteWrapperName = "__tsSite";

    /// <summary>
    /// <c>__tsDecorate(cls, classDecorators, members)</c> applies the decorators and returns the class to bind. <c>members</c> is an
    /// array of <c>[kind, key, isStatic, isPrivate, decorators]</c>, where <c>kind</c> is <c>"method"</c>, <c>"getter"</c>,
    /// <c>"setter"</c>, <c>"accessor"</c> or <c>"field"</c>.
    /// </summary>
    public const string DecorateName = "__tsDecorate";

    /// <summary><c>__tsField(self, name, value)</c> returns the initial value of a decorated instance field.</summary>
    public const string DecoratedFieldName = "__tsField";

    /// <summary>
    /// With host-stored fields (<see cref="ClassInstrumentation.HostStoredFields"/>): the name of the method, taking no arguments,
    /// that a class gets for its field initializers. The host calls it.
    /// </summary>
    public const string FieldInitMethodName = "__tsInit";

    /// <summary>
    /// With host-stored fields: <c>__tsFieldInit(self, name, thunk)</c>, called by <see cref="FieldInitMethodName"/> once per field;
    /// calling <c>thunk()</c> gives the initial value.
    /// </summary>
    public const string FieldInitName = "__tsFieldInit";

    /// <summary>
    /// With activations (<see cref="ClassInstrumentation.TracksActivations"/>): <c>__tsEnter(self)</c> starts an activation and
    /// returns the token the functions below take. For a method that is not private or protected and has a fixed name it is
    /// <c>__tsEnter(self, name)</c>.
    /// </summary>
    public const string EnterName = "__tsEnter";

    /// <summary>With activations: <c>__tsLeave(token)</c> ends it; it runs however the body is left.</summary>
    public const string LeaveName = "__tsLeave";

    /// <summary>
    /// With activations: <c>__tsReturn(token, value)</c> sees the value of every <c>return</c> (and of an arrow's expression body)
    /// and must return it unchanged. A <c>finally</c> can override an earlier return, so the value that counts is the last one seen
    /// when <see cref="LeaveName"/> runs.
    /// </summary>
    public const string ReturnName = "__tsReturn";

    /// <summary>
    /// With activations: <c>__tsThrow(token)</c> says an error is escaping a method that <see cref="EnterName"/> was given a name
    /// for, after the method's own <c>catch</c> and <c>finally</c>. It is not given the error, which is rethrown as it is.
    /// </summary>
    public const string ThrowName = "__tsThrow";

    /// <summary>
    /// With activations: <c>__tsReenter(token)</c> at the start of a <c>catch</c> or <c>finally</c> block, which a rejected await
    /// reaches without resuming.
    /// </summary>
    public const string ReenterName = "__tsReenter";

    /// <summary>With activations: <c>__tsSuspend(token, value)</c> suspends before <c>await</c> or <c>yield</c> and returns <c>value</c>.</summary>
    public const string SuspendName = "__tsSuspend";

    /// <summary>With activations: <c>__tsResume(token, value)</c> resumes after <c>await</c> or <c>yield</c> and returns <c>value</c>.</summary>
    public const string ResumeName = "__tsResume";

    /// <summary>
    /// With activations: <c>__tsIterate(token, iterable, isAsync)</c> wraps the source of <c>yield*</c> or <c>for await</c> so that
    /// each step suspends and resumes.
    /// </summary>
    public const string IterateName = "__tsIterate";

    // names of lowering's own locals and members, which no host function answers to
    internal const string DefaultClass = "__tsDefault";
    internal const string AccessorSlot = "__tsAccessor_";
    internal const string SetterValue = "__tsValue";
    internal const string Frame = "__tsFrame";
    internal const string Caught = "__tsCaught";
    internal const string ImportedDefault = "__tsExports_";
    internal const string ImportedNamespace = "__tsImport_";
    internal const string NamespaceObject = "__tsScope_";
}

/// <summary>How a guarded member is used: the last argument of the access guards.</summary>
public enum AccessMode
{
    /// <summary>The member is read.</summary>
    Read,

    /// <summary>The member is assigned.</summary>
    Write,

    /// <summary>The member is deleted.</summary>
    Delete,
}

/// <summary>
/// Decides, for a call in a cell, whether the host wants its call site: returns a site id the host keeps the types for, or null.
/// Lowering then wraps the callee in <c>__tsSite(site, callee)</c> (<see cref="LoweringHooks.SiteWrapperName"/>), so a host function
/// such as <c>ask&lt;T&gt;()</c> learns its type arguments from the checker without any source text being rewritten. Types are
/// read with <see cref="CheckedModule.TypeOf"/>. It is asked while the cell is lowered, on the thread that called
/// <see cref="TsLowering.LowerCell"/> or on a helper thread for deeply nested source, either of which holds the universe's scope,
/// so it may enter that scope.
/// </summary>
public delegate int? CallSiteResolver(CheckedModule module, CallExpression call);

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
