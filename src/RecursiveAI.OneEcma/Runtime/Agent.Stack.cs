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

    // NativeCalls when the operation a host function asked for began; see StartOperationNumbering.
    internal long NativeCallsBase;

    /// <summary>
    /// Numbers the checks of an operation that a host function asked for from the operation's start, in the recording and in the replay.
    /// What the host's code itself asked of the engine since its call is not in the log and a replay does not do it, so it must not move
    /// the numbers. The events of the operation stand between its own in the log, which tells operations apart.
    /// </summary>
    internal void StartOperationNumbering()
    {
        StackChecks = 0;
        NativeCallsBase = NativeCalls;
    }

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

        return HasCallRoom(FrameMargin) || NoStack();
    }

    /// <summary>
    /// What <see cref="Descend"/> asks before compiled code answers <c>f.call(...)</c> of a built-in itself, without going a level deeper: true, and
    /// the question has its number. False and nothing is numbered where the answer is no or takes more than a look; the ordinary call then
    /// asks. A replay always asks there, since the log may say no.
    /// </summary>
    internal bool CountsRoom()
    {
        // Above StackStop there is more room than is asked for here (FreeHostRoom).
        if (_nesting >= MaxNesting || _describingLimit > 0 || Observing > 0 || Recorder is { Reader: not null }
            || (StackAddress.Current() < StackStop && !HasHostRoom()))
        {
            return false;
        }

        StackChecks++;
        return true;
    }

    /// <summary>
    /// The level of a built-in called through Function.prototype.call whose question <see cref="CountsRoom"/> has asked; paired with
    /// <see cref="Ascend"/>.
    /// </summary>
    internal void DescendCounted() => _nesting++;

    /// <summary>
    /// The RangeError where there is no room to call into host code. A replay does not run the host code, so it cannot count the
    /// question that was refused: the run cannot be replayed.
    /// </summary>
    internal JsException StackRanOutBeforeHostCode()
    {
        NoteUnnumberedRefusal("the calls nested too deeply for the stack of the host's thread before a call into host code");
        return StackRanOut();
    }

    /// <summary>
    /// Where there are no other threads to start again on, a parse or a compilation that the stack ended gives script an error that
    /// follows from the thread: a run that was under way cannot be replayed.
    /// </summary>
    internal static void NoteSourceTooDeepForThread()
        => CurrentOrNull?.Recorder?.Log.MarkNotReplayable("source was nested too deeply for the stack of the host's thread");

    /// <summary>
    /// Whether there is stack to go on, asked where the question cannot be numbered: a replay does not ask at the same places as its
    /// recording, or not as often. So a no is nothing a replay could repeat.
    /// </summary>
    internal bool HasUnnumberedRoom(string what)
    {
        if (HasHostRoom())
        {
            return true;
        }

        NoteUnnumberedRefusal(what);
        return false;
    }

    // A recording that was refused cannot be replayed. A replay that is refused where the log says nothing has a thread with less
    // stack than the run had: it starts again on a larger one.
    private void NoteUnnumberedRefusal(string what)
    {
        if (Recorder is not { } rec)
        {
            return;
        }

        if (rec.Reader is not null && _describingLimit == 0 && Observing == 0)
        {
            throw OutOfReplayStack(rec);
        }

        rec.Log.MarkNotReplayable(what);
    }

    // The note survives whatever turns the exception into something else on its way out, such as a host function that runs again.
    private static ReplayDivergedException OutOfReplayStack(Recorder rec)
    {
        rec.NeedsStack = true;
        return new ReplayDivergedException("the recorded run nested deeper than the stack of the replaying thread allows");
    }

    // How deep the calls stand, and how many built-ins have been called: what a refusal is noted with besides its number, so that a
    // replay that counted differently says so instead of refusing somewhere else and going on to another result. NativeDepth is not
    // part of it: how often the engine calls itself to run a getter depends on whether the getter has been compiled.
    private (long Calls, long Depth) Where() => (NativeCalls - NativeCallsBase, (long)CallDepth + _nesting);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool ReplayStack(LogReader reader)
    {
        if (reader.Peek == LogTag.StackOut && reader.PeekVarintAfterTag() == StackChecks)
        {
            reader.Tag();
            reader.Varint();
            var recorded = ((long)reader.Varint(), (long)reader.Varint());
            if (recorded != Where())
            {
                Recorder!.Divergence ??= "the stack ran out at another point of the script than in the recorded run";
                throw new ReplayDivergedException(Recorder.Divergence);
            }

            return false;
        }

        if (HasHostRoom())
        {
            return true;
        }

        // The recorded run went deeper than this thread can.
        throw OutOfReplayStack(Recorder!);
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
                (long calls, long depth) = Where();
                rec.Log.Varint((ulong)calls);
                rec.Log.Varint((ulong)depth);
            }
        }

        return false;
    }
}
