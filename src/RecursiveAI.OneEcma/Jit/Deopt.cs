using System.Reflection.Emit;
using System.Runtime.CompilerServices;

// LEAVING COMPILED CODE FOR THE INTERPRETER, AT ANY INSTRUCTION.
//
// Compiled code and the interpreter run the same bytecode, so a way out is: write the operand stack, the locals and the position into
// frames, make the innermost the running one, and return Exit. Every point is "before the instruction at pc": nothing of it has been
// charged or done. What each kind of activation needs:
//
//    a method with a frame          its own frame: operands, locals, Pc, Sp.
//    a frameless method             FreeDeopt makes its frame from the activation record. Its .NET callers make theirs as they do when
//                                   the host stack is short (Agent.Short, Frameless.cs).
//    an activation with no frame    an Act record like a frameless one, made by the same prologue (FreeCharge: step, depth, the frame's
//    that is part of a method       bill; FreeRecord), so stack traces, throw sites and limits need nothing else while it runs.
//    (inlined)                      DeoptInlined makes its frame on top of its caller's, outermost first; the code then stores the
//                                   arguments (DeoptArgs), the handlers (DeoptHandler), the locals and the operand stack. The caller's
//                                   frame is left as at a call: Pc at the call instruction, Sp at the callee's slot.
//
// No frame made here is billed: the call that made the activation was.
//
// DeoptChecks makes every translated instruction a way out that is taken now and then, for tests: a run that does so must be
// indistinguishable from one that is only interpreted.

namespace RecursiveAI.OneEcma
{
    internal sealed partial class Agent
    {
        /// <summary>
        /// Translate every instruction with a forced way out before it (<see cref="TakeDeopt"/>). Set by the first engine that asks for
        /// forced ways out, before it compiles anything, and never cleared: an engine with <see cref="DeoptEvery"/> at 0 asks and goes on.
        /// </summary>
        internal static volatile bool DeoptChecks;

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
            [MethodImpl(Inline)]
            internal static bool DeoptNow(Agent ag) => ag.TakeDeopt();

            /// <summary>
            /// The frame of a frameless method that leaves at an instruction, its position in <paramref name="act"/>. It becomes the running
            /// frame, and the one whose caller is still to be linked. Returns its stack, where the operands and the locals go.
            /// </summary>
            internal static JsValue[] FreeDeopt(Agent ag, Act act, Env? env, ThisContext? context, int sp)
            {
                Frame f = FrameOf(act, env, context, act.Pc, sp);
                ag.Frame = f;
                ag.Orphan = f;
                ag.Short = true;
                Profiling.FreeFramed(f);
                return f.Stack;
            }

            /// <summary>
            /// The frame of the activation one level above <paramref name="caller"/> that has a record but no .NET call of its own; it becomes
            /// the running frame. <paramref name="env"/> is null when it makes no scopes, <paramref name="context"/> when no closure holds
            /// its <c>this</c>.
            /// </summary>
            internal static Frame DeoptInlined(Agent ag, Frame caller, Env? env, ThisContext? context, int pc, int sp)
            {
                Frame f = FrameOf(ag.Acts[caller.Depth + 1], env, context, pc, sp);
                f.Caller = caller;
                ag.Frame = f;
                return f;
            }

            /// <summary>The arguments of a frame just made: returns where the <paramref name="count"/> values go.</summary>
            internal static JsValue[] DeoptArgs(Frame f, int count) => FreeArgs(f, count);

            /// <summary>A handler in place in a frame just made, the outermost first.</summary>
            internal static void DeoptHandler(Frame f, int pc, int sp, Env? env) =>
                (f.Handlers ??= new List<Handler>(2)).Add(new Handler { Pc = pc, Sp = sp, Env = env ?? f.Env });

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
