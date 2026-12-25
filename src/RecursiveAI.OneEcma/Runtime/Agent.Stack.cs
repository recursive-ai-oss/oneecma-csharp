using System.Runtime.CompilerServices;
using RecursiveAI.OneEcma.Diagnostics;

namespace RecursiveAI.OneEcma;

// Where the thread's stack runs out depends on the thread and on how the runtime compiled the code, not on the script. So the places
// that ask for stack are numbered, the record log notes the number at which the answer was no, and a replay answers no at the same
// number, however much stack its own thread has left.
internal sealed partial class Agent
{
    // Numbered within the entry call and, like NativeCalls, without what a replay does not run.
    internal long StackChecks;

    /// <summary>Whether there is stack left to nest one level deeper.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool HasStack()
    {
        if (_describingLimit > 0 || Observing > 0)
        {
            return HasHostRoom();
        }

        StackChecks++;
        if (Recorder is { Reader: { } reader })
        {
            return ReplayStack(reader);
        }

        return HasHostRoom() || NoStack();
    }

    /// <summary>
    /// The RangeError where there is no room to call into host code. A replay does not run the host code, so it cannot count the
    /// question that was refused: the run cannot be replayed.
    /// </summary>
    internal JsException StackRanOutBeforeHostCode()
    {
        Recorder?.Log.MarkNotReplayable("the calls nested too deeply for the stack of the host's thread before a call into host code");
        return StackRanOut();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool ReplayStack(LogReader reader)
    {
        if (reader.Peek == LogTag.StackOut && reader.PeekVarintAfterTag() == StackChecks)
        {
            reader.Tag();
            reader.Varint();
            return false;
        }

        if (HasHostRoom())
        {
            return true;
        }

        // The recorded run went deeper than this thread can: the replay starts again on one that can. The note survives whatever
        // turns the exception into something else on its way out, such as a host function that runs again.
        Recorder!.NeedsStack = true;
        throw new ReplayDivergedException("the recorded run nested deeper than the stack of the replaying thread allows");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool NoStack()
    {
        if (Recorder is { } rec)
        {
            if (rec.InHostFn || !Engine.Running)
            {
                rec.Log.MarkNotReplayable("the stack of the host's thread ran out inside a host call");
            }
            else if (rec.Log.IsReplayable)
            {
                rec.Log.Tag(LogTag.StackOut);
                rec.Log.Varint((ulong)StackChecks);
            }
        }

        return false;
    }
}
