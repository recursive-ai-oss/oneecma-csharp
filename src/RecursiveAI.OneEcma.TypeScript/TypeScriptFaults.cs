namespace RecursiveAI.OneEcma.TypeScript;

/// <summary>
/// The exceptions that only a mistake in the code raises leave this package as <see cref="JsInternalException"/>, as the engine's own
/// faults do. The entry points use <see cref="Is"/> as a filter, so what is thrown on purpose passes through untouched.
/// </summary>
internal static class TypeScriptFaults
{
    internal static bool Is(Exception e) => e is NullReferenceException or IndexOutOfRangeException or InvalidCastException;

    internal static JsInternalException Wrap(Exception e) =>
        new("Internal error in the TypeScript package, or in a callback it was given: " + e.GetType().Name + ": " + e.Message, e);
}
