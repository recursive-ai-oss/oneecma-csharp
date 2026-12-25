using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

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
    // The application's own code has catch blocks that end in a throw too, and the engine cannot rewrite them. What it can do is see to it
    // that no two of them, at different depths of script and host calls, are part of one dispatch: every way from the application's code into
    // script, and every host function, catches what is on its way out, lets the dispatch below end, and throws the same exception again from
    // outside the catch block. The next handler up then runs a few frames above this one, however deep the throw started.
    //
    //     catch (Exception e) { held = Unwind.Hold(e); }
    //     held.Throw();
    //
    // Throwing an ExceptionDispatchInfo gives the exception the stack trace it held when it was captured, and capturing copies the whole
    // trace. Capturing anew at every boundary would copy an ever longer one, so that leaving n levels took time and memory in n squared.
    // So an exception is captured once, at the first boundary, and every later one throws that capture again: the trace keeps the frames
    // up to the first boundary and those from the latest one outwards, and loses the ones between.
    private static readonly ConditionalWeakTable<Exception, Held> Captures = [];

    private sealed record Held(ExceptionDispatchInfo Capture, Frame[] Frames);

    // A frame of a stack trace: the method and the place in it.
    private readonly record struct Frame(string? Type, string? Method, int Offset);

    /// <summary>
    /// Keeps <paramref name="exception"/> to be thrown again once its catch block has been left, with the stack trace of where it was
    /// thrown.
    /// </summary>
    internal static ExceptionDispatchInfo Hold(Exception exception)
    {
        // A trace that continues from the capture begins with its frames. An application that throws one instance a second time
        // ("throw e") starts a new trace, which does not, and gets a capture of its own. The frames are compared as they are rather than
        // as the text of StackTrace, which costs several times as much to make, at every level.
        var trace = new StackTrace(exception, false);
        if (Captures.TryGetValue(exception, out Held? held) && Continues(trace, held.Frames))
        {
            return held.Capture;
        }

        ExceptionDispatchInfo capture = ExceptionDispatchInfo.Capture(exception);
        var frames = new Frame[trace.FrameCount];
        for (int i = 0; i < frames.Length; i++)
        {
            frames[i] = At(trace, i);
        }

        Captures.AddOrUpdate(exception, new Held(capture, frames));
        return capture;
    }

    private static bool Continues(StackTrace trace, Frame[] frames)
    {
        if (trace.FrameCount < frames.Length)
        {
            return false;
        }

        for (int i = 0; i < frames.Length; i++)
        {
            if (At(trace, i) != frames[i])
            {
                return false;
            }
        }

        return true;
    }

    private static Frame At(StackTrace trace, int index)
    {
        StackFrame frame = trace.GetFrame(index)!;
        DiagnosticMethodInfo? method = DiagnosticMethodInfo.Create(frame);
        return new Frame(method?.DeclaringTypeName, method?.Name, frame.GetILOffset());
    }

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
