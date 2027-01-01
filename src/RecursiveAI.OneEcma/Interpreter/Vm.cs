using System.Runtime.ExceptionServices;
using RecursiveAI.OneEcma.Runtime;
using System.Numerics;
using System.Runtime.CompilerServices;
using RecursiveAI.OneEcma.Syntax;

namespace RecursiveAI.OneEcma;

/// <summary>Hooks the interpreter calls around every operation; the lean run uses the empty implementation, so the call vanishes.</summary>
internal interface ITracer
{
    void OnOp(Frame frame, Instr ins, int pc, JsValue[] st, int sp);
}

internal struct NoTrace : ITracer
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly void OnOp(Frame frame, Instr ins, int pc, JsValue[] st, int sp)
    {
    }
}

/// <summary>The bytecode interpreter: an explicit frame stack, so script call depth is a counter and never host stack.</summary>
internal static partial class Vm
{
    // ---- entry from native code ---------------------------------------------------------------

    /// <summary>[[Call]] / [[Construct]] of a script function from native code.</summary>
    internal static JsValue CallFunction(ScriptFunction fn, JsValue thisValue, ReadOnlySpan<JsValue> args, JsObject? newTarget)
    {
        Agent ag = Agent.Current;
        ag.ThrowIfAsking();
        if (ag.NativeDepth >= ag.Limits.MaxNativeDepth)
        {
            throw ag.Limit(LimitKind.NativeDepth, "Native code re-entered the interpreter more than " + ag.Limits.MaxNativeDepth + " levels deep");
        }

        if (!ag.HasStack())
        {
            throw Agent.StackRanOut();
        }

        // A function with a frameless form runs without a frame here too (Frameless.cs), inside a running script: the stack has been asked
        // for above, where a refusal is recorded. Not above a frame that has stepped down to suspend or return (an await, the promise
        // of an async function being resolved): the records of frameless calls lie above the depth of the frame under them.
        if (newTarget is null && fn.Code.Free is not null && ag.CallDepth < ag.Limits.MaxCallDepth && ag.Trace is null
            && ag.Frame is { } top && top.Depth <= ag.CallDepth && ReferenceEquals(fn.Realm, ag.Realm))
        {
            return CallFree(ag, fn, thisValue, args);
        }

        Frame? savedFrame = ag.Frame;
        int savedDepth = ag.CallDepth;
        int savedNesting = ag.Nesting;
        Realm savedRealm = ag.Realm;
        NativeFunction? savedNative = ag.CurrentNative;
        JsValue savedNativeThis = ag.CurrentNativeThis;
        bool savedNativeNew = ag.CurrentNativeNew;
        ag.NativeDepth++;
        Profiling.HostEnter(ag, null);
        ExceptionDispatchInfo held;
        try
        {
            Frame f;
            if (newTarget is null && !args.IsEmpty)
            {
                // Nothing runs between here and the copy, so the arguments can go into the array the frame keeps for them.
                f = PrepareFrame(ag, fn, thisValue, [], 0, args.Length, null);
                JsValue[] own = f.OwnArgs is { } kept && kept.Length >= args.Length ? kept : f.OwnArgs = new JsValue[args.Length];
                JsValue.CopyInto(args, own);
                f.ArgArr = own;
            }
            else
            {
                // A constructor's field initializers run while its frame is prepared and may change what the arguments were read from.
                JsValue[] arr = args.ToArray();
                f = PrepareFrame(ag, fn, thisValue, arr, 0, arr.Length, newTarget);
            }

            f.IsEntry = true;
            f.Caller = savedFrame;
            f.NativeCaller = savedNative;
            f.NativeCallerThis = savedNativeThis;
            f.NativeCallerNew = savedNativeNew;
            ag.CurrentNative = null;
            JsValue result = ag.Trace is null && f.Code.Compiled is { } compiled ? RunCompiledEntry(ag, f, compiled) : Run(ag, f);

            // A frame that returned normally is finished with, like one a script call returns from.
            f.IsEntry = false;
            if (ag.Trace is null)
            {
                Frame.Recycle(f);
            }
            else
            {
                Frame.NoteRecycled(f);
            }

            return result;
        }
        catch (Exception e)
        {
            held = Unwind.Hold(e);
        }
        finally
        {
            ag.CurrentNative = savedNative;
            ag.CurrentNativeThis = savedNativeThis;
            ag.CurrentNativeNew = savedNativeNew;
            ag.NativeDepth--;
            Profiling.HostLeave(ag);
            ag.Frame = savedFrame;
            ag.CallDepth = savedDepth;
            ag.RestoreNesting(savedNesting);
            ag.Realm = savedRealm;
        }

        // Thrown again from here: see Unwind.
        held.Throw();
        return default;
    }

    /// <summary>
    /// Runs a fresh entry frame whose function is compiled without going through the interpreter loop, whose own frame is large and
    /// cleared on every entry. It does what the loop does around compiled code, and hands over to the loop for everything else: a call
    /// that left compiled code, or an exception.
    /// </summary>
    private static JsValue RunCompiledEntry(Agent ag, Frame f, CompiledCode compiled)
    {
        // The frame's own size counts against the host's reserve, as where the loop enters compiled code; without room it is interpreted.
        // CallFunction has just asked for stack (Agent.HasStack), so the runtime's own check is not asked a second time.
        if (!ag.KeepsReserve(Agent.CompiledMargin(f.Code)))
        {
            Profiling.Exit(f, ProfileExit.NoHostStack);
            return Run(ag, f);
        }

        return RunCompiledChecked(ag, f, compiled);
    }

    /// <summary>The same when the caller has seen to the host stack.</summary>
    private static JsValue RunCompiledChecked(Agent ag, Frame f, CompiledCode compiled)
    {
        ag.Frame = f;
        SetRealm(ag, f.Realm);
        f.Depth = ag.CallDepth + 1;
        if (++ag.CallDepth > ag.Limits.MaxCallDepth)
        {
            ag.CallDepth--;
            throw Errors.Range("Maximum call stack size exceeded");
        }

        JsException? raised = null;
        try
        {
            Profiling.Tier(f, compiled: true);
            JsValue result = compiled(ag, f, 0);
            if (!Jit.IsExit(result))
            {
                ag.CallDepth--;
                ag.Frame = f.Caller;
                return result;
            }

            if (ag.Short && f.Nested)
            {
                return result;
            }
        }
        catch (JsException e)
        {
            // Handled outside the catch block, which would keep the stack of the throw alive below the loop.
            Settle(ag, e);
            raised = e;
        }
        catch (Exception e) when (e is InvalidCastException or IndexOutOfRangeException or NullReferenceException)
        {
            throw Faults.FromInterpreter(e, Where(ag.Frame));
        }

        Profiling.Tier(f, compiled: false);

        // The loop takes over at the frame that is current now; it counts the entry frame's level again.
        f.HandoverFrame = ag.Frame;
        f.HandoverError = raised;
        f.State = FrameState.HandedOver;
        ag.CallDepth--;
        return Run(ag, f);
    }

    /// <summary>Which code and instruction an internal fault was met in, for its message.</summary>
    // Runs while another exception is being handled, so it must not fail itself, whatever state the fault left behind.
    private static string Where(Frame? at)
    {
        if (at?.Code?.Ops is not { } ops)
        {
            return "";
        }

        int pc = Math.Max(0, at.Pc);
        return pc < ops.Length ? " (in " + at.Code.Name + " at op " + ops[pc].Op + ")" : " (in " + at.Code.Name + ")";
    }

    /// <summary>Runs a prepared frame (script, module, eval) to completion from native code.</summary>
    internal static JsValue RunEntry(Agent ag, Frame f)
    {
        if (ag.CapturingJobContext)
        {
            throw Faults.Usage(new InvalidOperationException("The job context hook must not run script."));
        }

        ag.ThrowIfAsking();

        if (ag.NativeDepth >= ag.Limits.MaxNativeDepth)
        {
            throw ag.Limit(LimitKind.NativeDepth, "Native code re-entered the interpreter more than " + ag.Limits.MaxNativeDepth + " levels deep");
        }

        // Generators, async functions and modules re-enter here, and can nest as callbacks do.
        if (!ag.HasStack())
        {
            throw Agent.StackRanOut();
        }

        Frame? savedFrame = ag.Frame;
        int savedDepth = ag.CallDepth;
        int savedNesting = ag.Nesting;
        Realm savedRealm = ag.Realm;
        NativeFunction? savedNative = ag.CurrentNative;
        JsValue savedNativeThis = ag.CurrentNativeThis;
        bool savedNativeNew = ag.CurrentNativeNew;
        ag.NativeDepth++;
        Profiling.HostEnter(ag, null);
        ExceptionDispatchInfo held;
        try
        {
            f.IsEntry = true;
            f.Caller = savedFrame;
            f.NativeCaller = savedNative;
            f.NativeCallerThis = savedNativeThis;
            f.NativeCallerNew = savedNativeNew;
            ag.CurrentNative = null;
            return Run(ag, f);
        }
        catch (Exception e)
        {
            held = Unwind.Hold(e);
        }
        finally
        {
            ag.CurrentNative = savedNative;
            ag.CurrentNativeThis = savedNativeThis;
            ag.CurrentNativeNew = savedNativeNew;
            ag.NativeDepth--;
            Profiling.HostLeave(ag);
            ag.Frame = savedFrame;
            ag.CallDepth = savedDepth;
            ag.RestoreNesting(savedNesting);
            ag.Realm = savedRealm;

            // A suspended frame must not keep its caller: that frame is reused.
            f.LeaveCaller();
        }

        held.Throw();
        return default;
    }

