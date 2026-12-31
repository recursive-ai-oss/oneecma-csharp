using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;
using System.Runtime.CompilerServices;
using RecursiveAI.OneEcma.Diagnostics;
using RecursiveAI.OneEcma.Runtime;
using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma;

/// <summary>What the host boundary knows about a script error beyond the error object: extra report lines, the .NET frames and the original exception.</summary>
internal sealed class HostErrorInfo
{
    internal string? PrimaryLabel;
    internal List<string> Notes = [];
    internal List<string> Help = [];
    internal Exception? Cause;
    internal List<StackFrameInfo> HostFrames = [];
}

/// <summary>
/// The <see cref="HostErrorInfo"/> of error objects made at the host boundary. The error holds it itself: through the exception it
/// keeps, it can lead to an earlier error, and a <see cref="System.Runtime.CompilerServices.ConditionalWeakTable{TKey, TValue}"/>
/// with such a chain stalls the collector (see <see cref="WeakMapTable"/>).
/// </summary>
internal static class HostErrors
{
    internal static void Attach(JsObject error, HostErrorInfo info) => ((JsError)error).HostInfo = info;

    internal static Exception? CauseOf(JsValue thrown) => (thrown.Ref as JsError)?.HostInfo?.Cause;

    /// <summary>Adds the boundary's labels, help and .NET frames to a report built from <paramref name="thrown"/>.</summary>
    internal static void Decorate(Diagnostic d, JsValue thrown)
    {
        if ((thrown.Ref as JsError)?.HostInfo is not { } info)
        {
            return;
        }

        if (info.PrimaryLabel is not null)
        {
            d.PrimaryLabel = info.PrimaryLabel;
        }

        d.Notes.AddRange(info.Notes);
        d.Help.AddRange(info.Help);
        if (info.HostFrames.Count > 0)
        {
            var stack = new List<StackFrameInfo>(info.HostFrames.Count + d.Stack.Count);
            stack.AddRange(info.HostFrames);
            stack.AddRange(d.Stack);
            d.Stack = stack;
        }
    }

    /// <summary>
    /// Turns a .NET exception thrown by a host function into the script error: an <c>Error</c> whose message names the .NET type
    /// and carries its message, with the full type name in <c>dotnetType</c>. The original exception comes back as the
    /// <see cref="Exception.InnerException"/> if the error reaches C# uncaught.
    /// </summary>
    internal static JsException FromException(Exception e, string member, IReadOnlyList<StackFrameInfo>? scriptFrames = null)
        => e is OutOfMemoryException ? throw Agent.Current.MemoryExhausted() : FromParts(e.GetType().Name, e.GetType().FullName ?? e.GetType().Name, e.Message, ParseFrames(e), e, member, scriptFrames);

    /// <summary>The same from a recorded exception: its type names, message and .NET frames (a replay has no live exception).</summary>
    internal static JsException FromParts(string typeName, string fullName, string message, List<StackFrameInfo> frames, Exception? cause, string member, IReadOnlyList<StackFrameInfo>? scriptFrames)
    {
        string text = typeName + ": " + message;
        JsException je = Errors.Make("Error", text);
        var err = (JsError)je.Value.Ref!;
        var info = new HostErrorInfo { Cause = cause };
        info.HostFrames.AddRange(frames);
        if (info.HostFrames.Count == 0 && member.Length > 0)
        {
            info.HostFrames.Add(new StackFrameInfo(member, new SourceText(string.Empty, member), new Span(0, 0)) { IsHost = true });
        }

        // The .NET frames come first in `stack`, as the frames of the exception came first where it was thrown; they stand for the
        // host function's own built-in frame, which is dropped.
        err.LeadingHostFrames = info.HostFrames;
        if (err.Frames is { Count: > 0 } own && own[0].IsNative && own[0].Function == member)
        {
            own.RemoveAt(0);
        }

        if (scriptFrames is not null)
        {
            // The failure surfaced later than the call (an async host method): report the script frames of the call, not of now.
            err.Frames = [.. scriptFrames];
            err.DefineDirect("stack", JsValue.FromString(Errors.FormatStack("Error: " + text, err.AllFrames())), PropFlags.Hidden);
        }

        err.DefineDirect("dotnetType", JsValue.FromString(fullName), PropFlags.Hidden);

        string where = info.HostFrames.Count > 0 ? info.HostFrames[0].Function : member;
        info.Notes.Add("thrown by .NET code: " + fullName + (where.Length > 0 ? " in " + where : string.Empty));
        Attach(err, info);
        return je;
    }

