using RecursiveAI.OneEcma.SourceMaps;

namespace RecursiveAI.OneEcma;

public sealed partial class ScriptEngine
{
    /// <summary>
    /// Whether script of this engine is on the stack now: a script, module, eval or function body, also while it is in a host function or
    /// built-in it called, in a job, and in the entry calls such a host function makes. False between calls, and in host code that no script
    /// led to (a getter of a host object the host reads itself, a host function the host calls directly). Frames that a stack trace only
    /// shows as history (<c>at async</c>) do not count.
    /// </summary>
    /// <remarks>
    /// A plain read for a host that asks often, such as at every microtask checkpoint: it allocates nothing and, unlike
    /// <see cref="CaptureStack"/>, is no entry into the engine, so it records nothing and takes no pending interrupt or termination.
    /// An idle engine answers false to any thread.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Another thread is inside the engine.</exception>
    public bool IsScriptRunning
    {
        get
        {
            CheckThread();
            // Outside a call the frame may be a left-over, so the count of calls is asked first.
            return _active > 0 && _agent.Frame is not null;
        }
    }

    /// <summary>
    /// Captures the script stack that is running now, as <c>Error.captureStackTrace</c> and <c>new Error().stack</c> would: innermost frame
    /// first, async frames stitched across awaits and host tasks. Call it from a host function to know which script called it; the host function's own
    /// frame is left out. Outside any script call the result is empty (plus the frames of the current <see cref="AsyncStackContext"/>, if any).
    /// </summary>
    /// <param name="maxFrames">The most frames to keep; V8's default is 10.</param>
    /// <param name="applySourceMaps">When the engine has source maps (<see cref="UseStackSourceMaps"/>), whether frames carry their original position (<see cref="StackFrameInfo.Original"/> and the text). Ignored when it has none.</param>
    /// <returns>The frames and their V8 text.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxFrames"/> is negative.</exception>
    public CapturedTrace CaptureStack(int maxFrames = 10, bool applySourceMaps = true)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxFrames);
        // One extra for the host function asking; a host that wants every frame may pass int.MaxValue.
        int max = Math.Min(maxFrames, int.MaxValue - 1) + 1;
        List<StackFrameInfo> frames;
        if (_agent.CapturingJobContext || _agent.AskingGuard)
        {
            // The job context hook: the engine is at rest around it, and nothing may be logged or counted.
            CheckThread();
            frames = _agent.CaptureFrames(max, null, applySourceMaps);
        }
        else
        {
            // The state goes in by value: a closure would be allocated on every path through the method.
            frames = Guard((_agent, max, applySourceMaps), static s => s._agent.CaptureFrames(s.max, null, s.applySourceMaps), default);
        }

        // The native function on top is the host function that asks; under a guard it is the built-in making the change.
        if (frames.Count > 0 && frames[0].IsNative && !_agent.AskingGuard)
        {
            frames.RemoveAt(0);
        }

        if (frames.Count > maxFrames)
        {
            frames.RemoveRange(maxFrames, frames.Count - maxFrames);
        }

        return new CapturedTrace(frames);
    }

    /// <summary>
    /// Captures what a stack shows of the script that is running now, for a host that carries work across its own queue: capture when the work is
    /// queued, and wrap the callback into script in <see cref="AsyncStackContext.Enter"/> when it runs, so an error there lists the queuing code as <c>at async</c> frames.
    /// A host function that returns a <see cref="Task"/> needs none of this.
    /// </summary>
    /// <param name="maxFrames">The most frames to keep.</param>
    /// <returns>The context to enter later.</returns>
    public AsyncStackContext CaptureAsyncContext(int maxFrames = 10)
    {
        CapturedTrace stack = CaptureStack(maxFrames, applySourceMaps: false);
        var captured = new AsyncStackContext(_agent, stack.Frames);
        if (_agent.JobContextHook is not null)
        {
            captured.Job = new HostFlow(_agent, _agent.CaptureJobContext(), null);
        }

        return captured;
    }

    /// <summary>
    /// Applies source maps (ECMA-426) to stack traces: <c>err.stack</c> and <see cref="CaptureStack"/> then name the original file, line and
    /// column where the script's source has a map with a mapping there. Off until called, so <c>err.stack</c> is V8's own text by default; reports are
    /// mapped separately with <see cref="SourceMaps.SourceMapReports"/>. A replay does not carry the maps: call this again in <see cref="ScriptEngineOptions.Configure"/>.
    /// </summary>
    /// <param name="resolver">Finds the map for a script by the name it was run under (the <c>fileName</c> given to <see cref="Evaluate(string, string, CancellationToken)"/>, a module id), or null for none. Results are cached per name.</param>
    public void UseStackSourceMaps(Func<string, SourceMap?>? resolver)
    {
        _agent.StackMaps = resolver;
        _agent.ClearStackMapCache();
    }
}
