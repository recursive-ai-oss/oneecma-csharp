namespace RecursiveAI.OneEcma.Jit.Opt;

/// <summary>
/// <see cref="IFeedback"/> over what the engine records while its optimizing tier is on. Where an operator or an element
/// access has nothing recorded, it is reported as having seen numbers (a dense array and a number key): only what leaves
/// that path is recorded. <see cref="SiteFeedback.Ran"/> false at a call or property site means nothing is known there.
/// </summary>
internal sealed class RecordedFeedback : IFeedback
{
    internal static readonly RecordedFeedback Instance = new();

    public SiteFeedback At(FunctionCode code, int pc)
    {
        Instr ins = code.Ops[pc];
        switch (Analysis.Plain(ins.Op))
        {
            case Op.GetProp or Op.GetMethod or Op.SetProp or Op.SetPropStrict:
                return Property(code.Caches[ins.B]);

            case Op.Call or Op.New:
                return Calls(code.CallsAt(pc));

            case Op.GetElem or Op.GetElemMethod or Op.SetElem or Op.SetElemStrict:
                return Operands(code, pc, TypeSet.Array, TypeSet.Number);

            case Op.Add or Op.Sub or Op.Mul or Op.Div or Op.Mod or Op.BitAnd or Op.BitOr or Op.BitXor or Op.Shl or Op.Shr or Op.UShr
                or Op.Lt or Op.Le or Op.Gt or Op.Ge:
                return Operands(code, pc, TypeSet.Number, TypeSet.Number);

            // Equality is not recorded: it takes any two values without calling out, so there is nothing to guard.
            case Op.Eq or Op.Ne or Op.StrictEq or Op.StrictNe:
                return new SiteFeedback { Ran = true, Left = TypeSet.Any, Right = TypeSet.Any };

            default:
                return default;
        }
    }

    private static SiteFeedback Operands(FunctionCode code, int pc, TypeSet left, TypeSet right)
    {
        TypeSet seen = code.LeftTypes(pc);
        return seen == TypeSet.None
            ? new SiteFeedback { Ran = true, Left = left, Right = right }
            : new SiteFeedback { Ran = true, Left = seen, Right = code.RightTypes(pc) };
    }

    private static SiteFeedback Property(PropCache? cache)
    {
        if (cache is null)
        {
            return default;
        }

        var site = new SiteFeedback { Ran = true, Left = TypeSet.Any };
        if (cache.Seen is { } seen)
        {
            site.Properties = seen.Read();
            site.Megamorphic = seen.Megamorphic;
        }
        else if (cache.Shape is { } shape)
        {
            // A site that has had one shape of receiver keeps no list: the cache says it all.
            site.Properties = [new SeenProperty(shape, cache.Slot, cache.Holder, cache.HolderShape)];
        }

        // A read found along the prototype chain is not among the shapes kept: a guard on those would fail on it again and again.
        site.Megamorphic |= cache.Chain is not null;

        return site;
    }

    private static SiteFeedback Calls(CallSite? calls)
    {
        if (calls is null)
        {
            return default;
        }

        var targets = new List<SeenTarget>(CallSite.MaxTargets);
        for (int i = 0; i < CallSite.MaxTargets && calls.Callee(i, out object? callee); i++)
        {
            if (callee is not null)
            {
                targets.Add(new SeenTarget(callee as FunctionCode, callee as NativeFunction, calls.Count(i)));
            }
        }

        targets.Sort(static (a, b) => b.Count.CompareTo(a.Count));
        return new SiteFeedback
        {
            Ran = true,
            Targets = [.. targets],
            Forwarded = One(calls.Forwarded, calls.ForwardedCount),
            Bound = One(calls.Bound, calls.BoundCount),
            Megamorphic = calls.Megamorphic,
        };
    }

    private static SeenTarget? One(object? callee, int count) =>
        callee is FunctionCode or NativeFunction ? new SeenTarget(callee as FunctionCode, callee as NativeFunction, count) : null;
}