    /// <summary>Reads the frames of a .NET stack trace, innermost first, leaving out the engine's own frames, generated binding code and async plumbing.</summary>
    internal static List<StackFrameInfo> ParseFrames(Exception e)
    {
        var frames = new List<StackFrameInfo>();
        string? trace = e.StackTrace;
        if (trace is null)
        {
            return frames;
        }

        foreach (string raw in trace.Split('\n'))
        {
            string line = raw.Trim();
            if (!line.StartsWith("at ", StringComparison.Ordinal))
            {
                continue;
            }

            line = line[3..];
            string file = string.Empty;
            int lineNo = 0;
            int inIdx = line.LastIndexOf(" in ", StringComparison.Ordinal);
            if (inIdx >= 0)
            {
                string loc = line[(inIdx + 4)..];
                line = line[..inIdx];
                int colon = loc.LastIndexOf(":line ", StringComparison.Ordinal);
                if (colon >= 0)
                {
                    _ = int.TryParse(loc.AsSpan(colon + 6), System.Globalization.NumberStyles.None, System.Globalization.NumberFormatInfo.InvariantInfo, out lineNo);
                    loc = loc[..colon];
                }

                int slash = Math.Max(loc.LastIndexOf('/'), loc.LastIndexOf('\\'));
                file = slash >= 0 ? loc[(slash + 1)..] : loc;
            }

            int paren = line.IndexOf('(', StringComparison.Ordinal);
            string method = paren >= 0 ? line[..paren] : line;
            method = CleanName(method);
            if (method.StartsWith("RecursiveAI.OneEcma.", StringComparison.Ordinal) || method.StartsWith("System.", StringComparison.Ordinal)
                || method.StartsWith("Microsoft.", StringComparison.Ordinal) || method.Contains("JsBinding", StringComparison.Ordinal) || method.Length == 0)
            {
                continue;
            }

            frames.Add(new StackFrameInfo(method, new SourceText(string.Empty, file.Length > 0 ? file : method), new Span(0, 0)) { IsHost = true, HostLine = lineNo });
            if (frames.Count >= 8)
            {
                break;
            }
        }

        return frames;
    }

    /// <summary>Turns <c>Ns.Type.&lt;RunAsync&gt;d__3.MoveNext</c> into <c>Ns.Type.RunAsync</c> and drops lambda display-class noise.</summary>
    private static string CleanName(string method)
    {
        int d = method.IndexOf(">d__", StringComparison.Ordinal);
        if (d > 0)
        {
            int open = method.LastIndexOf('<', d);
            if (open >= 0)
            {
                return method[..open].TrimEnd('.') is { } prefix && prefix.Length > 0 ? prefix + "." + method[(open + 1)..d] : method[(open + 1)..d];
            }
        }

        int dc = method.IndexOf(".<>c", StringComparison.Ordinal);
        return dc > 0 ? method[..dc] + ".<lambda>" : method;
    }
}

/// <summary>The host code of one unlogged call (see <see cref="HostCalls.Direct"/>).</summary>
internal interface IHostCall
{
    JsValue Run(Agent agent);
}

