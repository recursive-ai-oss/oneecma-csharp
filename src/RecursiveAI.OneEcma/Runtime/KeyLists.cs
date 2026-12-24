namespace RecursiveAI.OneEcma;

/// <summary>
/// A list of property keys for a copy that is done with it before it returns: spread, rest and <c>Object.assign</c>. One is kept per
/// thread. A copy that runs script (a getter) may start another, which finds none free and makes its own.
/// </summary>
internal static class KeyLists
{
    /// <summary>A larger list is left to the collector, so that one wide object does not stay paid for.</summary>
    private const int MaxKept = 64;

    [ThreadStatic]
    private static List<PropertyKey>? t_free;

    internal static List<PropertyKey> Rent()
    {
        List<PropertyKey> keys = t_free ?? [];
        t_free = null;
        return keys;
    }

    /// <summary>Gives a list back; nothing may hold on to it. A copy that throws simply does not.</summary>
    internal static void Return(List<PropertyKey> keys)
    {
        if (keys.Capacity <= MaxKept)
        {
            keys.Clear();
            t_free = keys;
        }
    }
}
