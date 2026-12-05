using RecursiveAI.OneEcma.Syntax;

namespace RecursiveAI.OneEcma;

/// <summary>The declaration a resource came from, kept in a code's table so a disposal error can name it.</summary>
internal sealed record UsingSite(string Name, int Start, int End);

internal sealed partial class Compiler
{
    /// <summary>
    /// Opens the code that owns the resources of the <c>using</c> declarations that follow: a record in a local, and a handler that
    /// disposes them when the code throws. Jumps out (break, continue, return) dispose through <see cref="Control.Dispose"/>.
    /// </summary>
    private DisposeRegion BeginDispose(bool async)
    {
        var r = new DisposeRegion { Temp = NewTemp(), Async = async, BaseDepth = _f.Depth };
        Emit(Op.DisposeNew);
        Emit(Op.StoreLocal, r.Temp);
        Jump(Op.TryEnter, r.Handler);
        r.Ctl = new Control { Kind = Control.K.Try, Dispose = r };
        _f.Controls.Add(r.Ctl);
        _f.Disposes.Add(r);
        return r;
    }

    /// <summary>Closes the region: DisposeResources (7.5.4) with a normal completion, and with the thrown value on the handler path.</summary>
    private void EndDispose(DisposeRegion r, (int Start, int End)? closer)
    {
        PopControl(r.Ctl!);
        _f.Disposes.Remove(r);
        Emit(Op.TryLeave);
        EmitDisposeRun(r, closer);
        Jump(Op.Jmp, r.End);
        _f.Depth = r.BaseDepth + 1;
        Mark(r.Handler);
        Emit(Op.DisposeSetErr, r.Temp);
        EmitDisposeRun(r, closer);
        Mark(r.End);
        _f.Depth = r.BaseDepth;
        FreeTemp(r.Temp);
    }

    /// <summary>Disposes the resources recorded so far, in reverse order, and throws the error they leave, if any.</summary>
    private void EmitDisposeRun(DisposeRegion r, (int Start, int End)? closer)
    {
        int ss = _f.CurS;
        int se = _f.CurE;
        int sp = _f.CurP;
        if (closer is { } c)
        {
            SetSpan(c.Start, c.End);
        }

        if (!r.Async)
        {
            Emit(Op.DisposeRun, r.Temp);
        }
        else
        {
            // Await between resources: each awaited value is handed out by DisposeStep; a rejection is folded into the error.
            int baseDepth = _f.Depth;
            JumpLabel loop = NewLabel();
            JumpLabel done = NewLabel();
            JumpLabel caught = NewLabel();
            _f.HasAwait = true;
            Mark(loop);
            Jump(Op.DisposeStep, done, r.Temp);
            Jump(Op.TryEnter, caught, 1);
            Emit(Op.Await);
            Emit(Op.TryLeave);
            Emit(Op.Pop);
            Jump(Op.Jmp, loop);
            _f.Depth = baseDepth + 1;
            Mark(caught);
            Emit(Op.DisposeCatch, r.Temp);
            Jump(Op.Jmp, loop);
            _f.Depth = baseDepth;
            Mark(done);
            Emit(Op.DisposeFinish, r.Temp);
        }

        _f.CurS = ss;
        _f.CurE = se;
        _f.CurP = sp;
    }

    /// <summary>14.3.1.3 BindingEvaluation with a sync-dispose or async-dispose kind: the value is recorded as a resource, then bound.</summary>
    private void UsingBinding(VariableDeclaration vd, VariableDeclarator d)
    {
        DisposeRegion region = _f.Disposes[^1];
        var id = (Identifier)d.Id;
        ExprNamed(d.Init!, id.Name);
        _f.ValS = d.Init!.Start;
        _f.ValE = d.Init.End;
        SetSpan(d.Init);
        Emit(Op.DisposeAdd, region.Temp, (AddTable(new UsingSite(id.Name, vd.Start, d.End)) << 1) | (vd.DeclarationKind == VarKind.AwaitUsing ? 1 : 0));
        InitIdent(id.Name);
        _f.ValS = -1;
    }
}
