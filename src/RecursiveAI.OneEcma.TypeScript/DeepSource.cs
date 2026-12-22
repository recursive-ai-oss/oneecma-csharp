using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma.TypeScript;

/// <summary>
/// Walks over a syntax tree or a type recurse as deep as the source nests (a long <c>a + b + c</c> chain is a deep tree). Each
/// recursive step checks that stack is left, so hostile source ends in an exception the entry points report, not a dead process.
/// </summary>
internal static class DeepSource
{
    public const string Message = "The code is nested too deeply.";

    public static void Check() => RuntimeHelpers.EnsureSufficientExecutionStack();

    public static T Checked<T>(T value)
    {
        Check();
        return value;
    }
}