/// <summary>Wraps host callbacks so a .NET exception becomes a script error.</summary>
internal static class HostCalls
{
    /// <param name="fn">The host's implementation.</param>
    /// <param name="member">The name the log and error reports use.</param>
    /// <param name="live">True for a platform member (an operation, attribute or constructor of a platform object). Its host state lives in the host, which a replay rebuilds by running the same members, so a replay runs it again and matches its calls into the engine with the log; an ordinary host function's recorded answer is used instead.</param>
    internal static NativeFn Wrap(HostFunction fn, string member, bool live = false)
    {
        var site = new Site(member) { Live = live };
        return (t, a, nt) => Invoke(fn, site, t, a);
    }

    /// <summary>A wrapped host function's name, encoded for the log the first time it is written.</summary>
    internal class Site
    {
        private string? _member;

        internal Site(string member) => _member = member;

        /// <summary>For a site that puts its name together when it is first asked for (see <see cref="MakeMember"/>).</summary>
        private protected Site()
        {
        }

        internal string Member => _member ??= MakeMember();

        private protected virtual string MakeMember() => string.Empty;

        /// <summary>A replay runs the member again (see <see cref="Wrap"/>).</summary>
        internal bool Live { get; init; }

        /// <summary>The record log that last wrote this member's name and the number it gave it there (see <see cref="RecordLog.Member(Site)"/>).</summary>
        internal RecordLog? LogOwner;
        internal int LogId;
        private byte[]? _encoded;

        internal byte[] Encoded => _encoded ??= RecordLog.EncodeStr(Member);
    }

    internal static JsValue Invoke(HostFunction fn, Site site, JsValue t, ReadOnlySpan<JsValue> a)
    {
        ExceptionDispatchInfo held;
        try
        {
            return InvokeHere(fn, site, t, a);
        }
        catch (Exception e)
        {
            held = Unwind.Hold(e);
        }

        // Whatever the host function's own handlers did, the next one up starts from here: see Unwind.
        held.Throw();
        return default;
    }

    private static JsValue InvokeHere(HostFunction fn, Site site, JsValue t, ReadOnlySpan<JsValue> a)
    {
        // A task the call starts is told apart by whether the call read the stop token.
        Agent ag = Agent.Current;
        StopScope? read = ag.TokenRead;
        ag.TokenRead = null;
        Profiling.HostEnter(ag, site.Member);
        try
        {
            return Run(ag, fn, site, t, a);
        }
        finally
        {
            Profiling.HostLeave(ag);
            ag.TokenRead = read;
        }
    }

    private static JsValue Run(Agent ag, HostFunction fn, Site site, JsValue t, ReadOnlySpan<JsValue> a)
    {
        string member = site.Member;
        if (IsUnlogged(ag, out Recorder? rec))
        {
            try
            {
                JsValue unrecorded;
                (long Serial, double Deadline) mark = ag.StopMark;
                try
                {
                    unrecorded = fn(t, a);
                }
                catch (Exception e) when (e is not (JsInternalException or ReplayDivergedException) && !ag.Diagnosing && ag.Observing == 0 && ag.FiredStop(mark) is { } over)
                {
                    throw ag.Halt(over.Cause, over.LimitMs);
                }

                // A token the function watched has fired: whatever it returned, script does not see it.
                if (!ag.Diagnosing && ag.Observing == 0 && ag.FiredStop() is { } stop)
                {
                    throw ag.Halt(stop.Cause, stop.LimitMs);
                }

                ValueCodec.Charge(ag, unrecorded);
                return unrecorded;
            }
            catch (Exception e) when (e is not (JsException or JsLimitException or JsInternalException or OperationCanceledException))
            {
                throw HostErrors.FromException(e, member);
            }
        }

        // A replay does not run the host's code, so the built-ins it calls are not numbered.
        long calls = ag.NativeCalls;
        long checks = ag.StackChecks;
        long callsBase = ag.NativeCallsBase;
        try
        {
            return rec.Replaying ? Replay(rec, fn, site, t, a) : Record(ag, rec, fn, site, t, a);
        }
        finally
        {
            ag.NativeCalls = calls;
            ag.StackChecks = checks;
            ag.NativeCallsBase = callsBase;
        }
    }

