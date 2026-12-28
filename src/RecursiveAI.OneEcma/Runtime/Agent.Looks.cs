using System.Runtime.CompilerServices;
using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Runtime;

namespace RecursiveAI.OneEcma;

// Fuel and allocation do not measure every built-in's work: many cost a step or so however long their input is, so a loop of
// them would reach the next poll thousands of calls after a limit. Every call of a built-in therefore looks at one flag, which
// is raised by whatever can end a run from outside the work done: a stop request, a cancellation, and a timer set for the
// deadline. The timer only says when to look; the host clock decides. Looking spends nothing.
internal sealed partial class Agent
{
    /// <summary>The flag a built-in call looks at.</summary>
    internal readonly Alarm Alarm = new();

    // The built-in calls of the entry call that is running, without those a replay does not make: those inside a host function,
    // whose code it does not run, and those of reports and of the tracer. A stop or a budget's deadline found at a call is logged
    // with this number, and a replay stops at the same call.
    internal long NativeCalls;

    // The timer's Change method, which keeps the timer alive. An engine is not disposable, and none is needed: a timer that is
    // collected closes itself.
    private Func<long, long, bool>? _setLookTimer;

    // The least time between two looks when the host clock has not reached the deadline that the timer was set for.
    private const double MinRearmMs = 10;

    /// <summary>Called on every call of a built-in, before it does anything, so a call that threw is followed by a look too.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void EnterNative()
    {
        NativeCalls++;
        if (Alarm.Rung)
        {
            Look();
        }
    }

