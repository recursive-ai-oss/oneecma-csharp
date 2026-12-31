using System.Text.RegularExpressions;

namespace RecursiveAI.OneEcma.Tests;

/// <summary>
/// The engine must stay free of ambient authority, nondeterminism and unsafe code. Host access
/// (clock, randomness) is allowed in exactly one file, <c>HostDefaults.cs</c>.
/// </summary>
public class SourceGuardTests
{
    private const string AllowedFile = "HostDefaults.cs";

    // The compiled tier is the one place that may emit IL.
    private const string EmitDirectory = "Jit";

    // The one file with unsafe code: it takes the address of a local to know where the stack is.
    private const string StackAddressFile = "StackAddress.cs";

    private static readonly (string Name, Regex Pattern)[] Forbidden =
    [
        ("unsafe", new Regex(@"\bunsafe\b")),
        ("Unsafe.", new Regex(@"\bUnsafe\.")),
        ("MemoryMarshal", new Regex(@"MemoryMarshal")),
        ("Reflection.Emit", new Regex(@"Reflection\.Emit")),
        ("DynamicMethod", new Regex(@"DynamicMethod")),
        ("HttpClient", new Regex(@"HttpClient")),
        ("System.Net", new Regex(@"System\.Net")),
        ("Process", new Regex(@"\bProcess\.|Diagnostics\.Process")),
        ("System.IO.File", new Regex(@"System\.IO\.File|\bFile\.")),
        ("Environment.GetEnvironmentVariable", new Regex(@"Environment\.GetEnvironmentVariable")),
        ("DateTime.Now", new Regex(@"DateTime\.(Utc)?Now")),
        ("new Random", new Regex(@"new\s+Random\b")),
        ("Stopwatch", new Regex(@"Stopwatch")),
    ];

    [Fact]
    public void EngineSourceHasNoForbiddenApis()
    {
        string dir = Path.Combine(RepoPaths.Root, "src", "RecursiveAI.OneEcma");
        var hits = new List<string>();
        foreach (string file in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories))
        {
            if (Path.GetFileName(file) == AllowedFile || file.Contains("/obj/", StringComparison.Ordinal))
            {
                continue;
            }

            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                foreach (var (name, pattern) in Forbidden)
                {
                    bool emits = name is "Reflection.Emit" or "DynamicMethod" && Path.GetRelativePath(dir, file).StartsWith(EmitDirectory + Path.DirectorySeparatorChar, StringComparison.Ordinal);
                    if (!emits && !(name == "unsafe" && Path.GetFileName(file) == StackAddressFile) && pattern.IsMatch(lines[i]))
                    {
                        hits.Add($"{Path.GetRelativePath(dir, file)}:{i + 1}: {name}");
                    }
                }
            }
        }

        Assert.Empty(hits);
    }

    // Generated code reads and sets the two fields of a value through the address of an array element, which the runtime
    // bounds-checks. These three methods of the translator, and one of the optimizing tier, are the only code that takes such
    // an address.
    [Fact]
    public void OnlyTheseEmittersTakeTheAddressOfAnArrayElement()
    {
        string dir = Path.Combine(RepoPaths.Root, "src", "RecursiveAI.OneEcma");
        var method = new Regex(@"^    (?:private|internal) [\w<>\[\]?, ]+ (\w+)\(");
        var hits = new List<string>();
        foreach (string file in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains("/obj/", StringComparison.Ordinal))
            {
                continue;
            }

            string within = "";
            foreach (string line in File.ReadAllLines(file))
            {
                within = method.Match(line) is { Success: true } m ? m.Groups[1].Value : within;
                if (line.Contains("OpCodes.Ldelema", StringComparison.Ordinal))
                {
                    hits.Add(Path.GetRelativePath(dir, file).Replace('\\', '/') + ": " + within + ": " + line.Trim());
                }
            }
        }

        Assert.Equal(
            [
                "Jit/Translator.cs: StoreInElement: _il.Emit(OpCodes.Ldelema, typeof(JsValue));",
                "Jit/Translator.cs: LoadElement: _il.Emit(OpCodes.Ldelema, typeof(JsValue));",
                "Jit/Translator.cs: Instruction: _il.Emit(OpCodes.Ldelema, typeof(JsValue));",
                "Jit/Opt/Lowering.cs: Element: il.Emit(OpCodes.Ldelema, typeof(JsValue));",
            ],
            hits);
    }

    [Fact]
    public void EngineHasNoPackageReferences()
    {
        string proj = File.ReadAllText(Path.Combine(
            RepoPaths.Root, "src", "RecursiveAI.OneEcma", "RecursiveAI.OneEcma.csproj"));
        Assert.DoesNotContain("PackageReference", proj, StringComparison.Ordinal);
    }
}