    /// <summary>Creates the frame for a call (10.2.1 / 10.2.2): this-binding, class-constructor check, arguments view.</summary>
    internal static Frame PrepareFrame(Agent ag, ScriptFunction fn, in JsValue thisValue, JsValue[] args, int off, int argc, JsObject? newTarget)
    {
        FunctionCode code = fn.Code;
        if (newTarget is null && fn.IsClassConstructor)
        {
            // 10.2.1 [[Call]] step 2.b: the TypeError is created in the callee's realm.
            // A class that had no name where it was written gets Node's other wording.
            string subject = code.Name.Length == 0 ? "Class constructors" : "Class constructor " + code.Name;
            throw Errors.In(fn.Realm, "TypeError", subject + " cannot be invoked without 'new'");
        }

        if (code.FramedCalls != 0 && newTarget is null)
        {
            WantFree(ag, code);
        }

        var f = Frame.Obtain(code, fn.Realm);
        Profiling.Call(f);
        f.Func = fn;
        f.Env = fn.Env;
        f.NewTarget = newTarget;
        f.ArgArr = args;
        f.ArgOff = off;
        f.ArgCount = argc;
        f.IsConstruct = newTarget is not null;
        if (code.Kind == FunctionKind.Arrow)
        {
            f.Context = fn.OuterThis ?? (ThisContext)f;
            f.This = default;
            f.CallReceiver = thisValue;
        }
        else if (newTarget is not null)
        {
            if (fn.IsDerived)
            {
                f.This = JsValue.Tdz;
            }
            else
            {
                JsObject proto = Ops.GetPrototypeFromConstructor(newTarget, static r => r.ObjectPrototype);
                var obj = new JsObject(proto);
                f.This = JsValue.FromObject(obj);
                if (fn.Fields is not null || fn.PrivateMethods is not null)
                {
                    InitializeInstanceElements(obj, fn);
                }
            }
        }
        else if (code.Strict)
        {
            JsValue.CopyFields(ref f.This, in thisValue);
        }
        else if (thisValue.IsNullish)
        {
            f.This = JsValue.FromObject(fn.Realm.GlobalThis);
        }
        else if (!thisValue.IsObject)
        {
            f.This = JsValue.FromObject(Ops.ToObject(thisValue));
        }
        else
        {
            JsValue.CopyFields(ref f.This, in thisValue);
        }

        if (code.IsAsync && !code.IsGenerator)
        {
            f.Owner = Promises.NewPromise(fn.Realm);
        }

        return f;
    }

    /// <summary>InitializeInstanceElements (7.3.34): private methods first, then fields in order.</summary>
    internal static void InitializeInstanceElements(JsObject o, ScriptFunction ctor)
    {
        if (ctor.PrivateMethods is not null)
        {
            foreach (PrivateMethodDef m in ctor.PrivateMethods)
            {
                o.PrivateAddMethod(m);
            }
        }

        if (ctor.Fields is not null)
        {
            foreach (ClassFieldDef fd in ctor.Fields)
            {
                JsValue v = fd.Init is null ? default : fd.Init.Call(JsValue.FromObject(o), fd.NameFromKey is { } nameKey ? [nameKey] : default);
                if (fd.Private is not null)
                {
                    o.PrivateFieldAdd(fd.Private, v);
                }
                else
                {
                    if (fd.NameFromKey is { } key)
                    {
                        NameFieldValue(v, key);
                    }

                    o.CreateDataPropertyOrThrow(fd.Key, v);
                }
            }
        }
    }

    // ---- the dispatch loop ----------------------------------------------------------------------

    internal static JsValue Run(Agent ag, Frame entry) => Precompiled
        ? ag.Trace is null ? RunPrecompiled<NoTrace>(ag, entry) : RunPrecompiled<RecordingTrace>(ag, entry)
        : ag.Trace is null ? Run<NoTrace>(ag, entry) : Run<RecordingTrace>(ag, entry);

    // The interpreter loop is in this assembly twice. Compiled at run time it needs AggressiveOptimization: without it the first
    // calls run unoptimised, with a much larger stack frame, until on-stack replacement. ReadyToRun never precompiles a method
    // marked that way, so every process would start by compiling the whole loop. The build therefore copies the marked method,
    // without the attribute, to RunPrecompiled, and a process takes the copy when this assembly was compiled ahead of time.
    private static readonly bool Precompiled = IsPrecompiled();

