using System.Runtime.CompilerServices;
using RecursiveAI.OneEcma.Runtime;

namespace RecursiveAI.OneEcma;

// A host's sampling profiler. A request only raises flags; the engine's thread looks at them where it looks for a stop request
// anyway: at a fuel refill and, through the alarm, at a built-in call. Sampling reads the frames and changes nothing script or a
// record log can see.
internal sealed partial class Agent
{
    private int _sampleRequested;

    internal Action<IReadOnlyList<SampledFrame>>? StackSampled;

    // As with the deadline's timer: the Change method, which keeps the timer alive.
    private Func<long, long, bool>? _setSampleTimer;

    internal void SetStackSampled(Action<IReadOnlyList<SampledFrame>>? sampled)
    {
        StackSampled = sampled;
        if (sampled is null)
        {
            _setSampleTimer?.Invoke(Timeout.Infinite, Timeout.Infinite);
            Volatile.Write(ref _sampleRequested, 0);
        }
    }

    internal void RequestSample(TimeSpan delay)
    {
        if (delay <= TimeSpan.Zero)
        {
            RequestSample();
            return;
        }

        if (_setSampleTimer is null)
        {
            // No async locals are captured, as for the deadline's timer.
            using AsyncFlowControl? flow = ExecutionContext.IsFlowSuppressed() ? null : ExecutionContext.SuppressFlow();
            _setSampleTimer = new Timer(static s => ((Agent)s!).RequestSample(), this, Timeout.Infinite, Timeout.Infinite).Change;
        }

        _setSampleTimer((long)Math.Clamp(delay.TotalMilliseconds, 1, int.MaxValue), Timeout.Infinite);
    }

    internal void RequestSample()
    {
        Volatile.Write(ref _sampleRequested, 1);
        Alarm.Ring();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Sample()
    {
        if (Observing > 0 || Recorder is { Replaying: true } || Interlocked.Exchange(ref _sampleRequested, 0) == 0
            || StackSampled is not { } sampled)
        {
            return;
        }

        var frames = new List<SampledFrame>();
        int depth = CallDepth;
        for (Frame? f = Frame; f is not null && frames.Count < ScriptEngine.MaxSampledFrames; f = f.Caller)
        {
            // Frameless calls made above this frame (Frameless.cs), as in CaptureFrames.
            for (; depth > f.Depth && frames.Count < ScriptEngine.MaxSampledFrames; depth--)
            {
                ScriptFunction func = Acts[depth].Func!;
                frames.Add(Sampled(func.Code, func, func.Realm));
            }

            if (frames.Count >= ScriptEngine.MaxSampledFrames)
            {
                break;
            }

            depth = f.Depth - 1;
            frames.Add(Sampled(f.Code, f.Func, f.Realm));
        }

        try
        {
            sampled(frames);
        }
        catch (Exception)
        {
            // A profiler's fault is not the script's.
        }
    }

    private static SampledFrame Sampled(FunctionCode code, ScriptFunction? func, Realm realm)
    {
        StackFrameInfo info = Frame.InfoOf(code, func, realm, JsValue.Undefined, 0, false, false);
        int at = info.IsTopLevel ? 0 : ParametersStart(code);
        var position = info.IsTopLevel ? new Text.LinePosition(code.Source.FirstLine, code.Source.FirstColumn) : code.Source.GetPosition(at);
        return new SampledFrame(ScriptEngine.JsRealmOf(realm), info.Function, code.Source.Name, position.Line, position.Column);
    }

    // Where the parameter list begins: the first parenthesis of the function's text, or the parameter of an arrow function that has
    // none. Only so much is looked at; past it the function's own start is given.
    private static int ParametersStart(FunctionCode code)
    {
        string text = code.Source.Text;
        int end = Math.Min(Math.Min(code.SrcEnd, text.Length), code.SrcStart + 1024);
        for (int i = code.SrcStart; i < end; i++)
        {
            if (text[i] == '(')
            {
                return i;
            }

            if (text[i] == '=' && i + 1 < end && text[i + 1] == '>')
            {
                break;
            }
        }

        return code.SrcStart;
    }
}
