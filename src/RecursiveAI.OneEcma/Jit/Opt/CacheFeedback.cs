namespace RecursiveAI.OneEcma.Jit.Opt;

/// <summary>
/// What the interpreter's own caches already say: the property a site's cache holds, and the built-in noted at a call. No types and
/// no script call targets, which need a profile of their own.
/// </summary>
internal sealed class CacheFeedback : IFeedback
{
    internal static readonly CacheFeedback Instance = new();

    public SiteFeedback At(FunctionCode code, int pc)
    {
        var seen = default(SiteFeedback);
        Instr ins = code.Ops[pc];
        switch (Analysis.Plain(ins.Op))
        {
            case Op.GetProp or Op.GetMethod or Op.SetProp or Op.SetPropStrict when code.Caches[ins.B] is { Shape: { } shape } cache:
                // Older entries are kept by number only, so a site that has had more than one shape is left general.
                seen.Ran = true;
                seen.Megamorphic = cache.Others is not null || cache.Chain is not null;
                seen.Properties = [new SeenProperty(shape, cache.Slot, cache.Holder, cache.HolderShape)];
                break;
            case Op.Call when code.SeenBuiltins is { } builtins && builtins[pc] is NativeFunction fn:
                seen.Ran = true;
                seen.Targets = [new SeenTarget(null, fn, 1)];
                break;
        }

        return seen;
    }
}
