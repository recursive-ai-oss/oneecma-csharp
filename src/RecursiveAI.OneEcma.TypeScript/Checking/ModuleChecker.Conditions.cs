using RecursiveAI.OneEcma.TypeScript.Syntax;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Checking;

/// <summary>
/// <c>&amp;&amp;</c>, <c>||</c>, <c>??</c>, <c>!</c>, parentheses and <c>?:</c>, walked with a stack of our own. Each operand is
/// visited once and hands up what is known when it is true and when it is false, so a chain costs the same per link however long
/// it is, and uses no more host stack.
/// <para>
/// What a condition proves is defined on the flow that holds after all of it was checked. The outcomes built on the way are the
/// same unless an assignment inside the condition changed the flow they started from; only then is that part narrowed again.
/// </para>
/// </summary>
internal sealed partial class ModuleChecker
{
    /// <summary>The outcomes of a condition somebody is going to read; the others are not computed.</summary>
    [Flags]
    private enum Outcomes
    {
        None = 0,
        True = 1,
        False = 2,
        Both = True | False,
    }

    // narrowing again costs as much as the part it narrows: past this, a condition full of assignments keeps what it has
    private const int MaxRenarrowSteps = 100_000;

    // Basis is the state of the flow the outcomes were narrowed from
    private readonly record struct Outcome(TypeSymbol Type, Flow? True, Flow? False, object? Basis);

    private sealed class Link(Expression node, TypeSymbol? ctxType, Outcomes wanted, Flow flow)
    {
        public Expression Node { get; } = node;

        public TypeSymbol? CtxType { get; } = ctxType;

        public Outcomes Wanted { get; } = wanted;

        /// <summary>What holds before the node; only read when narrowing without checking.</summary>
        public Flow Flow { get; } = flow;

        public int Done { get; set; }

        public Outcome First { get; set; }

        /// <summary>The type of the first branch of a conditional.</summary>
        public TypeSymbol? Consequent { get; set; }

        /// <summary>The context and branch flow to leave when the operand checked under a narrowed flow returns.</summary>
        public (Ctx Saved, Flow Branch)? Entered { get; set; }

        /// <summary>The state of the flow the right operand starts from.</summary>
        public object? RightBasis { get; set; }

        public Flow? WhenFalse { get; set; }
    }

    internal Flow NarrowCondition(Expression e, bool truthy, Flow flow)
    {
        if (!IsCompound(e, checking: false))
        {
            return NarrowSimple(e, truthy, flow);
        }

        var outcome = WalkCondition(e, null, truthy ? Outcomes.True : Outcomes.False, flow, checking: false);
        return (truthy ? outcome.True : outcome.False)!;
    }

    /// <summary>Checks a chain of conditions, operand by operand under what the ones before it prove, and returns its type.</summary>
    private TypeSymbol CheckChain(Expression e, TypeSymbol? ctxType) => WalkCondition(e, ctxType, Outcomes.None, _ctx.Flow, checking: true).Type;

    // only checking looks inside `??` and `?:`: testing their result says nothing about their operands
    private static bool IsCompound(Expression e, bool checking) => e switch
    {
        ParenthesizedExpression or UnaryExpression { Operator: "!" } or BinaryExpression { Operator: "&&" or "||" } => true,
        BinaryExpression { Operator: "??" } or ConditionalExpression => checking,
        _ => false,
    };

