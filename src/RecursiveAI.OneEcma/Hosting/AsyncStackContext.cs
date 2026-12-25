using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma;

/// <summary>
/// The script frames that were running when work was handed to host code that will call back into script later (an <c>async</c> .NET
/// method awaiting I/O, a host queue). While script runs inside <see cref="Enter"/>, errors created and reports built there list these
/// frames after the real ones as <c>at async …</c> lines, as V8 does across an <c>await</c>, so a failure in a callback shows what started
/// the work.
/// </summary>
/// <remarks>
/// A host function that returns a <see cref="Task"/> gets this for free: the context flows with the task's continuations (it is stored in
/// an <see cref="AsyncLocal{T}"/>), so a callback made after <c>await</c> is stitched to the call that started the task, in both directions
/// (script awaiting a task, and .NET awaiting a script promise and calling script again). A host that moves work through its own queue
/// captures the context with <see cref="ScriptEngine.CaptureAsyncContext"/> when it enqueues and enters it when it dequeues.
/// </remarks>
public sealed class AsyncStackContext
{
    private static readonly AsyncLocal<AsyncStackContext?> s_current = new();

    // The stop tokens a host task read, for the engine to settle it by. Under the lock of the engine's stop signal.
    internal bool ForTask;
    internal bool StopDone;
    internal List<Runtime.StopScope>? StopReads;

    internal AsyncStackContext(Agent owner, IReadOnlyList<StackFrameInfo> frames)
    {
        Owner = owner;
        Frames = frames;
    }

    internal Agent Owner { get; }

    /// <summary>The job context that goes with these frames, when the engine tracks one.</summary>
    internal HostFlow? Job { get; set; }

    /// <summary>True while the host call that made this context is still running on the engine's thread: a callback then is an ordinary nested call, and the real frames already show it.</summary>
    internal volatile bool InSyncCall;

    /// <summary>The frames of the work's origin, innermost first.</summary>
    public IReadOnlyList<StackFrameInfo> Frames { get; }

    /// <summary>The context of the code running now (it flows through <c>await</c>), or null.</summary>
    public static AsyncStackContext? Current => s_current.Value;

    /// <summary>Makes <paramref name="context"/> the current one until the returned scope is disposed.</summary>
    /// <param name="context">The context to enter; null clears it.</param>
    /// <returns>A scope that restores the previous context when disposed.</returns>
    public static AsyncStackScope Enter(AsyncStackContext? context)
    {
        AsyncStackContext? previous = s_current.Value;
        s_current.Value = context;
        HostFlow? flow = HostFlow.Current;
        if (context is null)
        {
            HostFlow.Current = null;
        }
        else
        {
            context.Job?.Push();
        }

        return new AsyncStackScope(previous, flow);
    }

    internal static void Set(AsyncStackContext? context) => s_current.Value = context;

    /// <summary>The frames to put after a stack that has reached its bottom in <paramref name="agent"/>, flagged as async.</summary>
    internal static IReadOnlyList<StackFrameInfo>? TailFor(Agent agent) => s_current.Value is { InSyncCall: false } c && ReferenceEquals(c.Owner, agent) ? c.Frames : null;
}

/// <summary>Restores the previous <see cref="AsyncStackContext"/> when disposed; returned by <see cref="AsyncStackContext.Enter"/>.</summary>
public readonly struct AsyncStackScope : IDisposable
{
    private readonly AsyncStackContext? _previous;

    private readonly HostFlow? _flow;

    internal AsyncStackScope(AsyncStackContext? previous, HostFlow? flow)
    {
        _previous = previous;
        _flow = flow;
    }

    /// <summary>Restores the context that was current before <see cref="AsyncStackContext.Enter"/>.</summary>
    public void Dispose()
    {
        AsyncStackContext.Set(_previous);
        HostFlow.Current = _flow;
    }
}

/// <summary>A stack captured at one moment: structured frames and V8's text.</summary>
public sealed class CapturedTrace
{
    internal CapturedTrace(IReadOnlyList<StackFrameInfo> frames) => Frames = frames;

    /// <summary>The frames, innermost first. A frame stitched from an async function or a host task has <see cref="StackFrameInfo.IsAsync"/>; when the engine was given source maps (<see cref="ScriptEngine.UseStackSourceMaps"/>) each mapped frame has <see cref="StackFrameInfo.Original"/>.</summary>
    public IReadOnlyList<StackFrameInfo> Frames { get; }

    /// <summary>The frames in V8's <c>stack</c> format, one <c>    at name (file:line:column)</c> line each, without a header line and with no trailing newline; empty when there are no frames.</summary>
    public string Text
    {
        get
        {
            string formatted = Errors.FormatStack(string.Empty, Frames);
            return formatted.Length > 0 && formatted[0] == '\n' ? formatted[1..] : formatted;
        }
    }

    /// <summary>The text of an <c>Error</c>'s <c>stack</c> property for this capture: <paramref name="header"/> (usually <c>Name: message</c>), then the frames.</summary>
    /// <param name="header">The first line.</param>
    /// <returns>The header and the frame lines, separated by newlines.</returns>
    public string Format(string header)
    {
        ArgumentNullException.ThrowIfNull(header);
        return Errors.FormatStack(header, Frames);
    }

    /// <inheritdoc/>
    public override string ToString() => Text;
}
