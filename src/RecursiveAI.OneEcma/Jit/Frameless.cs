using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace RecursiveAI.OneEcma;

// SCRIPT CALLS WITHOUT A HEAP FRAME.
//
// A function that compiles and that uses nothing which needs a Frame (Analysis.FreeArity: no shared instruction but those with a
// helper that takes values, FramelessOps.cs; at most 12 parameters) is translated a second time once it has gone on being called (CodeCache: compiling in two steps), to
//
//     JsValue js_name(object unused, Agent ag, ScriptFunction fn, JsValue self, JsValue a0, ... JsValue aN-1)      FreeCodeN
//
// kept in FunctionCode.Free. Its parameters and `this` are .NET arguments, its locals and operands .NET locals as in the form with a
// frame, its environment is a local that starts at fn.Env. What is left of the frame is the activation record Act: function, receiver
// and position, one object per depth, made once and used again, in Agent.Acts at the index CallDepth. A Frame remembers the depth it
// runs at (Frame.Depth), so a walk of the activations finds the frameless ones between two frames: Agent.CaptureFrames,
// ScriptFunction.LegacyCaller, Agent.Here. Agent.Frame stays the innermost activation that has a frame.
//
// A function with a rest parameter, and one that does nothing with `arguments` but read its length and elements and writes none of its
// parameters, takes the arguments as a span, however many the call passes:
//
//     JsValue js_name(object unused, Agent ag, ScriptFunction fn, JsValue self, ReadOnlySpan<JsValue> args)                 FreeCodeV
//
// The caller puts them in a span on its .NET stack (FreeSpanN), or passes the part of the array that has them already; they stay as they
// are until the call returns, so an element is a read from the span. In a sloppy function an element is the parameter while there is
// one for it: such a read goes to the parameter's slot, which a closure may have written. The object itself is made only when a read needs
// one (an index out of range, a key that is no number) and is then kept in the record (Act.Arguments) for the reads that follow, as
// Frame.ArgsObject is. A frame made on the way out gets the arguments and that object (FreeExitSpan, FreeNoRoomSpan).
//
// The calls, by who calls whom:
//
//    compiled (either form) -> frameless      compiled into the caller (FreeSiteN, FramedSiteN): is the callee a ScriptFunction whose Free is a
//                                             FreeCode of this argument count, in the current realm? Then the delegate, with the
//                                             operands as they are. No spill, no Exit. Other argument counts: FreeAdapted.
//    compiled, the plain form -> frameless    Jit.PlainCall: FreeAdapted, with the operands in the caller's frame
//    frameless -> anything else               FreeCallN: the arguments go into a span on the .NET stack.
//        built-in, bound function, proxy      NativeFunction.Call / JsObject.Call with the span
//        script function that has no Free     FreeToFramed: a nested entry of the engine with a Frame of its own, like
//        or is not compiled yet               Vm.CallFunction but not counted as a call from a built-in and with nothing to restore
//    built-in, proxy trap -> frameless        Vm.CallFree, from Vm.CallFunction: what that saves and restores, without the frame
//    interpreter -> script                    with a Frame
//
// A try statement is a .NET exception block for JsException in the function's IL (Translator.FreeTry): entering and leaving it costs
// nothing, and a throw in the same function under it is a jump. A throw from further up arrives as a .NET exception, which is far dearer
// than the frame-by-frame unwinding of the interpreter, so a function that such exceptions pass often gets its frames back (Unwound).
// Inside the block the IL may not branch out or return: Translator.FreeRet and Leave do both.
//
// A frameless function charges the step and tests the depth in its prologue (FreeCharge), before its record is on top, so a limit
// stops the run with the same activations as a call with a frame.
//
// When the host stack runs short, frameless code leaves to the interpreter as compiled code with a frame does, and the script goes
// on to MaxCallDepth on any thread:
//   1. The callee that finds no room (FreeRoom in its prologue; FreeToFramed for a callee with a frame) gets its frame, made ready to
//      start, which becomes the running one, and Exit is returned. Agent.Short says that the frameless callers are to get frames too
//      (also when a frameless method leaves at an instruction, Deopt.cs).
//   2. A frameless caller that gets Exit back makes its own frame: FreeExit from its record, its environment and `this` context, then
//      its operands below the call and its locals, as the exit of the framed form leaves them. It links the frame above to it
//      (Agent.Orphan is the frame still without a caller) and returns Exit.
//      A call inside a try statement leaves its .NET block (Leave) and the frame gets the handlers in place there (FreeExitHandler).
//   3. A framed caller links the last of them to itself (Adopt) and exits as before. FreeToFramed turns the entry it made into a plain
//      call and passes Exit on, also out of an interpreter loop it started, so that the loop which takes over is one that a built-in or
//      the host started, with all the stack of the compiled calls given back. CallFree is such a border: it runs the loop itself.
// None of this is a question the record log numbers (Agent.HasStack): leaving for the interpreter changes nothing a script can see.
// The numbered question is asked where a built-in calls back into script, in Vm.CallFunction, before it comes here.
//
// The bill: a call is billed for a frame exactly when a call with a frame would be billed for a new one. FunctionCode.Bank counts
// the frames the free list would then hold; every call takes one (FreeCharge, Frame.Obtain) and every return gives one back
// (FreeLeave, Frame.Recycle), whether a frame is there or not. What a frame pool holds in fact (FreeCount) does not decide the bill.