    /// <summary>
    /// Whether a host call made now goes into no log. Nothing is recorded for a log no replay can use (it outgrew its limit, or the run
    /// did something it cannot hold), nor for what diagnostics read; the host code just runs. The recording of a replayable log is the
    /// cost the rest of this class keeps small.
    /// </summary>
    internal static bool IsUnlogged(Agent ag, [NotNullWhen(false)] out Recorder? rec)
    {
        rec = ag.Recorder;
        return rec is null || ag.Diagnosing || ag.Observing > 0 || (rec.Log.NotReplayableReason is not null && rec.Reader is null);
    }

    /// <summary>
    /// A read that goes into no log (see <see cref="IsUnlogged"/>), in one frame: an attribute or a question to a legacy platform
    /// handler. Script makes these in tight loops, so the layers of <see cref="Invoke"/> would cost more than most host code does. It
    /// must keep doing what <see cref="Invoke"/> does for such a call: the stop token, the allocation charge, the translation of .NET
    /// exceptions and the new throw outside the catch block. The way there is nothing to do is kept short; what a failed or stopped
    /// call needs is in methods of its own.
    /// </summary>
    internal static JsValue Direct<T>(Agent ag, Site site, T call)
        where T : struct, IHostCall, allows ref struct
    {
        // A task the call starts is told apart by whether the call read the stop token.
        StopScope? read = ag.TokenRead;
        if (read is not null)
        {
            ag.TokenRead = null;
        }

        Profiling.HostEnter(ag, site.Member);
        (long Serial, double Deadline) mark = ag.StopMark;
        bool returned = false;
        ExceptionDispatchInfo held;
        try
        {
            JsValue answer = call.Run(ag);
            returned = true;
            if (ag.Stop is { AnyFired: true })
            {
                ThrowIfStopped(ag);
            }

            if (answer.Ref is not null)
            {
                ValueCodec.Charge(ag, answer);
            }

            Left(ag, read);
            return answer;
        }
        catch (Exception e) when (!returned && e is not (JsInternalException or ReplayDivergedException) && !ag.Diagnosing && ag.Observing == 0 && ag.FiredStop(mark) is { } over)
        {
            held = Stopped(ag, over.Cause, over.LimitMs, read);
        }
        catch (Exception e)
        {
            held = Failed(ag, site, e, read);
        }

        held.Throw();
        return default;
    }

    private static void Left(Agent ag, StopScope? read)
    {
        Profiling.HostLeave(ag);
        if (!ReferenceEquals(ag.TokenRead, read))
        {
            ag.TokenRead = read;
        }
    }

    // A token the function watched has fired: whatever it returned, script does not see it.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowIfStopped(Agent ag)
    {
        if (!ag.Diagnosing && ag.Observing == 0 && ag.FiredStop() is { } stop)
        {
            throw ag.Halt(stop.Cause, stop.LimitMs);
        }
    }

    private static ExceptionDispatchInfo Stopped(Agent ag, int cause, double limitMs, StopScope? read)
    {
        try
        {
            try
            {
                throw ag.Halt(cause, limitMs);
            }
            finally
            {
                Left(ag, read);
            }
        }
        catch (Exception e)
        {
            return Unwind.Hold(e);
        }
    }

    // A .NET exception of the host's becomes the script error.
    private static ExceptionDispatchInfo Failed(Agent ag, Site site, Exception failure, StopScope? read)
    {
        try
        {
            try
            {
                if (failure is not (JsException or JsLimitException or JsInternalException or OperationCanceledException))
                {
                    throw HostErrors.FromException(failure, site.Member);
                }

                return Unwind.Hold(failure);
            }
            finally
            {
                Left(ag, read);
            }
        }
        catch (Exception e)
        {
            return Unwind.Hold(e);
        }
    }

