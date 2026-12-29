using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using RecursiveAI.OneEcma;

// One program in one process, for arms.py:
//   oneecma-arms <program.js> warm|first [--warmup n] [--iterations n] [--control <ctl> <ack>]
//                [--set Type.Member=value]... [--opt Field=value,...]
// The program defines __run(), which does one iteration and returns a string (or "async", leaving the string in __out).
// "first" counts loading the program and its first iteration; "warm" counts the iterations after the warm-up. --control
// names the two pipes of `perf stat --control`, so that its counters run over the counted part only.

const BindingFlags Statics = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
string source = File.ReadAllText(args[0]);
bool first = args[1] == "first";
int warmup = 60, iterations = 40;
StreamWriter? control = null;
StreamReader? ack = null;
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

            settingsType.GetField("ForThisThread", Statics)!.SetValue(null, settings);
            break;
        default:
            throw new ArgumentException("unknown option " + args[i]);
    }
}

Type Find(string name) => engineAssembly.GetType(name, throwOnError: true)!;

void Counting(bool on)
{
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
times.Sort();
double ms = first ? firstMs : times[times.Count / 2];
string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(result)))[..16];
Console.WriteLine("{\"ms\":" + ms.ToString("R", CultureInfo.InvariantCulture) + ",\"result\":\"" + hash + "\"}");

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
