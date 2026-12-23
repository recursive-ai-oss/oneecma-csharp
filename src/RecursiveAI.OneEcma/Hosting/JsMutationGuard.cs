namespace RecursiveAI.OneEcma;

/// <summary>
/// Asked before script changes a guarded object (<see cref="JsRealm.GuardObject"/>). Returning lets the change happen; throwing
/// refuses it: nothing has changed, and script gets the error, which it can catch. A <see cref="JsException"/> is thrown as its value
/// (<c>throw realm.NewException("TypeError", "...")</c>); any other exception becomes an <c>Error</c> naming the .NET type, as for a
/// host function. The guard must not run script or call into the engine (that throws <see cref="InvalidOperationException"/>);
/// it may create an error with <see cref="JsRealm.NewError"/> or <see cref="JsRealm.NewException"/>, take the script stack with
/// <see cref="ScriptEngine.CaptureStack"/> and read <see cref="ScriptEngine.JobContext"/>. It is not called when a run is replayed.
/// </summary>
/// <param name="mutation">What is about to change.</param>
public delegate void JsMutationGuard(JsMutation mutation);

/// <summary>The kind of change a <see cref="JsMutationGuard"/> is asked about.</summary>
public enum JsMutationKind
{
    /// <summary>[[DefineOwnProperty]]: a property is added, written (also by plain assignment) or reconfigured. The key is the property key.</summary>
    DefineProperty,

    /// <summary>[[Delete]]: the key is the property key.</summary>
    DeleteProperty,

    /// <summary>[[SetPrototypeOf]] with another prototype. No key.</summary>
    SetPrototype,

    /// <summary>[[PreventExtensions]], the first step of <c>Object.seal</c> and <c>Object.freeze</c>. No key.</summary>
    PreventExtensions,

    /// <summary>A <c>Map</c> or <c>WeakMap</c> entry is written, or a value added to a <c>Set</c> or <c>WeakSet</c>. The key is the entry key or the value.</summary>
    AddEntry,

    /// <summary>An entry of a <c>Map</c>, <c>Set</c>, <c>WeakMap</c> or <c>WeakSet</c> is deleted. The key is the entry key or the value.</summary>
    DeleteEntry,

    /// <summary><c>clear()</c> on a <c>Map</c> or <c>Set</c>. No key.</summary>
    ClearEntries,

    /// <summary>A <c>Date</c> gets a new time value. No key.</summary>
    SetTime,

    /// <summary><c>RegExp.prototype.compile</c> (or the constructor's initialization) replaces a <c>RegExp</c>'s pattern. No key.</summary>
    Recompile,
}

/// <summary>One change a <see cref="JsMutationGuard"/> is asked about.</summary>
public readonly struct JsMutation
{
    internal JsMutation(JsObject target, JsMutationKind kind, JsValue key)
    {
        Target = target;
        Kind = kind;
        Key = key;
    }

    /// <summary>The guarded object that is about to change.</summary>
    public JsObject Target { get; }

    /// <summary>The kind of change.</summary>
    public JsMutationKind Kind { get; }

    /// <summary>The property key (a string or symbol), entry key or value; <c>undefined</c> for a kind that has none.</summary>
    public JsValue Key { get; }
}
