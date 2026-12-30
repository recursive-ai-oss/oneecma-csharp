namespace RecursiveAI.OneEcma.Jit.Opt;

// LEAVING OPTIMIZED CODE.
//
// Optimized code takes the place of a function's frameless form (Frameless.cs) and leaves the way that form does when the host stack
// is short: the innermost activation gets a frame, ready for the interpreter to run the instruction of the state, it becomes
// Agent.Frame and Agent.Orphan, and Exit is returned; each caller then makes its own frame. Inlined callers are made in the same go,
// from their activation records (Vm.Jit.FreeExit), since no .NET frame will return to do it.
//
// The emitted code knows no layout: at a failed guard it stores FrameState.Values(), in order, into a new JsValue[] (boxing numbers,
// undefined for a null entry) and calls  Vm.Jit.Deoptimize(Agent, OptData, int point, JsValue[] values),  then returns Vm.Jit.Exit().

/// <summary>What the interpreter needs to go on: one function's state before an instruction, and its inlined callers'.</summary>
internal sealed class FrameState(InlineContext context, int pc, Node?[] locals, Node[] stack, Node[] args, FrameState? caller, Node? env = null)
{
    /// <summary>The environment, of a function that makes scopes; null for one whose environment is the one it was made in.</summary>
    internal Node? Env = env;

    internal readonly InlineContext Context = context;

    /// <summary>
    /// The instruction to run next. In a caller's state it is the call, which is not run again: the callee's return lands after it,
    /// and <see cref="Stack"/> holds only the operands below the function, receiver and arguments.
    /// </summary>
    internal readonly int Pc = pc;

    /// <summary>One entry per local of the function; null where the local is not read again.</summary>
    internal readonly Node?[] Locals = locals;

    internal readonly Node[] Stack = stack;

    /// <summary>The arguments, where the function may still read one (LoadArg); else empty.</summary>
    internal readonly Node[] Args = args;

    internal readonly FrameState? Caller = caller;

    /// <summary>The handlers in place at <see cref="Pc"/> in the root, the outermost first; null where there are none.</summary>
    internal DeoptHandler[]? Handlers { get; init; }

    /// <summary>The values to store, outermost function first: of each its locals, then its stack, then its arguments, then its environment if it has one
    /// of its own (a <see cref="Rep.Env"/> node: stored with <c>Vm.Jit.EnvValue</c>).</summary>
    internal IEnumerable<Node?> Values()
    {
        if (Caller is not null)
        {
            foreach (Node? n in Caller.Values())
            {
                yield return n;
            }
        }

        foreach (Node? n in Locals)
        {
            yield return n;
        }

        foreach (Node n in Stack)
        {
            yield return n;
        }

        foreach (Node n in Args)
        {
            yield return n;
        }

        if (Env is not null)
        {
            yield return Env;
        }
    }
}

internal enum DeoptReason : byte
{
    Type,
    Shape,
    Holder,
    Callee,
    Builtin,

    /// <summary>A path the code was made without.</summary>
    Unseen,

    /// <summary>Something thrown where a handler of the function covers it: the interpreter runs the handler.</summary>
    Catch,

    Stress,
}

/// <summary>A handler in place in a frame: where it starts, the stack slot it finds the thrown value in, and how many scopes have been
/// entered since it was set up.</summary>
internal readonly record struct DeoptHandler(int Pc, int Sp, int Hops);

/// <summary>The layout of one function's share of a deoptimization's values.</summary>
internal readonly record struct DeoptFrame(FunctionCode Code, int Pc, int Locals, int Stack, int Args, bool Env = false, DeoptHandler[]? Handlers = null);

/// <summary>One place optimized code can leave from.</summary>
internal sealed class DeoptPoint(DeoptReason reason, DeoptFrame[] frames)
{
    internal readonly DeoptReason Reason = reason;

    /// <summary>Outermost first; the last is where the failed test is.</summary>
    internal readonly DeoptFrame[] Frames = frames;

    /// <summary>How often it was taken.</summary>
    internal int Count;

    internal static DeoptPoint Of(DeoptReason reason, FrameState state)
    {
        var frames = new List<DeoptFrame>();
        for (FrameState? s = state; s is not null; s = s.Caller)
        {
            frames.Add(new DeoptFrame(s.Context.Code, s.Pc, s.Locals.Length, s.Stack.Length, s.Args.Length, s.Env is not null, s.Handlers));
        }

        frames.Reverse();
        return new DeoptPoint(reason, [.. frames]);
    }
}

/// <summary>
/// One optimized method of one engine, and the object its delegate is bound to: emitted code reads everything it guesses from here.
/// Nothing in it is shared between engines.
/// </summary>
internal sealed class OptData(FunctionCode code, Delegate baseline)
{
    internal readonly FunctionCode Code = code;

    /// <summary>The frameless form it replaced, put back when it is discarded.</summary>
    internal readonly Delegate Baseline = baseline;

    /// <summary>The shapes, objects, strings and code the method refers to, by the indexes compiled into it.</summary>
    internal object[] Constants = [];

    internal DeoptPoint[] Points = [];

    /// <summary>For a method that pools the values of its states: by point, which of the pooled values make up its state.</summary>
    internal int[][]? ExitValues;

    /// <summary>For each instruction of the root that a handler covers, the point to leave from when it throws.</summary>
    internal readonly Dictionary<int, int> CatchPoints = [];

    /// <summary>Deoptimizations so far.</summary>
    internal int Deopts;

    /// <summary>The method is being compiled off the engine's thread and installs itself.</summary>
    internal bool Pending;
}
