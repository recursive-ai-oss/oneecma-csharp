using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using RecursiveAI.OneEcma;

// One program in one process, for arms.py:
//   oneecma-arms <program.js> warm|first [--warmup n] [--iterations n] [--control <ctl> <ack>]
//                [--set Type.Member=value]... [--opt Field=value,...] [--result <file>] [--interp]
// The program defines __run(), which does one iteration and returns a string (or "async", leaving the string in __out).
// "first" counts loading the program and its first iteration; "warm" counts the iterations after the warm-up. --control
// names the two pipes of `perf stat --control`, so that its counters run over the counted part only. Without perf the process
// reads its own counters over the same part, for all its threads: processor time everywhere, cycles on Windows and macOS,
// instructions on macOS.

const BindingFlags Statics = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
string source = File.ReadAllText(args[0]);
bool first = args[1] == "first";
int warmup = 60, iterations = 40;
StreamWriter? control = null;
StreamReader? ack = null;
string? resultFile = null;
bool interp = false;
List<string>? log = null;
Assembly engineAssembly = typeof(ScriptEngine).Assembly;
for (int i = 2; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--warmup": warmup = int.Parse(args[++i], CultureInfo.InvariantCulture); break;
        case "--iterations": iterations = int.Parse(args[++i], CultureInfo.InvariantCulture); break;
        case "--control":
            control = new StreamWriter(new FileStream(args[++i], FileMode.Open, FileAccess.Write)) { AutoFlush = true };
            ack = new StreamReader(new FileStream(args[++i], FileMode.Open, FileAccess.Read));
            break;
        case "--result":
            // The whole text the last iteration returned, for comparing two arms' output rather than its short hash.
            resultFile = args[++i];
            break;
        case "--interp":
            interp = true;
            break;
        case "--set":
            string[] set = args[++i].Split('=', 2);
            int dot = set[0].LastIndexOf('.');
            Type type = Find(set[0][..dot]);
            FieldInfo field = type.GetField(set[0][(dot + 1)..], Statics) ?? throw new ArgumentException("no static field " + set[0]);
            field.SetValue(null, Convert.ChangeType(set[1], field.FieldType, CultureInfo.InvariantCulture));
            break;
        case "--opt":
            // The optimizing tier's settings for this thread; Backend names a type, the other fields take numbers or flags.
            Type settingsType = Find("RecursiveAI.OneEcma.Jit.Opt.OptSettings");
            object settings = Activator.CreateInstance(settingsType, nonPublic: true)!;
            foreach (string pair in args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                string[] p = pair.Split('=', 2);
                FieldInfo f = settingsType.GetField(p[0], Fields) ?? throw new ArgumentException("no setting " + p[0]);
                f.SetValue(settings, f.Name is "Backend" or "Feedback" ? Activator.CreateInstance(Find(p[1]), nonPublic: true) : Convert.ChangeType(p[1], f.FieldType, CultureInfo.InvariantCulture));
            }

            // With ARMS_LOG set, what the tier made and refused goes to the error stream.
            if (Environment.GetEnvironmentVariable("ARMS_LOG") is not null)
            {
                settingsType.GetField("Log", Fields)!.SetValue(settings, log = []);
            }

            settingsType.GetField("ForThisThread", Statics)!.SetValue(null, settings);
            break;
        default:
            throw new ArgumentException("unknown option " + args[i]);
    }
}

Type Find(string name) => engineAssembly.GetType(name, throwOnError: true)!;

var counters = new Counters();

void Counting(bool on)
{
    if (on)
    {
        counters.Start();
    }
    else
    {
        counters.Stop();
    }

    if (control is not null)
    {
        control.Write(on ? "enable\n" : "disable\n");
        ack!.ReadLine();
    }
}

if (first)
{
    Counting(true);
}

long start = Stopwatch.GetTimestamp();
var engine = new ScriptEngine(new ScriptEngineOptions
{
    Host = new FixedHost(),
    ExplainErrors = false,
    ThrowOnUnhandledRejection = false,
    CompileHotCode = !interp,
    Limits = new EngineLimits { Fuel = long.MaxValue / 2, MaxAllocatedBytes = long.MaxValue / 2 },
});
engine.Evaluate(source);

string Once()
{
    JsValue v = engine.Evaluate("__run()");
    if (v.IsString && v.AsString == "async")
    {
        v = engine.Evaluate("__out");
    }

    return v.IsString ? v.AsString : engine.ToDisplayString(v);
}

string result = Once();
double firstMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
var times = new List<double>();
if (first)
{
    Counting(false);
}
else
{
    for (int i = 1; i < warmup; i++)
    {
        Once();
    }

    Counting(true);
    for (int i = 0; i < iterations; i++)
    {
        long a = Stopwatch.GetTimestamp();
        result = Once();
        times.Add(Stopwatch.GetElapsedTime(a).TotalMilliseconds);
    }

    Counting(false);
}

engine.Evaluate("typeof __check === 'function' && __check()");
if (resultFile is not null)
{
    File.WriteAllText(resultFile, result);
}

log?.ForEach(Console.Error.WriteLine);
times.Sort();
double ms = first ? firstMs : times[times.Count / 2];
string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(result)))[..16];
Console.WriteLine("{\"ms\":" + ms.ToString("R", CultureInfo.InvariantCulture) + counters + ",\"result\":\"" + hash + "\"}");

/// <summary>What the process used between <see cref="Start"/> and <see cref="Stop"/>, as members of a JSON object.</summary>
internal sealed class Counters
{
    private readonly Process _process = Process.GetCurrentProcess();
    private (double Cpu, ulong Instructions, ulong Cycles) _start;
    private string _used = "";

    public void Start() => _start = Read();

    public void Stop()
    {
        var end = Read();
        _used = ",\"cpu\":" + (end.Cpu - _start.Cpu).ToString("R", CultureInfo.InvariantCulture)
            + (end.Instructions == 0 ? "" : ",\"instructions\":" + (end.Instructions - _start.Instructions).ToString(CultureInfo.InvariantCulture))
            + (end.Cycles == 0 ? "" : ",\"cycles\":" + (end.Cycles - _start.Cycles).ToString(CultureInfo.InvariantCulture));
    }

    public override string ToString() => _used;

    private (double Cpu, ulong Instructions, ulong Cycles) Read()
    {
        _process.Refresh();
        double cpu = _process.TotalProcessorTime.TotalMilliseconds;
        if (OperatingSystem.IsWindows())
        {
            return (cpu, 0, QueryProcessCycleTime(_process.Handle, out ulong cycles) ? cycles : 0);
        }

        if (OperatingSystem.IsMacOS())
        {
            // struct rusage_info_v4 of <sys/resource.h>: a 16-byte id, then 64-bit fields; ri_instructions is the 30th and
            // ri_cycles the 31st.
            byte[] usage = new byte[512];
            if (ProcPidRusage(_process.Id, 4, usage) == 0)
            {
                return (cpu, BitConverter.ToUInt64(usage, 16 + (29 * 8)), BitConverter.ToUInt64(usage, 16 + (30 * 8)));
            }
        }

        return (cpu, 0, 0);
    }

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryProcessCycleTime(IntPtr process, out ulong cycles);

    [DllImport("libSystem.dylib", EntryPoint = "proc_pid_rusage")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int ProcPidRusage(int pid, int flavor, byte[] buffer);
}

/// <summary>A clock and randomness that are the same in every run, so that every arm does the same work.</summary>
internal sealed class FixedHost : DefaultHost
{
    private double _now = 1_700_000_000_000;

    public FixedHost()
        : base(1)
    {
    }

    public override double CurrentTimeMs() => _now += 1;
}
