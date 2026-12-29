using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using RecursiveAI.OneEcma.Jit;

namespace RecursiveAI.OneEcma.Jit
{
    // A for-in OVER A PLAIN OBJECT IN COMPILED CODE.
    //
    // The interpreter walks an object with a ForInState, which is its operand while the loop runs. Over a plain object whose shape lists its
    // keys (Shape.PlainKeys) compiled code makes no such walk: the operand stays the object, and the method keeps the list, the shape it is
    // of and the number of the next key. Each turn is the step, a compare of that number with the length and of the object's shape with the
    // one it began with, and key i of the list.
    //
    // The engine's walk is made, in the state it would have there (ForInState.Resume), when the object has got another shape, when at the
    // end of the keys a prototype has an enumerable one, before a handler is set inside the loop (the interpreter runs it), and on the way
    // out at a call for want of host stack. The loop then goes on with it. A frame taken over in the middle of the loop has the engine's
    // walk already: the method's locals are null, and the list being null says so.
    //
    // Which loops there are follows from the bytecode alone; shapes and keys are read at run time.
    internal sealed partial class Analysis
    {
        /// <summary>A <c>for-in</c> loop, whose operand is the walk while it runs.</summary>
        internal sealed class Walk
        {
            /// <summary>The position of its <see cref="Op.ForInStart"/>, and which operand the walk is.</summary>
            internal int Start;
            internal int Depth;

            /// <summary>The instructions before which that operand is there; the first and the last of them, the start included.</summary>
            internal bool[] Open = [];
            internal int First;
            internal int Last;
        }

        private List<Walk>? _walks;

        /// <summary>The for-in loops, in the order of their positions.</summary>
        internal List<Walk> Walks => _walks ??= FindWalks();

        private List<Walk> FindWalks()
        {
            var found = new List<Walk>();
            for (int pc = 0; pc < Ops.Length; pc++)
            {
                if (Ops[pc].Op == Op.ForInStart && Stack[pc] is not null && Follow(pc) is { } walk)
                {
                    found.Add(walk);
                }
            }

            return found;
        }

        /// <summary>Finds where the walk made at <paramref name="start"/> is on the operand stack; null when something else than the loop could move or copy it.</summary>
        private Walk? Follow(int start)
        {
            var walk = new Walk { Start = start, Depth = Stack[start]!.Length - 1, Open = new bool[Ops.Length], First = start, Last = start };
            var work = new Stack<int>();
            Reach(start + 1);
            while (work.Count > 0)
            {
                int pc = work.Pop();
                Op op = Ops[pc].Op;
                int moved = op switch { Op.Dup => 1, Op.Swap or Op.DupUnder or Op.Dup2 => 2, Op.Rot3 => 3, Op.Rot4 => 4, _ => 0 };
                if (moved > 0 && Stack[pc]!.Length - moved <= walk.Depth)
                {
                    return null;
                }

                Next(pc, out int jump, out bool falls);
                Reach(op == Op.TryEnter ? Ops[pc].A : jump);
                Reach(falls ? pc + 1 : -1);
            }

            return walk;

            void Reach(int pc)
            {
                if (pc >= 0 && !walk.Open[pc] && Stack[pc]!.Length > walk.Depth)
                {
                    walk.Open[pc] = true;
                    walk.First = Math.Min(walk.First, pc);
                    walk.Last = Math.Max(walk.Last, pc);
                    work.Push(pc);
                }
            }
        }
    }

    internal sealed partial class Translator
    {
        private static readonly FieldInfo ObjectShape = typeof(JsObject).GetField("Shape", Members)!;

        // The loops whose keys this method walks itself, those that lie in one range, and what it keeps of the one at each operand.
        private readonly List<Analysis.Walk> _walks = [];
        private readonly Dictionary<int, (LocalBuilder Object, LocalBuilder Keys, LocalBuilder Shape, LocalBuilder Next)> _walked = [];

        private void FindWalks()
        {
            foreach (Analysis.Walk walk in _a.Walks)
            {
                if (walk.First >= _from && walk.Last < _to)
                {
                    _walks.Add(walk);
                }
            }
        }

        /// <summary>The loop the ForInStart or ForInNext at <paramref name="pc"/> belongs to, if this method walks its keys.</summary>
        private Analysis.Walk? WalkAt(int pc, Kind[] s)
        {
            foreach (Analysis.Walk walk in _walks)
            {
                if (walk.Start == pc || (walk.Open[pc] && walk.Depth == s.Length - 1 && _a.Ops[pc].Op == Op.ForInNext))
                {
                    return walk;
                }
            }

            return null;
        }

