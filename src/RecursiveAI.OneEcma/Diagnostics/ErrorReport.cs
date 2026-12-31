namespace RecursiveAI.OneEcma.Diagnostics;

/// <summary>Builds the <see cref="Diagnostic"/> for a script error or a limit hit at the engine boundary.</summary>
internal static class ErrorReport
{
    private static readonly Text.SourceText Empty = new(string.Empty, "<unknown>");

    internal static Diagnostic ForException(JsException e, string code = "runtime")
    {
        JsValue v = e.Value;
        IReadOnlyList<StackFrameInfo> frames = e.Frames;
        string kind = "Error";
        string headline;
        if (v.Ref is JsError err)
        {
            kind = err.KindName ?? ErrorName(err);
            headline = ErrorMessage(err);
        }
        else
        {
            kind = ThrownTypeName(v);
            headline = "Uncaught " + Describe(v);
        }

        Diagnostic d = v.Ref is JsError { Preset: { } preset } ? WithStack(preset, frames) : Build(kind, code, headline, frames);
        // A report made where the error was raised (a module that cannot be found or linked) is never explained by a replay, so a traced
        // one must add nothing to it either: its report has to be the one the recorded run gave.
        if (Agent.CurrentOrNull?.Trace is { } trace && v.Ref is JsError { Preset: null })
        {
            try
            {
                // Diagnostics work reads host objects without calling their hosts: those calls are not part of the recorded run.
                Agent.Current.Diagnose(() =>
                {
                    Explain.Apply(d, headline, trace);
                    return 0;
                });
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not JsLimitException)
            {
                // An explanation is a bonus: if building it fails, the plain report stands.
            }
        }

        HostErrors.Decorate(d, v);
        DisposalReport.Apply(d, v);
        return v.Ref is JsError { Preset: not null } || e.ThrowSite is not { } site ? d : ShowThrowSite(d, site, frames);
    }

    /// <summary>
    /// Puts the report's main position on the place the value left script. An error thrown where it was created keeps the report as it is;
    /// one thrown elsewhere (created earlier and thrown again, or made by a helper) keeps a label on its creation, and a value that is
    /// not an error has no other position.
    /// </summary>
    private static Diagnostic ShowThrowSite(Diagnostic d, StackFrameInfo site, IReadOnlyList<StackFrameInfo> frames)
    {
        StackFrameInfo? created = null;
        foreach (StackFrameInfo f in frames)
        {
            if (!f.IsNative && !f.IsHost)
            {
                created = f;
                break;
            }
        }

        if (created is null)
        {
            // A thrown primitive, or an error the host made: no frames of its own, or only .NET ones, which stay in the stack.
            var at = new Diagnostic(d.Kind, d.Code, d.Headline, site.Source, site.Span) { Stack = [.. d.Stack, site], PrimaryLabel = "thrown here" };
            Carry(d, at);
            return at;
        }

        bool sameSource = ReferenceEquals(created.Source, site.Source);
        int offset = created.Pos >= 0 ? created.Pos : created.Span.Start;
        if (sameSource && ((offset >= site.Span.Start && offset < site.Span.End) || (created.Span.Start >= site.Span.Start && created.Span.End <= site.Span.End)))
        {
            return d;
        }

        if (sameSource && ReferenceEquals(d.Source, site.Source))
        {
            Text.Span before = d.PrimarySpan;
            string label = d.PrimaryLabel.Length == 0 ? "the error was created here" : "created here: " + d.PrimaryLabel;
            d.MovePrimary(site.Span);
            d.PrimaryLabel = "thrown here";
            d.SecondaryLabels.Add(new Label(before, label));
            return d;
        }

        // The labels of one report can only point into one source, so the creation becomes a note.
        var moved = new Diagnostic(d.Kind, d.Code, d.Headline, site.Source, site.Span) { Stack = d.Stack, PrimaryLabel = "thrown here" };
        Text.LinePosition p = created.Position;
        moved.Notes.Add(string.Create(System.Globalization.NumberFormatInfo.InvariantInfo, $"the error was created at {created.Source.Name}:{p.Line}:{p.Column}"));
        Carry(d, moved);
        return moved;
    }

