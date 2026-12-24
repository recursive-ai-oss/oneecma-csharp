using RecursiveAI.OneEcma.Runtime;
using System.Globalization;
using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma;

/// <summary>
/// The TypeErrors Web IDL bindings throw, with the headline V8 uses where Node has one and a report that names the interface, the member,
/// the argument path and what was found. A binding generator calls these instead of formatting its own messages.
/// </summary>
public static class JsPlatform
{
    /// <summary>
    /// The error for a member called on something that is not an instance of its interface (Web IDL 3.7.6 and 3.7.7, "throw a TypeError").
    /// The message is V8's <c>Illegal invocation</c>; the report says which interface the member belongs to and what <c>this</c> was.
    /// </summary>
    /// <param name="interfaceName">The interface, such as <c>Element</c>.</param>
    /// <param name="member">The member, such as <c>getAttribute</c> (shown as <c>Element.getAttribute</c>).</param>
    /// <param name="thisValue">The receiver that failed the brand check.</param>
    /// <returns>The exception to throw.</returns>
    public static JsException IllegalInvocation(string interfaceName, string member, JsValue thisValue) => IllegalInvocation(interfaceName, member, thisValue, false);

    /// <summary>
    /// <see cref="IllegalInvocation(string, string, JsValue)"/> with the choice of message. With <paramref name="detailed"/> the message reads
    /// <c>Illegal invocation: Element.prototype.getAttribute called on an object that is not an Element</c> (see <see cref="ScriptEngineOptions.DetailedIllegalInvocation"/>).
    /// </summary>
    /// <param name="interfaceName">The interface.</param>
    /// <param name="member">The member.</param>
    /// <param name="thisValue">The receiver that failed the brand check.</param>
    /// <param name="detailed">Whether to put the member and receiver in the message.</param>
    /// <returns>The exception to throw.</returns>
    public static JsException IllegalInvocation(string interfaceName, string member, JsValue thisValue, bool detailed)
    {
        ArgumentNullException.ThrowIfNull(interfaceName);
        ArgumentNullException.ThrowIfNull(member);
        string full = interfaceName + "." + member;
        string actual = JsMarshal.Describe(thisValue);
        string message = "Illegal invocation";
        if (detailed)
        {
            string receiver = thisValue.Ref is JsObject ? "an object" : actual;
            message += ": " + interfaceName + ".prototype." + member + " called on " + receiver + (thisValue.Ref is JsObject ? " that is not " : ", which is not ") + JsMarshal.An(interfaceName);
        }

        JsException ex = Errors.Make("TypeError", message);
        var info = new HostErrorInfo { PrimaryLabel = "`this` is " + actual + " here, but " + full + " needs " + JsMarshal.An(interfaceName) + " object" };
        info.Help.Add("call it on the object, as in obj." + member + "(...), or bind it first: obj." + member + ".bind(obj)");
        info.Notes.Add("interface member: " + full);
        info.HostFrames.Add(new StackFrameInfo(full, new SourceText(string.Empty, full), new Span(0, 0)) { IsHost = true });
        HostErrors.Attach((JsObject)ex.Value.Ref!, info);
        return ex;
    }

    /// <summary>The error for an interface object called without <c>new</c>, or one that has no constructor (<c>Illegal constructor</c>).</summary>
    /// <param name="interfaceName">The interface.</param>
    /// <param name="constructible">Whether the interface has a constructor; if so the error is the missing <c>new</c>.</param>
    /// <returns>The exception to throw.</returns>
    public static JsException IllegalConstructor(string interfaceName, bool constructible)
    {
        ArgumentNullException.ThrowIfNull(interfaceName);
        JsException ex = Errors.Make("TypeError", constructible ? "Class constructor " + interfaceName + " cannot be invoked without 'new'" : "Illegal constructor");
        var info = new HostErrorInfo { PrimaryLabel = constructible ? "`" + interfaceName + "` is a class: call it with new" : "`" + interfaceName + "` has no constructor" };
        if (constructible)
        {
            info.Help.Add("write new " + interfaceName + "(...)");
        }
        else
        {
            info.Notes.Add("instances of " + interfaceName + " are created by the platform, not by script");
        }

        info.HostFrames.Add(new StackFrameInfo(interfaceName, new SourceText(string.Empty, interfaceName), new Span(0, 0)) { IsHost = true });
        HostErrors.Attach((JsObject)ex.Value.Ref!, info);
        return ex;
    }

    /// <summary>
    /// The error for a call with fewer arguments than the operation requires (Web IDL 3.7.7: "If n &lt; the minimum length, throw a TypeError").
    /// </summary>
    /// <param name="member">The member as shown to script, such as <c>Element.setAttribute</c>.</param>
    /// <param name="signature">The operation's signature for the help line, such as <c>setAttribute(DOMString name, DOMString value)</c>; may be empty.</param>
    /// <param name="required">The number of required arguments.</param>
    /// <param name="found">The number passed.</param>
    /// <returns>The exception to throw.</returns>
    public static JsException ArgumentsRequired(string member, string signature, int required, int found)
    {
        ArgumentNullException.ThrowIfNull(member);
        string req = required.ToString(NumberFormatInfo.InvariantInfo);
        JsException ex = Errors.Make("TypeError", member + ": " + req + (required == 1 ? " argument" : " arguments") + " required, but " + found.ToString(NumberFormatInfo.InvariantInfo) + " found.");
        var info = new HostErrorInfo { PrimaryLabel = "called with " + found.ToString(NumberFormatInfo.InvariantInfo) + (found == 1 ? " argument" : " arguments") + ", needs at least " + req };
        if (!string.IsNullOrEmpty(signature))
        {
            info.Help.Add("pass " + signature);
            info.Notes.Add("host function: " + signature);
        }

        info.HostFrames.Add(new StackFrameInfo(member, new SourceText(string.Empty, member), new Span(0, 0)) { IsHost = true });
        HostErrors.Attach((JsObject)ex.Value.Ref!, info);
        return ex;
    }

