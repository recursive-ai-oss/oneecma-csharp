namespace RecursiveAI.OneEcma.Jit.Opt;

// LEAVES.
//
// Most calls in real programs are of tiny functions that only read: a variable of an outer scope, a property, a test of the type of an
// argument. Such a call is replaced by the body, with no activation record and no exit states of its own, which is what makes it cheap
// in the caller. It rests on the body doing nothing that can be seen:
//
//  - it writes nothing and runs no script, so every way out of it can be a way out of the caller before the call, which the interpreter
//    then makes from the start;
//  - it throws nothing and bills nothing, so no stack trace or limit report can need its activation;
//  - what the call itself bills is billed where the body returns, with the caller's record at the call, as when the call is made.
//
// The list below is of what is allowed; anything else keeps the call.
internal static class Leaves
{
    /// <summary>Whether the graph of a function on its own has only what a leaf may have.</summary>
    internal static bool Allows(Graph graph) => graph.Blocks.All(b => b.Nodes.All(n => Allows(n) || n.Op is IrOp.Callee or IrOp.Receiver or IrOp.Param or IrOp.Return));

    /// <summary>Whether what was built into callers as leaves still has only that.</summary>
    internal static bool StillAllows(Graph graph) =>
        graph.Blocks.All(b => b.Nodes.All(n => n.Context is not { Leaf: true } || n.Op == IrOp.LeaveLeaf || Allows(n)));

    private static bool Allows(Node n) => n.Op switch
    {
        IrOp.Constant or IrOp.Phi or IrOp.FunctionEnv or IrOp.ParentEnv or IrOp.LoadSlot or IrOp.LoadSlotChecked or IrOp.LoadField
            or IrOp.Unbox or IrOp.Box or IrOp.FAdd or IrOp.FSub or IrOp.FMul or IrOp.FDiv or IrOp.FMod or IrOp.FNeg or IrOp.FCompare
            or IrOp.SameValue or IrOp.BitNot or IrOp.BoxBit or IrOp.ToBoolean or IrOp.GuardType or IrOp.GuardInitialized
            or IrOp.GuardShape or IrOp.GuardHolder or IrOp.GuardStress or IrOp.Jump or IrOp.Branch or IrOp.Deopt => true,
        IrOp.Operator => n.BytecodeOp switch
        {
            Op.Not or Op.Typeof => true,

            // Against a number, a boolean, undefined or null nothing is converted or flattened.
            Op.StrictEq or Op.StrictNe or Op.JmpIfStrictEq => Fixed(n.Inputs[0], n.Inputs[1]) || Fixed(n.Inputs[1], n.Inputs[0]),
            Op.Eq or Op.Ne => Nullish(n.Inputs[0]) || Nullish(n.Inputs[1]) || TypeName(n.Inputs[0], n.Inputs[1]) || TypeName(n.Inputs[1], n.Inputs[0]),
            _ => false,
        },
        _ => false,
    };

    // A string constant only against what typeof gives, which is never a string still to be joined, so comparing bills nothing.
    private static bool Fixed(Node constant, Node other) => constant.Op == IrOp.Constant
        && (constant.Value.Ref is null || TypeName(constant, other));

    // Two strings, so == is === here.
    private static bool TypeName(Node constant, Node other) =>
        constant.Op == IrOp.Constant && constant.Value.Ref is string && other.Op == IrOp.Operator && other.BytecodeOp == Op.Typeof;

    private static bool Nullish(Node n) => n.Op == IrOp.Constant && JsValue.Nullish(n.Value);
}
