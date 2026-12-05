using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma;

/// <summary>How a script value is converted to a callback function type or callback interface type (Web IDL 3.2.18 and 3.2.19).</summary>
[Flags]
public enum JsCallbackConversion
{
    /// <summary>A non-nullable callback type: <c>null</c>, <c>undefined</c> and non-objects throw a TypeError.</summary>
    None = 0,

    /// <summary>A nullable callback type (<c>EventListener?</c>): <c>null</c> and <c>undefined</c> convert to <see langword="null"/>.</summary>
    Nullable = 1,

    /// <summary>
    /// [LegacyTreatNonObjectAsNull] on a nullable callback function type, as on <c>EventHandler</c>: any value that is not callable converts to
    /// <see langword="null"/> instead of throwing. Implies <see cref="Nullable"/>.
    /// </summary>
    TreatNonObjectAsNull = 2,
}

/// <summary>
/// A script callback held by the platform: a callback function (a callable object) or a callback interface value (a callable object, or an object
/// with the interface's operation). Made by <see cref="JsCallbacks"/>; it keeps the realm it was converted in (the "callback context").
/// Call it on the engine's thread; calls go through <see cref="JsRealm.Call"/>, so they are part of the record log.
/// </summary>
public sealed class JsCallback
{
    private readonly string _member;
    private readonly string _argumentPath;

    internal JsCallback(JsRealm realm, JsObject value, string? operation, string member, string argumentPath)
    {
        Realm = realm;
        ScriptObject = value;
        OperationName = operation;
        _member = member;
        _argumentPath = argumentPath;
    }

    /// <summary>The realm the value was converted in.</summary>
    public JsRealm Realm { get; }

    /// <summary>The script object: the function, or the object that implements the callback interface.</summary>
    public JsObject ScriptObject { get; }

    /// <summary>The script object as a value.</summary>
    public JsValue Value => JsValue.FromObject(ScriptObject);

    /// <summary>The callback interface's operation looked up on <see cref="ScriptObject"/> when it is not itself callable (<c>handleEvent</c>), or <see langword="null"/> for a callback function.</summary>
    public string? OperationName { get; }

    /// <summary>Whether two callbacks hold the same script object, as <c>removeEventListener</c> compares listeners (DOM 2.7.3 "remove an event listener").</summary>
    /// <param name="other">Another callback, or <see langword="null"/>.</param>
    public bool IsSameCallback(JsCallback? other) => other is not null && ReferenceEquals(other.ScriptObject, ScriptObject);

    /// <summary>
    /// Invokes the callback and lets a throw escape (Web IDL 3.12 "invoke a callback function" and "call a user object's operation", exception behavior
    /// "rethrow"). A callable object is called with <paramref name="thisArg"/>; otherwise the operation is read from the object when the call happens,
    /// and the object is the receiver.
    /// </summary>
    /// <param name="thisArg">The <c>this</c> value for a callable callback; ignored when the operation of an object is called.</param>
    /// <param name="args">The arguments, already converted to script values.</param>
    /// <returns>What the callback returned; convert it to the operation's return type.</returns>
    /// <exception cref="JsException">The operation is missing or not callable (a TypeError naming it), or the callback threw.</exception>
    public JsValue Invoke(JsValue thisArg, params ReadOnlySpan<JsValue> args)
    {
        JsValue x = Value;
        JsValue receiver = thisArg;
        if (!Ops.IsCallable(x))
        {
            // 3.12 step: when O is not callable, X = ? Get(O, opName), and it must be callable; the receiver is O.
            string op = OperationName ?? string.Empty;
            x = Realm.Get(ScriptObject, op);
            if (!Ops.IsCallable(x))
            {
                throw JsPlatform.CallbackNotCallable(_member, _argumentPath, op, x);
            }

            receiver = Value;
        }

        return Realm.Call(x, receiver, args);
    }

