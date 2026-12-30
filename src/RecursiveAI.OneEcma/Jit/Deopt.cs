using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using RecursiveAI.OneEcma.Jit.Opt;

// LEAVING COMPILED CODE FOR THE INTERPRETER, AT ANY INSTRUCTION.
//
// Compiled code and the interpreter run the same bytecode, so a way out is: write the operand stack, the locals and the position into
// frames, make the innermost the running one, and return Exit. Every point is "before the instruction at pc": nothing of it has been
// charged or done. What each kind of activation needs:
//
//    a method with a frame          its own frame: operands, locals, Pc, Sp.
//    a frameless method             FreeDeopt makes its frame from the activation record. Its .NET callers make theirs as they do when
//                                   the host stack is short (Agent.Short, Frameless.cs).
//    an optimized method            Deoptimize (a failed test) or LeaveAtCall (a callee that exited). The calls compiled into it have
//                                   activation records like frameless calls, made by the same prologue (FreeCharge: step, depth, the
//                                   frame's bill; FreeRecord), so stack traces, throw sites and limits need nothing else while they
//                                   run; their frames are made here together with the method's own.
//
// No frame made here is billed: the call that made the activation was.
//
// FunctionCode.DeoptChecks makes every translated instruction a way out that is taken now and then, for tests: a run that does so must be
// indistinguishable from one that is only interpreted.

namespace RecursiveAI.OneEcma
{
    internal sealed partial class Agent
    {
        /// <summary>About how many instructions of compiled code run between two forced ways out (1: every one); 0: none are forced.</summary>
        internal int DeoptEvery;

        /// <summary>How many ways out were forced.</summary>
        internal long ForcedDeopts;

        private int _deoptLeft;
        private uint _deoptSeed = 2463534242;

        /// <summary>Whether this is the instruction to leave at. The distance varies, so that a loop is left at different places.</summary>
        internal bool TakeDeopt()
        {
            if (DeoptEvery == 0 || --_deoptLeft > 0)
            {
                return false;
            }

            _deoptSeed ^= _deoptSeed << 13;
            _deoptSeed ^= _deoptSeed >> 17;
            _deoptSeed ^= _deoptSeed << 5;
            _deoptLeft = 1 + (int)(_deoptSeed % (uint)((2L * DeoptEvery) - 1));
            ForcedDeopts++;
            return true;
        }
    }

    internal static partial class Vm
    {
        internal static partial class Jit
        {
            /// <summary>An environment among the values handed to <see cref="Deoptimize"/>.</summary>
            [MethodImpl(Inline)]
            internal static JsValue EnvValue(Env env) => new(env);

            [MethodImpl(Inline)]
            internal static bool DeoptNow(Agent ag) => ag.TakeDeopt();

            /// <summary>
            /// The frame of a frameless method that leaves at an instruction, its position in <paramref name="act"/>. It becomes the running
            /// frame, and the one whose caller is still to be linked. Returns its stack, where the operands and the locals go.
            /// </summary>
            internal static JsValue[] FreeDeopt(Agent ag, Act act, Env? env, ThisContext? context, int sp)
            {
                // Before the function has made its arguments object (ECMA-262 10.2.11) the record may still hold the one of an
                // earlier call at this depth, which the frame must not get. Only forced ways out stand that early.
                if (act.Arguments is not null && !Array.Exists(act.Func!.Code.Ops[..act.Pc], i => i.Op == Op.LazyArguments))
                {
                    act.Arguments = null;
                }

                Frame f = FrameOf(act, env, context, act.Pc, sp);
                ag.Frame = f;
                ag.Orphan = f;
                ag.Short = true;
                Profiling.FreeFramed(f);
                return f.Stack;
            }

            /// <summary>Times one point of an optimized method is taken before the method is discarded.</summary>
            internal const int DeoptsPerPoint = 10;

            /// <summary>The same for all its points together.</summary>
            internal const int DeoptsPerMethod = 100;

            /// <summary>
            /// Methods of one function made with a countdown before it is left alone. Each made again guesses at fewer places, so a function
            /// with several sites that do not hold to what was seen settles after as many rounds.
            /// </summary>
            internal const int MethodsPerFunction = 8;

            /// <summary>
            /// A test in optimized code has failed before an instruction: makes the frames of the method's activation and of the calls
            /// compiled into it from their records and <paramref name="values"/> (<c>Jit.Opt.FrameState.Values</c>). The innermost becomes
            /// the running frame, the outermost is left for the .NET caller to link; the method then returns <see cref="Exit"/>.
            /// </summary>
            internal static void Deoptimize(Agent ag, OptData data, int point, JsValue[] values)
            {
                DeoptPoint at = data.Points[point];
                (Frame outer, Frame inner) = MakeFrames(ag, at, values, ag.CallDepth);
                ag.Frame = inner;
                ag.Orphan = outer;
                ag.Short = true;
                Profiling.FreeFramed(outer);
                if (at.Reason != DeoptReason.Stress)
                {
                    Failed(ag, data, at);
                }
            }