    private static JsValue Record(Agent ag, Recorder rec, HostFunction fn, Site site, JsValue t, ReadOnlySpan<JsValue> a)
    {
        string member = site.Member;
        // A call made straight from script (the usual one) finds every piece of call state at its resting value, so it sets them and puts the
        // resting values back without keeping copies; a call made while another host call is running saves and restores them.
        bool top = !rec.InHostFn && !rec.TaskStarted && rec.Deferred is null && !rec.Deferring && rec.Dirty is null && !rec.ForceOpaque && !rec.HostFnNotRerun && rec.LastCallbackError is null;
        long previous = rec.CurrentCall;
        bool previousTask = false;
        List<Action>? previousDeferred = null;
        bool previousDeferring = false;
        bool previousDirect = false;
        bool previousOpaque = false;
        JsException? previousError = null;
        List<JsObject>? previousDirty = null;
        bool previousNotRerun = false;
        if (!top)
        {
            previousTask = rec.TaskStarted;
            previousDeferred = rec.Deferred;
            previousDeferring = rec.Deferring;
            previousDirect = rec.InHostFn;
            previousOpaque = rec.ForceOpaque;
            previousError = rec.LastCallbackError;
            previousDirty = rec.Dirty;
            previousNotRerun = rec.HostFnNotRerun;
        }

        rec.CurrentCall = rec.NextCallId++;
        if (!top)
        {
            // A call made straight from script found these at their resting values already (that is what `top` tested).
            rec.TaskStarted = false;
            rec.Deferred = null;
            rec.Dirty = null;
            rec.ForceOpaque = false;
            rec.LastCallbackError = null;
        }

        rec.Deferring = true;
        if (site.Live && rec.LiveStopped)
        {
            rec.Log.MarkNotReplayable("a platform member ran after another was ended by its stop token, and a replay does not run that one");
        }

        bool written = false;
        long errorsBefore = ag.HostErrorsMade;
        rec.RegisterKnownQuick(t, a);
        rec.InHostFn = true;
        rec.HostFnNotRerun = !site.Live;
        JsException? thrown = null;
        JsLimitException? passing = null;
        try
        {
            JsValue result;
            (long Serial, double Deadline) mark = ag.StopMark;
            try
            {
                result = fn(t, a);
            }
            catch (Exception e) when (e is not (JsInternalException or ReplayDivergedException) && ag.FiredStop(mark) is { } over
                && (e is not JsLimitException l || l.Kind == KindOf(over.Cause)))
            {
                written = true;
                throw Stop(ag, rec, site, over.Cause, over.LimitMs);
            }
            catch (JsLimitException) when (ag.FiredStop(mark) is not null && Unrepeatable(rec))
            {
                throw; // the filter declines: never reached
            }

            if (ag.FiredStop() is { } stop)
            {
                written = true;
                throw Stop(ag, rec, site, stop.Cause, stop.LimitMs);
            }

            if (rec.Dirty is not null)
            {
                rec.FlushDirty();
            }

            MarkSwallowedCut(ag, rec, site);

            // A replay reads a plain string from the log, so script gets one here too.
            if (result.Ref is Rope parts && rec.Log.IsReplayable)
            {
                result = JsValue.FromString(parts.Peek());
            }

            rec.WriteHostCallValue(site, result);
            written = true;
            if (!rec.TaskStarted)
            {
                // The host's answer has entered the engine and the log holds a copy (the log is size-capped): both count. The entry is
                // written first so that a replay, which reads the entry and then charges, stops at the same call.
                if (result.Ref is not null)
                {
                    ValueCodec.Charge(ag, result);
                }
            }

            // What the host hands back to script is something it may hand to a callback later: it gets a number now.
            if (result.Ref is not (null or string))
            {
                rec.Register(result);
            }

            return result;
        }
        catch (Exception je) when (Unwind.Note(je, ref thrown))
        {
            throw; // the filter declines: never reached
        }
        catch (Exception e) when (e is not (JsException or JsLimitException or JsInternalException or OperationCanceledException))
        {
            MarkSwallowedCut(ag, rec, site);
            rec.FlushDirty();

            // Only a function that runs again starts its task, which the log settles after this call.
            rec.ForceOpaque |= rec.DoneTaskCall == rec.CurrentCall;
            if (rec.ForceOpaque)
            {
                rec.WriteOpaqueCall(member);
            }
            else
            {
                rec.WriteDotNet("host", member, e);
            }

            throw HostErrors.FromException(e, member);
        }
        catch (Exception e) when (!written && Unwind.Note(e, ref passing))
        {
            throw; // the filter declines: never reached
        }
        finally
        {
            // A script error or a limit on its way out is written here and not in a catch block that throws it again (see Unwind).
            if (thrown is not null)
            {
                rec.FlushDirty();
                rec.ForceOpaque |= rec.DoneTaskCall == rec.CurrentCall;
                rec.WriteHostThrow(member, thrown, errorsBefore);
            }

            if (passing is not null && ag.BudgetsUsed)
            {
                // A limit passed through the host function. It only ended the run for this caller, so the replay runs the function again.
                rec.FlushDirty();
                rec.WriteOpaqueCall(member);
            }
            else if (passing is not null)
            {
                // The call leaves no event, so a replay does not start its task: the task's settlement must not be logged either.
                if (rec.TaskStarted)
                {
                    (rec.CutCalls ??= []).Add(rec.CurrentCall);

                    // Script may hold the promise and see it settle, or the host may hear of its rejection: a replay has no promise.
                    if (rec.ExposedTaskCalls?.Contains(rec.CurrentCall) == true)
                    {
                        rec.Log.MarkNotReplayable("a limit ended a host function whose task's promise script may hold or the host may hear of");
                    }
                }

                if (rec.CutHere && rec.Log.IsReplayable)
                {
                    ag.WriteCutState(rec.Log);
                }
            }

            rec.CurrentCall = previous;
            // Without a budget the limit ends the run inside this call, which leaves no event: nothing may stand between it and the
            // end of the entry call, where a replay raises it.
            List<Action>? deferred = passing is null || ag.BudgetsUsed ? rec.Deferred : null;
            if (top)
            {
                rec.TaskStarted = false;
                rec.Deferred = null;
                rec.Deferring = false;
                rec.InHostFn = false;
                rec.HostFnNotRerun = false;
                rec.ForceOpaque = false;
                rec.LastCallbackError = null;
                rec.Dirty = null;
            }
            else
            {
                rec.TaskStarted = previousTask;
                rec.Deferred = previousDeferred;
                rec.Deferring = previousDeferring;
                rec.InHostFn = previousDirect;
                rec.HostFnNotRerun = previousNotRerun;
                rec.ForceOpaque = previousOpaque;
                rec.LastCallbackError = previousError;
                rec.Dirty = previousDirty;
            }

            if (deferred is not null)
            {
                foreach (Action write in deferred)
                {
                    rec.Emit(write);
                }
            }
        }
    }

