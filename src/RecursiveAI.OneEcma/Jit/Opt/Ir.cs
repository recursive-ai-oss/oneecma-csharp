namespace RecursiveAI.OneEcma.Jit.Opt;

// THE OPTIMIZING TIER'S INTERMEDIATE FORM.
//
// A graph of basic blocks in SSA form. A block holds its phis, then its nodes in execution order; the last node is its terminator.
// A value is the node that makes it. Nothing is scheduled later: a code generator emits the blocks in the order of Graph.Blocks (a
// reverse postorder) and each block's nodes as they stand. Variables of the bytecode (locals, operands) exist only as values, and in
// the frame states that say how to give them back to the interpreter. Scope slots, object slots and elements are memory.

/// <summary>How a value is held.</summary>
internal enum Rep : byte
{
    /// <summary>The node makes no value.</summary>
    None,

    /// <summary>A <see cref="JsValue"/>.</summary>
    Tagged,

    /// <summary>A <see cref="double"/>: a number.</summary>
    Float64,

    /// <summary>An <see cref="int"/> that is 0 or 1.</summary>
    Bit,

    /// <summary>An <see cref="Env"/> reference.</summary>
    Env,
}

/// <summary>What a value is known to be: the set of types it can have.</summary>
[Flags]
internal enum TypeSet : ushort
{
    None = 0,
    Undefined = 1,
    Null = 2,
    Boolean = 4,
    Number = 8,
    String = 16,
    Symbol = 32,
    BigInt = 64,

    /// <summary>An object that is neither callable nor an array.</summary>
    Object = 128,
    Array = 256,
    Function = 512,

    AnyObject = Object | Array | Function,
    Any = Undefined | Null | Boolean | Number | String | Symbol | BigInt | AnyObject,
}

internal enum IrOp : byte
{
    // ---- values ----
    /// <summary>The constant in <see cref="Node.Value"/>.</summary>
    Constant,

    /// <summary>Parameter <see cref="Node.Imm"/> of the root function.</summary>
    Param,

    /// <summary>The root function object.</summary>
    Callee,

    /// <summary>The root's receiver, as bound at entry (an inlined function's is the value of its <see cref="EnterInline"/>).</summary>
    Receiver,

    Phi,

    // ---- environments ----
    /// <summary>A new scope inside input 0: scope <see cref="Node.Imm"/> of <see cref="Node.Context"/>'s code (PushScope, which may bill).</summary>
    PushScope,

    /// <summary>The next iteration's copy of input 0 (CopyScope).</summary>
    CopyScope,

    /// <summary>A closure of function <see cref="Node.Imm"/> of the context's code over input 0, made by the function object input 1; none
    /// that uses its maker's <c>this</c>.</summary>
    MakeClosure,

    /// <summary>The environment a function was made in: input is the function.</summary>
    FunctionEnv,

    /// <summary><see cref="Node.Imm"/> steps outwards from input 0.</summary>
    ParentEnv,

    /// <summary>Slot <see cref="Node.Imm"/> of input 0.</summary>
    LoadSlot,

    /// <summary>The same, throwing as the interpreter does while the binding is uninitialized; the name is <see cref="Node.Imm2"/>.</summary>
    LoadSlotChecked,

    /// <summary>Stores input 1 in slot <see cref="Node.Imm"/> of input 0.</summary>
    StoreSlot,

    // ---- generic operations: the semantics, billing and errors of the bytecode instruction <see cref="Node.BytecodeOp"/> ----
    /// <summary>An operator on tagged inputs (Add, Lt, StrictEq, Typeof, Neg, ...). May call script unless its input types rule it out.</summary>
    Operator,

    /// <summary>A test of input 0 as a <see cref="Rep.Bit"/>; <see cref="Node.Imm"/> says which: 0 ToBoolean, 1 is nullish, 2 is undefined.</summary>
    ToBoolean,

    /// <summary>GetProp/GetMethod of input 0, with the site's cache (<see cref="Node.Imm"/> name, <see cref="Node.Imm2"/> cache). The method form's receiver is input 0 itself.</summary>
    GetProp,

    /// <summary>SetProp: input 1 into input 0.</summary>
    SetProp,

    GetElem,
    SetElem,
    LoadGlobal,

    /// <summary>StoreGlobal of input 0.</summary>
    StoreGlobal,
    NewObject,
    NewArray,
    ArrayPush,
    DefineField,

    /// <summary>A call: inputs are function, receiver, arguments.</summary>
    Call,

    /// <summary>A construction: inputs are constructor, arguments.</summary>
    Construct,

    /// <summary>
    /// A call of the built-in in <see cref="Node.Value"/> (inputs: function, receiver, arguments), valid only after
    /// <see cref="GuardBuiltin"/>. Charged and counted exactly as a call of it is (the step, <see cref="Agent.NativeCalls"/>).
    /// With <see cref="Node.Imm"/> 1 it is called through <c>call</c> (inputs: <c>call</c>, function, receiver, arguments, the first
    /// two guarded), and counted as the two calls it is.
    /// </summary>
    CallBuiltin,