        private (LocalBuilder Object, LocalBuilder Keys, LocalBuilder Shape, LocalBuilder Next) WalkLocals(int depth)
        {
            if (!_walked.TryGetValue(depth, out (LocalBuilder, LocalBuilder, LocalBuilder, LocalBuilder) locals))
            {
                _walked[depth] = locals = (_il.DeclareLocal(typeof(JsObject)), _il.DeclareLocal(typeof(string[])), _il.DeclareLocal(typeof(Shape)), _il.DeclareLocal(typeof(int)));
            }

            return locals;
        }

        /// <summary>The start of a loop: the keys, or the engine's walk as the operand and no keys.</summary>
        private void StartWalk(int pc, Analysis.Walk walk, Kind[] s)
        {
            _record?.InPlace.Add(pc);
            BoxNumbers(s, s.Length);
            Position(pc);
            LocalBuilder operand = ValueAt(walk.Depth);
            (LocalBuilder o, LocalBuilder keys, LocalBuilder shape, LocalBuilder next) = WalkLocals(walk.Depth);
            Label started = _il.DefineLabel();
            Label engine = Cold(pc, () =>
            {
                if (_a.Ops[pc + 1].Op == Op.ForInNext)
                {
                    // Nothing to walk: the step of the ForInNext that would find that out, and past the loop.
                    Label some = _il.DefineLabel();
                    _il.Emit(OpCodes.Ldloc, operand);
                    Call(nameof(Vm.Jit.IsNullish));
                    _il.Emit(OpCodes.Brfalse, some);
                    Position(pc + 1);
                    _il.Emit(OpCodes.Ldarg_1);
                    Call(nameof(Vm.Jit.Fuel));
                    _il.Emit(OpCodes.Br, To(_a.Ops[pc + 1].A));
                    _il.MarkLabel(some);
                }

                _il.Emit(OpCodes.Ldarg_1);
                _il.Emit(OpCodes.Ldloc, operand);
                Call(nameof(Vm.Jit.FreeForIn));
                _il.Emit(OpCodes.Stloc, operand);
                _il.Emit(OpCodes.Br, started);
            });
            _il.Emit(OpCodes.Ldloc, operand);
            Call(nameof(Vm.Jit.ForInKeys));
            _il.Emit(OpCodes.Stloc, keys);
            _il.Emit(OpCodes.Ldloc, keys);
            _il.Emit(OpCodes.Brfalse, engine);
            _il.Emit(OpCodes.Ldloc, operand);
            _il.Emit(OpCodes.Ldfld, ValueRef);
            _il.Emit(OpCodes.Castclass, typeof(JsObject));
            _il.Emit(OpCodes.Stloc, o);
            _il.Emit(OpCodes.Ldloc, o);
            _il.Emit(OpCodes.Ldfld, ObjectShape);
            _il.Emit(OpCodes.Stloc, shape);
            Int(0);
            _il.Emit(OpCodes.Stloc, next);
            _il.MarkLabel(started);
            ForgetAll();
        }

