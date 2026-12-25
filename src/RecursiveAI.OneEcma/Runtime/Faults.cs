namespace RecursiveAI.OneEcma.Runtime;

/// <summary>
/// Tells the faults of the engine from everything else that can be thrown. What the engine throws on purpose for a wrong use of the
/// API, and what host code throws, is marked in <see cref="Exception.Data"/> and keeps its type; anything unmarked that is not a script
/// error, a limit or a cancellation is a fault.
/// </summary>
internal static class Faults
{
    private const string HostKey = "OneEcma.Host";

    /// <summary>Marks an exception thrown on purpose for a wrong use of the API: it is not a fault of the engine.</summary>
    internal static T Usage<T>(T exception)
        where T : Exception
    {
        exception.Data[HostKey] = true;
        return exception;
    }

    /// <summary>For an exception filter around a call of host code: records which callback threw, and declines the exception.</summary>
    internal static bool NoteHost(Exception exception, string callback)
    {
        if (IsUnexpected(exception))
        {
            exception.Data[HostKey] = callback;
        }

        return false;
    }

    /// <summary>True for an exception that nothing threw on purpose and no host code threw: a fault of the engine.</summary>
    internal static bool IsUnexpected(Exception e)
        => e is not (JsException or JsLimitException or JsInternalException or OperationCanceledException or OutOfMemoryException or ReplayDivergedException or DeepStack.Needed)
            && !e.Data.Contains(HostKey);

    /// <summary>
    /// The filter for an entry point that only reads source, without an engine or host code: <see cref="ArgumentException"/> is how it
    /// refuses its arguments, and anything else unexpected is a fault.
    /// </summary>
    internal static bool IsSourceFault(Exception e) => e is not ArgumentException && IsUnexpected(e);

    internal static JsInternalException Wrap(Exception e, string where = "")
        => new("Internal engine error: " + e.GetType().Name + ": " + e.Message + where, e);

    /// <summary>
    /// What leaves an outermost call for an exception that is not a script error, a limit or a cancellation: a fault gets its own type,
    /// and everything else (wrong use of the API, a host callback) is wrapped in a plain <see cref="InvalidOperationException"/>.
    /// </summary>
    internal static InvalidOperationException Surface(Exception e)
        => IsUnexpected(e) ? Wrap(e) : new InvalidOperationException("Internal engine error: " + e.GetType().Name + ": " + e.Message, e);

    /// <summary>
    /// The same for what the interpreter met running script: the runtime's own exceptions, which a host callback can throw too.
    /// </summary>
    internal static InvalidOperationException FromInterpreter(Exception e, string where)
        => IsUnexpected(e) ? Wrap(e, where) : Usage(new InvalidOperationException("internal error" + where.Replace(" (", " ", StringComparison.Ordinal).TrimEnd(')') + ": " + e.Message, e));

    /// <summary>Runs engine code that host code reached without a guarded call, so that a fault in it is typed before the host can catch it.</summary>
    internal static JsValue Call(JsValue function, JsValue thisValue, ReadOnlySpan<JsValue> args)
    {
        try
        {
            return Ops.Call(function, thisValue, args.ToArray());
        }
        catch (Exception e) when (IsUnexpected(e))
        {
            throw Wrap(e);
        }
    }
}
