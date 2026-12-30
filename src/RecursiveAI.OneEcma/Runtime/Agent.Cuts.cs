using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Runtime;

namespace RecursiveAI.OneEcma;

/// <summary>Where a <see cref="LogTag.Cut"/> was made.</summary>
internal enum CutAt
{
    /// <summary>As host code was about to call into the engine: the call is not in the log.</summary>
    HostCall,

    /// <summary>At a numbered stop check of the entry call, such as every fuel refill.</summary>
    Check,

    /// <summary>At a numbered built-in call of the entry call.</summary>
    Native,
}

// The wall clock, cancellation and another thread's requests do not follow from the work done. Where one of them ends script that
// host code called, the log notes the place, and a replay, which looks at no clock, ends there: also in a loop without an end.
internal sealed partial class Agent
{
    // The stop checks made before the current entry call: a place is numbered from there, so that the checks an event loop makes
    // while it waits, which a replay does not make, do not move it.
    internal long EntryChecks;

    internal void StartEntryNumbering()
    {
        EntryChecks = _stopChecks;
        NativeCalls = 0;
        StackChecks = 0;
        NativeCallsBase = 0;
        _beforeUsedUp = null;
    }

    internal void SkipStopChecks(long made) => _stopChecks = Math.Max(_stopChecks, made);

    private void NoteCut(CutAt at, long position, int cause, double limitMs)
    {
        if (Recorder is not { Replaying: false, Deferring: true } rec || !rec.Log.IsReplayable || _describingLimit > 0 || Observing > 0)
        {
            return;
        }

        rec.Log.Tag(LogTag.Cut);
        rec.Log.Varint((ulong)((position << 2) | (uint)at));
        rec.Log.Byte((byte)cause);
        if (cause == StopCause.WallClock)
        {
            rec.Log.Double(limitMs);
        }

        rec.CutHere = true;
        if (BudgetsUsed)
        {
            // Script may go on after a budget's limit: only running the host function again makes what it does next happen.
            rec.ForceOpaque = true;
            rec.HostFnNotRerun = false;
        }
    }

    // A replay does not run a host function that a limit ended, so it misses what the function made the engine count: the stop
    // checks that number a later stop, and the fuel and memory that decide when the next checks and limits come.
    internal void WriteCutState(RecordLog log)
    {
        log.Tag(LogTag.CutState);
        log.Varint((ulong)_stopChecks);
        log.Varint((ulong)Fuel);
        log.Varint((ulong)_fuelTotal);
        log.Varint((ulong)_allocated);
        log.Varint((ulong)_unpolled);
    }

    // A host also makes calls the log does not hold (text of a primitive, a wait that looks for a stop request). Their stop checks,
    // fuel and memory are counted but not made again, so where one of them moved a count, the recording notes the counts before its
    // next call: a stop request found later is logged with its check number, and memory and fuel limits end where they did.
    private (long, long, long, long, long) _logged;

    private (long, long, long, long, long) Counts => (_stopChecks, Fuel, _fuelTotal, _allocated, _unpolled);

    /// <summary>A logged call is over (or the engine is ready): a replay has the same counts here.</summary>
    internal void NoteLoggedCounts() => _logged = Counts;

    /// <summary>Called before a call is logged.</summary>
    internal void SyncCounts(RecordLog log)
    {
        if (log.IsReplayable && Counts != _logged)
        {
            WriteCutState(log);
        }
    }

    // In a replay, the fuel left and the bytes allocated as they stood before LimitReachedInHostCall marked one of them used up.
    private (long Fuel, long Allocated)? _beforeUsedUp;

    // Far past anything a run reaches, and low enough that sums of two counts cannot overflow.
    private const long MaxCount = long.MaxValue / 4;

    // A log is data from outside. A replay counts no more than the recording did, so a CutState can only take away: it never leaves
    // more fuel, or fewer bytes allocated or stop checks made, than the replay counted itself, and so none above the replay's own
    // limits (which may be smaller than the recording's).
    internal void ReplayCutStates(LogReader reader)
    {
        while (reader.HasMore && reader.Peek == LogTag.CutState)
        {
            reader.Tag();
            long checks = (long)reader.Varint();
            long fuel = (long)reader.Varint();
            long total = (long)reader.Varint();
            long allocated = (long)reader.Varint();
            long unpolled = (long)reader.Varint();

            // The two fuel counts go below zero where a charge overshoots; the slice is never refilled past 4096.
            if (checks is < 0 or > MaxCount || fuel is < -MaxCount or > 4096 || total is < -MaxCount or > long.MaxValue - 4096
                || allocated is < 0 or > MaxCount || unpolled is < 0 or >= BytesPerPoll)
            {
                string damaged = "the log is damaged: a CutState event holds a count out of range";
                if (Recorder is { } rec)
                {
                    rec.Divergence ??= damaged;
                }

                throw new ReplayDivergedException(damaged);
            }

            (long fuelCeiling, long allocatedFloor) = _beforeUsedUp ?? (FuelRemaining, _allocated);
            _beforeUsedUp = null;
            _stopChecks = Math.Max(_stopChecks, checks);
            if (total + fuel <= fuelCeiling)
            {
                Fuel = fuel;
                _fuelTotal = total;
            }

            _allocated = Math.Max(allocated, allocatedFloor);
            _unpolled = unpolled;
        }
    }

    /// <summary>In a replay, ends the run when the log's next event is a cut made at this place.</summary>
    internal void ReplayCut(LogReader reader, CutAt at, long position)
    {
        if (!reader.HasMore || reader.Peek != LogTag.Cut)
        {
            return;
        }

        long place = reader.PeekVarintAfterTag();
        if ((CutAt)(place & 3) != at || position < (place >> 2))
        {
            return;
        }

        reader.Tag();
        reader.Varint();
        int cause = reader.Next();
        throw Halt(cause, cause == StopCause.WallClock ? reader.Double() : 0);
    }

    /// <summary>
    /// Called as host code is about to call into the engine. Such a call of a short function spends no fuel and makes no built-in
    /// call, so a host that makes them in a loop would otherwise never meet a limit.
    /// </summary>
    internal void LookForHost()
    {
        if (_describingLimit > 0 || Observing > 0 || Diagnosing)
        {
            return;
        }

        if (Recorder is { Reader: { } reader })
        {
            ReplayCut(reader, CutAt.HostCall, 0);
            return;
        }

        // A token that has fired ends the run here; the end of the host function records it.
        if (FiredStop() is { } fired)
        {
            throw Halt(fired.Cause, fired.LimitMs);
        }

        if (!Alarm.Rung)
        {
            return;
        }

        // Lowered before the sources are read, as in Look.
        Alarm.Lower();
        int cause;
        double ms = 0;
        int request = Volatile.Read(ref _stopRequest);
        if (request != 0)
        {
            cause = request == 2 ? StopCause.Terminate : StopCause.Interrupt;
        }
        else if (_cancel.IsCancellationRequested)
        {
            Alarm.Ring();
            cause = StopCause.Cancel;
        }
        else
        {
            if (_deadline <= 0)
            {
                return;
            }

            double left = _deadline - PollClock();
            if (left >= 0)
            {
                ArmLook(Math.Max(left, MinRearmMs));
                return;
            }

            Alarm.Ring();
            cause = StopCause.WallClock;
            ms = _wallClockMs ?? Limits.WallClockMs;
        }

        NoteCut(CutAt.HostCall, 0, cause, ms);
        throw Halt(cause, ms);
    }
}
