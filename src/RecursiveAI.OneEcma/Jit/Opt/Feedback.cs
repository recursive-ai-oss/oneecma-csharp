namespace RecursiveAI.OneEcma.Jit.Opt;

// WHAT WAS SEEN WHERE.
//
// A site is a function's code and the position of an instruction in it (the plain instruction: a fused one has the position of the
// first it stands for). The same bytecode runs in the interpreter and in the compiled forms, so both report the same sites.
// The graph builder asks only through IFeedback, on the engine's thread.

/// <summary>A property as one shape of receiver had it: what the interpreter's cache holds, and only what it may hold.</summary>
internal readonly record struct SeenProperty(Shape Receiver, int Slot, JsObject? Holder, Shape? HolderShape);

/// <summary>A function a call site called: script by its code, or one built-in.</summary>
internal readonly record struct SeenTarget(FunctionCode? Code, NativeFunction? Builtin, int Count);

internal struct SiteFeedback
{
    /// <summary>The instruction has run. When false, nothing else here means anything.</summary>
    internal bool Ran;

    /// <summary>The types of the inputs: the operands of an operator, the object and the key of an element access, the receiver of a property access.</summary>
    internal TypeSet Left;
    internal TypeSet Right;

    /// <summary>Property sites: at most four, the most frequent first.</summary>
    internal SeenProperty[]? Properties;

    /// <summary>Call and construct sites: at most four, the most frequent first.</summary>
    internal SeenTarget[]? Targets;

    /// <summary>
    /// Call sites that went to <c>Function.prototype.call</c> or <c>apply</c>: the one function they ran, with how often; null when there
    /// were none, several, or one that is neither a script function nor a built-in.
    /// </summary>
    internal SeenTarget? Forwarded;

    /// <summary>
    /// Call sites that went to bound functions: the one function those led to, under the same conditions as <see cref="Forwarded"/>.
    /// Bound functions are not among <see cref="Targets"/>.
    /// </summary>
    internal SeenTarget? Bound;

    /// <summary>More shapes or targets were seen than are kept.</summary>
    internal bool Megamorphic;
}

internal interface IFeedback
{
    SiteFeedback At(FunctionCode code, int pc);
}
