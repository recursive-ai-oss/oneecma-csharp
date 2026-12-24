namespace RecursiveAI.OneEcma.Runtime;

/// <summary>
/// Tells the exceptions the engine means to throw from the ones it did not expect. What the engine throws on purpose for a wrong use of
/// the API, and what a host callback throws, is marked in <see cref="Exception.Data"/> (the exception keeps its type); anything else
/// that is not a script error, a limit or a cancellation is a fault of the engine.
/// </summary>
internal static class Faults
{
    private const string UsageKey = "OneEcma.Usage";
    private const string HostKey = "OneEcma.Host";

    /// <summary>Marks an exception thrown on purpose for a wrong use of the API: it reaches the host as it is.</summary>
    internal static T Usage<T>(T exception)
        where T : Exception
    {
        exception.Data[UsageKey] = true;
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

    /// <summary>True for an exception that nothing threw on purpose, or that a host callback threw: it must not be turned into anything script can see.</summary>
    internal static bool IsUnexpected(Exception e)
        => e is not (JsException or JsLimitException or JsInternalException or OperationCanceledException or OutOfMemoryException or ReplayDivergedException or DeepStack.Needed)
            && !e.Data.Contains(UsageKey);

    /// <summary>
    /// The filter for an entry point that only reads source, without an engine or host code: <see cref="ArgumentException"/> is how it
    /// refuses its arguments, and anything else unexpected is a fault.
    /// </summary>
    internal static bool IsSourceFault(Exception e) => e is not ArgumentException && IsUnexpected(e);

    /// <summary>
    /// What an unexpected exception reaches the host as: a <see cref="JsInternalException"/>, or, for a host callback, an
    /// <see cref="InvalidOperationException"/> that names it.
    /// </summary>
    internal static InvalidOperationException Wrap(Exception e, string where = "")
        => e.Data[HostKey] is string callback
            ? Usage(new InvalidOperationException("The host's " + callback + " threw " + e.GetType().Name + ": " + e.Message, e))
            : new JsInternalException("Internal engine error: " + e.GetType().Name + ": " + e.Message + where, e);
}