    // ---- speculation: each deoptimizes to <see cref="Node.State"/> when its test fails, before anything of its instruction was done ----
    /// <summary>Input 0 is one of the types <see cref="Node.Imm"/> (a <see cref="TypeSet"/>). The result is the value, known to be that.</summary>
    GuardType,

    /// <summary>Input 0 is not the mark of an uninitialized binding; the interpreter throws the error when it is.</summary>
    GuardInitialized,

    /// <summary>Input 0 is an object whose shape is one of <see cref="Node.Shapes"/>: the test of the interpreter's cache hit. With
    /// <see cref="Node.Imm"/> 1 the object is to be written: it must also not be one whose writes are asked about (SlowWrite).</summary>
    GuardShape,

    /// <summary>The object in <see cref="Node.Value"/> still has the shape <see cref="Node.Shapes"/>[0] (a prototype that holds a property).</summary>
    GuardHolder,

    /// <summary>Input 0 is a <see cref="ScriptFunction"/> of the code <see cref="Node.Target"/> in the current realm.</summary>
    GuardCallee,

    /// <summary>Input 0 is the built-in function in <see cref="Node.Value"/>.</summary>
    GuardBuiltin,

    /// <summary>Fails on the schedule of a stress run (<see cref="OptSettings.StressEvery"/>); otherwise does nothing.</summary>
    GuardStress,

    // ---- after a guard ----
    /// <summary>Slot <see cref="Node.Imm"/> of object input 0, whose shape has been guarded and not changed since.</summary>
    LoadField,

    /// <summary>Stores input 1 in slot <see cref="Node.Imm"/> of object input 0: a writable data property of the guarded shape.</summary>
    StoreField,

    // ---- numbers ----
    /// <summary>The double of input 0, known to be a number.</summary>
    Unbox,
    Box,
    FAdd,
    FSub,
    FMul,
    FDiv,
    FMod,
    FNeg,

    /// <summary>Comparisons of two doubles, to a <see cref="Rep.Bit"/>; <see cref="Node.BytecodeOp"/> says which.</summary>
    FCompare,

    /// <summary>Whether two tagged values are the same reference and bits: strict equality where the types allow it to be that.</summary>
    SameValue,
    BitNot,

    /// <summary>A boolean value from a <see cref="Rep.Bit"/>.</summary>
    BoxBit,

    // ---- billing that stays when the work is removed ----
    /// <summary>One step of fuel, and the looks that go with it (a loop's back edge).</summary>
    Fuel,

    /// <summary>Bills <see cref="Node.Imm"/> bytes: an allocation that was removed.</summary>
    Alloc,

    // ---- inlining ----
    /// <summary>
    /// Enters the inlined call <see cref="Node.Context"/> (inputs: function, receiver): the step, the depth test, the activation record
    /// and the frame bill of a frameless call (Frameless.cs, FreeCharge and FreeRecord). <see cref="Node.State"/> is the caller at the call.
    /// The value is the receiver as bound.
    /// </summary>
    EnterInline,

    /// <summary>Leaves it (FreeLeave; with the function's environment as input 0, when it makes scopes, FreeLeaveScopes).</summary>
    LeaveInline,

    /// <summary>The return of a leaf built into its caller (inputs: function, receiver): all that the call bills, the caller's record
    /// saying it is at the call.</summary>
    LeaveLeaf,

    // ---- terminators ----
    Jump,

    /// <summary>To successor 0 when input 0 (a <see cref="Rep.Bit"/>) is 1, else successor 1.</summary>
    Branch,

    /// <summary>Returns input 0 from the root; input 1, when there, is its environment (FreeLeaveScopes).</summary>
    Return,

    /// <summary><c>this</c> of the arrow function input 0, which is its maker's; throws while that has none yet.</summary>
    OuterThis,

    /// <summary>The walk a <c>for-in</c> over input 0 goes on with: the interpreter's own, so a way out inside the loop has nothing to make.</summary>
    ForInStart,

    /// <summary>The step of a turn and the next key of walk input 0, or the mark of <c>Vm.Jit.Exit</c> at the end.</summary>
    ForInNext,

    /// <summary>Before an instruction of the root that a handler covers: what the handler would find, in <see cref="Node.State"/>, should the
    /// instruction, or a call inlined at it, throw. Does nothing but say in the root's record which instruction that is.</summary>
    CatchPoint,

    /// <summary>Leaves to the interpreter at <see cref="Node.State"/>, unconditionally.</summary>
    Deopt,

    /// <summary>After a node that always throws.</summary>
    Unreachable,
}