/// <summary>What a stack trace, a throw site and a limit report need of a call that has no frame.</summary>
internal sealed class Act
{
    internal ScriptFunction? Func;
    internal JsValue This;
    internal int Pc;

    /// <summary>Its index in <see cref="Agent.Acts"/>: the call depth of the activations it stands for.</summary>
    internal readonly int Depth;

    internal Act(int depth) => Depth = depth;

    /// <summary>The arguments object of a call that reads its arguments from a span, once a read has needed one; reset by <see cref="Vm.Jit.FreeArguments"/>.</summary>
    internal JsArguments? Arguments;

    /// <summary>The built-in that made this call, with its receiver, as <see cref="Frame.NativeCaller"/>; null for a call from script.</summary>
    internal NativeFunction? NativeCaller;
    internal JsValue NativeCallerThis;
    internal bool NativeCallerNew;

    internal StackFrameInfo ToInfo() => Frame.InfoOf(Func!.Code, Func, Func.Realm, This, Pc, false, false);
}

internal sealed partial class Agent
{
    /// <summary>The records of frameless activations by call depth. An entry a frame's depth points at is not used.</summary>
    internal Act[] Acts = [];

    /// <summary>The depth from which a frameless call must look closer: the call-depth limit, or the end of <see cref="Acts"/>.</summary>
    internal int FreeDepth;

    /// <summary>The address below which a frameless call must ask for host stack; the highest there is until it has asked once.</summary>
    internal nuint StackStop = nuint.MaxValue;

    /// <summary>Levels between two looks at the host stack, and what one level may take for that to be enough.</summary>
    internal const int FreeStride = 8;

    internal const int FreeFrameBytes = 16 << 10;

    internal const int FreeMargin = FrameMargin + (FreeStride * FreeFrameBytes);

    /// <summary>Which depths look at the host stack: every eighth, or every one while less than <see cref="FreeMargin"/> is left.</summary>
    internal int FreeMask = FreeStride - 1;

    /// <summary>Compiled code has returned Exit because the host stack is short: loops that compiled code started return too.</summary>
    internal bool Short;

    /// <summary>While frameless activations get their frames: the last one made, whose caller is still to be linked.</summary>
    internal Frame? Orphan;

    /// <summary>The engine is entered, perhaps on another thread, perhaps with other limits.</summary>
    internal void ResetFreeRoom()
    {
        FreeDepth = 0;
        StackStop = nuint.MaxValue;
        FreeMask = FreeStride - 1;
        Short = false;
        Orphan = null;
    }