    private Outcome WalkCondition(Expression root, TypeSymbol? rootCtxType, Outcomes rootWanted, Flow rootFlow, bool checking)
    {
        DeepSource.Check();
        var outer = _ctx;
        var stack = new Stack<Link>();
        Outcome result = default;
        long renarrowed = 0;

        void Push(Expression e, TypeSymbol? ctxType, Outcomes wanted, Flow flow) => stack.Push(new Link(e, ctxType, wanted, flow));

        // the operand is checked as a branch of its own when the flow it starts from is not the current one
        void Enter(Link link, Flow branch)
        {
            if (checking)
            {
                link.Entered = (_ctx, branch);
                _ctx = _ctx with { Flow = branch };
            }
        }

        Flow Branch(Flow flow) => !checking || ReferenceEquals(flow, _ctx.Flow) ? flow : flow.Clone();

        void Leave(Link link)
        {
            if (link.Entered is { } entered)
            {
                _ctx = entered.Saved;
                foreach (var k in entered.Branch.Assigned)
                {
                    _ctx.Flow.Invalidate(k);
                }

                link.Entered = null;
            }
        }

        Outcome Simple(Expression e, TypeSymbol? type, Outcomes wanted, Flow flow)
        {
            var at = checking ? _ctx.Flow : flow;
            var whenTrue = (wanted & Outcomes.True) != 0 ? NarrowSimple(e, true, at) : null;
            var whenFalse = (wanted & Outcomes.False) != 0 ? NarrowSimple(e, false, at) : null;
            return new(type!, whenTrue, whenFalse, at.Narrowed.State);
        }

        // an assignment has changed the flow an outcome was built on since
        bool Stale(object? basis, object? current) => checking && basis != current && renarrowed < MaxRenarrowSteps;

        Outcome Renarrow(Expression e, TypeSymbol? type, Outcomes wanted)
        {
            long before = Store.ConditionSteps;
            var at = _ctx.Flow;
            var whenTrue = (wanted & Outcomes.True) != 0 ? NarrowCondition(e, true, at) : null;
            var whenFalse = (wanted & Outcomes.False) != 0 ? NarrowCondition(e, false, at) : null;
            renarrowed += Store.ConditionSteps - before;
            return new(type!, whenTrue, whenFalse, at.Narrowed.State);
        }

        try
        {
            Push(root, rootCtxType, rootWanted, rootFlow);
            while (stack.TryPeek(out var link))
            {
                CheckCancellation.Poll();
                var node = link.Node;
                var wanted = link.Wanted;
                int step = link.Done++;
                if (step == 0)
                {
                    Store.ConditionSteps++;
                    // nothing can be narrowed in code that is never reached, but it is still checked
                    if (!checking && link.Flow.Unreachable)
                    {
                        result = new(null!, link.Flow, link.Flow, null);
                        stack.Pop();
                        continue;
                    }

                    if (!IsCompound(node, checking))
                    {
                        result = Simple(node, checking ? CheckExpr(node, link.CtxType) : null, wanted, link.Flow);
                        stack.Pop();
                        continue;
                    }
                }
                else if (step == 1)
                {
                    link.First = result;
                }

                TypeSymbol? type = null;
                switch (node)
                {
                    case ParenthesizedExpression p:
                        if (step == 0)
                        {
                            Push(p.Expression, link.CtxType, wanted, link.Flow);
                            continue;
                        }

                        result = link.First;
                        break;

                    case UnaryExpression u:
                        if (step == 0)
                        {
                            var swapped = ((wanted & Outcomes.True) != 0 ? Outcomes.False : 0) | ((wanted & Outcomes.False) != 0 ? Outcomes.True : 0);
                            Push(u.Operand, null, swapped, link.Flow);
                            continue;
                        }

                        result = new(checking ? Store.Boolean : null!, link.First.False, link.First.True, link.First.Basis);
                        break;

                    case BinaryExpression { Operator: "&&" or "||" } b:
                        {
                            // the right side runs when the left one is true for `&&`, false for `||`
                            bool and = b.Operator == "&&";
                            if (step == 0)
                            {
                                Push(b.Left, link.CtxType, wanted | (and ? Outcomes.True : Outcomes.False), link.Flow);
                                continue;
                            }

                            var leftWanted = wanted | (and ? Outcomes.True : Outcomes.False);
                            if (step == 1)
                            {
                                if (Stale(link.First.Basis, _ctx.Flow.Narrowed.State))
                                {
                                    link.First = Renarrow(b.Left, link.First.Type, leftWanted);
                                }

                                var start = (and ? link.First.True : link.First.False)!;
                                link.RightBasis = start.Narrowed.State;
                                var branch = Branch(start);
                                Enter(link, branch);
                                Push(b.Right, link.CtxType, wanted, branch);
                                continue;
                            }

                            Leave(link);
                            var left = link.First;
                            var right = result;
                            if (checking)
                            {
                                type = and ? Store.Union(FalsyPart(left.Type), right.Type) : Store.UnionReduced(TruthyPart(left.Type), right.Type);
                            }

                            if (Stale(left.Basis, _ctx.Flow.Narrowed.State) || Stale(right.Basis, link.RightBasis))
                            {
                                result = Renarrow(b, type, wanted);
                                break;
                            }

                            var whenTrue = (wanted & Outcomes.True) == 0 ? null : and ? right.True : Flow.Join(left.True!, right.True!, Store);
                            var whenFalse = (wanted & Outcomes.False) == 0 ? null : and ? Flow.Join(left.False!, right.False!, Store) : right.False;
                            result = new(type!, whenTrue, whenFalse, left.Basis);
                            break;
                        }

                    case BinaryExpression b:
                        if (step < 2)
                        {
                            Push(step == 0 ? b.Left : b.Right, link.CtxType, Outcomes.None, link.Flow);
                            continue;
                        }

                        result = Simple(b, Store.UnionReduced(RemoveNullish(link.First.Type), result.Type), wanted, link.Flow);
                        break;

                    case ConditionalExpression c:
                        if (step == 0)
                        {
                            Push(c.Test, null, Outcomes.Both, link.Flow);
                            continue;
                        }

                        if (step == 1)
                        {
                            if (Stale(link.First.Basis, _ctx.Flow.Narrowed.State))
                            {
                                link.First = Renarrow(c.Test, link.First.Type, Outcomes.Both);
                            }

                            // both branches start from what held before either of them assigned anything
                            var consequent = Branch(link.First.True!);
                            link.WhenFalse = Branch(link.First.False!);
                            Enter(link, consequent);
                            Push(c.Consequent, link.CtxType, Outcomes.None, consequent);
                            continue;
                        }

                        Leave(link);
                        if (step == 2)
                        {
                            link.Consequent = result.Type;
                            Enter(link, link.WhenFalse!);
                            Push(c.Alternate, link.CtxType, Outcomes.None, link.WhenFalse!);
                            continue;
                        }

                        break;
                }

                if (node is ConditionalExpression)
                {
                    result = Simple(node, Store.UnionReduced(link.Consequent!, result.Type), wanted, link.Flow);
                }

                if (checking)
                {
                    Record(node, result.Type);
                }

                stack.Pop();
            }
        }
        finally
        {
            // only an exception leaves operands on the stack, possibly inside a branch
            if (stack.Count > 0)
            {
                _ctx = outer;
            }
        }

        return result;
    }
}