        /// <summary>
        /// The next key: while the object has the shape it began with, key i of that shape, else what the engine's walk says from there on
        /// (<see cref="Vm.Jit.ForInLeave"/>). The step is charged before the tests, as in the interpreter.
        /// </summary>
        private void NextKey(int pc, Analysis.Walk walk, Kind[] s)
        {
            _record?.InPlace.Add(pc);

            // Both ways on expect every operand as an arbitrary value.
            BoxNumbers(s, s.Length);
            Position(pc);
            LocalBuilder operand = ValueAt(walk.Depth);
            LocalBuilder key = ValueAt(s.Length);
            (LocalBuilder o, LocalBuilder keys, LocalBuilder shape, LocalBuilder next) = WalkLocals(walk.Depth);
            Label engine = _il.DefineLabel();
            Label more = _il.DefineLabel();
            Label over = To(_a.Ops[pc].A);
            Label leave = Cold(pc, () =>
            {
                _il.Emit(OpCodes.Ldarg_1);
                _il.Emit(OpCodes.Ldloc, operand);
                _il.Emit(OpCodes.Ldloc, keys);
                _il.Emit(OpCodes.Ldloc, shape);
                _il.Emit(OpCodes.Ldloc, next);
                Call(nameof(Vm.Jit.ForInLeave));
                _il.Emit(OpCodes.Stloc, operand);
                IfExit(operand, over);
                _il.Emit(OpCodes.Ldnull);
                _il.Emit(OpCodes.Stloc, keys);
                _il.MarkLabel(engine);
                _il.Emit(OpCodes.Ldarg_1);
                _il.Emit(OpCodes.Ldloc, operand);
                Call(nameof(Vm.Jit.ForInGoOn));
                _il.Emit(OpCodes.Stloc, key);
                IfExit(key, over);
                _il.Emit(OpCodes.Br, more);
            });
            _il.Emit(OpCodes.Ldarg_1);
            Call(nameof(Vm.Jit.Fuel));
            _il.Emit(OpCodes.Ldloc, keys);
            _il.Emit(OpCodes.Brfalse, engine);
            _il.Emit(OpCodes.Ldloc, next);
            _il.Emit(OpCodes.Ldloc, keys);
            _il.Emit(OpCodes.Ldlen);
            _il.Emit(OpCodes.Conv_I4);
            _il.Emit(OpCodes.Bge_Un, leave);
            _il.Emit(OpCodes.Ldloc, o);
            _il.Emit(OpCodes.Ldfld, ObjectShape);
            _il.Emit(OpCodes.Ldloc, shape);
            _il.Emit(OpCodes.Bne_Un, leave);
            _il.Emit(OpCodes.Ldloc, keys);
            _il.Emit(OpCodes.Ldloc, next);
            Call(nameof(Vm.Jit.ForInKey));
            _il.Emit(OpCodes.Stloc, key);
            _il.Emit(OpCodes.Ldloc, next);
            Int(1);
            _il.Emit(OpCodes.Add);
            _il.Emit(OpCodes.Stloc, next);
            _il.MarkLabel(more);
            ForgetAll();
        }

        /// <summary>Makes operand <paramref name="depth"/>, that of a loop, what the interpreter has there: the engine's walk.</summary>
        private void HandOverWalk(int depth)
        {
            (_, LocalBuilder keys, LocalBuilder shape, LocalBuilder next) = WalkLocals(depth);
            _il.Emit(OpCodes.Ldarg_1);
            _il.Emit(OpCodes.Ldloc, ValueAt(depth));
            _il.Emit(OpCodes.Ldloc, keys);
            _il.Emit(OpCodes.Ldloc, shape);
            _il.Emit(OpCodes.Ldloc, next);
            Call(nameof(Vm.Jit.ForInHandOver));
            _il.Emit(OpCodes.Stloc, ValueAt(depth));
        }
    }
}

namespace RecursiveAI.OneEcma
{
    internal static partial class Vm
    {
        internal static partial class Jit
        {
            /// <summary>
            /// The keys a <c>for-in</c> over <paramref name="v"/> begins with, for compiled code to walk itself while the object keeps its
            /// shape; null when the engine has to walk (<see cref="ForInState"/>): not a plain object, or one whose shape does not list its keys.
            /// </summary>
            internal static string[]? ForInKeys(JsValue v) =>
                v.Ref is { } r && r.GetType() == typeof(JsObject) && ((JsObject)r).PlainKeys is { Length: < Agent.LongTextChars } keys ? keys : null;

            [MethodImpl(Inline)]
            internal static JsValue ForInKey(string[] keys, int i) => JsValue.FromString(keys[i]);

            /// <summary>
            /// Compiled code walking <paramref name="keys"/> of <paramref name="o"/> itself has come to <paramref name="next"/>, the end or a key
            /// before which the object has another shape: <see cref="Exit"/> when the loop is over, else the engine's walk, which goes on
            /// from there.
            /// </summary>
            internal static JsValue ForInLeave(Agent ag, JsValue o, string[] keys, Shape shape, int next)
            {
                var walked = (JsObject)o.Ref!;
                return next == keys.Length && ReferenceEquals(walked.Shape, shape) && ForInState.NothingAbove(walked)
                    ? Exit()
                    : new JsValue(ForInState.Resume(ag, walked, keys, shape, next), 0);
            }

            /// <summary>
            /// The operand of a <c>for-in</c> as the interpreter has it, when it is to have the frame: the walk, made from what compiled code keeps
            /// instead. Past the end of the loop, where the operand only waits to be dropped, it is no object any more.
            /// </summary>
            [MethodImpl(MethodImplOptions.NoInlining)]
            internal static JsValue ForInHandOver(Agent ag, JsValue o, string[]? keys, Shape shape, int next) =>
                keys is null ? o
                    : o.Ref is JsObject walked ? new JsValue(ForInState.Resume(ag, walked, keys, shape, next), 0)
                    : default;
        }
    }
}
