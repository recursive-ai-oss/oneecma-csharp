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
                args.CopyTo(own);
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
        // the frame's own size counts against the host's reserve, as where the loop enters compiled code; without room it is interpreted
        if (!ag.HasHostRoom(Agent.CompiledMargin(f.Code)))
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
            throw Faults.FromInterpreter(e, Where(ag.Frame!));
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
    private static string Where(Frame at) => " (in " + at.Code.Name + " at op " + at.Code.Ops[Math.Max(0, at.Pc)].Op + ")";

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
        TTrace tracer = default;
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
                        code = f.Code.Ops;
                        fc = f.Code;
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
                    code = f.Code.Ops;
                    fc = f.Code;
                }
            }

            try
            {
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
                while (true)
                {
                    Instr ins = code[pc];
                    f.Pc = pc;
                    pc++;
                    tracer.OnOp(f, ins, pc - 1, st, sp);
                    switch (ins.Op)
                    {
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
                            JsValue.Copy(ref st[sp++], fc.Consts[ins.A]);
                            break;
                        case Op.Pop:
                            sp--;
                            break;
                        case Op.Dup:
                            JsValue.Copy(ref st[sp], st[sp - 1]);
                            sp++;
                            break;
                        case Op.Swap:
                            (st[sp - 1], st[sp - 2]) = (st[sp - 2], st[sp - 1]);
                            break;
                        case Op.LoadLocal:
                            JsValue.Copy(ref st[sp++], st[ins.A]);
                            break;
                        case Op.StoreLocal:
                            JsValue.Copy(ref st[ins.A], st[--sp]);
                            break;
                        case Op.SetLocal:
                            JsValue.Copy(ref st[ins.A], st[sp - 1]);
                            break;
                        case Op.FCmpLocalInt:
                        case Op.FCmpSlotInt:
                            {
                                ref JsValue fv = ref (ins.Op == Op.FCmpLocalInt ? ref st[ins.A] : ref SlotRef(f.Env!, ins.A, ins.B));
                                if (fv.IsNumber)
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
                            f.Pc = pc;
                            pc++;
                            goto case Op.Add;

                        case Op.FStore2:
                            {
                                JsValue sv = st[--sp];
                                JsValue.Copy(ref st[ins.A], sv);
                                JsValue.Copy(ref st[ins.B], sv);
                                pc += 2;
                                break;
                            }

                        case Op.FAddIntLocalC:
                            {
                                ref JsValue fv = ref st[ins.A];
                                if (fv.IsNumber)
                                {
                                    JsValue nv = JsValue.FromNumber(fv.Num + code[pc].A);
                                    fv = nv;
                                    st[ins.B] = nv;
                                    pc += 5;
                                    break;
                                }

                                goto case Op.LoadLocal;
                            }

                        case Op.FIncLocal:
                        case Op.FIncSlot:
                            {
                                ref JsValue fv = ref (ins.Op == Op.FIncLocal ? ref st[ins.A] : ref SlotRef(f.Env!, ins.A, ins.B));
                                if (fv.IsNumber)
                                {
                                    fv = JsValue.FromNumber(fv.Num + 1);
                                    pc += 3;
                                    break;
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
                                if (fv.IsNumber)
                                {
                                    fv = JsValue.FromNumber(fv.Num + code[pc].A);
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
                                JsValue b = st[sp - 1];
                                JsValue a = st[sp - 2];
                                if (a.IsNumber && b.IsNumber)
                                {
                                    sp -= 2;
                                    pc = a.Num < b.Num ? pc + 1 : code[pc].A;
                                    break;
                                }

                                goto case Op.Lt;
                            }

                        case Op.FLeJf:
                            {
                                JsValue b = st[sp - 1];
                                JsValue a = st[sp - 2];
                                if (a.IsNumber && b.IsNumber)
                                {
                                    sp -= 2;
                                    pc = a.Num <= b.Num ? pc + 1 : code[pc].A;
                                    break;
                                }

                                goto case Op.Le;
                            }

                        case Op.FGtJf:
                            {
                                JsValue b = st[sp - 1];
                                JsValue a = st[sp - 2];
                                if (a.IsNumber && b.IsNumber)
                                {
                                    sp -= 2;
                                    pc = a.Num > b.Num ? pc + 1 : code[pc].A;
                                    break;
                                }

                                goto case Op.Gt;
                            }

                        case Op.FGeJf:
                            {
                                JsValue b = st[sp - 1];
                                JsValue a = st[sp - 2];
                                if (a.IsNumber && b.IsNumber)
                                {
                                    sp -= 2;
                                    pc = a.Num >= b.Num ? pc + 1 : code[pc].A;
                                    break;
                                }

                                goto case Op.Ge;
                            }

                        case Op.FStrictEqJf:
                            {
                                JsValue b = st[sp - 1];
                                JsValue a = st[sp - 2];
                                if (a.IsNumber && b.IsNumber)
                                {
                                    sp -= 2;
                                    pc = a.Num == b.Num ? pc + 1 : code[pc].A;
                                    break;
                                }

                                goto case Op.StrictEq;
                            }

                        case Op.FStrictNeJf:
                            {
                                JsValue b = st[sp - 1];
                                JsValue a = st[sp - 2];
                                if (a.IsNumber && b.IsNumber)
                                {
                                    sp -= 2;
                                    pc = a.Num != b.Num ? pc + 1 : code[pc].A;
                                    break;
                                }

                                goto case Op.StrictNe;
                            }

                        case Op.LoadLocalChecked:
                            {
                                JsValue v = st[ins.A];
                                if (v.IsTdz)
                                {
                                    throw Errors.Reference("Cannot access '" + fc.Names[ins.B] + "' before initialization");
                                }

                                JsValue.Copy(ref st[sp++], v);
                                break;
                            }

                        case Op.StoreLocalChecked:
                            if (st[ins.A].IsTdz)
                            {
                                throw Errors.Reference("Cannot access '" + fc.Names[ins.B] + "' before initialization");
                            }

                            JsValue.Copy(ref st[ins.A], st[--sp]);
                            break;
                        case Op.InitLocalTdz:
                            for (int i = 0; i < ins.B; i++)
                            {
                                st[ins.A + i] = JsValue.Tdz;
                            }

                            break;
                        case Op.ChargeEnv:
                            ag.Alloc(ins.A);
                            break;

                        // ---- bindings ----
                        case Op.LoadSlot:
                            {
                                Env e = f.Env!;
                                for (int h = ins.A; h > 0; h--)
                                {
                                    e = e.Parent!;
                                }

                                JsValue.Copy(ref st[sp++], e.Slots[ins.B]);
                                break;
                            }

                        case Op.LoadSlotChecked:
                            {
                                Env e = f.Env!;
                                for (int h = ins.A; h > 0; h--)
                                {
                                    e = e.Parent!;
                                }

                                JsValue v = e.Slots[ins.B];
                                if (v.IsTdz)
                                {
                                    throw Errors.Reference("Cannot access '" + e.Info!.Names[ins.B] + "' before initialization");
                                }

                                JsValue.Copy(ref st[sp++], v);
                                break;
                            }

                        case Op.StoreSlot:
                            {
                                Env e = f.Env!;
                                for (int h = ins.A; h > 0; h--)
                                {
                                    e = e.Parent!;
                                }

                                JsValue.Copy(ref e.Slots[ins.B], st[--sp]);
                                break;
                            }

                        case Op.StoreSlotChecked:
                            {
                                Env e = f.Env!;
                                for (int h = ins.A; h > 0; h--)
                                {
                                    e = e.Parent!;
                                }

                                if (e.Slots[ins.B].IsTdz)
                                {
                                    throw Errors.Reference("Cannot access '" + e.Info!.Names[ins.B] + "' before initialization");
                                }

                                JsValue.Copy(ref e.Slots[ins.B], st[--sp]);
                                break;
                            }

                        case Op.InitSlot:
                            {
                                Env e = f.Env!;
                                for (int h = ins.A; h > 0; h--)
                                {
                                    e = e.Parent!;
                                }

                                JsValue.Copy(ref e.Slots[ins.B], st[--sp]);
                                break;
                            }

                        case Op.LoadGlobal:
                            st[sp++] = LoadGlobal(f.Realm, fc.Names[ins.A], fc.Cache(ins.B));
                            break;
                        case Op.StoreGlobal:
                            StoreGlobal(f.Realm, fc.Names[ins.A], st[--sp], fc.Cache(ins.B >> 1), (ins.B & 1) != 0);
                            break;
                        case Op.PushScope:
                            f.Env = Env.Obtain(f.Env, fc.Scopes[ins.A]);
                            break;
                        case Op.PopScope:
                            f.Env = typeof(TTrace) == typeof(NoTrace) ? Env.Leave(f.Env!) : f.Env!.Parent;
                            break;
                        case Op.CopyScope:
                            f.Env = f.Env!.Copy();
                            break;
                        case Op.LoadArg:
                            JsValue.Copy(ref st[sp++], ins.A < f.ArgCount ? f.ArgArr![f.ArgOff + ins.A] : default);
                            break;
                        case Op.LoadThis:
                            {
                                JsValue t = f.Context.This;
                                if (t.IsTdz)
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
                                    st[sp - 1] = JsValue.FromNumber(la.Length);
                                    break;
                                }

                                goto case Op.GetProp;
                            }

                        case Op.GetProp:
                            {
                                JsValue o = st[sp - 1];
                                if (o.Ref is JsObject obj)
                                {
                                    PropCache c = fc.Cache(ins.B);
                                    if (ReferenceEquals(obj.Shape, c.Shape))
                                    {
                                        if (c.Holder is null)
                                        {
                                            JsValue.Copy(ref st[sp - 1], obj.Slots[c.Slot]);
                                            break;
                                        }

                                        if (ReferenceEquals(c.Holder.Shape, c.HolderShape))
                                        {
                                            JsValue.Copy(ref st[sp - 1], c.Holder.Slots[c.Slot]);
                                            break;
                                        }
                                    }

                                    st[sp - 1] = GetPropSlow(ag, obj, o, fc.Names[ins.A], c);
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
                                        fnv = GetPropSlow(ag, obj, o, fc.Names[ins.A], c);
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
                            {
                                JsValue k = st[--sp];
                                JsValue o = st[sp - 1];
                                st[sp - 1] = GetElem(o, k);
                                break;
                            }

                        case Op.GetElemMethod:
                            {
                                JsValue k = st[sp - 1];
                                JsValue o = st[sp - 2];
                                st[sp - 2] = GetElem(o, k);
                                st[sp - 1] = o;
                                break;
                            }

                        case Op.SetElem:
                            {
                                JsValue v = st[--sp];
                                JsValue k = st[--sp];
                                JsValue o = st[sp - 1];
                                SetElem(o, k, v, fc.Strict);
                                JsValue.Copy(ref st[sp - 1], v);
                                break;
                            }

                        case Op.NewObject:
                            ag.Alloc(64);
                            st[sp++] = JsValue.FromObject(NewLiteral(f.Realm, ins.A));
                            break;
                        case Op.NewArray:
                            ag.Alloc(48);
                            // A is the element count of a literal without spread, else 0.
                            st[sp++] = JsValue.FromObject(new JsArray(f.Realm.ArrayPrototype, ins.A));
                            break;
                        case Op.ArrayPush:
                            {
                                JsValue v = st[--sp];
                                ((JsArray)st[sp - 1].Ref!).Push(v);
                                break;
                            }

                        case Op.Add:
                            {
                                JsValue b = st[--sp];
                                JsValue a = st[sp - 1];
                                if (a.IsNumber && b.IsNumber)
                                {
                                    st[sp - 1] = JsValue.FromNumber(a.Num + b.Num);
                                }
                                else if (a.IsString && b.IsString)
                                {
                                    st[sp - 1] = Ops.Concat(ag, a, b);
                                }
                                else if (a.IsString && b.IsNumber)
                                {
                                    st[sp - 1] = Ops.Concat(ag, a, JsValue.FromString(Ops.NumberToStr(b.Num)));
                                }
                                else
                                {
                                    st[sp - 1] = Ops.Add(a, b);
                                }

                                break;
                            }

                        case Op.Sub:
                            {
                                JsValue b = st[--sp];
                                JsValue a = st[sp - 1];
                                // Stored in its own branch: a number has no reference, and the JIT then needs no write barrier.
                                if (a.IsNumber && b.IsNumber)
                                {
                                    st[sp - 1] = JsValue.FromNumber(a.Num - b.Num);
                                }
                                else
                                {
                                    st[sp - 1] = Ops.Arith(BinaryOp.Subtract, a, b);
                                }
                                break;
                            }

                        case Op.Mul:
                            {
                                JsValue b = st[--sp];
                                JsValue a = st[sp - 1];
                                // Stored in its own branch: a number has no reference, and the JIT then needs no write barrier.
                                if (a.IsNumber && b.IsNumber)
                                {
                                    st[sp - 1] = JsValue.FromNumber(a.Num * b.Num);
                                }
                                else
                                {
                                    st[sp - 1] = Ops.Arith(BinaryOp.Multiply, a, b);
                                }
                                break;
                            }

                        case Op.Div:
                            {
                                JsValue b = st[--sp];
                                JsValue a = st[sp - 1];
                                // Stored in its own branch: a number has no reference, and the JIT then needs no write barrier.
                                if (a.IsNumber && b.IsNumber)
                                {
                                    st[sp - 1] = JsValue.FromNumber(a.Num / b.Num);
                                }
                                else
                                {
                                    st[sp - 1] = Ops.Arith(BinaryOp.Divide, a, b);
                                }
                                break;
                            }

                        case Op.Mod:
                            {
                                JsValue b = st[--sp];
                                JsValue a = st[sp - 1];
                                // Stored in its own branch: a number has no reference, and the JIT then needs no write barrier.
                                if (a.IsNumber && b.IsNumber)
                                {
                                    st[sp - 1] = JsValue.FromNumber(Ops.Remainder(a.Num, b.Num));
                                }
                                else
                                {
                                    st[sp - 1] = Ops.Arith(BinaryOp.Remainder, a, b);
                                }
                                break;
                            }

                        case Op.BitAnd:
                            {
                                JsValue b = st[--sp];
                                JsValue a = st[sp - 1];
                                // Stored in its own branch: a number has no reference, and the JIT then needs no write barrier.
                                if (a.IsNumber && b.IsNumber)
                                {
                                    st[sp - 1] = JsValue.FromNumber(Ops.ToInt32(a.Num) & Ops.ToInt32(b.Num));
                                }
                                else
                                {
                                    st[sp - 1] = Ops.Arith(BinaryOp.BitwiseAnd, a, b);
                                }
                                break;
                            }

                        case Op.BitOr:
                            {
                                JsValue b = st[--sp];
                                JsValue a = st[sp - 1];
                                // Stored in its own branch: a number has no reference, and the JIT then needs no write barrier.
                                if (a.IsNumber && b.IsNumber)
                                {
                                    st[sp - 1] = JsValue.FromNumber(Ops.ToInt32(a.Num) | Ops.ToInt32(b.Num));
                                }
                                else
                                {
                                    st[sp - 1] = Ops.Arith(BinaryOp.BitwiseOr, a, b);
                                }
                                break;
                            }

                        case Op.BitXor:
                            {
                                JsValue b = st[--sp];
                                JsValue a = st[sp - 1];
                                // Stored in its own branch: a number has no reference, and the JIT then needs no write barrier.
                                if (a.IsNumber && b.IsNumber)
                                {
                                    st[sp - 1] = JsValue.FromNumber(Ops.ToInt32(a.Num) ^ Ops.ToInt32(b.Num));
                                }
                                else
                                {
                                    st[sp - 1] = Ops.Arith(BinaryOp.BitwiseXor, a, b);
                                }
                                break;
                            }

                        case Op.Shl:
                            {
                                JsValue b = st[--sp];
                                JsValue a = st[sp - 1];
                                st[sp - 1] = a.IsNumber && b.IsNumber ? JsValue.FromNumber(Ops.ToInt32(a.Num) << (Ops.ToInt32(b.Num) & 31)) : Ops.Arith(BinaryOp.ShiftLeft, a, b);
                                break;
                            }

                        case Op.Shr:
                            {
                                JsValue b = st[--sp];
                                JsValue a = st[sp - 1];
                                st[sp - 1] = a.IsNumber && b.IsNumber ? JsValue.FromNumber(Ops.ToInt32(a.Num) >> (Ops.ToInt32(b.Num) & 31)) : Ops.Arith(BinaryOp.ShiftRight, a, b);
                                break;
                            }

                        case Op.UShr:
                            {
                                JsValue b = st[--sp];
                                JsValue a = st[sp - 1];
                                st[sp - 1] = a.IsNumber && b.IsNumber ? JsValue.FromNumber(Ops.ToUint32(a.Num) >> (Ops.ToInt32(b.Num) & 31)) : Ops.Arith(BinaryOp.UnsignedShiftRight, a, b);
                                break;
                            }

                        case Op.Eq:
                            {
                                JsValue b = st[--sp];
                                st[sp - 1] = JsValue.FromBoolean(Ops.LooseEquals(st[sp - 1], b));
                                break;
                            }

                        case Op.Ne:
                            {
                                JsValue b = st[--sp];
                                st[sp - 1] = JsValue.FromBoolean(!Ops.LooseEquals(st[sp - 1], b));
                                break;
                            }

                        case Op.StrictEq:
                            {
                                JsValue b = st[--sp];
                                st[sp - 1] = JsValue.FromBoolean(Ops.StrictEquals(st[sp - 1], b));
                                break;
                            }

                        case Op.StrictNe:
                            {
                                JsValue b = st[--sp];
                                st[sp - 1] = JsValue.FromBoolean(!Ops.StrictEquals(st[sp - 1], b));
                                break;
                            }

                        case Op.Lt:
                            {
                                JsValue b = st[--sp];
                                JsValue a = st[sp - 1];
                                st[sp - 1] = JsValue.FromBoolean(a.IsNumber && b.IsNumber ? a.Num < b.Num : Ops.LessThan(a, b, true) == 1);
                                break;
                            }

                        case Op.Gt:
                            {
                                JsValue b = st[--sp];
                                JsValue a = st[sp - 1];
                                st[sp - 1] = JsValue.FromBoolean(a.IsNumber && b.IsNumber ? a.Num > b.Num : Ops.LessThan(b, a, false) == 1);
                                break;
                            }

                        case Op.Le:
                            {
                                JsValue b = st[--sp];
                                JsValue a = st[sp - 1];
                                st[sp - 1] = JsValue.FromBoolean(a.IsNumber && b.IsNumber ? a.Num <= b.Num : Ops.LessThan(b, a, false) == 0);
                                break;
                            }

                        case Op.Ge:
                            {
                                JsValue b = st[--sp];
                                JsValue a = st[sp - 1];
                                st[sp - 1] = JsValue.FromBoolean(a.IsNumber && b.IsNumber ? a.Num >= b.Num : Ops.LessThan(a, b, true) == 0);
                                break;
                            }

                        case Op.Plus:
                            st[sp - 1] = JsValue.FromNumber(Ops.ToNumber(st[sp - 1]));
                            break;
                        case Op.Not:
                            st[sp - 1] = JsValue.FromBoolean(!Ops.ToBoolean(st[sp - 1]));
                            break;
                        case Op.ToNumeric:
                            if (!st[sp - 1].IsNumber)
                            {
                                st[sp - 1] = Ops.ToNumeric(st[sp - 1]);
                            }

                            break;
                        case Op.Inc:
                            {
                                JsValue a = st[sp - 1];
                                // Stored in its own branch: a number has no reference, and the JIT then needs no write barrier.
                                if (a.IsNumber)
                                {
                                    st[sp - 1] = JsValue.FromNumber(a.Num + 1);
                                }
                                else
                                {
                                    st[sp - 1] = JsValue.FromBigInt(BigMath.Step((BigInteger)a.Ref!, 1));
                                }
                                break;
                            }

                        case Op.Dec:
                            {
                                JsValue a = st[sp - 1];
                                // Stored in its own branch: a number has no reference, and the JIT then needs no write barrier.
                                if (a.IsNumber)
                                {
                                    st[sp - 1] = JsValue.FromNumber(a.Num - 1);
                                }
                                else
                                {
                                    st[sp - 1] = JsValue.FromBigInt(BigMath.Step((BigInteger)a.Ref!, -1));
                                }
                                break;
                            }

                        case Op.Jmp:
                            pc = ins.A;
                            break;
                        case Op.JmpBack:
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
                                JsValue c = st[--sp];
                                if (c.IsNumber ? c.Num == 0 || double.IsNaN(c.Num) : c.Ref is null ? !c.IsTrue : !Ops.ToBoolean(c))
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
                            if (!Ops.ToBoolean(st[sp - 1]))
                            {
                                pc = ins.A;
                            }
                            else
                            {
                                sp--;
                            }

                            break;
                        case Op.JmpIfTrueKeep:
                            if (Ops.ToBoolean(st[sp - 1]))
                            {
                                pc = ins.A;
                            }
                            else
                            {
                                sp--;
                            }

                            break;
                        case Op.JmpIfNotNullishKeep:
                            if (!st[sp - 1].IsNullish)
                            {
                                pc = ins.A;
                            }
                            else
                            {
                                sp--;
                            }

                            break;
                        case Op.JmpIfNotUndefKeep:
                            if (!st[sp - 1].IsUndefined)
                            {
                                pc = ins.A;
                            }
                            else
                            {
                                sp--;
                            }

                            break;
                        case Op.JmpNullishUndef:
                            if (st[sp - 1].IsNullish)
                            {
                                st[sp - 1] = default;
                                pc = ins.A;
                            }

                            break;
                        case Op.JmpNullishUndef2:
                            if (st[sp - 2].IsNullish)
                            {
                                sp -= 1;
                                st[sp - 1] = default;
                                pc = ins.A;
                            }

                            break;
                        case Op.JmpIfStrictEq:
                            {
                                JsValue b = st[--sp];
                                JsValue a = st[--sp];
                                if (Ops.StrictEquals(a, b))
                                {
                                    pc = ins.A;
                                }

                                break;
                            }

                        case Op.TryEnter:
                            (f.Handlers ??= new List<Handler>(2)).Add(new Handler { Pc = ins.A, Sp = sp - ins.B, Env = f.Env });
                            break;
                        case Op.TryLeave:
                            f.Handlers!.RemoveAt(f.Handlers.Count - 1);
                            break;
                        case Op.Throw:
                            thrown = st[--sp];
                            ag.Unwinding = new ThrowPoint(fc, pc - 1);
                            hasThrown = true;
                            goto handle;
                        case Op.Rethrow:
                            {
                                var pending = (PendingThrow)st[--sp].Ref!;
                                thrown = pending.Value;
                                ag.Unwinding = pending.At;
                                hasThrown = true;
                                goto handle;
                            }
                        case Op.ReturnUndef:
                            st[sp++] = default;
                            goto case Op.Return;
                        case Op.Return:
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

                                    JsValue r2 = fo.Call(st[bs + 1], new ReadOnlySpan<JsValue>(st, bs + 2, argc));
                                    sp = bs;
                                    st[sp++] = r2;
                                    break;
                                }

                                throw Errors.NotAFunction(fc.NameAt(ins.B));
                            }

                        case Op.TailCall:
                        case Op.TailCallEval:
                            {
                                int argc = ins.A;
                                int bs = sp - argc - 2;
                                if (st[bs].Ref is ScriptFunction sf && !f.IsConstruct)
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
                            st[sp++] = SuperConstructorOf(f);
                            break;
                        case Op.SuperCallOn:
                            sp = SuperCallOn(f, st, sp, ins.A);
                            break;
                        case Op.SuperCall:
                            {
                                JsValue[] args;
                                if (ins.A < 0)
                                {
                                    args = new JsValue[f.ArgCount];
                                    Array.Copy(f.ArgArr!, f.ArgOff, args, 0, f.ArgCount);
                                }
                                else
                                {
                                    args = new JsValue[ins.A];
                                    Array.Copy(st, sp - ins.A, args, 0, ins.A);
                                    sp -= ins.A;
                                }

                                st[sp++] = SuperCall(f, args);
                                break;
                            }

                        case Op.CallEval:
                        case Op.CallEvalSpread:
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
                                    if (args.Length == 0 || !args[0].IsString)
                                    {
                                        st[sp++] = args.Length == 0 ? default : args[0];
                                        break;
                                    }

                                    // A direct eval is a built-in call that does not pass through the function object.
                                    ag.EnterNative();
                                    Frame ef = PrepareDirectEval(ag, f, args[0].AsString, ins.Op != Op.CallEvalSpread ? ins.B : EvalFlagsFor(f) | ins.A);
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
                            st[sp++] = JsValue.FromObject(MakeClosure(f, fc.Functions[ins.A]));
                            break;

                        // ---- iteration ----
                        case Op.AsyncIterCloseStart:
                            {
                                var it = st[sp - 2 - ins.B];
                                JsValue ret = Ops.GetMethod(it, "return");
                                if (ret.IsUndefined)
                                {
                                    pc = ins.A;
                                }
                                else
                                {
                                    st[sp++] = ((JsObject)ret.Ref!).Call(it, default);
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
                            (sp, pc) = RunCold(ag, f, st, fc, ins, sp, pc);
                            break;
                    }

                    continue;
                handle:
                    break;
                }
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
                // The unwinding above sets the stack pointer and the program counter from the handler it finds. Defining the registers of the
                // dispatch loop here, before anything reads them, keeps them out of the set of variables the handler needs, so the compiler
                // can hold them in machine registers instead of writing every update through to the stack.
                sp = 0;
                pc = 0;
                st = f.Stack;
                code = f.Code.Ops;
                fc = f.Code;
            }
            catch (Exception e) when (e is InvalidCastException or IndexOutOfRangeException or NullReferenceException)
            {
                throw Faults.FromInterpreter(e, Where(f));
            }
        }
    }
    // </interpreter-loop>
}
