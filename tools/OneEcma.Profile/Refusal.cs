using System.Globalization;
using System.Reflection;
using RecursiveAI.OneEcma.Jit;
using RecursiveAI.OneEcma.Jit.Opt;

namespace RecursiveAI.OneEcma.Profile;

/// <summary>
/// Why the optimizing tier's graph builder does not take a function: every reason there is, so that the time a change to the
/// builder would win can be added up. It asks the builder itself about each instruction, and only reads the code.
/// </summary>
internal static class Refusal
{
    private static readonly MethodInfo Supports = typeof(Builder).GetMethod("Supports", BindingFlags.NonPublic | BindingFlags.Static)!;

    private static readonly int MaxRootOps =
        (int)typeof(Builder).GetField("MaxRootOps", BindingFlags.NonPublic | BindingFlags.Static)!.GetRawConstantValue()!;

    /// <summary>Empty where the builder takes the function.</summary>
    internal static IReadOnlyList<string> Reasons(FunctionCode code)
    {
        var reasons = new SortedSet<string>(StringComparer.Ordinal);
        if (code.Kind is FunctionKind.Script or FunctionKind.Module or FunctionKind.Eval)
        {
            return ["top-level code"];
        }

        if (code.IsAsync || code.IsGenerator)
        {
            return ["async or generator"];
        }

        if (code.Pending is not null)
        {
            return ["never compiled to bytecode"];
        }

        if (code.Ops.Length > MaxRootOps)
        {
            reasons.Add("too large");
        }

        if (Analysis.Of(code) is not { } a)
        {
            reasons.Add("the compiled tier does not take it");
            return [.. reasons];
        }

        bool kind = code.Kind is FunctionKind.Normal or FunctionKind.Arrow or FunctionKind.Method;
        if (!kind)
        {
            reasons.Add("kind " + code.Kind);
        }

        for (int pc = 0; pc < a.Ops.Length; pc++)
        {
            if (a.Stack[pc] is null)
            {
                continue;
            }

            Op op = a.Ops[pc].Op;
            if (Analysis.Shared(op) && !Analysis.SharedFree(op))
            {
                reasons.Add("no frameless form: " + op);
            }
            else if (!(bool)Supports.Invoke(null, [code, a, pc])!)
            {
                reasons.Add(op switch
                {
                    Op.MakeClosure => "closure that uses this",
                    Op.LoadThis => "this in an arrow",
                    _ => op.ToString(),
                });
            }
        }

        int arity = a.FreeArity();
        if (arity == Analysis.SpanArity)
        {
            reasons.Add("arguments object");
        }
        else if (arity < 0 && kind && !reasons.Any(r => r.StartsWith("no frameless form", StringComparison.Ordinal)))
        {
            reasons.Add("no frameless form: " + (code.Length > Analysis.MaxFreeArity ? "more than " + Analysis.MaxFreeArity.ToString(CultureInfo.InvariantCulture) + " parameters" : "arguments or handler regions"));
        }

        return [.. reasons];
    }
}
