using RecursiveAI.OneEcma.Diagnostics;

namespace RecursiveAI.OneEcma;

/// <summary>What a <see cref="LogTag.HostCharge"/> event of the record log does; the numbers are part of the log.</summary>
internal enum HostChargeKind : byte
{
    Steps = 0,
    Memory = 1,
    ReleaseMemory = 2,
}

public sealed partial class ScriptEngine
{
    /// <summary>
    /// Charges work the host does for the running script against the step limit (<see cref="EngineLimits.Fuel"/>) of the current budget
    /// (see <see cref="RunWithBudget{T}"/>), as script's own steps are. Long work should be charged in pieces, before each piece: the
    /// wall clock, cancellation and <see cref="Terminate"/> are looked at only when charges and script together have spent about 4,096
    /// more steps, so a small charge may not notice them.
    /// </summary>
    /// <remarks>
    /// Call it from a host function that script called, or between calls into the engine. The charge is recorded, so a replay stops at the
    /// same place whether or not it runs the host function again. In a host method that returns a task, a limit ends the run whether it
    /// is reached before or after an <c>await</c>: script cannot catch it, and after an <c>await</c> it is thrown by the call that runs
    /// the continuation (<see cref="RunUntilIdle"/>, <see cref="Await"/> or their async versions). It ends a run once: a limit that
    /// arrives after a limit has already ended a run, or after the budget the task was started in has closed, is dropped and the
    /// promise stays pending; a <see cref="LimitKind.Terminated"/> stop (<see cref="Interrupt"/>, <see cref="Terminate"/>) is never
    /// dropped. A host that wraps the limit in an exception of its own makes it catchable for script. A continuation that charges must
    /// run on the engine's thread, so do not leave it with <c>ConfigureAwait(false)</c>. A charge made from other host code the engine runs (a job callback, a
    /// promise reaction, a module host) is counted, but the run can no longer be replayed.
    /// </remarks>
    /// <param name="steps">The number of steps; zero does nothing.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="steps"/> is negative.</exception>
    /// <exception cref="InvalidOperationException">Another thread is inside the engine, or an object guard is calling.</exception>
    /// <exception cref="JsLimitException">A limit is reached; let it pass through the host function, which ends the run. Script cannot catch it.</exception>
    /// <exception cref="JsInternalException">A fault of the engine; see <see cref="HasFaulted"/>.</exception>
    public void ChargeSteps(long steps) => ChargeFromHost(HostChargeKind.Steps, steps);

    /// <summary>
    /// Charges memory the host is about to allocate for the script against the allocation limit
    /// (<see cref="EngineLimits.MaxAllocatedBytes"/>) of the current budget. Call it before allocating: a charge that does not fit throws
    /// and counts nothing. The wall clock and cancellation are looked at only about once per MiB charged. Recorded and replayed as
    /// <see cref="ChargeSteps"/> is, with the same rules for tasks and threads.
    /// </summary>
    /// <param name="bytes">The number of bytes; zero does nothing.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="bytes"/> is negative.</exception>
    /// <exception cref="InvalidOperationException">Another thread is inside the engine, or an object guard is calling.</exception>
    /// <exception cref="JsLimitException">A limit is reached; let it pass through the host function, which ends the run. Script cannot catch it.</exception>
    /// <exception cref="JsInternalException">A fault of the engine; see <see cref="HasFaulted"/>.</exception>
    public void ChargeMemory(long bytes) => ChargeFromHost(HostChargeKind.Memory, bytes);

    /// <summary>
    /// Gives back memory charged with <see cref="ChargeMemory"/> that the host no longer holds. At most what is still charged that way
    /// in the current allocation count is given back (a budget with a fresh count has its own), never what script or the engine used;
    /// the rest of <paramref name="bytes"/> is ignored. Recorded and replayed as <see cref="ChargeSteps"/> is.
    /// </summary>
    /// <remarks>
    /// Release in the budget that was charged. The engine does not track which charge a release belongs to: releasing outside a fresh
    /// budget what was charged inside it lowers the outer count, and lets the host then hold more than the limit.
    /// </remarks>
    /// <param name="bytes">The number of bytes; zero does nothing.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="bytes"/> is negative.</exception>
    /// <exception cref="InvalidOperationException">Another thread is inside the engine, or an object guard is calling.</exception>
    public void ReleaseMemory(long bytes) => ChargeFromHost(HostChargeKind.ReleaseMemory, bytes);

