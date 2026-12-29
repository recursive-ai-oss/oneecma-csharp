namespace RecursiveAI.OneEcma.Runtime;

/// <summary>
/// Passes every member on to the host and records, on an exception that comes out of one, that the host threw it, so that it is not
/// reported as a fault of the engine. Every member of <see cref="IJsHost"/> is forwarded, the ones with defaults too.
/// </summary>
internal sealed class MarkingHost(IJsHost host) : IJsHost
{
    public double CurrentTimeMs()
    {
        try
        {
            return host.CurrentTimeMs();
        }
        catch (Exception e) when (Faults.NoteHost(e, nameof(IJsHost.CurrentTimeMs)))
        {
            throw; // the filter declines: never reached
        }
    }

    public double MonotonicMs()
    {
        try
        {
            return host.MonotonicMs();
        }
        catch (Exception e) when (Faults.NoteHost(e, nameof(IJsHost.MonotonicMs)))
        {
            throw; // the filter declines: never reached
        }
    }

    public double NextRandom()
    {
        try
        {
            return host.NextRandom();
        }
        catch (Exception e) when (Faults.NoteHost(e, nameof(IJsHost.NextRandom)))
        {
            throw; // the filter declines: never reached
        }
    }

    public string DefaultLocale
    {
        get
        {
            try
            {
                return host.DefaultLocale;
            }
            catch (Exception e) when (Faults.NoteHost(e, nameof(IJsHost.DefaultLocale)))
            {
                throw; // the filter declines: never reached
            }
        }
    }

    public string TimeZoneId
    {
        get
        {
            try
            {
                return host.TimeZoneId;
            }
            catch (Exception e) when (Faults.NoteHost(e, nameof(IJsHost.TimeZoneId)))
            {
                throw; // the filter declines: never reached
            }
        }
    }

    public bool TryGetTimeZoneOffset(string zoneId, double epochMs, out int offsetMs, out bool isDaylight)
    {
        try
        {
            return host.TryGetTimeZoneOffset(zoneId, epochMs, out offsetMs, out isDaylight);
        }
        catch (Exception e) when (Faults.NoteHost(e, nameof(IJsHost.TryGetTimeZoneOffset)))
        {
            throw; // the filter declines: never reached
        }
    }

    public bool TryGetTimeZoneTransition(string zoneId, double epochMs, bool forward, out double transitionMs)
    {
        try
        {
            return host.TryGetTimeZoneTransition(zoneId, epochMs, forward, out transitionMs);
        }
        catch (Exception e) when (Faults.NoteHost(e, nameof(IJsHost.TryGetTimeZoneTransition)))
        {
            throw; // the filter declines: never reached
        }
    }

    public HostModule? ResolveModule(string specifier, string? referrerId, IReadOnlyDictionary<string, string> attributes)
    {
        try
        {
            return host.ResolveModule(specifier, referrerId, attributes);
        }
        catch (Exception e) when (Faults.NoteHost(e, nameof(IJsHost.ResolveModule)))
        {
            throw; // the filter declines: never reached
        }
    }

    public void HostLoadImportedModule(ModuleLoadRequest request)
    {
        try
        {
            host.HostLoadImportedModule(request);
        }
        catch (Exception e) when (Faults.NoteHost(e, nameof(IJsHost.HostLoadImportedModule)))
        {
            throw; // the filter declines: never reached
        }
    }

    public IReadOnlyList<string>? SupportedImportAttributes
    {
        get
        {
            try
            {
                return host.SupportedImportAttributes;
            }
            catch (Exception e) when (Faults.NoteHost(e, nameof(IJsHost.SupportedImportAttributes)))
            {
                throw; // the filter declines: never reached
            }
        }
    }

    public IReadOnlyList<KeyValuePair<string, JsValue>> GetImportMetaProperties(string moduleId)
    {
        try
        {
            return host.GetImportMetaProperties(moduleId);
        }
        catch (Exception e) when (Faults.NoteHost(e, nameof(IJsHost.GetImportMetaProperties)))
        {
            throw; // the filter declines: never reached
        }
    }