    /// <summary>Copies what does not point into the source.</summary>
    private static void Carry(Diagnostic from, Diagnostic to)
    {
        to.Notes.AddRange(from.Notes);
        to.Help.AddRange(from.Help);
        to.Suggestions.AddRange(from.Suggestions);
    }

    private static Diagnostic WithStack(Diagnostic d, IReadOnlyList<StackFrameInfo> frames)
    {
        var script = new List<StackFrameInfo>(frames.Count);
        foreach (StackFrameInfo f in frames)
        {
            if (!f.IsNative)
            {
                // A traced replay captures each frame's locals, which the recorded run did not.
                script.Add(f.Locals is null && f.ScopeEnv is null ? f : f with { Locals = null, ScopeEnv = null, ScopeRealm = null, Unbound = null });
            }
        }

        d.Stack = script;
        return d;
    }

    internal static Diagnostic ForLimit(JsLimitException e) => Build("Limit", "limit:" + e.Kind.ToString().ToLowerInvariant(), e.Message, e.Frames);

    private static Diagnostic Build(string kind, string code, string headline, IReadOnlyList<StackFrameInfo> frames)
    {
        // Built-in functions are frames of err.stack, not of the report: the report points at the script code that called them.
        var script = new List<StackFrameInfo>(frames.Count);
        foreach (StackFrameInfo f in frames)
        {
            if (!f.IsNative)
            {
                script.Add(f);
            }
        }

        Text.SourceText src = script.Count > 0 ? script[0].Source : Empty;
        Text.Span span = script.Count > 0 ? script[0].Span : new Text.Span(0, 0);
        return new Diagnostic(kind, code, headline, src, span) { Stack = script };
    }

    /// <summary>The constructor name of a thrown non-Error object (for example a harness-defined error class), else "Error".</summary>
    private static string ThrownTypeName(JsValue v)
    {
        try
        {
            if (v.Ref is JsObject o && Read(o, "constructor").Ref is JsObject c && Read(c, "name") is { IsString: true } n && n.AsString.Length > 0)
            {
                return n.AsString;
            }
        }
        catch (JsException)
        {
            // A throwing getter: fall back to the generic kind.
        }

        return "Error";
    }

    // A report is built after the failing work has ended. While the host tracks who runs what, that must not run script: a getter or a
    // proxy trap made of a host function would run with nothing to say who installed it. Such a run cannot be replayed, because a
    // replay, which tracks nothing, would run it.
    private static JsValue Read(JsObject o, string name)
    {
        if (Agent.CurrentOrNull is not { JobContextHook: not null } agent)
        {
            return o.Get(name);
        }

        int links = 0;
        for (JsObject? q = o; q is not null; q = q.Proto)
        {
            Agent.Link(ref links);
            bool found = false;
            PropertyDescriptor d = default;
            if (!q.IsOpaque)
            {
                found = q.GetOwnProperty(name, out d);
            }

            if (q.IsOpaque || (found && d.IsAccessor))
            {
                agent.Recorder?.Log.MarkNotReplayable("the thrown value has accessors, which a report does not run while a job context is tracked");
                return default;
            }

            if (found)
            {
                return d.Value;
            }
        }

        return default;
    }

    private static string ErrorName(JsError e)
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

    private static string ErrorMessage(JsError e)
    {
        int s = e.Shape.Lookup("message", out PropFlags f);
        return s >= 0 && (f & PropFlags.Accessor) == 0 && e.Slots[s].IsString ? e.Slots[s].AsString : string.Empty;
    }

    private static string Describe(JsValue v)
    {
        try
        {
            if (v.Ref is JsObject o && v.Ref is not JsFunction && Read(o, "message") is { IsString: true } m)
            {
                return ThrownTypeName(v) + ": " + m.AsString;
            }

            return v.IsString ? "'" + v.AsString + "'" : Ops.DisplayValue(v);
        }
        catch (JsException)
        {
            return "exception";
        }
    }
}
