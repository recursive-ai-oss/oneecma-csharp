using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma;

/// <summary>
/// Where a value was thrown: a compiled code and an instruction in it. Capturing one costs two stores, so every throw keeps it; the
/// frame the host sees is built only when the exception or rejection is asked for it.
/// </summary>
internal readonly record struct ThrowPoint(FunctionCode? Code, int Pc)
{
    internal bool IsNone => Code is null;

    /// <summary>The instruction a running frame is at.</summary>
    internal static ThrowPoint At(Frame? f) => f is null ? default : new ThrowPoint(f.Code, f.Pc);

    internal StackFrameInfo? ToInfo()
    {
        if (Code is null || Code.SpanStart.Length == 0)
        {
            return null;
        }

        int pc = Math.Clamp(Pc, 0, Code.SpanStart.Length - 1);
        bool top = Code.Kind is FunctionKind.Script or FunctionKind.Module || Code.IsBody;
        string name = top ? "" : Code.StackName ?? (Code.Kind == FunctionKind.Eval ? "eval" : Code.Name);
        return new StackFrameInfo(name, Code.Source, new Span(Code.SpanStart[pc], Code.SpanEnd[pc]))
        {
            Pos = Code.Pos.Length > pc ? Code.Pos[pc] : -1,
            IsTopLevel = top,
        };
    }
}

/// <summary>
/// A thrown value set aside while a finally block or an iterator's <c>return</c> runs. Code run there may throw and catch values of
/// its own, so the throw site travels with the value until it is thrown on. Only compiler temporaries ever hold one.
/// </summary>
internal sealed class PendingThrow(JsValue value, ThrowPoint at)
{
    internal readonly JsValue Value = value;
    internal readonly ThrowPoint At = at;
}