    // A function that caught a limit of the run and went on: without budgets a replay does not run it, and ends at the cut.
    private static void MarkSwallowedCut(Agent ag, Recorder rec, Site site)
    {
        if (rec.CutHere && !ag.BudgetsUsed)
        {
            rec.Log.MarkNotReplayable("a host function went on after a limit of the run had ended a call it made");
        }
    }

    // Marks the log. Returns false, so an exception filter can use it and let the exception pass.
    private static bool Unrepeatable(Recorder rec)
    {
        rec.Log.MarkNotReplayable("a host function was ended by its stop token after work in the engine that a replay cannot repeat");
        return false;
    }

    private static LimitKind KindOf(int cause) => cause switch
    {
        StopCause.WallClock => LimitKind.WallClock,
        StopCause.Cancel => LimitKind.Cancelled,
        _ => LimitKind.Terminated,
    };

    // A token the host function watched has fired: script does not see what the function did, and the run ends here. The log gets
    // this in place of the call's result, so a replay ends at the same call without running the function.
    private static JsLimitException Stop(Agent ag, Recorder rec, Site site, int cause, double limitMs)
    {
        rec.FlushDirty();

        // A budget the function opened, or an operation of its own that a limit cut short, only happens again if the function runs
        // again, and there its token would not fire. So does a task that an inner call finished, which is dropped here.
        if (rec.ForceOpaque || rec.CutShort || (rec.Deferred is not null && rec.NextCallId > rec.CurrentCall + 1))
        {
            Unrepeatable(rec);
        }

        rec.Deferred = null;
        rec.LiveStopped |= site.Live;
        (rec.StoppedCalls ??= []).Add(rec.CurrentCall);
        if (rec.Log.IsReplayable)
        {
            rec.Log.Tag(LogTag.HostStop);
            rec.Log.Varint((ulong)cause);
            if (cause == StopCause.WallClock)
            {
                rec.Log.Double(limitMs);
            }
        }

        return ag.Halt(cause, limitMs);
    }