    /// <summary>Invokes the callback and reports a throw through <paramref name="error"/> instead of throwing (exception behavior "report", as DOM's "inner invoke" does for event listeners).</summary>
    /// <param name="thisArg">The <c>this</c> value for a callable callback.</param>
    /// <param name="args">The arguments.</param>
    /// <param name="result">What the callback returned; <c>undefined</c> when it threw.</param>
    /// <param name="error">The exception, with its report, or <see langword="null"/> on success. Only script exceptions are caught; a limit or cancellation still escapes.</param>
    /// <returns>Whether the callback returned normally.</returns>
    public bool TryInvoke(JsValue thisArg, ReadOnlySpan<JsValue> args, out JsValue result, out JsException? error)
    {
        try
        {
            result = Invoke(thisArg, args);
            error = null;
            return true;
        }
        catch (JsException e)
        {
            result = default;
            error = e;
            return false;
        }
    }
}

/// <summary>Conversions of script values to callback function types and callback interface types (Web IDL 3.2.18 and 3.2.19), with errors that name the member and argument.</summary>
public static class JsCallbacks
{
    /// <summary>
    /// Converts a value to a callback function type: it must be callable. With <see cref="JsCallbackConversion.Nullable"/>, <c>null</c> and <c>undefined</c>
    /// give <see langword="null"/>; with <see cref="JsCallbackConversion.TreatNonObjectAsNull"/> every non-callable value does.
    /// </summary>
    /// <param name="realm">The realm of the call (the callback context).</param>
    /// <param name="value">The script value.</param>
    /// <param name="member">The member being called, such as <c>Element.addEventListener</c>.</param>
    /// <param name="signature">The member's signature for the help line, or empty.</param>
    /// <param name="argumentPath">The argument's path, such as <c>callback</c>.</param>
    /// <param name="flags">Nullability and [LegacyTreatNonObjectAsNull].</param>
    /// <returns>The callback, or <see langword="null"/> when the type is nullable and the value is null-like.</returns>
    /// <exception cref="JsException">A TypeError naming the member and the argument path: the value is not a function.</exception>
    public static JsCallback? ToFunction(JsRealm realm, JsValue value, string member, string signature, string argumentPath, JsCallbackConversion flags = JsCallbackConversion.None)
    {
        ArgumentNullException.ThrowIfNull(realm);
        ArgumentNullException.ThrowIfNull(member);
        ArgumentNullException.ThrowIfNull(argumentPath);
        if (value.Ref is JsObject o && Ops.IsCallable(value))
        {
            return new JsCallback(realm, o, null, member, argumentPath);
        }

        if ((flags & JsCallbackConversion.TreatNonObjectAsNull) != 0 || (value.IsNullish && (flags & JsCallbackConversion.Nullable) != 0))
        {
            return null;
        }

        throw JsPlatform.ArgumentType(realm, member, signature, argumentPath, "a function", value, "pass a function, for example (event) => { ... }");
    }

    /// <summary>
    /// Converts a value to a callback interface type: it must be an object. When it is not callable, <paramref name="operation"/> is looked up each time
    /// the callback is invoked, not now (3.12), so an object whose method is added later still works.
    /// </summary>
    /// <param name="realm">The realm of the call.</param>
    /// <param name="value">The script value.</param>
    /// <param name="operation">The interface's operation, such as <c>handleEvent</c> or <c>acceptNode</c>.</param>
    /// <param name="member">The member being called, such as <c>EventTarget.addEventListener</c>.</param>
    /// <param name="signature">The member's signature for the help line, or empty.</param>
    /// <param name="argumentPath">The argument's path, such as <c>listener</c>.</param>
    /// <param name="flags">Nullability.</param>
    /// <returns>The callback, or <see langword="null"/> when the type is nullable and the value is null-like.</returns>
    /// <exception cref="JsException">A TypeError naming the member and the argument path: the value is not an object.</exception>
    public static JsCallback? ToInterface(JsRealm realm, JsValue value, string operation, string member, string signature, string argumentPath, JsCallbackConversion flags = JsCallbackConversion.None)
    {
        ArgumentNullException.ThrowIfNull(realm);
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(member);
        ArgumentNullException.ThrowIfNull(argumentPath);
        if (value.Ref is JsObject o)
        {
            return new JsCallback(realm, o, operation, member, argumentPath);
        }

        if (value.IsNullish && (flags & (JsCallbackConversion.Nullable | JsCallbackConversion.TreatNonObjectAsNull)) != 0)
        {
            return null;
        }

        throw JsPlatform.ArgumentType(realm, member, signature, argumentPath, "a function or an object with a '" + operation + "' method", value,
            "pass a function, or an object such as { " + operation + "(...) { ... } }");
    }
}