    /// <summary>
    /// The error for an argument that cannot be converted to its IDL type: <c>Member: argument 'path' must be &lt;expected&gt;, got &lt;actual&gt;</c>,
    /// with the call as the primary span, a label with the path and the found value, and help.
    /// </summary>
    /// <param name="realm">The realm the call runs in.</param>
    /// <param name="member">The member, such as <c>Element.setAttribute</c>.</param>
    /// <param name="signature">The operation's signature, or empty.</param>
    /// <param name="argumentPath">The argument and the path inside it, such as <c>options.items[2].price</c>.</param>
    /// <param name="expected">What was expected, such as <c>a Node object</c> or <c>a string (DOMString)</c>.</param>
    /// <param name="actual">The value found.</param>
    /// <param name="hint">An extra suggestion for the help line, or <see langword="null"/>.</param>
    /// <returns>The exception to throw.</returns>
    public static JsException ArgumentType(JsRealm realm, string member, string signature, string argumentPath, string expected, JsValue actual, string? hint = null)
    {
        ArgumentNullException.ThrowIfNull(realm);
        ArgumentNullException.ThrowIfNull(member);
        ArgumentNullException.ThrowIfNull(argumentPath);
        ArgumentNullException.ThrowIfNull(expected);
        var conv = new JsConv(realm, member, signature ?? string.Empty);
        conv.Arg(argumentPath);
        conv.Fail(expected, actual, hint);
        return conv.ToException();
    }

    /// <summary>The error for invoking a callback interface value whose operation is missing or not callable (Web IDL 3.12, "call a user object's operation").</summary>
    /// <param name="member">The member the callback was passed to, such as <c>EventTarget.addEventListener</c>.</param>
    /// <param name="argumentPath">The argument it was passed as, such as <c>listener</c>.</param>
    /// <param name="operation">The operation looked up, such as <c>handleEvent</c>.</param>
    /// <param name="found">What the lookup returned.</param>
    /// <returns>The exception to throw.</returns>
    public static JsException CallbackNotCallable(string member, string argumentPath, string operation, JsValue found)
    {
        ArgumentNullException.ThrowIfNull(member);
        ArgumentNullException.ThrowIfNull(argumentPath);
        ArgumentNullException.ThrowIfNull(operation);
        string path = argumentPath.Length == 0 ? "callback" : argumentPath;
        JsException ex = Errors.Make("TypeError", path + "." + operation + " is not a function");
        var info = new HostErrorInfo { PrimaryLabel = "`" + path + "." + operation + "` is " + JsMarshal.Describe(found) + ", it must be a function" };
        info.Help.Add("give the object a method named `" + operation + "`, or pass a function instead of an object");
        info.Notes.Add("the object was passed to " + member + "; its `" + operation + "` is read each time the platform calls it");
        info.HostFrames.Add(new StackFrameInfo(member, new SourceText(string.Empty, member), new Span(0, 0)) { IsHost = true });
        HostErrors.Attach((JsObject)ex.Value.Ref!, info);
        return ex;
    }

    /// <summary>The error for a required argument or dictionary member that is absent: <c>Member: argument 'path' is missing; expected &lt;expected&gt;</c>.</summary>
    /// <param name="realm">The realm the call runs in.</param>
    /// <param name="member">The member.</param>
    /// <param name="signature">The operation's signature, or empty.</param>
    /// <param name="argumentPath">The missing argument or member path.</param>
    /// <param name="expected">What is expected.</param>
    /// <returns>The exception to throw.</returns>
    public static JsException ArgumentMissing(JsRealm realm, string member, string signature, string argumentPath, string expected)
    {
        ArgumentNullException.ThrowIfNull(realm);
        ArgumentNullException.ThrowIfNull(member);
        ArgumentNullException.ThrowIfNull(argumentPath);
        ArgumentNullException.ThrowIfNull(expected);
        var conv = new JsConv(realm, member, signature ?? string.Empty);
        conv.Arg(argumentPath);
        conv.Missing(expected);
        return conv.ToException();
    }

    internal static void RequireOnlyReturnsPromise(JsExtendedAttributes flags)
    {
        if ((flags & ~JsExtendedAttributes.ReturnsPromise) != 0)
        {
            throw Faults.Usage(new ArgumentException("Only ReturnsPromise applies to this member.", nameof(flags)));
        }
    }

    /// <summary>
    /// The function of a member with <paramref name="flags"/>: for a promise type, what the body throws becomes a promise of the
    /// function's realm rejected with it (Web IDL 3.7.7, "create an operation function"; 3.7.6 for getters). It wraps the recorded host
    /// call, so the log holds a throw and a replay makes the same promise.
    /// </summary>
    internal static NativeFn Returning(Realm realm, JsExtendedAttributes flags, NativeFn body)
    {
        if ((flags & JsExtendedAttributes.ReturnsPromise) == 0)
        {
            return body;
        }

        return (t, a, nt) =>
        {
            try
            {
                return body(t, a, nt);
            }
            catch (JsException e)
            {
                PromiseObject p = Promises.NewPromise(realm);
                Promises.Reject(p, e.Value, e.Site);
                return JsValue.FromObject(p);
            }
        };
    }
}