            /// <summary>
            /// A call made by optimized code returned <see cref="Exit"/>, so the callee has its frame and the method's activations get
            /// theirs below it. The states are those at the calls: each operand stack is what lies below its call.
            /// </summary>
            internal static void LeaveAtCall(Agent ag, OptData data, int point, JsValue[] values)
            {
                Frame above = ag.Orphan!;
                (Frame outer, Frame inner) = MakeFrames(ag, data.Points[point], values, above.Depth - 1);
                above.Caller = inner;
                ag.Orphan = outer;
                Profiling.ExitAt(inner, above);
            }

            // The frames of the activations of a point, the innermost at depth top, linked among themselves. Nothing is billed: each call was
            // when it was entered.
            private static (Frame Outer, Frame Inner) MakeFrames(Agent ag, DeoptPoint point, JsValue[] values, int top)
            {
                DeoptFrame[] frames = point.Frames;
                Frame? outer = null, inner = null;
                int next = 0;
                for (int i = 0; i < frames.Length; i++)
                {
                    DeoptFrame d = frames[i];
                    Act act = ag.Acts[top - (frames.Length - 1) + i];
                    if (!ReferenceEquals(act.Func!.Code, d.Code))
                    {
                        // The values would be read with another function's layout.
                        throw new InvalidOperationException("internal error: optimized code left with a record of another function");
                    }

                    Frame f = FrameOf(act, null, null, d.Pc, d.Code.NumLocals + d.Stack);
                    values.AsSpan(next, d.Locals).CopyTo(f.Stack);
                    next += d.Locals;
                    values.AsSpan(next, d.Stack).CopyTo(f.Stack.AsSpan(d.Code.NumLocals));
                    next += d.Stack;
                    values.AsSpan(next, d.Args).CopyTo(FreeArgs(f, d.Args));
                    next += d.Args;
                    if (d.Env)
                    {
                        f.Env = (Env)values[next++].Ref!;
                    }

                    foreach (DeoptHandler h in d.Handlers ?? [])
                    {
                        Env scope = f.Env!;
                        for (int hop = 0; hop < h.Hops; hop++)
                        {
                            scope = scope.Parent!;
                        }

                        (f.Handlers ??= new List<Handler>(2)).Add(new Handler { Pc = h.Pc, Sp = h.Sp, Env = scope });
                    }

                    if (inner is null)
                    {
                        outer = f;
                    }
                    else
                    {
                        f.Caller = inner;
                    }

                    inner = f;
                }

                return (outer!, inner!);
            }

            /// <summary>Which point to leave from for something thrown in the root's activation; thrown on when no handler of the root covers it.</summary>
            internal static int CatchPointOf(JsException e, OptData data, Act act) => data.CatchPoints.TryGetValue(act.Pc, out int point) ? point : throw e;

            /// <summary>
            /// Something was thrown where a handler of an optimized function covers it, and <see cref="FreeCatch"/> has taken it: the function gets
            /// its frame, at the handler and with the thrown value, and the interpreter carries on with it as after <see cref="Deoptimize"/>.
            /// </summary>
            internal static void CatchInInterpreter(Agent ag, OptData data, int point, JsValue[] values, JsValue thrown)
            {
                DeoptPoint at = data.Points[point];
                (Frame outer, Frame inner) = MakeFrames(ag, at, values, ag.CallDepth);
                Handler h = inner.Handlers![^1];
                inner.Handlers.RemoveAt(inner.Handlers.Count - 1);
                inner.Env = h.Env;
                inner.Stack[h.Sp] = thrown;
                inner.Sp = h.Sp + 1;
                inner.Pc = h.Pc;
                ag.Frame = inner;
                ag.Orphan = outer;
                ag.Short = true;
                Profiling.FreeFramed(outer);
                Failed(ag, data, at);
            }

