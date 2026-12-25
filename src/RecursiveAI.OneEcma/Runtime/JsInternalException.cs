namespace RecursiveAI.OneEcma;

/// <summary>
/// A fault inside the engine: something went wrong that is neither an error of the script, a resource limit, a cancellation nor a wrong
/// use of the API. It is a bug in the engine; <see cref="Exception.InnerException"/> holds the original exception for the report.
/// Script cannot catch it.
/// </summary>
/// <remarks>
/// The run stopped part-way through an operation, so what the script had changed is only partly changed and the engine's internal state
/// cannot be vouched for. The engine still accepts calls and sets <see cref="ScriptEngine.HasFaulted"/>; discard it, and create a new
/// one, as soon as the host can.
/// </remarks>
public sealed class JsInternalException : InvalidOperationException
{
    /// <summary>Creates the exception; the engine and the packages built on it throw it.</summary>
    /// <param name="message">What failed.</param>
    /// <param name="innerException">The original exception.</param>
    public JsInternalException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