    /// <summary>
    /// Records above <paramref name="depth"/> let go of their function and receiver: no call runs there. Done when the outermost call returns
    /// (0) and at every refill of the step counter, so a record keeps an object alive for at most 4,096 steps after its call. Clearing
    /// at each return would cost the next call at that depth two write barriers. None beyond <see cref="FreeDepth"/> was used.
    /// </summary>
    internal void ForgetActs(int depth)
    {
        for (int i = Math.Min(FreeDepth, Acts.Length - 1); i > depth; i--)
        {
            Acts[i].Func = null;
            Acts[i].This = default;
            Acts[i].Arguments = null;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal void FreeDeeper()
    {
        if (CallDepth >= Limits.MaxCallDepth)
        {
            throw Errors.Range("Maximum call stack size exceeded");
        }

        int have = Acts.Length;
        if (CallDepth + 1 >= have)
        {
            Array.Resize(ref Acts, Math.Max(256, (CallDepth + 1) * 2));
            for (int i = have; i < Acts.Length; i++)
            {
                Acts[i] = new Act(i);
            }
        }

        // Grows as it is used, so that it also bounds what ForgetActs has to look at.
        FreeDepth = Math.Min(Math.Min(Limits.MaxCallDepth, Acts.Length - 1), Math.Max(16, (CallDepth + 1) * 2));
    }

    /// <summary>Whether <paramref name="code"/> can run compiled here. Near the end of the stack this is asked on every call.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal bool FreeHostRoom(FunctionCode code)
    {
        if (HasHostRoom(FreeMargin))
        {
            int reserve = Reserve((nint)(t_top - t_low));
            StackStop = reserve == 0 ? nuint.MaxValue : t_low + (nuint)(reserve + FreeMargin);
            FreeMask = FreeStride - 1;
            return true;
        }

        FreeMask = 0;
        return HasHostRoom(CompiledMargin(code));
    }

    /// <summary>No finished frame of <paramref name="code"/> is banked: a call with a frame would make one here.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal void FreeBill(FunctionCode code)
    {
        code.Bank = 0;
        Alloc(Frame.Bill(code));
        if (!code.Tracked)
        {
            Track(code);
        }
    }

    /// <summary>Where the running activation is.</summary>
    internal ThrowPoint Here() => Here(Frame);

    /// <summary>The same when <paramref name="top"/> is the last frame that runs: the frameless call at the current depth, or that frame.</summary>
    internal ThrowPoint Here(Frame? top) => top is { } f && CallDepth > f.Depth ? new ThrowPoint(Acts[CallDepth].Func!.Code, Acts[CallDepth].Pc) : ThrowPoint.At(top);

    /// <summary>The file name of code made from text by the running activation (<see cref="Frame.EvalOrigin()"/>).</summary>
    internal string? EvalOrigin() => Frame is { } f && CallDepth > f.Depth ? Frame.EvalOrigin(Acts[CallDepth].ToInfo()) : Frame?.EvalOrigin();
}

internal static partial class Vm
{
    /// <summary>
    /// A throw has reached a frame: the frameless calls above it are gone. The exception keeps where it was thrown when that was in one
    /// of them, and the depth is again that of the frame.
    /// </summary>
    private static void Settle(Agent ag, JsException e)
    {
        if (ag.Frame is { } f && ag.CallDepth > f.Depth)
        {
            Unwound(ag, e, f.Depth);
            if (e.Site.IsNone)
            {
                e.Site = ag.Here();
            }

            ag.CallDepth = f.Depth;
        }
    }

    /// <summary>
    /// How often a function may be left or resumed by a script throw before it gets frames again: a throw between framed activations unwinds
    /// in the interpreter and makes no .NET exception, which costs some 2 microseconds more.
    /// </summary>
    internal const int MaxFreeThrows = 200;

    /// <summary>
    /// An exception has passed the frameless activations above <paramref name="floor"/>: counts it for each function on the way (one that
    /// calls itself once), and takes the frameless form of those that reach the limit. All of them, the thrower, the catcher and what is
    /// between, since one frameless activation on the way is enough to need the .NET exception. An error the engine raised is a .NET
    /// exception with frames too, and costs more with them, so it does not count.
    /// </summary>
    private static void Unwound(Agent ag, JsException e, int floor)
    {
        if (!e.ByFrameless)
        {
            return;
        }

        const int Look = 64;
        floor = Math.Max(floor, Math.Max(ag.CallDepth - Look, ag.Frame?.Depth ?? 0));
        FunctionCode? above = null;
        for (int d = ag.CallDepth; d > floor; d--)
        {
            FunctionCode code = ag.Acts[d].Func!.Code;
            if (!ReferenceEquals(code, above) && ++code.FreeThrows > MaxFreeThrows)
            {
                code.Free = null;
            }

            above = code;
        }
    }

    /// <summary>
    /// Compiled code was called with a frame. When that has happened <see cref="Agent.HotThreshold"/> times it is asked for its frameless
    /// form, once: a second method for the runtime to compile, which only code that goes on being called earns back.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void WantFree(Agent ag, FunctionCode code)
    {
        if (code.FramedCalls < ag.HotThreshold)
        {
            code.FramedCalls++;
            return;
        }

        if (!RoomToCompile(ag, code))
        {
            return;
        }

        code.FramedCalls = 0;
        if (RuntimeFeature.IsDynamicCodeSupported)
        {
            RecursiveAI.OneEcma.Jit.CodeCache.RequestFurther(code, direct: false, ag.CompileInBackground);
        }
    }

    /// <summary>
    /// A further form is asked for in the middle of a call, at whatever depth the script is. Compiled in the background that costs the
    /// script's thread nothing; compiled on that thread (a test's setting) the runtime's compiler and the first call of the new method
    /// take stack there, the method's frame and more for code with many call sites. Without that much to spare the form waits for a
    /// later call.
    /// </summary>
    private static bool RoomToCompile(Agent ag, FunctionCode code) => ag.CompileInBackground || ag.HasHostRoom(4 * Agent.CompiledMargin(code));

    /// <summary>
    /// A call site of the plain form of <paramref name="code"/> called a frameless function. When that has happened
    /// <see cref="Agent.HotThreshold"/> times the code is asked for the form that calls such functions directly, once.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void WantDirect(Agent ag, FunctionCode code)
    {
        if (code.AdaptedCalls < ag.HotThreshold)
        {
            code.AdaptedCalls++;
            return;
        }

        if (!RoomToCompile(ag, code))
        {
            return;
        }

        code.AdaptedCalls = 0;
        if (RuntimeFeature.IsDynamicCodeSupported)
        {
            RecursiveAI.OneEcma.Jit.CodeCache.RequestFurther(code, direct: true, ag.CompileInBackground);
        }
    }

    /// <summary>
    /// An exception is leaving a frameless callee of a built-in (<see cref="CallFree"/>) while the depth is still that of the throw: it
    /// keeps where it was thrown, which the unwinding of a callee with a frame would have noted.
    /// </summary>
    private static void Mark(Agent ag, JsException e)
    {
        // Through a built-in a throw is a .NET exception whether or not its caller and its callback have frames.
        e.ByFrameless = false;
        if (e.Site.IsNone)
        {
            // A frame made current for a call that the depth limit then refused never ran: the site is the activation below it, the call
            // of the built-in. CallFunction and RunEntry put their caller's frame back before the exception gets here; this is for any
            // way out that does not.
            e.Site = ag.Frame is { } f && f.Depth > ag.CallDepth ? ag.Here(f.Caller) : ag.Here();
        }
    }

    /// <summary>
    /// <see cref="CallFunction"/> for a function with a frameless form, below the depth limit and inside a running script. A call from
    /// .NET code is charged no step, and the callee's prologue charges one, so the step is given back first; what the prologue would
    /// bill is billed before the built-in that calls is set aside.
    /// </summary>
    private static JsValue CallFree(Agent ag, ScriptFunction fn, JsValue thisValue, ReadOnlySpan<JsValue> args)
    {
        Frame? savedFrame = ag.Frame;
        int savedDepth = ag.CallDepth;
        int savedNesting = ag.Nesting;
        int savedNativeDepth = ag.NativeDepth;
        Realm savedRealm = ag.Realm;
        NativeFunction? savedNative = ag.CurrentNative;
        JsValue savedNativeThis = ag.CurrentNativeThis;
        bool savedNativeNew = ag.CurrentNativeNew;
        if (savedDepth >= ag.FreeDepth)
        {
            ag.FreeDeeper();
        }

        // What the callee's prologue bills before its record is on top is billed here, while the built-in is still the one that runs:
        // a limit met by the bill names the built-in first, as for a callee with a frame, which CallFunction prepares before it takes
        // the built-in away. That is the frame a call would make new, which FreeCharge then finds in the bank, and the flattening of
        // a string that a sloppy function gets as `this`.
        FunctionCode code = fn.Code;
        if (code.Bank <= 0)
        {
            ag.FreeBill(code);
            code.Bank = 1;
        }

        if (thisValue.Ref is Rope && !code.Strict && code.Kind != FunctionKind.Arrow)
        {
            thisValue = Jit.FreeSloppyThis(fn, thisValue);
        }

        Act act = ag.Acts[savedDepth + 1];
        if (savedNative is not null)
        {
            act.NativeCaller = savedNative;
            act.NativeCallerThis = savedNativeThis;
            act.NativeCallerNew = savedNativeNew;
            ag.CurrentNative = null;
        }

        ag.NativeDepth++;
        Profiling.HostEnter(ag, null);
        ag.Fuel++;
        ExceptionDispatchInfo held;
        try
        {
            JsValue result = Jit.FreeAdapted(ag, fn, thisValue, args);
            return Jit.IsExit(result) ? GoOn(ag, savedFrame, savedNative, savedNativeThis, savedNativeNew) : result;
        }
        catch (Exception e)
        {
            if (e is JsException thrown)
            {
                Mark(ag, thrown);
            }

            held = Unwind.Hold(e);
        }
        finally
        {
            if (savedNative is not null)
            {
                act.NativeCaller = null;
                act.NativeCallerThis = default;
                ag.CurrentNative = savedNative;
                ag.CurrentNativeThis = savedNativeThis;
            }

            ag.CurrentNativeNew = savedNativeNew;
            ag.NativeDepth = savedNativeDepth;
            Profiling.HostLeave(ag);
            if (!ReferenceEquals(ag.Frame, savedFrame))
            {
                ag.Frame = savedFrame;
            }

            ag.CallDepth = savedDepth;
            ag.RestoreNesting(savedNesting);
            SetRealm(ag, savedRealm);
        }

        // Thrown again from here, as CallFunction does: see Unwind.
        held.Throw();
        return default;
    }

    /// <summary>
    /// A frameless callee of a built-in left compiled code: the interpreter goes on here, as for an entry frame whose compiled code left
    /// (<see cref="RunCompiledChecked"/>).
    /// </summary>
    private static JsValue GoOn(Agent ag, Frame? caller, NativeFunction? native, JsValue nativeThis, bool nativeNew)
    {
        Frame f = ag.Orphan!;
        ag.Orphan = null;
        Profiling.ExitToLoop(f);
        f.IsEntry = true;
        f.Caller = caller;
        f.NativeCaller = native;
        f.NativeCallerThis = nativeThis;
        f.NativeCallerNew = nativeNew;
        f.HandoverFrame = ag.Frame;
        f.State = FrameState.HandedOver;
        ag.CallDepth--;
        JsValue result = Run(ag, f);
        f.IsEntry = false;
        Frame.Recycle(f);
        return result;
    }

    internal static partial class Jit
    {
        // ---- leaving for the interpreter ----

        /// <summary>
        /// The frame of a call that found no host stack to run on, ready to start, as <see cref="PrepareFrame"/> makes it: what the call costs
        /// has been charged, and <paramref name="self"/> is bound. It becomes the running frame. Returns where its arguments go.
        /// </summary>
        internal static JsValue[] FreeNoRoom(Agent ag, ScriptFunction fn, JsValue self, int arity)
        {
            Frame f = FreeFrame(fn, self);
            JsValue[] own = FreeArgs(f, arity);
            f.Depth = ++ag.CallDepth;
            ag.Frame = f;
            ag.Orphan = f;
            ag.Short = true;
            Profiling.FreeFramed(f);
            return own;
        }

        /// <summary>
        /// The frame of a frameless activation whose callee returned Exit, at its call, and the frame above linked to it. Returns its stack,
        /// where the operands below the call and the locals go.
        /// </summary>
        internal static JsValue[] FreeExit(Agent ag, Act act, Env? env, ThisContext? context, int sp)
        {
            Frame above = ag.Orphan!;
            Frame f = FreeFrame(act.Func!, act.This);
            f.Env = env ?? f.Env;
            f.Context = context ?? f.Context;
            f.Pc = act.Pc;
            f.Sp = sp;
            f.Depth = above.Depth - 1;
            above.Caller = f;
            ag.Orphan = f;
            Profiling.ExitAt(f, above);
            return f.Stack;
        }

        /// <summary>
        /// A handler in place at the call, for the frame <see cref="FreeExit"/> just made (the outermost first): what <see cref="TryEnter"/> would
        /// have noted in it. <paramref name="env"/> is null when the function makes no scopes.
        /// </summary>
        internal static void FreeExitHandler(Agent ag, int pc, int sp, Env? env)
        {
            Frame f = ag.Orphan!;
            (f.Handlers ??= new List<Handler>(2)).Add(new Handler { Pc = pc, Sp = sp, Env = env ?? f.Env });
        }

        /// <summary>The same function's arguments, when it may still read one after a call.</summary>
        internal static JsValue[] FreeExitArgs(Agent ag, int arity) => FreeArgs(ag.Orphan!, arity);

        private static JsValue[] FreeArgs(Frame f, int arity)
        {
            JsValue[] own = f.OwnArgs is { } kept && kept.Length >= arity ? kept : f.OwnArgs = new JsValue[arity];
            f.ArgArr = own;
            f.ArgCount = arity;
            return own;
        }

        /// <summary><see cref="FreeNoRoom"/> for a function that takes its arguments as a span: the frame gets them all.</summary>
        internal static void FreeNoRoomSpan(Agent ag, ScriptFunction fn, JsValue self, ReadOnlySpan<JsValue> args) =>
            args.CopyTo(FreeNoRoom(ag, fn, self, args.Length));

        /// <summary>
        /// What <see cref="FreeExit"/> leaves out for such a function: the arguments, the object made of them if there is one, and the
        /// environment of the parameters they are mapped to (null when they are not).
        /// </summary>
        internal static void FreeExitSpan(Agent ag, Act act, ReadOnlySpan<JsValue> args, Env? parameters)
        {
            args.CopyTo(FreeExitArgs(ag, args.Length));
            ag.Orphan!.ArgsObject = act.Arguments;
            ag.Orphan.ArgsEnv = parameters;
        }

        private static Frame FreeFrame(ScriptFunction fn, JsValue self)
        {
            Frame f = Frame.Take(fn.Code, fn.Realm);
            f.Func = fn;
            f.Env = fn.Env;
            f.NewTarget = null;
            if (fn.Code.Kind == FunctionKind.Arrow)
            {
                f.Context = fn.OuterThis ?? (ThisContext)f;
                f.This = default;
                f.CallReceiver = self;
            }
            else
            {
                f.This = self;
            }

            return f;
        }

        /// <summary>At the exit of compiled code with a frame: the frames made above it, if any, were called from it.</summary>
        internal static void Adopt(Agent ag, Frame f)
        {
            if (ag.Orphan is { } above)
            {
                above.Caller = f;
                ag.Orphan = null;
                Profiling.ExitAt(f, above);
            }
        }

        // ---- entering and leaving ----

        /// <summary>First in the prologue: the step, the depth, and the frame a call would take, which is billed when it would be a new one.</summary>
        [MethodImpl(Inline)]
        internal static void FreeCharge(Agent ag, ScriptFunction fn)
        {
            Profiling.FreeCall(fn.Code);
            Fuel(ag);
            if (ag.CallDepth >= ag.FreeDepth)
            {
                ag.FreeDeeper();
            }

            FunctionCode code = fn.Code;
            if (--code.Bank < 0)
            {
                ag.FreeBill(code);
            }

            if (code.OptCountdown != 0 && --code.OptCountdown == 0)
            {
                RecursiveAI.OneEcma.Jit.Opt.Optimizer.Consider(ag, fn);
            }
        }

        /// <summary>Then whether there is host stack to run on; mostly every few levels only.</summary>
        [MethodImpl(Inline)]
        internal static bool FreeRoom(Agent ag, ScriptFunction fn) =>
            (ag.CallDepth & ag.FreeMask) != 0 || StackAddress.Current() >= ag.StackStop || ag.FreeHostRoom(fn.Code);

        /// <summary>The same for a function whose native frame may be large: it looks at the host stack on every call.</summary>
        internal static bool FreeRoomLarge(Agent ag, ScriptFunction fn) => ag.HasCallRoom(Agent.CompiledMargin(fn.Code));

        [MethodImpl(Inline)]
        internal static Act FreeRecord(Agent ag, ScriptFunction fn, JsValue self)
        {
            int d = ag.CallDepth + 1;
            Act a = ag.Acts[d];
            ag.CallDepth = d;

            // The same function mostly runs at the same depth again; testing first saves the write barrier.
            if (!ReferenceEquals(a.Func, fn))
            {
                a.Func = fn;
            }

            if (self.Ref is null)
            {
                JsValue.Copy(ref a.This, self);
            }
            else if (!ReferenceEquals(a.This.Ref, self.Ref))
            {
                a.This = self;
            }

            return a;
        }

        [MethodImpl(Inline)]
        internal static void FreeLeave(Agent ag, FunctionCode code)
        {
            ag.CallDepth--;
            if (code.Bank < Frame.MaxFreePerCode)
            {
                code.Bank++;
            }
        }

        /// <summary>The return of a function that makes scopes. As in <see cref="Frame.Recycle"/>, they are only given back with the frame.</summary>
        internal static void FreeLeaveScopes(Agent ag, FunctionCode code, Env env)
        {
            ag.CallDepth--;
            if (code.Bank < Frame.MaxFreePerCode)
            {
                code.Bank++;
                Env.Release(env);
            }
        }

        // ---- the call site ----

        [MethodImpl(Inline)]
        private static JsValue At(ReadOnlySpan<JsValue> a, int i) => (uint)i < (uint)a.Length ? a[i] : default;

        /// <summary>A call from frameless code that its site did not make directly.</summary>
        private static JsValue FreeCall(Agent ag, JsValue fv, JsValue self, ReadOnlySpan<JsValue> args)
        {
            if (fv.Ref is NativeFunction nfn)
            {
                Fuel(ag);
                if (ReferenceEquals(nfn.Fn, Builtins.CharCodeAt) && args.Length == 1 && args[0].IsNumber && TryCharCode(self.Ref, args[0].Num, out char unit))
                {
                    return JsValue.FromNumber(unit);
                }

                return nfn.Call(ag, self, args);
            }

            if (fv.Ref is ScriptFunction sf)
            {
                if (sf.Code.Free is not null && ReferenceEquals(sf.Realm, ag.Realm))
                {
                    return FreeAdapted(ag, sf, self, args);
                }

                return FreeToFramed(ag, sf, self, args, null);
            }

            if (fv.Ref is JsObject fo && fo.IsCallable)
            {
                Fuel(ag);
                return fo.Call(self, args);
            }

            throw Errors.NotAFunction(CalleeText(ag));
        }

        /// <summary>The same for more arguments than a call site passes as .NET arguments.</summary>
        internal static JsValue FreeCallMany(Agent ag, JsValue fv, JsValue self, JsValue[] args) => FreeCall(ag, fv, self, args);

        internal static JsValue FreeNewMany(Agent ag, JsValue cv, JsValue[] args) => FreeNew(ag, cv, args);

        /// <summary><c>new</c> from frameless code.</summary>
        private static JsValue FreeNew(Agent ag, JsValue cv, ReadOnlySpan<JsValue> args)
        {
            if (cv.Ref is ScriptFunction sf && sf.IsConstructor)
            {
                return FreeToFramed(ag, sf, default, args, sf);
            }

            if (cv.Ref is JsObject co && co.IsConstructor)
            {
                return co.Construct(args, co);
            }

            throw Errors.Type(CalleeText(ag) + " is not a constructor");
        }

        private static string CalleeText(Agent ag)
        {
            Act a = ag.Acts[ag.CallDepth];
            FunctionCode code = a.Func!.Code;
            return code.NameAt(code.Ops[a.Pc].B);
        }

        /// <summary>
        /// Calls a script function that needs a frame: a nested entry of the engine. A throw leaves nothing to restore here, since whoever
        /// catches it sets the running frame, the depth and the realm.
        /// </summary>
        private static JsValue FreeToFramed(Agent ag, ScriptFunction sf, JsValue self, ReadOnlySpan<JsValue> args, JsObject? newTarget)
        {
            Fuel(ag);
            if (ag.CallDepth >= ag.Limits.MaxCallDepth)
            {
                throw Errors.Range("Maximum call stack size exceeded");
            }

            Realm realm = ag.Realm;
            Frame f = PrepareFrame(ag, sf, self, [], 0, args.Length, newTarget);
            if (!args.IsEmpty)
            {
                JsValue[] own = f.OwnArgs is { } kept && kept.Length >= args.Length ? kept : f.OwnArgs = new JsValue[args.Length];
                args.CopyTo(own);
                f.ArgArr = own;
            }

            // One compare answers for the entry and for the callee's own native frame, unless that may be a large one.
            int margin = Agent.CompiledMargin(f.Code);
            if (margin > Agent.FreeMargin ? !ag.HasHostRoom(margin) : StackAddress.Current() < ag.StackStop && !ag.FreeHostRoom(f.Code))
            {
                f.Depth = ++ag.CallDepth;
                ag.Frame = f;
                SetRealm(ag, f.Realm);
                ag.Orphan = f;
                ag.Short = true;
                return Exit();
            }

            f.IsEntry = true;
            f.Nested = true;
            f.Caller = ag.Frame;
            JsValue result = f.Code.Compiled is { } compiled ? RunCompiledChecked(ag, f, compiled) : Run(ag, f);
            if (IsExit(result))
            {
                // It left for want of stack, from its compiled code or from the loop: from here on it is a plain call, in the frame at the
                // bottom, which a tail call may have replaced.
                f.Nested = false;
                if (f.State == FrameState.Completed)
                {
                    for (f = ag.Frame!; !f.IsEntry; f = f.Caller!)
                    {
                    }
                }

                f.IsEntry = false;
                f.Caller = null;
                ag.Orphan = f;
                return result;
            }

            f.IsEntry = false;
            f.Nested = false;
            if (f.Replacement is { } last)
            {
                // A tail call took the frame's place. The frame that returned is the finished one, and the one it replaced is not used
                // again: what the loop does between two script frames, so that the next calls are billed the same frames.
                f.Replacement = null;
                last.IsEntry = false;
                f = last;
            }

            Frame.Recycle(f);
            SetRealm(ag, realm);
            return result;
        }

        // ---- what a frame was asked for ----

        /// <summary><c>this</c> of a sloppy function (10.2.1.2 OrdinaryCallBindThis).</summary>
        [MethodImpl(Inline)]
        internal static JsValue FreeSloppyThis(ScriptFunction fn, JsValue self) => self.Ref is JsObject ? self : FreeSloppyThisSlow(fn, self);

        private static JsValue FreeSloppyThisSlow(ScriptFunction fn, JsValue self) =>
            self.IsNullish ? JsValue.FromObject(fn.Realm.GlobalThis) : self.IsObject ? self : JsValue.FromObject(Ops.ToObject(self));

        /// <summary>The same for one that never reads it: only the flattening of a string for its wrapper is billed.</summary>
        [MethodImpl(Inline)]
        internal static JsValue FreeSloppyUnread(ScriptFunction fn, JsValue self) => self.Ref is Rope ? FreeSloppyThisSlow(fn, self) : self;

        /// <summary><c>this</c> of an arrow function.</summary>
        internal static JsValue FreeOuterThis(ScriptFunction fn)
        {
            JsValue t = fn.OuterThis is { } outer ? outer.This : default;
            if (t.IsTdz)
            {
                throw Errors.Reference("Must call super constructor in derived class before accessing 'this' or returning from derived constructor");
            }

            return t;
        }

        internal static JsValue FreeLoadSlot(Env e, int hops, int slot) => SlotRef(e, hops, slot);

        internal static JsValue FreeLoadSlotChecked(Env e, int hops, int slot)
        {
            for (; hops > 0; hops--)
            {
                e = e.Parent!;
            }

            JsValue v = e.Slots[slot];
            if (v.IsTdz)
            {
                Uninitialized(e.Info!.Names[slot]);
            }

            return v;
        }

        [MethodImpl(Inline)]
        internal static void FreeStoreSlot(Env e, int hops, int slot, JsValue v) => JsValue.Copy(ref SlotRef(e, hops, slot), v);

        internal static void FreeStoreSlotChecked(Env e, int hops, int slot, JsValue v)
        {
            for (; hops > 0; hops--)
            {
                e = e.Parent!;
            }

            if (e.Slots[slot].IsTdz)
            {
                Uninitialized(e.Info!.Names[slot]);
            }

            JsValue.Copy(ref e.Slots[slot], v);
        }

        internal static JsValue FreeLoadGlobal(ScriptFunction fn, FunctionCode fc, int name, int cache) => Vm.LoadGlobal(fn.Realm, fc.Names[name], fc.Cache(cache));

        internal static void FreeStoreGlobal(ScriptFunction fn, FunctionCode fc, int name, JsValue v, int operand) => Vm.StoreGlobal(fn.Realm, fc.Names[name], v, fc.Cache(operand >> 1), (operand & 1) != 0);

        internal static Env FreePushScope(Env env, FunctionCode fc, int scope) => Env.Obtain(env, fc.Scopes[scope]);

        internal static Env FreePopScope(Env env) => Env.Leave(env)!;

        internal static Env FreeCopyScope(Env env) => env.Copy();

        internal static JsValue FreeNewObject(Agent ag, ScriptFunction fn, int slots)
        {
            ag.Alloc(64);
            return JsValue.FromObject(NewLiteral(fn.Realm, slots));
        }

        internal static JsValue FreeNewConstantArray(Agent ag, ScriptFunction fn, FunctionCode code, int table)
        {
            ag.Alloc(48);
            return JsValue.FromObject(ConstantArray(fn.Realm, code, table));
        }

        internal static JsValue FreeNewArray(Agent ag, ScriptFunction fn, int capacity)
        {
            ag.Alloc(48);
            return JsValue.FromObject(new JsArray(fn.Realm.ArrayPrototype, capacity));
        }

        /// <summary>A closure made without a frame. The arrow functions of one call share the context made for the first of them that reads <c>this</c>.</summary>
        internal static JsValue FreeClosure(ScriptFunction fn, Env env, FunctionCode fc, int i, JsValue self, ref ThisContext? context)
        {
            FunctionCode code = fc.Functions[i];
            ScriptFunction made = NewClosure(fn.Realm, code.Detached ? fn.Env : env, code);
            if (code.UsesOuterThis)
            {
                made.OuterThis = fc.Kind == FunctionKind.Arrow && fn.OuterThis is { } outer ? outer
                    : context ??= new ThisContext { Func = fn, This = fc.Kind == FunctionKind.Arrow ? default : self };
            }

            made.Module = fn.Module;
            return JsValue.FromObject(made);
        }

        internal static JsValue FreeForIn(Agent ag, JsValue o) => new(ForInState.Start(ag, o), 0);

        internal static JsValue FreeDeleteProp(JsValue o, FunctionCode fc, int name, int strict) => JsValue.FromBoolean(DeleteMember(o, new PropertyKey(fc.Names[name]), strict != 0));

        internal static JsValue FreeDeleteElem(JsValue o, JsValue k, int strict) => o.IsNullish
            ? throw Errors.Type("Cannot convert undefined or null to object")
            : JsValue.FromBoolean(DeleteMember(o, Ops.ToPropertyKey(k), strict != 0));

        // ---- arguments read from a span ----
        // The operand is the marker Op.LazyArguments leaves, except where a function declared in a block has taken the name (B.3.2): hence
        // the test of it. The way with the object sets the position itself, so that the reads that need none do not.

        /// <summary><see cref="Op.LazyArguments"/>: bills what <see cref="LazyArguments"/> does, and the call has no object yet.</summary>
        internal static JsValue FreeArguments(Agent ag, Act act, ReadOnlySpan<JsValue> args, Env? env, int mapped)
        {
            if (act.Arguments is not null)
            {
                act.Arguments = null;
            }

            ag.Alloc(ArgumentsBytes(args.Length, mapped != 0));
            if (mapped != 0)
            {
                env?.ChargeAsCaptured();
            }

            return JsValue.LazyArguments;
        }

        [MethodImpl(Inline)]
        internal static JsValue FreeArgumentsLength(JsValue value, ReadOnlySpan<JsValue> args, Act act, int pc) =>
            value.IsLazyArguments && act.Arguments is null ? JsValue.FromNumber(args.Length) : FreeArgumentsLengthSlow(value, act, pc);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static JsValue FreeArgumentsLengthSlow(JsValue value, Act act, int pc)
        {
            act.Pc = pc;
            return Ops.GetV(value.IsLazyArguments ? JsValue.FromObject(act.Arguments!) : value, new PropertyKey("length"));
        }

        /// <summary><see cref="Op.ArgsElem"/> with a number for the key, in a function whose arguments are not mapped.</summary>
        [MethodImpl(Inline)]
        internal static JsValue FreeArgumentAt(JsValue value, double k, ReadOnlySpan<JsValue> args, Act act, int pc)
        {
            int i = double.ConvertToIntegerNative<int>(k);
            return (uint)i < (uint)args.Length && i == k && value.IsLazyArguments && act.Arguments is null
                ? args[i]
                : FreeArgumentSlow(value, JsValue.FromNumber(k), args, act, null, pc);
        }

        [MethodImpl(Inline)]
        internal static JsValue FreeArgument(JsValue value, JsValue k, ReadOnlySpan<JsValue> args, Act act, int pc) =>
            k.IsNumber ? FreeArgumentAt(value, k.Num, args, act, pc) : FreeArgumentSlow(value, k, args, act, null, pc);

        /// <summary>
        /// Every other read, and every one where the arguments are mapped to <paramref name="parameters"/>: <see cref="ArgumentsElement"/>
        /// without a frame.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static JsValue FreeArgumentSlow(JsValue value, JsValue k, ReadOnlySpan<JsValue> args, Act act, Env? parameters, int pc)
        {
            act.Pc = pc;
            if (value.IsLazyArguments)
            {
                int[]? map = act.Func!.Code.LazyArgumentsMap;
                if (act.Arguments is null)
                {
                    if (k.IsNumber)
                    {
                        double d = k.Num;
                        if (d >= 0 && d < args.Length && d == (int)d)
                        {
                            int i = (int)d;
                            return map is not null && i < map.Length && map[i] >= 0 ? parameters!.Slots[map[i]] : args[i];
                        }
                    }

                    // As in MaterializeArguments: a mapped object outlives the call with the environment it reads its elements from.
                    parameters?.MarkCaptured();
                    act.Arguments = NewArguments(act.Func, args, map, parameters);
                }

                value = JsValue.FromObject(act.Arguments);
            }

            return Vm.GetElem(value, k);
        }

        // ---- throwing ----

        internal static JsValue FreeThrow(FunctionCode fc, int pc, JsValue v)
        {
            throw new JsException(v) { Site = new ThrowPoint(fc, pc), ByFrameless = true };
        }

        /// <summary>A throw to a handler of the same function: what the interpreter notes at a throw; the site then jumps to the handler.</summary>
        internal static JsValue FreeThrowHere(Agent ag, FunctionCode fc, int pc, JsValue v)
        {
            ag.Unwinding = new ThrowPoint(fc, pc);
            return v;
        }

        /// <summary>The start of a finally block that a throw runs: the value and where it was thrown, for the end of it.</summary>
        internal static JsValue FreeSaveThrow(Agent ag, JsValue v) => new(new PendingThrow(v, ag.Unwinding));

        internal static JsValue FreeRethrowHere(Agent ag, JsValue v)
        {
            var pending = (PendingThrow)v.Ref!;
            ag.Unwinding = pending.At;
            return pending.Value;
        }

        internal static JsValue FreeRethrow(JsValue v)
        {
            var pending = (PendingThrow)v.Ref!;
            throw new JsException(pending.Value) { Site = pending.At, ByFrameless = true };
        }

        /// <summary>
        /// The catch block of a frameless activation: what <see cref="Catch"/> does for a frame. The running frame is again the innermost one
        /// below this activation, the depth and the realm are this activation's. The caller restores the environment. Returns the thrown value.
        /// </summary>
        internal static JsValue FreeCatch(JsException e, Agent ag, Act act)
        {
            ag.Unwinding = e.Site.IsNone ? ag.Here() : e.Site;
            Unwound(ag, e, act.Depth - 1);
            ag.CurrentNative = null;
            Frame f = ag.Frame!;
            while (f.Depth > act.Depth)
            {
                f.State = FrameState.Completed;
                f = f.Caller!;
            }

            ag.Frame = f;
            ag.CallDepth = act.Depth;
            SetRealm(ag, act.Func!.Realm);
            return e.Value;
        }

        internal static JsValue FreeThrowError(FunctionCode fc, int kind, int text) => throw kind switch
        {
            1 => Errors.Reference(fc.Names[text]),
            2 => Errors.Syntax(fc.Names[text]),
            3 => Errors.Range(fc.Names[text]),
            _ => Errors.Type(fc.Names[text]),
        };

        internal static JsValue FreeThrowConstLocal(JsValue v, FunctionCode fc, int name)
        {
            CheckLocal(v, fc, name);
            throw Errors.Type("Assignment to constant variable.");
        }

        internal static JsValue FreeThrowConst(Env e, int hops, int slot)
        {
            FreeLoadSlotChecked(e, hops, slot);
            throw Errors.Type("Assignment to constant variable.");
        }
    }
}