    public string? EnsureCanCompileStrings(CompileStringsRequest request)
    {
        try
        {
            return host.EnsureCanCompileStrings(request);
        }
        catch (Exception e) when (Faults.NoteHost(e, nameof(IJsHost.EnsureCanCompileStrings)))
        {
            throw; // the filter declines: never reached
        }
    }

    public string? GetCodeForEval(JsValue argument)
    {
        try
        {
            return host.GetCodeForEval(argument);
        }
        catch (Exception e) when (Faults.NoteHost(e, nameof(IJsHost.GetCodeForEval)))
        {
            throw; // the filter declines: never reached
        }
    }

    public void Print(string text)
    {
        try
        {
            host.Print(text);
        }
        catch (Exception e) when (Faults.NoteHost(e, nameof(IJsHost.Print)))
        {
            throw; // the filter declines: never reached
        }
    }

    public void JobEnqueued()
    {
        try
        {
            host.JobEnqueued();
        }
        catch (Exception e) when (Faults.NoteHost(e, nameof(IJsHost.JobEnqueued)))
        {
            throw; // the filter declines: never reached
        }
    }

    public void PromiseRejectionTracker(JsObject promise, bool handled)
    {
        try
        {
            host.PromiseRejectionTracker(promise, handled);
        }
        catch (Exception e) when (Faults.NoteHost(e, nameof(IJsHost.PromiseRejectionTracker)))
        {
            throw; // the filter declines: never reached
        }
    }

    public void InitializeImportMeta(string moduleId, JsObject meta)
    {
        try
        {
            host.InitializeImportMeta(moduleId, meta);
        }
        catch (Exception e) when (Faults.NoteHost(e, nameof(IJsHost.InitializeImportMeta)))
        {
            throw; // the filter declines: never reached
        }
    }

    public void WeakTargetsCollected(IReadOnlyList<long> ids)
    {
        try
        {
            host.WeakTargetsCollected(ids);
        }
        catch (Exception e) when (Faults.NoteHost(e, nameof(IJsHost.WeakTargetsCollected)))
        {
            throw; // the filter declines: never reached
        }
    }

    public bool WantsWeakCollection()
    {
        try
        {
            return host.WantsWeakCollection();
        }
        catch (Exception e) when (Faults.NoteHost(e, nameof(IJsHost.WantsWeakCollection)))
        {
            throw; // the filter declines: never reached
        }
    }

    public IReadOnlyList<long>? ReplayWeakCollection()
    {
        try
        {
            return host.ReplayWeakCollection();
        }
        catch (Exception e) when (Faults.NoteHost(e, nameof(IJsHost.ReplayWeakCollection)))
        {
            throw; // the filter declines: never reached
        }
    }

    public void WeakTargetDerefCollected(long deref, long id)
    {
        try
        {
            host.WeakTargetDerefCollected(deref, id);
        }
        catch (Exception e) when (Faults.NoteHost(e, nameof(IJsHost.WeakTargetDerefCollected)))
        {
            throw; // the filter declines: never reached
        }
    }

    public bool ReplayWeakDeref(long deref, long id)
    {
        try
        {
            return host.ReplayWeakDeref(deref, id);
        }
        catch (Exception e) when (Faults.NoteHost(e, nameof(IJsHost.ReplayWeakDeref)))
        {
            throw; // the filter declines: never reached
        }
    }

    public void CollectForWeakReferences()
    {
        try
        {
            host.CollectForWeakReferences();
        }
        catch (Exception e) when (Faults.NoteHost(e, nameof(IJsHost.CollectForWeakReferences)))
        {
            throw; // the filter declines: never reached
        }
    }

    public bool CanBlock
    {
        get
        {
            try
            {
                return host.CanBlock;
            }
            catch (Exception e) when (Faults.NoteHost(e, nameof(IJsHost.CanBlock)))
            {
                throw; // the filter declines: never reached
            }
        }
    }
}