    private static bool IsPrecompiled()
    {
        long before = System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true);
        CompiledAheadOfTimeProbe();
        return System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true) == before;
    }

    // Never called from anywhere else, so calling it compiles it unless that was done ahead of time.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CompiledAheadOfTimeProbe()
    {
    }

    private static JsException TypeErr(string m) => Errors.Type(m);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ref JsValue SlotRef(Env e, int hops, int slot)
    {
        for (; hops > 0; hops--)
        {
            e = e.Parent!;
        }

        return ref e.Slots[slot];
    }

    // <interpreter-loop>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static JsValue Run<TTrace>(Agent ag, Frame entry)
        where TTrace : struct, ITracer
    {
        Frame f = entry;
        ag.Frame = f;
        ag.Realm = f.Realm;
        if (f.State != FrameState.HandedOver)
        {
            f.Depth = ag.CallDepth + 1;
        }

        if (++ag.CallDepth > ag.Limits.MaxCallDepth)
        {
            ag.CallDepth--;
            throw Errors.Range("Maximum call stack size exceeded");
        }

        JsValue[] st = f.Stack;
        int sp = f.Sp;
        int pc = f.Pc;
        Instr[] code = f.Code.Ops;
        FunctionCode fc = f.Code;
        JsValue thrown = default;
        bool hasThrown = false;

        // Where compiled code takes over: the start of a function or a loop header. -1: compiled code has just handed over to the loop.
        int hot = 0;

        if (f.State == FrameState.HandedOver)
        {
            f.State = FrameState.Running;
            f = f.HandoverFrame!;
            ag.Frame = f;
            ag.Short = false;
            SetRealm(ag, f.Realm);
            st = f.Stack;
            sp = f.Sp;
            pc = f.Pc;
            code = f.Code.Ops;
            fc = f.Code;
            hot = -1;
            if (entry.HandoverError is { } raised)
            {
                // What the handler of a JsException below does.
                ag.CurrentNative = null;
                thrown = raised.Value;
                ag.Unwinding = raised.Site.IsNone ? ThrowPoint.At(f) : raised.Site;
                hasThrown = true;
            }

            entry.HandoverFrame = null;
            entry.HandoverError = null;
        }
        else if (f.State != FrameState.Running)
        {
            // Resuming a suspended generator, async function or module (the sent value was stored by the resumer).
            // Copies, so that the dispatch loop's own registers are never address-taken (which would keep them in memory).
            int resumeSp = sp;
            int resumePc = pc;
            bool resumed = ResumeSetup(f, ref resumeSp, ref resumePc, out thrown);
            sp = resumeSp;
            pc = resumePc;
            if (!resumed)
            {
                // A value sent into a suspended generator or function is thrown at the yield or await, unless a rejected promise says where.
                ag.Unwinding = f.SentFrom.IsNone ? new ThrowPoint(fc, pc - 1) : f.SentFrom;
                hasThrown = true;
            }
        }

        bool enterCompiled = hot == 0 && typeof(TTrace) == typeof(NoTrace) && !hasThrown && f.State == FrameState.Running && pc == 0 && Compiled(ag, fc) is not null;

        while (true)
        {
            if (hasThrown)
            {
                hasThrown = false;
                // Unwind to the nearest handler (ECMA-262 14.15 try statement), leaving frames that have none.
                while (true)
                {
                    if (f.Handlers is { Count: > 0 } hs)
                    {
                        Handler h = hs[^1];
                        hs.RemoveAt(hs.Count - 1);
                        f.Env = h.Env;
                        sp = h.Sp;
                        st[sp++] = thrown;
                        pc = h.Pc;
                        break;
                    }

                    ag.CallDepth--;
                    f.State = FrameState.Completed;
                    if (f.TrapTarget is not null)
                    {
                        f.TrapTarget = null;
                        ag.Ascend();
                    }

                    if (f.Owner is PromiseObject asyncPromise && f.Code.IsAsync && !f.Code.IsGenerator && f.Code.Kind != FunctionKind.Module)
                    {
                        Promises.Reject(asyncPromise, thrown, ag.Unwinding);
                        if (f.IsEntry)
                        {
                            // A call from native code gets the rejected promise back, as a call from script does.
                            ag.Frame = f.Caller;
                            return JsValue.FromObject(asyncPromise);
                        }

                        f = f.Caller!;
                        ag.Frame = f;
                        SetRealm(ag, f.Realm);
                        st = f.Stack;
                        sp = f.Sp;
                        pc = f.Pc + 1;
                        st[sp++] = JsValue.FromObject(asyncPromise);
                        break;
                    }

                    if (f.IsEntry)
                    {
                        ag.Frame = f.Caller;
                        throw new JsException(thrown) { Site = ag.Unwinding, ByFrameless = f.NativeCaller is null };
                    }

                    f = f.Caller!;
                    ag.Frame = f;
                    SetRealm(ag, f.Realm);
                    st = f.Stack;
                    sp = f.Sp;
                    pc = f.Pc;
                }
            }

            try
            {
                JsValue result = Loop<TTrace>(ag, entry, sp, pc, hot, enterCompiled, out bool threw);
                if (!threw)
                {
                    return result;
                }

                // A throw statement: the frame that threw is the running one.
                thrown = result;
                f = ag.Frame!;
                st = f.Stack;
                hasThrown = true;
            }
            catch (JsException ex)
            {
                // Compiled code may have thrown from a frame it entered itself: unwinding starts there, below any frameless calls.
                Settle(ag, ex);
                f = ag.Frame!;
                ag.CurrentNative = null;
                thrown = ex.Value;
                // An exception raised in this frame, by an operation or a built-in, was thrown where the frame is.
                ag.Unwinding = ex.Site.IsNone ? ThrowPoint.At(f) : ex.Site;
                hasThrown = true;
                st = f.Stack;
            }
            catch (Exception e) when (e is InvalidCastException or IndexOutOfRangeException or NullReferenceException)
            {
                throw Faults.FromInterpreter(e, Where(ag.Frame));
            }

            // The unwinding takes the stack pointer and the position from the handler it finds, or from a caller.
            sp = 0;
            pc = 0;
            enterCompiled = false;
        }
    }

    /// <summary>
    /// Runs the running frame, and the frames it calls, until the entry frame returns, or a throw statement needs a handler
    /// (<paramref name="threw"/>). It has no exception handler of its own, on purpose: a local that a handler can see is one the
    /// compiler keeps in memory, and the position and the instructions are read at every instruction.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static JsValue Loop<TTrace>(Agent ag, Frame entry, int sp, int pc, int hot, bool enterCompiled, out bool threw)
        where TTrace : struct, ITracer
    {
        TTrace tracer = default;
        Frame f = ag.Frame!;
        JsValue[] st = f.Stack;
        Instr[] code = f.Code.Ops;
        FunctionCode fc = f.Code;
        JsValue thrown;
        threw = false;

            if (!enterCompiled)
            {
                goto dispatch;
            }

            enterCompiled = false;
        compiled:
            f.Pc = pc;
            f.Sp = sp;
            Frame? resume = RunCompiled(ag, f, fc.Compiled!, hot, out JsValue completion, out bool returned);
            if (resume is null)
            {
                return completion;
            }

            if (ag.Short)
            {
                // For want of host stack. A loop that frameless code started (Jit.FreeToFramed) gives its own back too; its caller goes on.
                if (entry.Nested)
                {
                    return Jit.Exit();
                }

                ag.Short = false;
            }

            f = resume;
            st = f.Stack;
            sp = f.Sp;
            pc = f.Pc;
            code = f.Code.Ops;
            fc = f.Code;
            if (returned && fc.Compiled is not null)
            {
                // The caller has compiled code too: carry on there rather than here.
                hot = pc;
                goto compiled;
            }

        dispatch:
            // What the fused forms hand to the code they share: a receiver with its cache and where the value goes; the outcome of a
            // comparison with the bits of its jump (Compiler.JumpBits).
            object? on;
            int cache;
            int into;
            bool same;
            int jump;
            while (true)
            {
                int at = pc;
                ref Instr ins = ref code[at];
                pc = at + 1;
                if (typeof(TTrace) != typeof(NoTrace))
                {
                    f.Pc = at;
                }

                // Otherwise the frame is told where it is only by the operations that may throw, call, charge or be asked for their place (each
                // writes f.Pc first; pc is one past the operation at every case label). The rest cannot be seen from outside.
                tracer.OnOp(f, ins, at, st, sp);
                // A traced replay goes instruction by instruction, so that each is observed.
                Op op = typeof(TTrace) == typeof(NoTrace) ? ins.Fast : ins.Op;
                goto run;
            plain:
                // A form of Instr.Fast met what it does not do itself, before it did anything: the instruction alone, then the next.
                op = ins.Op;
            run:
                switch (op)
                {
                    // ---- the interpreter's own forms (Instr.Fast; Compiler.Mark). pc is past the first instruction of the sequence. ----
                    case Op.FGetLocal:
                        on = st[ins.A].Ref;
                        cache = ins.C;
                        into = 0;
                        goto read;
                    case Op.FGetLocalTo:
                        on = st[ins.A].Ref;
                        cache = ins.C;
                        into = 1;
                        goto read;
                    case Op.FGetDup:
                        on = st[sp - 1].Ref;
                        cache = ins.C >> 2;
                        into = ins.C & 3;
                        goto read;
                    case Op.FGetThis:
                        on = f.Context.This.Ref;
                        cache = ins.C >> 2;
                        into = ins.C & 3;
                        goto read;
                    case Op.FGetSlot:
                        {
                            Env e = f.Env!;
                            for (int h = ins.A; h > 0; h--)
                            {
                                e = e.Parent!;
                            }

                            on = e.Slots[ins.B].Ref;
                            cache = ins.C;
                            into = 0;
                        }

                    read:
                        {
                            if (on is JsObject obj && fc.Caches[cache] is { } c && ReferenceEquals(obj.Shape, c.Shape))
                            {
                                if (c.Holder is { } holder)
                                {
                                    if (!ReferenceEquals(holder.Shape, c.HolderShape))
                                    {
                                        goto plain;
                                    }

                                    obj = holder;
                                }

                                ref JsValue got = ref obj.Slots[c.Slot];
                                ref JsValue to = ref st[into == 0 ? sp : code[pc + 1].A];
                                if (into == 2)
                                {
                                    to = ref f.Env!.Slots[code[pc + 1].B];
                                }

                                if (got.Ref is null)
                                {
                                    to.Ref = null;
                                    to._bits = got._bits;
                                }
                                else
                                {
                                    to = got;
                                }

                                if (into == 0)
                                {
                                    sp++;
                                    pc++;
                                }
                                else
                                {
                                    pc += 2;
                                }

                                break;
                            }

                            goto plain;
                        }

                    case Op.FPush2:
                        {
                            int v = (short)ins.C;
                            int w = ins.C >> 16;
                            JsValue.CopyFields(ref st[sp], ref (v >= 0 ? ref st[v] : ref fc.Consts[~v]));
                            JsValue.CopyFields(ref st[sp + 1], ref (w >= 0 ? ref st[w] : ref fc.Consts[~w]));
                            sp += 2;
                            pc++;
                            break;
                        }

                    case Op.FGetElem2:
                        // Where GetElem is, for what it may throw or call.
                        pc += 2;
                        f.Pc = pc - 1;
                        if ((st[ins.A].Ref is not JsArray || !st[ins.C].IsNumber) && fc.Records(ag))
                        {
                            fc.SawTypes(pc - 1, st[ins.A], st[ins.C]);
                        }

                        st[sp] = GetElem(st[ins.A], st[ins.C], ag);
                        sp++;
                        break;
                    case Op.FGetElemV:
                        // Where GetElem is, for what it may throw or call.
                        f.Pc = pc;
                        pc++;
                        if ((st[sp - 1].Ref is not JsArray || !(ins.C >= 0 ? st[ins.C] : fc.Consts[~ins.C]).IsNumber) && fc.Records(ag))
                        {
                            fc.SawTypes(pc - 1, st[sp - 1], ins.C >= 0 ? st[ins.C] : fc.Consts[~ins.C]);
                        }

                        st[sp - 1] = GetElem(st[sp - 1], ins.C >= 0 ? st[ins.C] : fc.Consts[~ins.C], ag);
                        break;
                    case Op.FMove:
                        {
                            ref JsValue top = ref st[sp - 1];
                            JsValue.CopyFields(ref st[ins.A], ref top);
                            if (ins.C != ins.A)
                            {
                                JsValue.CopyFields(ref top, ref (ins.C >= 0 ? ref st[ins.C] : ref fc.Consts[~ins.C]));
                            }

                            pc++;
                            break;
                        }

                    case Op.FCallV:
                        JsValue.CopyFields(ref st[sp], ref (ins.C >= 0 ? ref st[ins.C] : ref fc.Consts[~ins.C]));
                        sp++;
                        ins = ref code[pc];
                        pc++;
                        goto case Op.Call;
                    case Op.FSlotUndef:
                    case Op.FSlotCallV:
                    case Op.FSlots2:
                        {
                            ref JsValue v = ref SlotRef(f.Env!, ins.A, ins.B);
                            if (v._bits == JsValue.TdzBits)
                            {
                                goto plain;
                            }

                            if (op != Op.FSlots2)
                            {
                                st[sp + 1] = default;
                                if (op == Op.FSlotCallV)
                                {
                                    JsValue.CopyFields(ref st[sp], ref v);
                                    JsValue.CopyFields(ref st[sp + 2], ref (ins.C >= 0 ? ref st[ins.C] : ref fc.Consts[~ins.C]));
                                    sp += 3;
                                    pc += 2;
                                    ins = ref code[pc];
                                    pc++;
                                    goto case Op.Call;
                                }
                            }
                            else
                            {
                                ref Instr second = ref code[pc];
                                ref JsValue w = ref SlotRef(f.Env!, second.A, second.B);
                                if (w._bits == JsValue.TdzBits)
                                {
                                    goto plain;
                                }

                                JsValue.CopyFields(ref st[sp + 1], ref w);
                            }

                            JsValue.CopyFields(ref st[sp], ref v);
                            sp += 2;
                            pc++;
                            break;
                        }

                    case Op.FArgs:
                    case Op.FArgSlots:
                        {
                            JsValue[] into2 = op == Op.FArgs ? st : f.Env!.Slots;
                            int left = ins.C;
                            while (true)
                            {
                                ref Instr store = ref code[pc];
                                ref JsValue to = ref into2[op == Op.FArgs ? store.A : store.B];
                                if (ins.A < f.ArgCount)
                                {
                                    JsValue.CopyFields(ref to, ref f.ArgArr![f.ArgOff + ins.A]);
                                }
                                else
                                {
                                    to = default;
                                }

                                pc++;
                                if (--left == 0)
                                {
                                    break;
                                }

                                ins = ref code[pc];
                                pc++;
                            }

                            break;
                        }

                    case Op.FVoid:
                        st[sp] = default;
                        sp++;
                        pc += 2;
                        break;
                    case Op.FPushOther:
                        JsValue.CopyFields(ref st[sp], ref fc.Consts[ins.C]);
                        sp++;
                        pc++;
                        break;
                    case Op.FSetPop:
                    case Op.FSetPopV:
                    case Op.FThisSet:
                    case Op.FLocalSet:
                        {
                            // The object and its value are on the stack; or the value is a V; or the object is not on the stack either.
                            int below = op == Op.FSetPop ? sp - 2 : op == Op.FSetPopV ? sp - 1 : sp;
                            int then = op == Op.FSetPop ? pc + 1 : op == Op.FSetPopV ? pc + 2 : pc + 3;
                            on = op == Op.FThisSet ? f.Context.This.Ref : st[op == Op.FLocalSet ? ins.A : below].Ref;
                            if (on is JsObject obj && !obj.SlowWrite)
                            {
                                ref JsValue v = ref st[0];
                                if (op == Op.FSetPop)
                                {
                                    v = ref st[sp - 1];
                                }
                                else
                                {
                                    v = ref (ins.C >= 0 ? ref st[ins.C] : ref fc.Consts[~ins.C]);
                                }

                                ref Instr set = ref code[then - 2];
                                PropCache c = fc.Cache(set.B);
                                if (ReferenceEquals(obj.Shape, c.Shape) && c.Holder is null)
                                {
                                    JsValue.CopyFields(ref obj.Slots[c.Slot], ref v);
                                }
                                else
                                {
                                    // Where SetProp is, for what it may throw or call.
                                    f.Pc = then - 2;
                                    SetPropSlow(obj, fc.Names[set.A], v, c, fc.Strict);
                                }

                                sp = below;
                                pc = then;
                                break;
                            }

                            goto plain;
                        }

                    case Op.FDefineV:
                        {
                            ref Instr define = ref code[pc];
                            f.Pc = pc;
                            pc++;
                            DefineField((JsObject)st[sp - 1].Ref!, fc.Names[define.A], ins.C >= 0 ? st[ins.C] : fc.Consts[~ins.C], fc.Cache(define.B));
                            break;
                        }

                    case Op.DefineField:
                        f.Pc = pc - 1;
                        sp--;
                        DefineField((JsObject)st[sp - 1].Ref!, fc.Names[ins.A], st[sp], fc.Cache(ins.B));
                        break;
                    case Op.FStrictV:
                    case Op.FLocalStrictV:
                        {
                            ref JsValue a = ref st[op == Op.FStrictV ? sp - 1 : ins.A];
                            jump = ins.C;
                            int v = jump >> 4;
                            ref JsValue b = ref (v >= 0 ? ref st[v] : ref fc.Consts[~v]);
                            if (op == Op.FStrictV)
                            {
                                sp--;
                            }
                            else
                            {
                                pc++;
                            }

                            // Where the comparison is: two long texts are charged for.
                            f.Pc = pc;
                            pc++;
                            same = a.Ref is null || b.Ref is null
                                ? (a._bits >> JsValue.NumberShift) != 0 && (b._bits >> JsValue.NumberShift) != 0
                                    ? a.Num == b.Num
                                    : a.Ref == b.Ref && (a._bits == b._bits || ((a._bits | b._bits) >> 32) == 0)
                                : (a.Ref == b.Ref && a.Ref is not Rope) || SameRefs(ref a, ref b);
                            goto jump;
                        }

                    case Op.FLooseJ:
                        f.Pc = pc - 1;
                        sp -= 2;
                        jump = ins.C;
                        same = Ops.LooseEquals(st[sp], st[sp + 1]);
                        goto jump;
                    case Op.FStrictJ:
                        f.Pc = pc - 1;
                        {
                            ref JsValue b = ref st[sp - 1];
                            ref JsValue a = ref st[sp - 2];
                            sp -= 2;
                            jump = ins.C;
                            same = a.Ref is null || b.Ref is null
                                ? (a._bits >> JsValue.NumberShift) != 0 && (b._bits >> JsValue.NumberShift) != 0
                                    ? a.Num == b.Num
                                    : a.Ref == b.Ref && (a._bits == b._bits || ((a._bits | b._bits) >> 32) == 0)
                                : (a.Ref == b.Ref && a.Ref is not Rope) || SameRefs(ref a, ref b);
                            goto jump;
                        }

                    case Op.FNotJ:
                        {
                            ref JsValue c = ref st[--sp];
                            jump = ins.C;
                            same = c.Ref is null ? (c._bits >> JsValue.NumberShift) != 0 ? c.Num is > 0 or < 0 : c._bits == JsValue.TrueBits : Ops.ToBoolean(c);
                            goto jump;
                        }

                    case Op.FLocalJ:
                        {
                            // The jumps that keep their value keep the local's, so nothing here goes through the code the comparisons share.
                            ref JsValue c = ref st[ins.A];
                            if ((c.Ref is null ? (c._bits >> JsValue.NumberShift) != 0 ? c.Num is > 0 or < 0 : c._bits == JsValue.TrueBits : Ops.ToBoolean(c))
                                == ((ins.C & 1) != 0))
                            {
                                if ((ins.C & 2) != 0)
                                {
                                    JsValue.CopyFields(ref st[sp], ref c);
                                    sp++;
                                }

                                pc = code[pc].A;
                            }
                            else
                            {
                                pc++;
                            }

                            break;
                        }

                    case Op.FDupStore:
                        // The value stays where it is.
                        JsValue.CopyFields(ref st[ins.C], ref st[sp - 1]);
                        pc++;
                        break;
                    case Op.FDupStoreJ:
                        {
                            ref JsValue c = ref st[sp - 1];
                            JsValue.CopyFields(ref st[ins.C >> 4], ref c);
                            pc++;
                            if ((c.Ref is null ? (c._bits >> JsValue.NumberShift) != 0 ? c.Num is > 0 or < 0 : c._bits == JsValue.TrueBits : Ops.ToBoolean(c))
                                == ((ins.C & 1) != 0))
                            {
                                if ((ins.C & 2) == 0)
                                {
                                    sp--;
                                }

                                pc = code[pc].A;
                            }
                            else
                            {
                                sp--;
                                pc++;
                            }

                            break;
                        }

                    case Op.FGetJ:
                    case Op.FGetMethodLocal:
                        {
                            if (st[ins.A].Ref is JsObject obj && fc.Caches[op == Op.FGetJ ? ins.C >> 4 : ins.C] is { } cached && ReferenceEquals(obj.Shape, cached.Shape))
                            {
                                if (cached.Holder is { } holder)
                                {
                                    if (!ReferenceEquals(holder.Shape, cached.HolderShape))
                                    {
                                        goto plain;
                                    }

                                    obj = holder;
                                }

                                ref JsValue c = ref obj.Slots[cached.Slot];
                                pc++;
                                if (op == Op.FGetMethodLocal)
                                {
                                    JsValue.CopyFields(ref st[sp], ref c);
                                    JsValue.CopyFields(ref st[sp + 1], ref st[ins.A]);
                                    sp += 2;
                                    break;
                                }

                                if ((c.Ref is null ? (c._bits >> JsValue.NumberShift) != 0 ? c.Num is > 0 or < 0 : c._bits == JsValue.TrueBits : Ops.ToBoolean(c))
                                    == ((ins.C & 1) != 0))
                                {
                                    if ((ins.C & 2) != 0)
                                    {
                                        JsValue.CopyFields(ref st[sp], ref c);
                                        sp++;
                                    }

                                    pc = code[pc].A;
                                }
                                else
                                {
                                    pc++;
                                }

                                break;
                            }

                            goto plain;
                        }

                    case Op.FGetLengthLocal:
                    case Op.FLessLength:
                        {
                            // The length of what holds it itself; a property named length of anything else is the plain way.
                            on = st[op == Op.FLessLength ? ins.C : ins.A].Ref;
                            double length;
                            if (on is JsArray array)
                            {
                                length = array.Length;
                            }
                            else if (on is string text)
                            {
                                length = text.Length;
                            }
                            else
                            {
                                goto plain;
                            }

                            if (op == Op.FGetLengthLocal)
                            {
                                st[sp].Ref = null;
                                st[sp]._bits = JsValue.NumberBits(length);
                                sp++;
                                pc++;
                                break;
                            }

                            ref JsValue i = ref st[ins.A];
                            if ((i._bits >> JsValue.NumberShift) == 0)
                            {
                                goto plain;
                            }

                            pc = i.Num < length ? pc + 4 : code[pc + 3].A;
                            break;
                        }

                    case Op.FIncLocalBack:
                        {
                            ref JsValue i = ref st[ins.A];
                            if ((i._bits >> JsValue.NumberShift) == 0)
                            {
                                goto plain;
                            }

                            i._bits = JsValue.NumberBits(i.Num + 1);
                            pc += 3;
                            ins = ref code[pc];
                            pc++;
                            goto case Op.JmpBack;
                        }

                    case Op.FConstLocalJ:
                        {
                            ref JsValue v = ref st[ins.C >> 4];
                            ref JsValue k = ref fc.Consts[ins.A];
                            jump = ins.C;
                            pc += 2;
                            if (v.Ref is null || k.Ref is null)
                            {
                                same = (v._bits >> JsValue.NumberShift) != 0 && (k._bits >> JsValue.NumberShift) != 0 && v.Num == k.Num;
                            }
                            else
                            {
                                // Where the comparison is: two long texts are charged for.
                                f.Pc = pc - 1;
                                same = v.Ref == k.Ref || SameRefs(ref k, ref v);
                            }

                            goto jump;
                        }

                    case Op.FIntLocalJ:
                        {
                            ref JsValue v = ref st[ins.C >> 4];
                            jump = ins.C;
                            pc += 2;
                            same = (v._bits >> JsValue.NumberShift) != 0 && v.Num == ins.A;
                            goto jump;
                        }

                    case Op.FNullLocalJ:
                        jump = ins.C;
                        pc += 2;
                        same = st[jump >> 4]._bits == JsValue.NullBits;
                        goto jump;
                    case Op.FIntGetJ:
                    case Op.FNullGetJ:
                    case Op.FIntGetAnd:
                    case Op.FGetAnd:
                        {
                            bool first = op == Op.FGetAnd;
                            jump = ins.C;
                            if (st[first ? ins.A : (jump >> 4) & 0xFFF].Ref is JsObject obj && fc.Caches[jump >>> 16] is { } c && ReferenceEquals(obj.Shape, c.Shape))
                            {
                                if (c.Holder is { } holder)
                                {
                                    if (!ReferenceEquals(holder.Shape, c.HolderShape))
                                    {
                                        goto plain;
                                    }

                                    obj = holder;
                                }

                                ref JsValue got = ref obj.Slots[c.Slot];
                                if (op == Op.FNullGetJ)
                                {
                                    same = got._bits == JsValue.NullBits;
                                }
                                else if (op == Op.FIntGetJ)
                                {
                                    same = (got._bits >> JsValue.NumberShift) != 0 && got.Num == ins.A;
                                }
                                else
                                {
                                    if ((got._bits >> JsValue.NumberShift) == 0)
                                    {
                                        goto plain;
                                    }

                                    int bits = Ops.ToInt32(got.Num) & (first ? code[pc + 1].A : ins.A);
                                    if ((jump & 8) != 0)
                                    {
                                        st[sp] = JsValue.FromNumber(bits);
                                        sp++;
                                        pc += 3;
                                        break;
                                    }

                                    same = bits != 0;
                                }

                                pc += 3;
                                goto jump;
                            }

                            goto plain;
                        }

                    case Op.FTypeofJ:
                        jump = ins.C;
                        pc += 3;
                        same = (string)fc.Consts[ins.A].Ref! == st[jump >> 4].TypeOf;
                        goto jump;
                    jump:
                        // pc is at the jump, or past the comparison when it has none (8). 1: jump when they are the same (without a jump: the
                        // comparison is negated); 2: a jump leaves its boolean on the stack, which is (4).
                        if ((jump & 8) != 0)
                        {
                            st[sp] = JsValue.FromBoolean(same != ((jump & 1) != 0));
                            sp++;
                            break;
                        }

                        if (same == ((jump & 1) != 0))
                        {
                            if ((jump & 2) != 0)
                            {
                                st[sp] = JsValue.FromBoolean((jump & 4) != 0);
                                sp++;
                            }

                            pc = code[pc].A;
                        }
                        else
                        {
                            pc++;
                        }

                        break;
                    case Op.FCases:
                        {
                            // The cases of a switch on a local, one after the other, until one is the same or something else follows.
                            ref JsValue v = ref st[ins.A];
                            while (true)
                            {
                                ref Instr label = ref code[pc];
                                if (label.Op == Op.PushInt)
                                {
                                    same = (v._bits >> JsValue.NumberShift) != 0 && v.Num == label.A;
                                }
                                else
                                {
                                    ref JsValue k = ref fc.Consts[label.A];
                                    if (v.Ref is null || k.Ref is null)
                                    {
                                        same = (v._bits >> JsValue.NumberShift) != 0 && (k._bits >> JsValue.NumberShift) != 0 && v.Num == k.Num;
                                    }
                                    else if (v.Ref is string s && k.Ref is string t && s.Length != t.Length)
                                    {
                                        same = false;
                                    }
                                    else
                                    {
                                        f.Pc = pc + 1;
                                        same = v.Ref == k.Ref || SameRefs(ref v, ref k);
                                    }
                                }

                                if (same)
                                {
                                    pc = code[pc + 1].A;
                                    break;
                                }

                                pc += 2;
                                ref Instr next = ref code[pc];
                                if (next.Fast != Op.FCases || next.A != ins.A)
                                {
                                    break;
                                }

                                pc++;
                            }

                            break;
                        }

                    case Op.Nop:
                        break;
                    case Op.PushUndef:
                        st[sp++] = default;
                        break;
                    case Op.PushNull:
                        st[sp++] = JsValue.Null;
                        break;
                    case Op.PushTrue:
                        st[sp++] = JsValue.True;
                        break;
                    case Op.PushFalse:
                        st[sp++] = JsValue.False;
                        break;
                    case Op.PushInt:
                        st[sp++] = JsValue.FromNumber(ins.A);
                        break;
                    case Op.PushConst:
                        JsValue.CopyFields(ref st[sp], ref fc.Consts[ins.A]);
                        sp++;
                        break;
                    case Op.Pop:
                        sp--;
                        break;
                    case Op.Dup:
                        JsValue.CopyFields(ref st[sp], ref st[sp - 1]);
                        sp++;
                        break;
                    case Op.LoadLocal:
                        JsValue.CopyFields(ref st[sp], ref st[ins.A]);
                        sp++;
                        break;
                    case Op.StoreLocal:
                        sp--;
                        JsValue.CopyFields(ref st[ins.A], ref st[sp]);
                        break;
                    case Op.SetLocal:
                        JsValue.CopyFields(ref st[ins.A], ref st[sp - 1]);
                        break;
                    case Op.FCmpLocalInt:
                    case Op.FCmpSlotInt:
                        {
                            ref JsValue fv = ref (ins.Op == Op.FCmpLocalInt ? ref st[ins.A] : ref SlotRef(f.Env!, ins.A, ins.B));
                            if ((fv._bits >> JsValue.NumberShift) != 0)
                            {
                                double x = fv.Num;
                                double y = code[pc].A;
                                bool r = code[pc + 1].Op switch
                                {
                                    Op.Lt or Op.FLtJf => x < y,
                                    Op.Le or Op.FLeJf => x <= y,
                                    Op.Gt or Op.FGtJf => x > y,
                                    _ => x >= y,
                                };
                                pc = r ? pc + 3 : code[pc + 2].A;
                                break;
                            }

                            if (ins.Op == Op.FCmpLocalInt)
                            {
                                goto case Op.LoadLocal;
                            }

                            goto case Op.LoadSlot;
                        }

                    case Op.FAddLocal:
                    case Op.FAddConst:
                        JsValue.Copy(ref st[sp++], ins.Op == Op.FAddLocal ? st[ins.A] : fc.Consts[ins.A]);
                        // The Add that follows runs here, so an error it raises is positioned at it.
                        pc++;
                        goto case Op.Add;

                    case Op.FStore2:
                        {
                            ref JsValue sv = ref st[--sp];
                            JsValue.CopyFields(ref st[ins.A], ref sv);
                            JsValue.CopyFields(ref st[ins.B], ref sv);
                            pc += 2;
                            break;
                        }

                    case Op.FAddIntLocalC:
                        {
                            ref JsValue fv = ref st[ins.A];
                            if ((fv._bits >> JsValue.NumberShift) != 0)
                            {
                                fv._bits = JsValue.NumberBits(fv.Num + code[pc].A);
                                st[ins.B] = fv;
                                pc += 5;
                                break;
                            }

                            goto case Op.LoadLocal;
                        }

                    case Op.FIncLocal:
                    case Op.FIncSlot:
                    case Op.FIncSlotChecked:
                        {
                            ref JsValue fv = ref (ins.Op == Op.FIncLocal ? ref st[ins.A] : ref SlotRef(f.Env!, ins.A, ins.B));
                            if ((fv._bits >> JsValue.NumberShift) != 0)
                            {
                                fv._bits = JsValue.NumberBits(fv.Num + 1);
                                pc += 3;
                                break;
                            }

                            if (op == Op.FIncSlotChecked)
                            {
                                goto plain;
                            }

                            if (ins.Op == Op.FIncLocal)
                            {
                                goto case Op.LoadLocal;
                            }

                            goto case Op.LoadSlot;
                        }

                    case Op.FAddIntLocal:
                    case Op.FAddIntSlot:
                        {
                            ref JsValue fv = ref (ins.Op == Op.FAddIntLocal ? ref st[ins.A] : ref SlotRef(f.Env!, ins.A, ins.B));
                            if ((fv._bits >> JsValue.NumberShift) != 0)
                            {
                                fv._bits = JsValue.NumberBits(fv.Num + code[pc].A);
                                pc += 3;
                                break;
                            }

                            if (ins.Op == Op.FAddIntLocal)
                            {
                                goto case Op.LoadLocal;
                            }

                            goto case Op.LoadSlot;
                        }

                    case Op.FLtJf:
                        {
                            ref JsValue b = ref st[sp - 1];
                            ref JsValue a = ref st[sp - 2];
                            if ((a._bits >> JsValue.NumberShift) != 0 && (b._bits >> JsValue.NumberShift) != 0)
                            {
                                sp -= 2;
                                pc = a.Num < b.Num ? pc + 1 : code[pc].A;
                                break;
                            }

                            goto case Op.Lt;
                        }

                    case Op.FLeJf:
                    case Op.FGtJf:
                    case Op.FGeJf:
                    case Op.FStrictEqJf:
                    case Op.FStrictNeJf:
                        {
                            ref JsValue b = ref st[sp - 1];
                            ref JsValue a = ref st[sp - 2];
                            if ((a._bits >> JsValue.NumberShift) != 0 && (b._bits >> JsValue.NumberShift) != 0)
                            {
                                double x = a.Num;
                                double y = b.Num;
                                same = op == Op.FGtJf ? x > y : op == Op.FLeJf ? x <= y : op == Op.FGeJf ? x >= y : op == Op.FStrictEqJf ? x == y : x != y;
                                sp -= 2;
                                pc = same ? pc + 1 : code[pc].A;
                                break;
                            }

                            op = Unfused(op);
                            goto run;
                        }

                    case Op.LoadLocalChecked:
                        f.Pc = pc - 1;
                        {
                            ref JsValue v = ref st[ins.A];
                            if (v._bits == JsValue.TdzBits)
                            {
                                throw Errors.Reference("Cannot access '" + fc.Names[ins.B] + "' before initialization");
                            }

                            JsValue.CopyFields(ref st[sp], ref v);
                            sp++;
                            break;
                        }

                    case Op.StoreLocalChecked:
                        f.Pc = pc - 1;
                        if (st[ins.A]._bits == JsValue.TdzBits)
                        {
                            throw Errors.Reference("Cannot access '" + fc.Names[ins.B] + "' before initialization");
                        }

                        JsValue.Copy(ref st[ins.A], st[--sp]);
                        break;
                    // ---- bindings ----
                    case Op.LoadSlot:
                        {
                            Env e = f.Env!;
                            for (int h = ins.A; h > 0; h--)
                            {
                                e = e.Parent!;
                            }

                            JsValue.CopyFields(ref st[sp], ref e.Slots[ins.B]);
                            sp++;
                            break;
                        }

                    case Op.LoadSlotChecked:
                        f.Pc = pc - 1;
                        {
                            Env e = f.Env!;
                            for (int h = ins.A; h > 0; h--)
                            {
                                e = e.Parent!;
                            }

                            ref JsValue v = ref e.Slots[ins.B];
                            if (v._bits == JsValue.TdzBits)
                            {
                                throw Errors.Reference("Cannot access '" + e.Info!.Names[ins.B] + "' before initialization");
                            }

                            JsValue.CopyFields(ref st[sp], ref v);
                            sp++;
                            break;
                        }

                    case Op.StoreSlot:
                        {
                            Env e = f.Env!;
                            for (int h = ins.A; h > 0; h--)
                            {
                                e = e.Parent!;
                            }

                            sp--;
                            JsValue.CopyFields(ref e.Slots[ins.B], ref st[sp]);
                            break;
                        }

                    case Op.StoreSlotChecked:
                        f.Pc = pc - 1;
                        {
                            Env e = f.Env!;
                            for (int h = ins.A; h > 0; h--)
                            {
                                e = e.Parent!;
                            }

                            if (e.Slots[ins.B]._bits == JsValue.TdzBits)
                            {
                                throw Errors.Reference("Cannot access '" + e.Info!.Names[ins.B] + "' before initialization");
                            }

                            sp--;
                            JsValue.CopyFields(ref e.Slots[ins.B], ref st[sp]);
                            break;
                        }

                    case Op.InitSlot:
                        {
                            Env e = f.Env!;
                            for (int h = ins.A; h > 0; h--)
                            {
                                e = e.Parent!;
                            }

                            sp--;
                            JsValue.CopyFields(ref e.Slots[ins.B], ref st[sp]);
                            break;
                        }

                    case Op.LoadGlobal:
                        f.Pc = pc - 1;
                        st[sp++] = LoadGlobal(f.Realm, fc.Names[ins.A], fc.Cache(ins.B));
                        break;
                    case Op.StoreGlobal:
                        f.Pc = pc - 1;
                        StoreGlobal(f.Realm, fc.Names[ins.A], st[--sp], fc.Cache(ins.B >> 1), (ins.B & 1) != 0);
                        break;
                    case Op.PushScope:
                        f.Pc = pc - 1;
                        f.Env = Env.Obtain(f.Env, fc.Scopes[ins.A]);
                        break;
                    case Op.PopScope:
                        f.Env = typeof(TTrace) == typeof(NoTrace) ? Env.Leave(f.Env!) : f.Env!.Parent;
                        break;
                    case Op.LoadArg:
                        JsValue.Copy(ref st[sp++], ins.A < f.ArgCount ? f.ArgArr![f.ArgOff + ins.A] : default);
                        break;
                    case Op.LoadThis:
                        f.Pc = pc - 1;
                        {
                            ref JsValue t = ref f.Context.This;
                            if (t._bits == JsValue.TdzBits)
                            {
                                throw Errors.Reference("Must call super constructor in derived class before accessing 'this' or returning from derived constructor");
                            }

                            st[sp++] = t;
                            break;
                        }

                    case Op.FGetLength:
                        {
                            object? lo = st[sp - 1].Ref;
                            if (lo is string ls)
                            {
                                st[sp - 1] = JsValue.FromNumber(ls.Length);
                                break;
                            }

                            if (lo is Rope lr)
                            {
                                st[sp - 1] = JsValue.FromNumber(lr.Length);
                                break;
                            }

                            if (lo is JsArray la)
                            {
                                // As GetPropMiss does, which no cache ever answers for.
                                st[sp - 1] = JsValue.FromNumber(la.Length);
                                break;
                            }

                            goto case Op.GetProp;
                        }

                    case Op.GetProp:
                        f.Pc = pc - 1;
                        {
                            ref JsValue o = ref st[sp - 1];
                            if (o.Ref is JsObject obj)
                            {
                                PropCache c = fc.Cache(ins.B);
                                if (ReferenceEquals(obj.Shape, c.Shape))
                                {
                                    if (c.Holder is null)
                                    {
                                        JsValue.CopyFields(ref o, ref obj.Slots[c.Slot]);
                                        break;
                                    }

                                    if (ReferenceEquals(c.Holder.Shape, c.HolderShape))
                                    {
                                        JsValue.CopyFields(ref o, ref c.Holder.Slots[c.Slot]);
                                        break;
                                    }
                                }

                                Frame? accessor = ReadInLoop(ag, f, obj, o, fc.Names[ins.A], c, out JsValue read);
                                if (accessor is null)
                                {
                                    st[sp - 1] = read;
                                }
                                else
                                {
                                    // A getter or a trap: it returns to this frame as a called function does, into the object's place.
                                    f.Sp = sp - 1;
                                    f = accessor;
                                    st = f.Stack;
                                    sp = f.Sp;
                                    pc = 0;
                                    code = f.Code.Ops;
                                    fc = f.Code;
                                    if (typeof(TTrace) == typeof(NoTrace) && Compiled(ag, fc) is not null)
                                    {
                                        hot = 0;
                                        goto compiled;
                                    }
                                }
                            }
                            else if (o.Ref is string or Rope)
                            {
                                st[sp - 1] = GetStringProp(ag.Realm, o, fc.Names[ins.A], fc.Cache(ins.B));
                            }
                            else
                            {
                                st[sp - 1] = Ops.GetV(o, new PropertyKey(fc.Names[ins.A]));
                            }

                            break;
                        }

                    case Op.GetMethod:
                        f.Pc = pc - 1;
                        {
                            JsValue o = st[sp - 1];
                            JsValue fnv;
                            if (o.Ref is JsObject obj)
                            {
                                PropCache c = fc.Cache(ins.B);
                                if (ReferenceEquals(obj.Shape, c.Shape) && (c.Holder is null ? true : ReferenceEquals(c.Holder.Shape, c.HolderShape)))
                                {
                                    fnv = c.Holder is null ? obj.Slots[c.Slot] : c.Holder.Slots[c.Slot];
                                }
                                else
                                {
                                    fnv = GetPropSlow(ag, obj, o, fc.Names[ins.A], c, false, out _);
                                }
                            }
                            else if (o.Ref is string or Rope)
                            {
                                fnv = GetStringProp(ag.Realm, o, fc.Names[ins.A], fc.Cache(ins.B));
                            }
                            else
                            {
                                fnv = Ops.GetV(o, new PropertyKey(fc.Names[ins.A]));
                            }

                            st[sp - 1] = fnv;
                            st[sp++] = o;
                            break;
                        }

                    case Op.SetProp:
                        f.Pc = pc - 1;
                        {
                            JsValue v = st[--sp];
                            JsValue o = st[sp - 1];
                            if (o.Ref is JsObject obj && !obj.SlowWrite)
                            {
                                PropCache c = fc.Cache(ins.B);
                                if (ReferenceEquals(obj.Shape, c.Shape) && c.Holder is null)
                                {
                                    JsValue.Copy(ref obj.Slots[c.Slot], v);
                                    JsValue.Copy(ref st[sp - 1], v);
                                    break;
                                }

                                SetPropSlow(obj, fc.Names[ins.A], v, c, fc.Strict);
                            }
                            else
                            {
                                Ops.SetV(o, new PropertyKey(fc.Names[ins.A]), v, fc.Strict);
                            }

                            JsValue.Copy(ref st[sp - 1], v);
                            break;
                        }

                    case Op.GetElem:
                        f.Pc = pc - 1;
                        {
                            JsValue k = st[--sp];
                            JsValue o = st[sp - 1];
                            if ((o.Ref is not JsArray || !k.IsNumber) && fc.Records(ag))
                            {
                                fc.SawTypes(pc - 1, o, k);
                            }

                            st[sp - 1] = GetElem(o, k, ag);
                            break;
                        }

                    case Op.SetElem:
                        f.Pc = pc - 1;
                        {
                            JsValue v = st[--sp];
                            JsValue k = st[--sp];
                            JsValue o = st[sp - 1];
                            if ((o.Ref is not JsArray || !k.IsNumber) && fc.Records(ag))
                            {
                                fc.SawTypes(pc - 1, o, k);
                            }

                            SetElem(o, k, v, fc.Strict);
                            JsValue.Copy(ref st[sp - 1], v);
                            break;
                        }

                    case Op.NewObject:
                        f.Pc = pc - 1;
                        ag.Alloc(64);
                        st[sp++] = JsValue.FromObject(NewLiteral(f.Realm, ins.A));
                        break;
                    case Op.NewArray:
                        f.Pc = pc - 1;
                        ag.Alloc(48);
                        // A is the element count of a literal without spread, else 0; B, if set, names the table of its constants.
                        st[sp++] = JsValue.FromObject(ins.B == 0 ? new JsArray(f.Realm.ArrayPrototype, ins.A) : ConstantArray(f.Realm, f.Code, ins.B - 1));
                        break;
                    case Op.ArrayPush:
                        f.Pc = pc - 1;
                        {
                            JsValue v = st[--sp];
                            ((JsArray)st[sp - 1].Ref!).Push(v);
                            break;
                        }

                    case Op.Add:
                        f.Pc = pc - 1;
                        {
                            // Two numbers: only the payload changes, as neither has a reference.
                            ref JsValue b = ref st[--sp];
                            ref JsValue a = ref st[sp - 1];
                            if ((a._bits >> JsValue.NumberShift) != 0 && (b._bits >> JsValue.NumberShift) != 0)
                            {
                                a._bits = JsValue.NumberBits(a.Num + b.Num);
                            }
                            else
                            {
                                if (fc.Records(ag))
                                {
                                    fc.SawTypes(pc - 1, a, b);
                                }

                                if (!AddTexts(ag, ref a, ref b))
                                {
                                    a = Ops.Add(a, b);
                                }
                            }

                            break;
                        }

                    case Op.Sub:
                        f.Pc = pc - 1;
                        {
                            ref JsValue b = ref st[--sp];
                            ref JsValue a = ref st[sp - 1];
                            if ((a._bits >> JsValue.NumberShift) != 0 && (b._bits >> JsValue.NumberShift) != 0)
                            {
                                a._bits = JsValue.NumberBits(a.Num - b.Num);
                            }
                            else
                            {
                                if (fc.Records(ag))
                                {
                                    fc.SawTypes(pc - 1, a, b);
                                }

                                a = Ops.Arith(BinaryOp.Subtract, a, b);
                            }

                            break;
                        }

                    case Op.Mul:
                        f.Pc = pc - 1;
                        {
                            ref JsValue b = ref st[--sp];
                            ref JsValue a = ref st[sp - 1];
                            if ((a._bits >> JsValue.NumberShift) != 0 && (b._bits >> JsValue.NumberShift) != 0)
                            {
                                a._bits = JsValue.NumberBits(a.Num * b.Num);
                            }
                            else
                            {
                                if (fc.Records(ag))
                                {
                                    fc.SawTypes(pc - 1, a, b);
                                }

                                a = Ops.Arith(BinaryOp.Multiply, a, b);
                            }

                            break;
                        }

                    case Op.BitAnd:
                        f.Pc = pc - 1;
                        {
                            ref JsValue b = ref st[--sp];
                            ref JsValue a = ref st[sp - 1];
                            if ((a._bits >> JsValue.NumberShift) != 0 && (b._bits >> JsValue.NumberShift) != 0)
                            {
                                a._bits = JsValue.NumberBits(Ops.ToInt32(a.Num) & Ops.ToInt32(b.Num));
                            }
                            else
                            {
                                if (fc.Records(ag))
                                {
                                    fc.SawTypes(pc - 1, a, b);
                                }

                                a = Ops.Arith(BinaryOp.BitwiseAnd, a, b);
                            }

                            break;
                        }

                    case Op.BitOr:
                        f.Pc = pc - 1;
                        {
                            ref JsValue b = ref st[--sp];
                            ref JsValue a = ref st[sp - 1];
                            if ((a._bits >> JsValue.NumberShift) != 0 && (b._bits >> JsValue.NumberShift) != 0)
                            {
                                a._bits = JsValue.NumberBits(Ops.ToInt32(a.Num) | Ops.ToInt32(b.Num));
                            }
                            else
                            {
                                if (fc.Records(ag))
                                {
                                    fc.SawTypes(pc - 1, a, b);
                                }

                                a = Ops.Arith(BinaryOp.BitwiseOr, a, b);
                            }

                            break;
                        }

                    // What follows can call script, and so recurse: only the part that can't is a method of its own (see RunCold).
                    case Op.Div:
                    case Op.Mod:
                    case Op.BitXor:
                    case Op.Shl:
                    case Op.Shr:
                    case Op.UShr:
                        f.Pc = pc - 1;
                        sp--;
                        if (!RareArith(ins.Op, ref st[sp - 1], ref st[sp]))
                        {
                            if (fc.Records(ag))
                            {
                                fc.SawTypes(pc - 1, st[sp - 1], st[sp]);
                            }

                            st[sp - 1] = Ops.Arith(RareOperator(ins.Op), st[sp - 1], st[sp]);
                        }

                        break;
                    case Op.Plus:
                        f.Pc = pc - 1;
                        if ((st[sp - 1]._bits >> JsValue.NumberShift) == 0)
                        {
                            st[sp - 1] = JsValue.FromNumber(Ops.ToNumber(st[sp - 1]));
                        }

                        break;
                    case Op.GetElemMethod:
                        f.Pc = pc - 1;
                        {
                            JsValue o = st[sp - 2];
                            if ((o.Ref is not JsArray || !st[sp - 1].IsNumber) && fc.Records(ag))
                            {
                                fc.SawTypes(pc - 1, o, st[sp - 1]);
                            }

                            st[sp - 2] = GetElem(o, st[sp - 1], ag);
                            st[sp - 1] = o;
                            break;
                        }

                    case Op.Eq:
                        f.Pc = pc - 1;
                        sp--;
                        same = Ops.LooseEquals(st[sp - 1], st[sp]);
                        goto outcome;

                    case Op.Ne:
                        f.Pc = pc - 1;
                        sp--;
                        same = !Ops.LooseEquals(st[sp - 1], st[sp]);
                        goto outcome;

                    case Op.StrictEq:
                        f.Pc = pc - 1;
                        sp--;
                        same = Ops.StrictEquals(st[sp - 1], st[sp]);
                        goto outcome;

                    case Op.StrictNe:
                        f.Pc = pc - 1;
                        sp--;
                        same = !Ops.StrictEquals(st[sp - 1], st[sp]);
                        goto outcome;

                    case Op.Lt:
                        f.Pc = pc - 1;
                        {
                            ref JsValue b = ref st[--sp];
                            ref JsValue a = ref st[sp - 1];
                            if ((a._bits >> JsValue.NumberShift) != 0 && (b._bits >> JsValue.NumberShift) != 0)
                            {
                                same = a.Num < b.Num;
                            }
                            else
                            {
                                if (fc.Records(ag))
                                {
                                    fc.SawTypes(pc - 1, a, b);
                                }

                                same = Ops.LessThan(a, b, true) == 1;
                            }

                            goto outcome;
                        }

                    case Op.Gt:
                        f.Pc = pc - 1;
                        {
                            ref JsValue b = ref st[--sp];
                            ref JsValue a = ref st[sp - 1];
                            if ((a._bits >> JsValue.NumberShift) != 0 && (b._bits >> JsValue.NumberShift) != 0)
                            {
                                same = a.Num > b.Num;
                            }
                            else
                            {
                                if (fc.Records(ag))
                                {
                                    fc.SawTypes(pc - 1, a, b);
                                }

                                same = Ops.LessThan(b, a, false) == 1;
                            }

                            goto outcome;
                        }

                    case Op.Le:
                        f.Pc = pc - 1;
                        {
                            ref JsValue b = ref st[--sp];
                            ref JsValue a = ref st[sp - 1];
                            if ((a._bits >> JsValue.NumberShift) != 0 && (b._bits >> JsValue.NumberShift) != 0)
                            {
                                same = a.Num <= b.Num;
                            }
                            else
                            {
                                if (fc.Records(ag))
                                {
                                    fc.SawTypes(pc - 1, a, b);
                                }

                                same = Ops.LessThan(b, a, false) == 0;
                            }

                            goto outcome;
                        }

                    case Op.Ge:
                        f.Pc = pc - 1;
                        {
                            ref JsValue b = ref st[--sp];
                            ref JsValue a = ref st[sp - 1];
                            if ((a._bits >> JsValue.NumberShift) != 0 && (b._bits >> JsValue.NumberShift) != 0)
                            {
                                same = a.Num >= b.Num;
                            }
                            else
                            {
                                if (fc.Records(ag))
                                {
                                    fc.SawTypes(pc - 1, a, b);
                                }

                                same = Ops.LessThan(a, b, true) == 0;
                            }

                            goto outcome;
                        }

                    case Op.Not:
                        f.Pc = pc - 1;
                        same = !Ops.ToBoolean(st[sp - 1]);
                        goto outcome;
                    outcome:
                        st[sp - 1] = JsValue.FromBoolean(same);
                        break;

                    case Op.ToNumeric:
                        f.Pc = pc - 1;
                        if ((st[sp - 1]._bits >> JsValue.NumberShift) == 0)
                        {
                            st[sp - 1] = Ops.ToNumeric(st[sp - 1]);
                        }

                        break;
                    case Op.Inc:
                        f.Pc = pc - 1;
                        {
                            ref JsValue a = ref st[sp - 1];
                            if ((a._bits >> JsValue.NumberShift) != 0)
                            {
                                a._bits = JsValue.NumberBits(a.Num + 1);
                            }
                            else
                            {
                                a = JsValue.FromBigInt(BigMath.Step((BigInteger)a.Ref!, 1));
                            }

                            break;
                        }

                    case Op.Dec:
                        f.Pc = pc - 1;
                        {
                            ref JsValue a = ref st[sp - 1];
                            if ((a._bits >> JsValue.NumberShift) != 0)
                            {
                                a._bits = JsValue.NumberBits(a.Num - 1);
                            }
                            else
                            {
                                a = JsValue.FromBigInt(BigMath.Step((BigInteger)a.Ref!, -1));
                            }

                            break;
                        }

                    case Op.Jmp:
                        pc = ins.A;
                        break;
                    case Op.JmpBack:
                        f.Pc = pc - 1;
                        if (--ag.Fuel < 0)
                        {
                            ag.Tick();
                        }

                        pc = ins.A;
                        if (typeof(TTrace) == typeof(NoTrace) && Compiled(ag, fc) is not null)
                        {
                            hot = pc;
                            goto compiled;
                        }

                        break;
                    case Op.JmpIfFalse:
                        {
                            ref JsValue c = ref st[--sp];
                            if (!(c.Ref is null ? (c._bits >> JsValue.NumberShift) != 0 ? c.Num is > 0 or < 0 : c._bits == JsValue.TrueBits : Ops.ToBoolean(c)))
                            {
                                pc = ins.A;
                            }

                            break;
                        }

                    case Op.JmpIfTrue:
                        if (Ops.ToBoolean(st[--sp]))
                        {
                            pc = ins.A;
                        }

                        break;
                    case Op.JmpIfFalseKeep:
                        {
                            ref JsValue c = ref st[sp - 1];
                            if (!(c.Ref is null ? (c._bits >> JsValue.NumberShift) != 0 ? c.Num is > 0 or < 0 : c._bits == JsValue.TrueBits : Ops.ToBoolean(c)))
                            {
                                pc = ins.A;
                            }
                            else
                            {
                                sp--;
                            }

                            break;
                        }

                    case Op.JmpIfTrueKeep:
                        {
                            ref JsValue c = ref st[sp - 1];
                            if ((c.Ref is null ? (c._bits >> JsValue.NumberShift) != 0 ? c.Num is > 0 or < 0 : c._bits == JsValue.TrueBits : Ops.ToBoolean(c)))
                            {
                                pc = ins.A;
                            }
                            else
                            {
                                sp--;
                            }

                            break;
                        }

                    case Op.JmpIfNotNullishKeep:
                        if (st[sp - 1].Ref is not null || st[sp - 1]._bits > JsValue.NullBits)
                        {
                            pc = ins.A;
                        }
                        else
                        {
                            sp--;
                        }

                        break;
                    case Op.JmpIfNotUndefKeep:
                        if (st[sp - 1].Ref is not null || (st[sp - 1]._bits >> 32) != 0)
                        {
                            pc = ins.A;
                        }
                        else
                        {
                            sp--;
                        }

                        break;
                    case Op.JmpIfStrictEq:
                        f.Pc = pc - 1;
                        {
                            sp -= 2;
                            if (Ops.StrictEquals(st[sp], st[sp + 1]))
                            {
                                pc = ins.A;
                            }

                            break;
                        }

                    case Op.Throw:
                        // A host told of a rejection reads the place from the frame.
                        f.Pc = pc - 1;
                        thrown = st[--sp];
                        ag.Unwinding = new ThrowPoint(fc, pc - 1);
                        goto handle;
                    case Op.Rethrow:
                        f.Pc = pc - 1;
                        {
                            var pending = (PendingThrow)st[--sp].Ref!;
                            thrown = pending.Value;
                            ag.Unwinding = pending.At;
                            goto handle;
                        }
                    case Op.ReturnUndef:
                        st[sp++] = default;
                        goto case Op.Return;
                    case Op.Return:
                        f.Pc = pc - 1;
                        {
                            JsValue rv = st[--sp];
                            if (f.IsConstruct)
                            {
                                // 10.2.2 [[Construct]] steps 10-13 run after the body has finished, so a try block around the
                                // return statement cannot catch the TypeError or ReferenceError raised here.
                                f.Handlers?.Clear();
                                rv = ConstructResult(f, rv);
                            }

                            ag.CallDepth--;
                            f.State = FrameState.Completed;
                            if (f.Code.IsAsync && f.Owner is PromiseObject ap && !f.Code.IsGenerator && f.Code.Kind != FunctionKind.Module)
                            {
                                Promises.ResolveWith(ap, rv);
                                rv = JsValue.FromObject(ap);
                            }

                            if (f.IsEntry)
                            {
                                ag.Frame = f.Caller;
                                f.Sp = sp;
                                return rv;
                            }

                            Frame done = f;
                            f = f.Caller!;
                            ag.Frame = f;
                            SetRealm(ag, f.Realm);
                            if (done.TrapTarget is { } trapTarget)
                            {
                                done.TrapTarget = null;
                                FinishTrapRead(ag, trapTarget, f, rv);
                            }

                            st = f.Stack;
                            sp = f.Sp;
                            pc = f.Pc + 1;
                            code = f.Code.Ops;
                            fc = f.Code;
                            st[sp++] = rv;
                            if (typeof(TTrace) == typeof(NoTrace))
                            {
                                Frame.Recycle(done);
                            }
                            else
                            {
                                Frame.NoteRecycled(done);
                            }

                            if (typeof(TTrace) == typeof(NoTrace) && fc.Compiled is not null)
                            {
                                hot = pc;
                                goto compiled;
                            }

                            break;
                        }

                    // ---- calls ----
                    case Op.Call:
                        f.Pc = pc - 1;
                        {
                            int argc = ins.A;
                            int bs = sp - argc - 2;
                            JsValue fv = st[bs];
                            if (fv.Ref is ScriptFunction sf)
                            {
                                if (--ag.Fuel < 0)
                                {
                                    ag.Tick();
                                }

                                if (ag.CallDepth >= ag.Limits.MaxCallDepth)
                                {
                                    throw Errors.Range("Maximum call stack size exceeded");
                                }

                                if (fc.Records(ag))
                                {
                                    fc.SawCall(f.Pc, sf.Code);
                                }

                                Frame nf = PrepareFrame(ag, sf, st[bs + 1], st, bs + 2, argc, null);
                                f.Sp = bs;
                                nf.Caller = f;
                                f = nf;
                                f.Depth = ++ag.CallDepth;
                                ag.Frame = f;
                                SetRealm(ag, f.Realm);
                                st = f.Stack;
                                sp = f.Sp;
                                pc = 0;
                                code = f.Code.Ops;
                                fc = f.Code;
                                if (typeof(TTrace) == typeof(NoTrace) && Compiled(ag, fc) is not null)
                                {
                                    hot = 0;
                                    goto compiled;
                                }

                                break;
                            }

                            if (fv.Ref is NativeFunction nfn)
                            {
                                if (--ag.Fuel < 0)
                                {
                                    ag.Tick();
                                }

                                JsValue r;
                                JsValue cv = st[bs + 1];
                                if (nfn.Known != KnownBuiltin.None && Warm(ag, fc))
                                {
                                    fc.SawBuiltin(f.Pc, nfn, cv.Ref);
                                }

                                if (fc.Records(ag))
                                {
                                    fc.SawCall(f.Pc, nfn, cv.Ref);
                                }

                                JsValue c0 = argc == 1 ? st[bs + 2] : default;
                                if (ReferenceEquals(nfn.Fn, Builtins.CharCodeAt) && argc == 1 && c0.IsNumber && TryCharCode(cv.Ref, c0.Num, out char unit))
                                {
                                    // A string receiver and an index in range: the answer needs no conversion and cannot throw, so the
                                    // native-call bookkeeping (which only matters to errors raised inside the function) is skipped.
                                    r = JsValue.FromNumber(unit);
                                }
                                else
                                {
                                    r = nfn.Call(ag, cv, new ReadOnlySpan<JsValue>(st, bs + 2, argc));
                                }

                                sp = bs;
                                st[sp++] = r;
                                break;
                            }

                            if (fv.Ref is JsObject fo && fo.IsCallable)
                            {
                                if (--ag.Fuel < 0)
                                {
                                    ag.Tick();
                                }

                                if (fo is BoundFunction bound && fc.Records(ag))
                                {
                                    fc.SawBoundCall(f.Pc, bound);
                                }

                                JsValue r2 = fo.Call(st[bs + 1], new ReadOnlySpan<JsValue>(st, bs + 2, argc));
                                sp = bs;
                                st[sp++] = r2;
                                break;
                            }

                            throw Errors.NotAFunction(fc.NameAt(ins.B));
                        }

                    case Op.TailCall:
                    case Op.TailCallEval:
                        f.Pc = pc - 1;
                        {
                            int argc = ins.A;
                            int bs = sp - argc - 2;
                            if (st[bs].Ref is ScriptFunction sf && !f.IsConstruct && (f.TrapTarget is null || !(sf.Code.IsAsync || sf.Code.IsGenerator)))
                            {
                                // ECMA-262 PrepareForTailCall (7.3.?): the callee takes this frame's place, so depth does not grow.
                                if (--ag.Fuel < 0)
                                {
                                    ag.Tick();
                                }

                                Frame nf = PrepareFrame(ag, sf, st[bs + 1], st, bs + 2, argc, null);
                                f.Sp = bs;
                                f.State = FrameState.Completed;
                                nf.Caller = f.Caller;
                                nf.Depth = f.Depth;
                                nf.IsEntry = f.IsEntry;
                                nf.TrapTarget = f.TrapTarget;
                                f.TrapTarget = null;
                                if (f.IsEntry && entry.Nested)
                                {
                                    // Frameless code made the entry frame: it finishes with the frame that returns to it (Jit.FreeToFramed).
                                    entry.Replacement = nf;
                                }

                                f = nf;
                                ag.Frame = f;
                                SetRealm(ag, f.Realm);
                                st = f.Stack;
                                sp = f.Sp;
                                pc = 0;
                                code = f.Code.Ops;
                                fc = f.Code;
                                break;
                            }

                            if (ins.Op == Op.TailCallEval)
                            {
                                goto case Op.CallEval;
                            }

                            goto case Op.Call;
                        }

                    case Op.New:
                        f.Pc = pc - 1;
                        {
                            int argc = ins.A;
                            int bs = sp - argc - 1;
                            JsValue cv = st[bs];
                            if (cv.Ref is ScriptFunction sf && sf.IsConstructor)
                            {
                                if (--ag.Fuel < 0)
                                {
                                    ag.Tick();
                                }

                                if (ag.CallDepth >= ag.Limits.MaxCallDepth)
                                {
                                    throw Errors.Range("Maximum call stack size exceeded");
                                }

                                if (fc.Records(ag))
                                {
                                    fc.SawCall(f.Pc, sf.Code);
                                }

                                Frame nf = PrepareFrame(ag, sf, default, st, bs + 1, argc, sf);
                                f.Sp = bs;
                                nf.Caller = f;
                                f = nf;
                                f.Depth = ++ag.CallDepth;
                                ag.Frame = f;
                                SetRealm(ag, f.Realm);
                                st = f.Stack;
                                sp = f.Sp;
                                pc = 0;
                                code = f.Code.Ops;
                                fc = f.Code;
                                if (typeof(TTrace) == typeof(NoTrace) && Compiled(ag, fc) is not null)
                                {
                                    hot = 0;
                                    goto compiled;
                                }

                                break;
                            }

                            if (cv.Ref is JsObject co && co.IsConstructor)
                            {
                                JsValue r = co.Construct(new ReadOnlySpan<JsValue>(st, bs + 1, argc), co);
                                sp = bs;
                                st[sp++] = r;
                                break;
                            }

                            throw Errors.Type(fc.NameAt(ins.B) + " is not a constructor");
                        }

                    // Both are in the loop, not in RunCold: every derived constructor whose arguments can run code goes through them.
                    case Op.SuperConstructor:
                        f.Pc = pc - 1;
                        st[sp++] = SuperConstructorOf(f);
                        break;
                    case Op.SuperCallOn:
                        f.Pc = pc - 1;
                        sp = SuperCallOn(f, st, sp, ins.A);
                        break;

                    case Op.SuperCall:
                        f.Pc = pc - 1;
                        {
                            JsValue[] args = SuperArguments(f, st, sp, ins.A);
                            sp -= Math.Max(ins.A, 0);
                            st[sp] = SuperCall(f, args);
                            sp++;
                            break;
                        }

                    case Op.CallEval:
                    case Op.CallEvalSpread:
                        f.Pc = pc - 1;
                        {
                            JsValue[] args;
                            int bs;
                            if (ins.Op != Op.CallEvalSpread)
                            {
                                args = new JsValue[ins.A];
                                Array.Copy(st, sp - ins.A, args, 0, ins.A);
                                bs = sp - ins.A - 2;
                            }
                            else
                            {
                                args = ArgsFromArray(st[--sp]);
                                bs = sp - 2;
                            }

                            JsValue fv = st[bs];
                            if (fv.Ref is JsObject eo && ReferenceEquals(eo, f.Realm.EvalFunction))
                            {
                                sp = bs;
                                f.Sp = sp;
                                string? evalCode = args.Length == 0 ? null : args[0].IsString ? args[0].AsString : Builtins.CodeForEval(f.Realm, args[0]);
                                if (evalCode is null)
                                {
                                    st[sp++] = args.Length == 0 ? default : args[0];
                                    break;
                                }

                                // A direct eval is a built-in call that does not pass through the function object.
                                ag.EnterNative();
                                Frame ef = PrepareDirectEval(ag, f, evalCode, args[0], ins.Op != Op.CallEvalSpread ? ins.B : EvalFlagsFor(f) | ins.A);
                                ef.Caller = f;
                                f = ef;
                                f.Depth = ++ag.CallDepth;
                                ag.Frame = f;
                                st = f.Stack;
                                sp = f.Sp;
                                pc = 0;
                                code = f.Code.Ops;
                                fc = f.Code;
                                break;
                            }

                            JsValue r = CallValue(fv, st[bs + 1], args, ins.Op != Op.CallEvalSpread ? "eval" : fc.NameAt(ins.B));
                            sp = bs;
                            st[sp++] = r;
                            break;
                        }

                    case Op.MakeClosure:
                        f.Pc = pc - 1;
                        st[sp++] = JsValue.FromObject(MakeClosure(f, fc.Functions[ins.A]));
                        break;

                    // ---- iteration ----
                    case Op.AsyncIterCloseStart:
                        f.Pc = pc - 1;
                        {
                            JsValue ret = Ops.GetMethod(st[sp - 2 - ins.B], "return");
                            if (ret.IsUndefined)
                            {
                                pc = ins.A;
                            }
                            else
                            {
                                st[sp] = ((JsObject)ret.Ref!).Call(st[sp - 2 - ins.B], default);
                                sp++;
                            }

                            break;
                        }

                    case Op.GenStart:
                        f.Pc = pc;
                        f.Sp = sp;
                        f.ArgArr = null;
                        if (f.Code.Kind == FunctionKind.Module)
                        {
                            f.State = FrameState.SuspendedStart;
                            ag.CallDepth--;
                            ag.Frame = f.Caller;
                            return default;
                        }
                        else
                        {
                            JsValue gen = Generators.Create(f);
                            ag.CallDepth--;
                            f.State = FrameState.SuspendedStart;
                            f.Handlers = null;
                            if (f.IsEntry)
                            {
                                ag.Frame = f.Caller;
                                return gen;
                            }

                            f = f.Caller!;
                            ag.Frame = f;
                            SetRealm(ag, f.Realm);
                            st = f.Stack;
                            sp = f.Sp;
                            pc = f.Pc + 1;
                            code = f.Code.Ops;
                            fc = f.Code;
                            st[sp++] = gen;
                            break;
                        }

                    case Op.Yield:
                        {
                            JsValue v = st[--sp];
                            f.Sp = sp;
                            f.Pc = pc;
                            f.State = FrameState.SuspendedYield;
                            ag.CallDepth--;
                            ag.Frame = f.Caller;
                            return v;
                        }

                    case Op.YieldStar:
                        f.Pc = pc - 1;
                        {
                            // [iterator, next, received] -> either suspends (re-executed on resume) or leaves [result].
                            int starSp = sp;
                            YieldStarResult yr = Generators.YieldStarStep(f, st, ref starSp, ins.B == 1);
                            sp = starSp;
                            if (yr.Kind == YieldStarKind.Yield)
                            {
                                f.Sp = sp;
                                f.Pc = pc;
                                f.State = FrameState.SuspendedYield;
                                ag.CallDepth--;
                                ag.Frame = f.Caller;
                                return yr.Value;
                            }

                            if (yr.Kind == YieldStarKind.Await)
                            {
                                f.Sp = sp;
                                f.Pc = pc;
                                f.State = FrameState.Awaiting;
                                ag.CallDepth--;
                                if (!Generators.AwaitInFrame(f, yr.Value, f.StarUnwrap ? st : null, sp))
                                {
                                    pc--;
                                    break;
                                }

                                ag.Frame = f.Caller;
                                return default;
                            }

                            if (yr.Kind == YieldStarKind.Return)
                            {
                                pc = ins.A;
                            }
                            else if (yr.Kind == YieldStarKind.ReturnNow)
                            {
                                pc = ins.A + 1; // past the Await the return path of an async generator starts with
                            }

                            break;
                        }

                    case Op.Await:
                        {
                            JsValue v = st[--sp];
                            f.Sp = sp;
                            f.Pc = pc;
                            f.State = FrameState.Awaiting;
                            ag.CallDepth--;
                            Generators.AwaitInFrame(f, v);
                            if (f.IsEntry)
                            {
                                ag.Frame = f.Caller;

                                // Native code that called an async function (Array.prototype.map, a host call, ScriptEngine) gets its promise at the
                                // first suspension, as a call from script does. When the job queue resumes the frame the value is ignored.
                                return f.Owner is PromiseObject own && f.Code.IsAsync && !f.Code.IsGenerator && f.Code.Kind != FunctionKind.Module
                                    ? JsValue.FromObject(own)
                                    : default;
                            }

                            // First suspension of an async function called from script: hand the promise to the caller.
                            f.IsEntry = true;
                            Frame callee = f;
                            f = f.Caller!;
                            callee.Caller = null;
                            ag.Frame = f;
                            SetRealm(ag, f.Realm);
                            st = f.Stack;
                            sp = f.Sp;
                            pc = f.Pc + 1;
                            code = f.Code.Ops;
                            fc = f.Code;
                            st[sp++] = JsValue.FromObject((JsObject)callee.Owner!);
                            break;
                        }

                    default:
                        f.Pc = pc - 1;
                        (sp, pc) = RunCold(ag, f, st, fc, ins, sp, pc);
                        break;
                }

                continue;
            handle:
                threw = true;
                return thrown;
            }
    }
    // </interpreter-loop>
}
