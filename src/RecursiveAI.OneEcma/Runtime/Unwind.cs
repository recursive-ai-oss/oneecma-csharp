namespace RecursiveAI.OneEcma;

/// <summary>
/// What a path that can nest does instead of catching an exception to throw it again. A <c>catch</c> block that ends in <c>throw;</c>
/// keeps the whole exception dispatch below it on the stack while the new one runs, some kilobytes a level, so an error passing
/// through many such levels could need far more stack than going down them did. A filter that only takes note, followed by a
/// <c>finally</c> that acts on the note, unwinds level by level instead. The body of such a clause is a <c>throw;</c> that is never
/// reached, there so the compiler knows control does not fall out of it.
/// </summary>
internal static class Unwind
{
    /// <summary>
    /// For an exception filter: records <paramref name="exception"/> when it is the kind the path acts on, and declines it. Clauses that
    /// use this name <see cref="Exception"/>, so that they see what replaces a noted exception on its way out (a limit reached in a
    /// <c>finally</c> further in) and forget the note: what a <c>catch</c> of the narrower type would not have caught, the
    /// <c>finally</c> must not act on. After a limit or a cancellation no further script runs on the way out.
    /// </summary>
    internal static bool Note<T>(Exception exception, ref T? seen)
        where T : Exception
    {
        seen = exception as T;
        return false;
    }
}