    private static JsValue Replay(Recorder rec, HostFunction fn, Site site, JsValue t, ReadOnlySpan<JsValue> a)
    {
        string member = site.Member;
        rec.RegisterKnown(t, a);
        long callId = rec.NextCallId++;
        if (rec.HostCallRunsAgain(site.Live))
        {
            return RunAgain(rec, fn, member, t, a, callId, site.Live);
        }

        // Operations the host made on script objects, and its charges to the budget, come before the host call's own entry. They run here, in order, because the host
        // function itself is not executed; each may call further host functions, which read their own events.
        JsException? lastThrown = null;
        while (rec.Reader!.Peek is LogTag.Callback or LogTag.HostCharge or LogTag.Cut or LogTag.DeferredMade)
        {
            if (rec.Reader.Peek == LogTag.Cut)
            {
                // Only one made as the function was about to call in can stand here.
                Agent.Current.ReplayCut(rec.Reader, CutAt.HostCall, 0);
                break;
            }

            if (rec.Reader.Peek == LogTag.DeferredMade)
            {
                rec.Engine!.ReplayDeferredMade(rec.Reader);
                continue;
            }

            if (rec.Reader.Peek == LogTag.HostCharge)
            {
                rec.Engine!.ReplayCharge(rec.Reader);
                continue;
            }

            rec.Reader.Tag();
            lastThrown = rec.RunNestedOp();
        }

        if (rec.Reader.HasMore && rec.Reader.Peek == LogTag.HostStop)
        {
            rec.Reader.Tag();
            int cause = (int)rec.Reader.Varint();
            throw Agent.Current.Halt(cause, cause == StopCause.WallClock ? rec.Reader.Double() : 0);
        }

        // A limit reached inside the host function, by what the engine did for it, left no event of the call.
        if (rec.Reader.TryPeekEntryFailure() is { } failure && Agent.LimitKindOf(failure) is { } limit)
        {
            throw Agent.Current.LimitReachedInHostCall(limit, failure);
        }

        LogReader r = rec.Expect(LogTag.HostCall);
        string recorded = r.Member();
        if (recorded != member)
        {
            rec.Divergence ??= "the script called host function '" + member + "' where the recorded run called '" + recorded + "'";
            throw new ReplayDivergedException(rec.Divergence);
        }

        // An error the function threw is made outside the diagnostics below, so that it is charged as the one the function made.
        if (r.Next() == Recorder.ThrownErrorOutcome)
        {
            throw new JsException(JsValue.FromObject(rec.ReadThrownError(r)));
        }

        r.SeekTo(r.Pos - 1);

        // What the call costs the script is charged below from the value, exactly as the recording charged what the host function
        // returned.
        bool opaque = false;
        long taskId = -1;
        JsValue v = rec.ReadAnswer(r, member, out opaque, out taskId, null, lastThrown);
        if (opaque)
        {
            throw rec.Diverged("a host result the log carries", LogTag.HostCall);
        }

        if (taskId >= 0)
        {
            PromiseObject p = Promises.NewPromise(Agent.Current.Realm);
            rec.PendingTasks[taskId] = p;
            rec.PendingSites[taskId] = (member, Agent.Current.CaptureFrames(10));
            rec.Register(JsValue.FromObject(p));
            rec.SettleReady();
            return JsValue.FromObject(p);
        }

        ValueCodec.Charge(Agent.Current, v);
        rec.Register(v);
        return v;
    }