            // Counts a way out that was taken for a reason, and discards a method that keeps taking them.
            private static void Failed(Agent ag, OptData data, DeoptPoint point)
            {
                DeoptFrame where = point.Frames[^1];
                ag.Opt?.Log?.Add("deopt " + point.Reason + " " + where.Code.Name + "@" + where.Pc + " " + where.Code.Ops[where.Pc].Op);
                if (point.Reason == DeoptReason.Catch)
                {
                    // Not a guess either. A function that goes on throwing to itself is left to the frameless form, which catches in place.
                    if (++point.Count > MaxFreeThrows)
                    {
                        Discard(data, 0);
                    }

                    return;
                }

                if (where.Code.Ops[where.Pc].Op is Op.Throw or Op.Rethrow or Op.ThrowError or Op.ThrowConstAssign or Op.ThrowConstAssignLocal)
                {
                    // Not a guess: a method made again would leave here too. A few throws cost less than losing the method; one that
                    // goes on throwing is left to the frameless form, which has its own limit for that, and is not made again.
                    if (++point.Count > MaxFreeThrows)
                    {
                        Discard(data, 0);
                    }

                    return;
                }

                if (point.Reason == DeoptReason.Holder)
                {
                    // The prototype has changed, so this fails for every receiver: the method goes at once. The next one guesses here
                    // again, from what the interpreter has seen since (the graph leaves out hits on a prototype as it was).
                    Discard(data, data.Code.OptDiscards < MethodsPerFunction - 1 ? ag.Opt?.Threshold ?? 0 : 0);
                    return;
                }

                // The next graph does not guess here; after some rounds the function keeps its frameless form.
                ag.ShareOf(where.Code);
                (where.Code.FailedGuesses ??= []).Add(where.Pc);
                if (++data.Deopts >= DeoptsPerMethod || ++point.Count >= DeoptsPerPoint)
                {
                    Discard(data, data.Code.OptDiscards < MethodsPerFunction - 1 ? ag.Opt?.Threshold ?? 0 : 0);
                }
            }

            // Puts the frameless form back, unless something newer is installed or nothing is: an older activation may still be leaving.
            // A method still compiling for this code is dropped with it (the epoch): it was made before these failures.
            private static void Discard(OptData data, int countdown)
            {
                FunctionCode code = data.Code;
                lock (code)
                {
                    if (ReferenceEquals(code.Free?.Target, data))
                    {
                        code.Free = data.Baseline;
                        code.OptEpoch++;
                        code.OptDiscards++;
                        code.OptCountdown = code.OptChunk = countdown;

                        // Nothing will be made again: call sites need not note what they call.
                        code.NoteAgain();
                        if (countdown == 0)
                        {
                            RecursiveAI.OneEcma.Jit.Opt.Optimizer.GiveUp(code);
                        }
                    }
                }
            }

            private static Frame FrameOf(Act act, Env? env, ThisContext? context, int pc, int sp)
            {
                Frame f = FreeFrame(act.Func!, act.This);
                f.Env = env ?? f.Env;
                f.Context = context ?? f.Context;
                f.Pc = pc;
                f.Sp = sp;
                f.Depth = act.Depth;
                return f;
            }
        }
    }
}

namespace RecursiveAI.OneEcma.Jit
{
    internal sealed partial class Translator
    {
        private readonly bool _deoptChecks;

        private void DeoptCheck(int pc, Kind[] s)
        {
            Label leave = Cold(pc, () => DeoptHere(pc, s));
            _il.Emit(OpCodes.Ldarg_1);
            Call(nameof(Vm.Jit.DeoptNow));
            _il.Emit(OpCodes.Brtrue, leave);
        }

        /// <summary>The way out before the instruction at <paramref name="pc"/>, with the operands <paramref name="s"/>.</summary>
        private void DeoptHere(int pc, Kind[] s)
        {
            int d = s.Length;
            foreach (Analysis.Walk walk in _walks)
            {
                if (walk.Depth < d && walk.Open[pc])
                {
                    HandOverWalk(walk.Depth);
                }
            }

            // A string constant that the instruction reads in place was never loaded.
            for (int i = 0; i < d; i++)
            {
                if (_unread[i])
                {
                    LoadAny(i, s[i]);
                    _il.Emit(OpCodes.Stloc, ValueAt(i));
                    _unread[i] = false;
                }
            }

            Position(pc);
            if (!_free)
            {
                SpillCold(s, d);
                StackPointer(d);
                _il.Emit(OpCodes.Br, _exit);
                return;
            }

            // The ways are outside every .NET try block, which can only be left like this.
            _il.Emit(_try < 0 ? OpCodes.Br : OpCodes.Leave, DeoptWay(pc, s));
        }

        /// <summary>The way out of a frameless method before an instruction (<see cref="Ways"/>): it has no callee whose frame it follows.</summary>
        private Label DeoptWay(int pc, Kind[] stack)
        {
            var live = new bool[_locals.Length];
            for (int i = 0; i < live.Length; i++)
            {
                live[i] = _a.LiveIn(pc, i);
                for (int t = _try; t >= 0; t = _a.Region[t])
                {
                    live[i] |= _a.LiveIn(_a.Ops[t].A, i);
                }
            }

            string key = "deopt " + string.Concat(stack.Select(k => k == Kind.Number ? 'n' : 'v')) + ' ' + string.Concat(live.Select(l => l ? '1' : '0'))
                + ' ' + _try.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!_ways.TryGetValue(key, out (Label Label, Kind[] Stack, bool[]? Live, int Try, List<int>? Walks, bool Deopt) way))
            {
                _ways[key] = way = (_il.DefineLabel(), stack, live, _try, null, true);
            }

            _record?.Spills.Add((_at, _stub, 0, stack.Length));
            return way.Label;
        }
    }
}
