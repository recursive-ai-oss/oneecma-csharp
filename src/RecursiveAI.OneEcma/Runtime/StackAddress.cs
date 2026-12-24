using System.Runtime.CompilerServices;

namespace RecursiveAI.OneEcma;

/// <summary>
/// Where the stack of the calling thread is now. The runtime has no safe way to ask, so this takes the address of a local as a number,
/// and it is the only unsafe code in the engine: nothing is read or written through the address.
/// </summary>
internal static class StackAddress
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static unsafe nuint Current()
    {
        byte local;
        return (nuint)(&local);
    }
}