    private void ChargeFromHost(HostChargeKind kind, long amount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(amount);
        CheckThread();

        // Before anything is logged: a refused call must leave no trace.
        ThrowIfCapturing();
        _agent.ThrowIfAsking();
        if (amount == 0)
        {
            return;
        }

        Recorder rec = _recorder;
        if (_configuring || rec.Suspended > 0)
        {
            // A replay runs this code again, except the code that builds the result of a task whose value is in the log.
            if (!_configuring && !rec.Replaying && rec.HostFnNotRerun && !rec.ForceOpaque)
            {
                NoteNotReplayable("the host charged the budget while building the result of a task, which a replay does not do");
            }

            ApplyInAgent(kind, amount);
            return;
        }

        if (rec.Replaying)
        {
            if (rec.LiveDepth > 0)
            {
                // A host function that runs again: the charge is the next event of the log.
                rec.Expect(LogTag.HostCharge);
                (HostChargeKind recordedKind, long recorded) = ReadCharge(rec.Reader!);
                if (recordedKind != kind || recorded != amount)
                {
                    rec.Divergence ??= "the host charged " + amount + " (" + kind + ") where the recorded run charged " + recorded + " (" + recordedKind + ")";
                    throw new ReplayDivergedException(rec.Divergence);
                }
            }
            else if (rec.Detached)
            {
                return; // the log's own events make this charge
            }

            ApplyInAgent(kind, amount);
            return;
        }

        if (rec.Log.IsReplayable)
        {
            if (_active == 0 || rec.InHostFn || _inHostContinuation)
            {
                rec.Log.Tag(LogTag.HostCharge);
                rec.Log.Byte((byte)kind);
                rec.Log.Varint((ulong)amount);
            }
            else
            {
                NoteNotReplayable("the host charged the budget from code the engine ran outside a host function, where a replay cannot repeat it");
            }
        }

        try
        {
            ApplyInAgent(kind, amount);
        }
        catch (JsLimitException) when (rec.InHostFn)
        {
            // The host function may catch this and return: a replay then has to run it again to do the same.
            rec.ForceOpaque = true;
            throw;
        }
    }

    /// <summary>
    /// Charges the copy a host function's first read of a string held in parts makes, as a charge of the host's own: the log holds
    /// it, so a replay, which does not run the function, makes it too. False where no charge can be logged; the copy is then not
    /// kept, and one the budget has no room for is refused.
    /// </summary>
    internal bool ChargeHostRead(long bytes)
    {
        Recorder rec = _recorder;
        if (_configuring || rec.Suspended > 0 || _agent.CapturingJobContext || _agent.AskingGuard)
        {
            if (!_agent.CanAlloc(bytes))
            {
                _agent.Alloc(bytes);
            }

            return false;
        }

        if (rec.Replaying)
        {
            // A function that runs again. The recording charged here unless an earlier read, which this replay did not make, had.
            LogReader r = rec.Reader!;
            if (r.Peek == LogTag.HostCharge)
            {
                int start = r.Pos;
                r.Tag();
                if (ReadCharge(r) == (HostChargeKind.Memory, bytes))
                {
                    ApplyInAgent(HostChargeKind.Memory, bytes);
                }
                else
                {
                    r.SeekTo(start);
                }
            }

            return true;
        }

        ChargeFromHost(HostChargeKind.Memory, bytes);
        return true;
    }

    private void ApplyInAgent(HostChargeKind kind, long amount)
    {
        if (_active > 0)
        {
            ApplyCharge(kind, amount);
            return;
        }

        Guard((this, kind, amount), static s =>
        {
            s.Item1.ApplyCharge(s.kind, s.amount);
            return 0;
        }, default);
    }

    private void ApplyCharge(HostChargeKind kind, long amount)
    {
        switch (kind)
        {
            case HostChargeKind.Steps:
                _agent.ChargeHostSteps(amount);
                break;
            case HostChargeKind.Memory:
                _agent.ChargeHostMemory(amount);
                break;
            default:
                _agent.ReleaseHostMemory(amount);
                break;
        }
    }

    private static (HostChargeKind Kind, long Amount) ReadCharge(LogReader r)
    {
        var kind = (HostChargeKind)r.Next();
        ulong amount = r.Varint();
        return kind <= HostChargeKind.ReleaseMemory && amount <= long.MaxValue
            ? (kind, (long)amount)
            : throw new FormatException("Unknown host charge in the record log.");
    }

    /// <summary>Makes the charge of a <see cref="LogTag.HostCharge"/> event whose tag is next, for a replay that does not run the host code that made it.</summary>
    internal void ReplayCharge(LogReader r)
    {
        r.Tag();
        (HostChargeKind kind, long amount) = ReadCharge(r);
        ApplyInAgent(kind, amount);
    }
}
