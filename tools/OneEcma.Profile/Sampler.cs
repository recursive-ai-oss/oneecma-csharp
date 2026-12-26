using System.Diagnostics;
using System.Reflection;

namespace RecursiveAI.OneEcma.Profile;

/// <summary>What the samples of one function in one phase add up to. Times are Stopwatch ticks.</summary>
internal sealed class Cell
{
    internal long Time;
    internal long Instructions;
    internal long CompiledTime;
    internal long BuiltinTime;
    internal long TotalTime;
    internal long TotalInstructions;
    internal long Allocated;
    internal long Seen;
}

internal sealed class PhaseSamples
{
    internal readonly Dictionary<FunctionCode, Cell> Functions = new(ReferenceEqualityComparer.Instance);
    internal readonly Cell Outside = new();
    internal readonly Cell Collector = new();
    internal long Count;
}

/// <summary>
/// Looks, from a thread of its own, at which function the script thread is in, and gives that function the time, instructions and
/// allocation since the last look. The script thread does nothing for it, so measuring hardly changes what is measured. It reads the
/// engine's frames without a lock: a look that lands in the middle of a call may name the caller, which over thousands of looks does
/// not move the ranking.
/// </summary>
internal sealed class Sampler(InstructionCounter? counter) : IDisposable
{
    private const int MaxDepth = 20_000;

    private static readonly FieldInfo AgentField = typeof(ScriptEngine).GetField("_agent", BindingFlags.Instance | BindingFlags.NonPublic)!;

    private readonly PhaseSamples[] _phases = [new(), new(), new()];
    private readonly long _interval = Stopwatch.Frequency / 20_000;
    private Thread? _thread;
    private Agent? _agent;
    private int _phase = -1;
    private int _looked = -1;
    private volatile bool _stop;

    internal PhaseSamples this[Phase phase] => _phases[(int)phase];

    internal void Watch(ScriptEngine engine) => Volatile.Write(ref _agent, (Agent)AgentField.GetValue(engine)!);

    internal void Start()
    {
        _thread = new Thread(Loop) { IsBackground = true, Name = "sampler" };
        _thread.Start();
    }

    internal void Enter(Phase phase)
    {
        Volatile.Write(ref _phase, (int)phase);
        Await((int)phase);
    }

    internal void Leave()
    {
        Volatile.Write(ref _phase, -1);
        Await(-1);
    }

    // The next phase's counters must not be read before the sampler has finished with this one.
    private void Await(int phase)
    {
        while (_thread is not null && Volatile.Read(ref _looked) != phase)
        {
            Thread.SpinWait(20);
        }
    }

    internal void Stop()
    {
        _stop = true;
        _thread?.Join();
    }

    public void Dispose() => Stop();

    private void Loop()
    {
        long time = 0, instructions = 0, allocated = 0, pause = 0;
        while (!_stop)
        {
            int phase = Volatile.Read(ref _phase);
            long now = Stopwatch.GetTimestamp();
            if (phase != _looked)
            {
                (time, instructions) = (now, counter?.Read() ?? 0);
                (allocated, pause) = (GC.GetTotalAllocatedBytes(), GC.GetTotalPauseDuration().Ticks);
                Volatile.Write(ref _looked, phase);
            }

            if (phase >= 0 && now - time >= _interval)
            {
                Agent? agent = Volatile.Read(ref _agent);
                NativeFunction? native = agent?.CurrentNative;
                long i = counter?.Read() ?? 0;
                long bytes = GC.GetTotalAllocatedBytes();
                long paused = GC.GetTotalPauseDuration().Ticks;
                Add(_phases[phase], agent, native is not null, now - time, i - instructions, bytes - allocated, (long)((paused - pause) * ((double)Stopwatch.Frequency / TimeSpan.TicksPerSecond)));
                (time, instructions, allocated, pause) = (now, i, bytes, paused);
            }

            Thread.SpinWait(30);
        }
    }

    private static void Add(PhaseSamples samples, Agent? agent, bool builtin, long time, long instructions, long bytes, long pause)
    {
        long id = ++samples.Count;
        if (pause > 0)
        {
            long collected = Math.Min(pause, time);
            samples.Collector.Time += collected;
            time -= collected;
        }

        // A function that runs without a frame is the innermost activation all the same: the walk gives it first.
        Profiling.Walk walk = agent is null ? default : new Profiling.Walk(agent);
        if (!walk.Next(out FunctionCode? code, out bool compiled) || code is null)
        {
            samples.Outside.Time += time;
            samples.Outside.Instructions += instructions;
            samples.Outside.Allocated += bytes;
            return;
        }

        Cell self = Of(samples, code);
        self.Time += time;
        self.Instructions += instructions;
        self.Allocated += bytes;
        self.CompiledTime += compiled ? time : 0;
        self.BuiltinTime += builtin ? time : 0;
        FunctionCode? above = code;
        for (int depth = 0; depth < MaxDepth; depth++)
        {
            if (depth > 0 && !walk.Next(out above, out _))
            {
                break;
            }

            if (above is not null)
            {
                Cell cell = Of(samples, above);

                // A recursive function is counted once for a look.
                if (cell.Seen != id)
                {
                    cell.Seen = id;
                    cell.TotalTime += time;
                    cell.TotalInstructions += instructions;
                }
            }
        }
    }

    private static Cell Of(PhaseSamples samples, FunctionCode code)
    {
        if (!samples.Functions.TryGetValue(code, out Cell? cell))
        {
            samples.Functions[code] = cell = new Cell();
        }

        return cell;
    }
}
