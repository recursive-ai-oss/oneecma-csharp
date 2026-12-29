using System.Diagnostics;

namespace RecursiveAI.OneEcma;

/// <summary>
/// The default host: the system clock, a seeded generator, no modules. This is the one file of the engine
/// that may touch the clock or a source of randomness.
/// </summary>
public class DefaultHost : IJsHost
{
    // Seeding an unseeded generator reads system entropy, so it is made on the first Math.random.
    private Random? _random;
    private readonly int? _seed;
    private readonly long _t0 = Stopwatch.GetTimestamp();

    /// <summary>Creates a host. A seed makes Math.random reproducible.</summary>
    public DefaultHost(int? seed = null) => _seed = seed;

    /// <inheritdoc/>
    public virtual double CurrentTimeMs() => Math.Floor((DateTime.UtcNow - DateTime.UnixEpoch).TotalMilliseconds);

    /// <inheritdoc/>
    public virtual double MonotonicMs() => Stopwatch.GetElapsedTime(_t0).TotalMilliseconds;

    /// <inheritdoc/>
    public virtual double NextRandom() => (_random ??= _seed is int s ? new Random(s) : new Random()).NextDouble();

    /// <inheritdoc/>
    public virtual string DefaultLocale => "en-US";

    /// <inheritdoc/>
    public virtual string TimeZoneId => "UTC";

    /// <inheritdoc/>
    public virtual bool TryGetTimeZoneOffset(string zoneId, double epochMs, out int offsetMs, out bool isDaylight)
    {
        bool known = Intl.TzdbSource.Shared.TryGetOffset(zoneId, epochMs, out Intl.TimeZoneOffset o);
        offsetMs = o.OffsetMs;
        isDaylight = o.IsDaylight;
        return known;
    }

    /// <inheritdoc/>
    public virtual HostModule? ResolveModule(string specifier, string? referrerId, IReadOnlyDictionary<string, string> attributes) => null;

    /// <inheritdoc/>
    public virtual void HostLoadImportedModule(ModuleLoadRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        HostModule? module = ResolveModule(request.Specifier, request.ReferrerId, request.Attributes);
        if (module is null)
        {
            request.NotFound();
        }
        else
        {
            request.Complete(module);
        }
    }

    /// <inheritdoc/>
    public virtual IReadOnlyList<string>? SupportedImportAttributes => null;

    /// <inheritdoc/>
    public virtual IReadOnlyList<KeyValuePair<string, JsValue>> GetImportMetaProperties(string moduleId) => [];

    /// <inheritdoc/>
    public virtual string? EnsureCanCompileStrings(CompileStringsRequest request) => null;

    /// <inheritdoc/>
    public virtual string? GetCodeForEval(JsValue argument) => null;

    /// <inheritdoc/>
    public virtual void Print(string text)
    {
    }

    /// <summary>
    /// How much the process allocates between two weak-reference collection points that <see cref="WantsWeakCollection"/> asks
    /// for. Default: 32 MiB, or a quarter of the managed heap when that is more.
    /// </summary>
    protected virtual long WeakCollectionGrowthBytes => Math.Max(32L << 20, GC.GetTotalMemory(false) / 4);

    private long _weakMark = -1;

    /// <summary>
    /// Asks for a collection point once the process has allocated <see cref="WeakCollectionGrowthBytes"/> since the last one (the
    /// first question only starts the count), so points come at a bounded distance in allocation and not at all while nothing is
    /// allocated. The count is the host's own and the answer is recorded by a
    /// recording engine, so a replay is exact.
    /// </summary>
    public virtual bool WantsWeakCollection()
    {
        long allocated = GC.GetTotalAllocatedBytes();
        if (_weakMark < 0)
        {
            _weakMark = allocated;
            return false;
        }

        if (allocated - _weakMark < WeakCollectionGrowthBytes)
        {
            return false;
        }

        _weakMark = allocated;
        return true;
    }

    /// <inheritdoc/>
    public virtual void CollectForWeakReferences() => GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false);

    /// <inheritdoc/>
    public virtual void JobEnqueued()
    {
    }

    /// <inheritdoc/>
    public virtual void PromiseRejectionTracker(JsObject promise, bool handled)
    {
    }

    /// <inheritdoc/>
    public virtual void InitializeImportMeta(string moduleId, JsObject meta)
    {
    }
}