    /// <summary>
    /// The recorded call returned something the log cannot carry (a function, a host object) or used objects it cannot name, so the host
    /// function runs again. Its own calls into the engine are matched with the events the recording wrote for them and done for real.
    /// </summary>
    private static JsValue RunAgain(Recorder rec, HostFunction fn, string member, JsValue t, ReadOnlySpan<JsValue> a, long callId, bool live)
    {
        long previous = rec.CurrentCall;
        bool previousTask = rec.TaskStarted;
        rec.CurrentCall = callId;
        rec.TaskStarted = false;
        rec.LiveDepth++;
        List<JsObject>? previousDirty = rec.Dirty;
        rec.Dirty = null;
        bool previousNotRerun = rec.HostFnNotRerun;
        rec.HostFnNotRerun = !live; // allocations are charged as the recording charged them
        JsValue v = default;
        Exception? failure = null;
        bool started;
        try
        {
            v = fn(t, a);
        }
        catch (JsException je)
        {
            failure = je;
        }
        catch (JsLimitException le) when (Agent.Current.BudgetsUsed && !TraceState.IsBudget(le))
        {
            failure = le;
        }
        catch (Exception e) when (e is not (JsLimitException or JsInternalException or OperationCanceledException or ReplayDivergedException))
        {
            failure = HostErrors.FromException(e, member);
        }
        finally
        {
            rec.LiveDepth--;
            started = rec.TaskStarted;
            rec.CurrentCall = previous;
            rec.TaskStarted = previousTask;
            rec.HostFnNotRerun = previousNotRerun;
        }

        // The writes the function made through spans were logged before its entry; match them.
        rec.FlushDirty();
        rec.Dirty = previousDirty;

        LogReader r = rec.Expect(LogTag.HostCall);
        string recorded = r.Member();
        if (recorded != member)
        {
            rec.Divergence ??= "the script called host function '" + member + "' where the recorded run called '" + recorded + "'";
            throw new ReplayDivergedException(rec.Divergence);
        }

        byte outcome = r.Next();
        if (outcome is 4 or 6)
        {
            r.Varint();
        }
        else if (live && outcome is 0 or 1 or 2 or 5 or 7 or 8 or Recorder.ThrownErrorOutcome)
        {
            // The recorded answer is not used: the run just made is the answer. Skip its bytes.
            r.SeekTo(r.Pos - 1);
            r.SkipOutcomeBytes();
        }
        else if (outcome != 3)
        {
            throw rec.Diverged("a host function that runs again", LogTag.HostCall);
        }

        if (failure is not null)
        {
            // The recording numbered the error it wrote, so the one this run threw takes the same number.
            if (outcome == Recorder.ThrownErrorOutcome && failure is JsException { Value.Ref: JsObject thrown })
            {
                rec.Number(thrown);
            }

            // A task that was done when the function got it is settled right after the call in the log, also when the call failed.
            if (started)
            {
                rec.SettleReady();
            }

            throw failure;
        }

        // As the recording did: a string it could write to the log, it handed to script as one plain string.
        if (v.Ref is Rope parts)
        {
            v = JsValue.FromString(parts.Peek());
        }

        if (!started)
        {
            ValueCodec.Charge(Agent.Current, v);
        }

        rec.Register(v);
        if (started)
        {
            rec.SettleReady();
        }

        return v;
    }
}