/// <summary>What a node can do beside making its value; check elimination keeps a fact only across nodes that cannot undo it.</summary>
[Flags]
internal enum Effects : byte
{
    None = 0,
    ReadsMemory = 1,

    /// <summary>Writes a slot, an element or a binding, and no object's shape.</summary>
    WritesMemory = 2,
    CanThrow = 4,

    /// <summary>Can run script or host code: every fact about memory and shapes is gone after it.</summary>
    CallsOut = 8,

    Everything = ReadsMemory | WritesMemory | CanThrow | CallsOut,
}

internal sealed class Node(int id, IrOp op, Rep rep, params Node[] inputs)
{
    /// <summary>Dense within a graph.</summary>
    internal readonly int Id = id;
    internal IrOp Op = op;
    internal Rep Rep = rep;
    internal TypeSet Type = TypeSet.Any;
    internal readonly List<Node> Inputs = [.. inputs];

    /// <summary>Set by <see cref="Passes.SetEffects"/>; until then a node may do anything.</summary>
    internal Effects Effects = Effects.Everything;

    /// <summary>The function, inlined or root, this node comes from, and the bytecode instruction in it.</summary>
    internal InlineContext Context = null!;
    internal int Pc;

    /// <summary>
    /// For a node that can throw, call out or be asked where it is: the position to write into the activation record first
    /// (<see cref="Act.Pc"/>) is <see cref="Pc"/>, and each inlined caller's record holds its call.
    /// </summary>
    internal bool Observable => (Effects & (Effects.CanThrow | Effects.CallsOut)) != 0;

    /// <summary>Set on guards, <see cref="IrOp.Deopt"/> and <see cref="IrOp.EnterInline"/>.</summary>
    internal FrameState? State;

    internal global::RecursiveAI.OneEcma.Op BytecodeOp;
    internal int Imm;
    internal int Imm2;
    internal JsValue Value;
    internal Shape[]? Shapes;
    internal FunctionCode? Target;

    public override string ToString() => "n" + Id + " " + Op;
}

internal sealed class Block(int id)
{
    internal readonly int Id = id;
    internal readonly List<Node> Phis = [];

    /// <summary>In execution order; the last is the terminator. A phi's inputs are in the order of <see cref="Predecessors"/>.</summary>
    internal readonly List<Node> Nodes = [];
    internal readonly List<Block> Predecessors = [];
    internal readonly List<Block> Successors = [];
    internal bool IsLoopHeader;

    internal Node Terminator => Nodes[^1];
}

/// <summary>A function's body in a graph: the root, or one inlined at a call.</summary>
internal sealed class InlineContext(FunctionCode code, InlineContext? parent, int callPc)
{
    internal readonly FunctionCode Code = code;
    internal readonly InlineContext? Parent = parent;

    /// <summary>The call instruction in the parent.</summary>
    internal readonly int CallPc = callPc;

    /// <summary>Levels below the root: the activation record is <c>Acts[root depth + Depth]</c>.</summary>
    internal readonly int Depth = parent is null ? 0 : parent.Depth + 1;

    /// <summary>Built into the caller without an activation of its own (<see cref="Leaves"/>).</summary>
    internal bool Leaf { get; init; }

    /// <summary>The function object and the receiver as passed.</summary>
    internal Node? Function;
    internal Node? Receiver;
}

internal sealed class Graph(FunctionCode code)
{
    private int _nodes;
    private int _blocks;

    internal readonly InlineContext Root = new(code, null, -1);

    /// <summary>Reverse postorder; the first is the entry.</summary>
    internal readonly List<Block> Blocks = [];

    /// <summary>One more than the highest <see cref="Node.Id"/>.</summary>
    internal int NodeCount => _nodes;

    /// <summary>For each instruction of the root, the handler it stands under, or a negative number (<see cref="Analysis.Region"/>).</summary>
    internal int[] Region = [];

    /// <summary>The most levels of inlining below the root.</summary>
    internal int MaxInlineDepth;

    /// <summary>Calls replaced by the body of a leaf.</summary>
    internal int Leaves;

    internal Node NewNode(IrOp op, Rep rep, params Node[] inputs) => new(_nodes++, op, rep, inputs);

    internal Block NewBlock() => new(_blocks++);

    /// <summary>For tests and debugging: a line per node, inlined nodes indented by their level.</summary>
    public override string ToString()
    {
        var text = new System.Text.StringBuilder();
        foreach (Block b in Blocks)
        {
            text.Append('b').Append(b.Id).Append(b.IsLoopHeader ? " loop" : "").Append(" <- ").AppendJoin(' ', b.Predecessors.Select(p => p.Id)).Append('\n');
            foreach (Node n in b.Phis.Concat(b.Nodes))
            {
                text.Append(' ', 2 + (2 * n.Context.Depth)).Append(n).Append(" (").AppendJoin(' ', n.Inputs.Select(i => i.Id)).Append(")\n");
            }
        }

        return text.ToString();
    }
}