    private void ArmLook(double ms)
    {
        if (Recorder is { Replaying: true })
        {
            return;
        }

        if (_setLookTimer is null)
        {
            // The state is the flag alone, so a dropped engine and its timer can be collected. No async locals are captured.
            using AsyncFlowControl? flow = ExecutionContext.IsFlowSuppressed() ? null : ExecutionContext.SuppressFlow();
            _setLookTimer = new Timer(static s => ((Alarm)s!).Ring(), Alarm, Timeout.Infinite, Timeout.Infinite).Change;
        }

        _setLookTimer((long)Math.Clamp(ms + 1, 1, int.MaxValue), Timeout.Infinite);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Look()
    {
        if (_describingLimit > 0 || Observing > 0)
        {
            return;
        }

        if (Recorder is { Reader: { } reader })
        {
            // A replay's alarm stays rung: it stops at the call the log names.
            if (reader.Peek == LogTag.NativeStop && NativeCalls >= (reader.PeekVarintAfterTag() >> 2))
            {
                reader.Tag();
                ulong kind = reader.Varint() & 3;
                throw kind == 0 ? WallClockLimit(reader.Double()) : Stopped(kind == 2);
            }

            ReplayCut(reader, CutAt.Native, NativeCalls);

            return;
        }

        // Lowered before the sources are read, so a request made while they are read raises it again.
        Alarm.Lower();
        if (_sampleRequested != 0)
        {
            Sample();
        }

        int s = Volatile.Read(ref _stopRequest);
        if (s != 0)
        {
            TakeInterrupt();
            LogNativeStop(s == 2 ? 2 : 1, 0);
            throw Stopped(s == 2);
        }

        if (_cancel.IsCancellationRequested)
        {
            Alarm.Ring();
            NoteCut(CutAt.Native, NativeCalls, StopCause.Cancel, 0);
            throw Limit(LimitKind.Cancelled, "Execution was cancelled");
        }

        if (_deadline > 0)
        {
            double left = _deadline - PollClock();
            if (left >= 0)
            {
                ArmLook(Math.Max(left, MinRearmMs));
                return;
            }

            // It stays past, so the flag stays raised.
            Alarm.Ring();
            double ms = _wallClockMs ?? Limits.WallClockMs;
            if (_budgets is { Count: > 0 })
            {
                LogNativeStop(0, ms);
            }
            else
            {
                NoteCut(CutAt.Native, NativeCalls, StopCause.WallClock, ms);
            }

            throw WallClockLimit(ms);
        }
    }

    /// <summary>
    /// Set while <see cref="CheckInterrupts"/> must leave the record log's numbering of polls alone, because a replay may not make the
    /// same ones. A limit or a stop request found then marks the log not replayable.
    /// </summary>
    internal bool UnnumberedPolls;

    private void PollUnnumbered()
    {
        if (Recorder is { Replaying: true })
        {
            return;
        }

        const string Reason = "a limit or a stop request ended the reading of a long BigInt literal";
        int s = Volatile.Read(ref _stopRequest);
        if (s != 0)
        {
            TakeInterrupt();
            Recorder?.Log.MarkNotReplayable(Reason);
            throw Stopped(s == 2);
        }

        if (_cancel.IsCancellationRequested)
        {
            throw Limit(LimitKind.Cancelled, "Execution was cancelled");
        }

        if (_deadline > 0 && PollClock() > _deadline)
        {
            Recorder?.Log.MarkNotReplayable(Reason);
            throw WallClockLimit(_wallClockMs ?? Limits.WallClockMs);
        }
    }

    /// <summary>
    /// Called where a suspended function goes on differently than in earlier versions: an await whose value cannot be turned into
    /// a promise, and a <c>yield*</c> reached after the body handled a <c>throw()</c>, a <c>return()</c> or a rejection, and (with a mark of its own) an async
    /// <c>yield*</c> that an inner <c>return()</c> completes. True for the present behaviour, which a recording marks. False in a replay of a log without the mark: it was made
    /// by an earlier version and replays as that version ran it.
    /// </summary>
    internal bool NewResumption(LogTag mark = LogTag.Resumption)
    {
        // As in LongConversion: a replay does not run diagnostics, nor host code outside an operation.
        if (Recorder is not { InHostFn: false } rec || _describingLimit > 0 || Observing > 0)
        {
            return true;
        }

        if (rec.Reader is not { } reader)
        {
            rec.Log.Tag(mark);
            return true;
        }

        if (reader.HasMore && reader.Peek == mark)
        {
            reader.Tag();
            return true;
        }

        return false;
    }

    /// <summary>
    /// Called before a conversion of more than <see cref="BigMath.LongDigits"/> digits, whose charges and polls earlier versions did
    /// not make. The log gets a mark, and a replay that does not find it says so instead of going on to a different result.
    /// </summary>
    internal void LongConversion()
    {
        // Not in diagnostics, nor in host code outside an operation: a replay does not run those.
        if (Recorder is not { InHostFn: false } rec || _describingLimit > 0 || Observing > 0)
        {
            return;
        }

        if (rec.Reader is not { } reader)
        {
            rec.Log.Tag(LogTag.LongConversion);
        }
        else if (reader.HasMore && reader.Peek == LogTag.LongConversion)
        {
            reader.Tag();
        }
        else
        {
            rec.Divergence ??= "the recording was made by an earlier version, which converted numbers of more than "
                + BigMath.LongDigits.ToString(System.Globalization.NumberFormatInfo.InvariantInfo) + " digits differently";
            throw new ReplayDivergedException(rec.Divergence);
        }
    }

    private JsLimitException Stopped(bool terminated)
    {
        JsLimitException stop = Limit(LimitKind.Terminated, terminated ? "Execution was terminated by the host" : "Execution was interrupted by the host");
        stop.KeepsJobs = !terminated && _interruptKeepsJobs;
        return stop;
    }

    private void LogNativeStop(int kind, double ms)
    {
        if (Recorder is not { } rec)
        {
            return;
        }

        if (rec.Deferring)
        {
            rec.Log.MarkNotReplayable("a limit or a stop request ended script inside a host call");
        }
        else if (rec.Log.IsReplayable)
        {
            rec.Log.Tag(LogTag.NativeStop);
            rec.Log.Varint((ulong)((NativeCalls << 2) | (uint)kind));
            if (kind == 0)
            {
                rec.Log.Double(ms);
            }
        }
    }
}

/// <summary>A flag another thread raises to have the engine look for a reason to stop.</summary>
internal sealed class Alarm
{
    private int _rung;

    internal bool Rung => Volatile.Read(ref _rung) != 0;

    internal void Ring() => Volatile.Write(ref _rung, 1);

    internal void Lower() => Interlocked.Exchange(ref _rung, 0);
}
