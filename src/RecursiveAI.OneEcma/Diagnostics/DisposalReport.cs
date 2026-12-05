using RecursiveAI.OneEcma.Text;

namespace RecursiveAI.OneEcma.Diagnostics;

/// <summary>
/// Explains errors that come out of <c>using</c> declarations (ECMA-262 7.5): a rejected declaration gets its label and help, an error
/// thrown while a resource was being disposed names the resource and its declaration, and a SuppressedError chain is listed
/// in the order the errors happened.
/// </summary>
internal static class DisposalReport
{
    private const int MaxChain = 20;

    internal static void Apply(Diagnostic d, JsValue thrown)
    {
        if (thrown.Ref is not JsError err)
        {
            return;
        }

        DisposalOrigin? o = err.Disposal;
        if (o is { AtDeclaration: true })
        {
            if (d.PrimaryLabel.Length == 0 && o.Label is not null)
            {
                d.PrimaryLabel = o.Label;
            }

            if (o.Help is not null)
            {
                d.Help.Add(o.Help);
            }

            return;
        }

        if (o is not null)
        {
            Origin(d, o, !IsSuppressed(err));
        }

        if (!IsSuppressed(err))
        {
            return;
        }

        var chain = new List<JsError>();
        bool truncated = false;
        Flatten(err, chain, ref truncated, 0);
        if (chain.Count < 2)
        {
            return;
        }

        d.Notes.Add("disposal failed " + chain.Count + " times; the errors, in the order they happened:");
        for (int i = 0; i < chain.Count; i++)
        {
            JsError c = chain[i];
            string line = "  " + (i + 1) + ". " + Name(c) + ": " + Message(c);
            if (c.Disposal is { AtDeclaration: false } co && co.Name is not null)
            {
                line += " (disposing `" + co.Name + "`)";
            }

            if (FirstScriptFrame(c) is { } f)
            {
                LinePosition p = f.Source.GetPosition(f.Span.Start);
                line += " at " + f.Source.Name + ":" + p.Line + ":" + p.Column;
            }

            d.Notes.Add(line);
        }

        if (truncated)
        {
            d.Notes.Add("  ... more errors not shown");
        }

        d.Help.Add("a SuppressedError holds the later error in `.error` and the earlier ones in `.suppressed`; fix the first error in the list, the later ones may follow from it");
    }

    private static void Origin(Diagnostic d, DisposalOrigin o, bool say)
    {
        string who = o.Name is null ? "a resource added to a stack" : "`" + o.Name + "`";
        if (o.Code is { } code && ReferenceEquals(code.Source, d.Source) && o.End > o.Start)
        {
            d.SecondaryLabels.Add(new Label(new Span(o.Start, o.End), who + " is disposed when its scope exits"));
        }
        else if (o.Code is { } c2 && o.End > o.Start)
        {
            LinePosition p = c2.Source.GetPosition(o.Start);
            d.Notes.Add(who + " is declared at " + c2.Source.Name + ":" + p.Line + ":" + p.Column);
        }

        if (say)
        {
            d.Notes.Add("thrown while disposing " + who);
        }
    }

    private static bool IsSuppressed(JsError e) => Name(e) == "SuppressedError";

    /// <summary>Earlier errors first: a SuppressedError's <c>suppressed</c> happened before its <c>error</c>.</summary>
    private static void Flatten(JsError e, List<JsError> into, ref bool truncated, int depth)
    {
        if (into.Count >= MaxChain || depth > MaxChain)
        {
            truncated = true;
            return;
        }

        if (IsSuppressed(e) && Slot(e, "suppressed") is { } s && Slot(e, "error") is { } err)
        {
            Flatten(s, into, ref truncated, depth + 1);
            Flatten(err, into, ref truncated, depth + 1);
            return;
        }

        into.Add(e);
    }

    /// <summary>The error stored in a data property, or null when it is absent or not an Error (a non-error value ends the chain).</summary>
    private static JsError? Slot(JsError e, string key)
    {
        int s = e.Shape.Lookup(key, out PropFlags f);
        return s >= 0 && (f & PropFlags.Accessor) == 0 ? e.Slots[s].Ref as JsError : null;
    }

    private static StackFrameInfo? FirstScriptFrame(JsError e)
    {
        if (e.Frames is null)
        {
            return null;
        }

        foreach (StackFrameInfo f in e.Frames)
        {
            if (!f.IsNative && !f.IsHost)
            {
                return f;
            }
        }

        return null;
    }

    private static string Name(JsError e)
    {
        for (JsObject? q = e; q is not null; q = q.Proto)
        {
            int ns = q.Shape.Lookup("name", out PropFlags nf);
            if (ns >= 0 && (nf & PropFlags.Accessor) == 0 && q.Slots[ns].IsString)
            {
                return q.Slots[ns].AsString;
            }
        }

        return "Error";
    }

    private static string Message(JsError e)
    {
        int s = e.Shape.Lookup("message", out PropFlags f);
        return s >= 0 && (f & PropFlags.Accessor) == 0 && e.Slots[s].IsString ? e.Slots[s].AsString : string.Empty;
    }
}
