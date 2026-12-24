using RecursiveAI.OneEcma.TypeScript.Checking;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>
/// Declarations that each name the next make the checker recurse as deep as there are declarations, however flat the text is. Such
/// source stays on the caller's thread, so every case here has a small thread and a universe of its own: once a universe has seen
/// deeply nested text it checks on a large stack, and would hide what a small one does. Without the guard these end the process.
/// </summary>
public class DeepWalkTests
{
    private const int Chain = 5_000;

    private static string Lines(int count, Func<int, string> line) => string.Join('\n', Enumerable.Range(0, count).Select(line)) + "\n";

    private static string Source(string shape, int n) => shape switch
    {
        "alias" => Lines(n, i => $"type T{i} = T{i + 1} | {i};") + $"type T{n} = 0;",
        "tuple" => Lines(n, i => $"type T{i} = [T{i + 1}];") + $"type T{n} = number;",
        "generic" => Lines(n, i => $"type T{i}<X> = T{i + 1}<X[]>;") + $"type T{n}<X> = X; type T = T0<number>;",
        "conditional" => Lines(n, i => $"type T{i}<X> = X extends number ? T{i + 1}<X> : never;") + $"type T{n}<X> = X; type T = T0<1>;",
        "interface" => "interface I0 { a: number }\n" + Lines(n, i => $"interface I{i + 1} extends I{i} {{}}") + $"declare const v: I{n}; const x: number = v.a;",
        "classes" => Lines(n, i => $"class C{i} extends C{i + 1} {{}}") + $"class C{n} {{}} const c = new C0();",
        "arrows" => Lines(n, i => $"const f{i} = () => f{i + 1}();") + $"const f{n} = () => 1; const x: number = f0();",
        "destructured" => "declare const a: any; const " + new string('[', n) + "x" + new string(']', n) + " = a;",
        _ => throw new ArgumentOutOfRangeException(nameof(shape)),
    };

    private static CellResult CheckOn(int stackKb, ReplEnvironment environment, string source)
    {
        CellResult? result = null;
        Exception? failure = null;
        var cancellation = TestContext.Current.CancellationToken;
        var thread = new Thread(
            () =>
            {
                try
                {
                    result = environment.CheckCell(source, cancellationToken: cancellation);
                }
                catch (Exception e)
                {
                    failure = e;
                }
            },
            stackKb * 1024);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
        return result!;
    }

    private static void AssertRefusedOrChecked(CellResult cell) =>
        Assert.All(cell.Diagnostics, d => Assert.True(d.Code == TypeScriptDiagnosticCodes.TooDeepToCheck || d.Code == "TS2589", d.ToString()));

    [Theory]
    [InlineData("alias")]
    [InlineData("tuple")]
    [InlineData("generic")]
    [InlineData("conditional")]
    [InlineData("interface")]
    [InlineData("classes")]
    [InlineData("arrows")]
    [InlineData("destructured")]
    public void A_long_chain_of_declarations_ends_in_a_result_or_a_diagnostic_on_a_small_thread(string shape)
    {
        foreach (var stackKb in new[] { 256, 1024, 1536 })
        {
            var universe = new TypeUniverse();
            // patterns nest in the text, which the parser limits by itself
            AssertRefusedOrChecked(CheckOn(stackKb, new ReplEnvironment(universe), Source(shape, shape == "destructured" ? 3_000 : Chain)));

            var after = CheckOn(stackKb, new ReplEnvironment(universe), "const a: number[] = [1, 2].map(x => x * 2); const s: string = a.join();");
            Assert.True(after.Success, string.Join("\n", after.Diagnostics));
        }
    }

    [Theory]
    [InlineData("alias", "const t: T0 = 0;", "const u: T0 = 'x';")]
    [InlineData("interface", "declare const w: I3000; const y: number = w.a;", "declare const z: I3000; const s: string = z.a;")]
    public void A_refusal_part_way_through_a_shared_type_leaves_it_whole(string shape, string right, string wrong)
    {
        var universe = new TypeUniverse();
        var environment = new ReplEnvironment(universe);

        // declared where there is room, and not read: its types are built by whoever asks first
        var declarations = shape == "interface" ? Source(shape, 3_000).Replace("declare const v", "//", StringComparison.Ordinal) : Source(shape, 3_000);
        var declared = CheckOn(16 * 1024, environment, declarations);
        Assert.True(declared.Success, string.Join("\n", declared.Diagnostics.Take(3)));
        environment.Commit(declared);

        var refused = CheckOn(256, environment, right);
        AssertRefusedOrChecked(refused);

        var later = CheckOn(16 * 1024, environment, right);
        Assert.True(later.Success, string.Join("\n", later.Diagnostics.Take(3)));
        var mistake = CheckOn(16 * 1024, environment, wrong);
        Assert.Equal("TS2322", Assert.Single(mistake.Diagnostics).Code);
    }
}
