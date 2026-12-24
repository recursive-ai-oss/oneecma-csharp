using RecursiveAI.OneEcma.TypeScript.Checking;
using RecursiveAI.OneEcma.TypeScript.Types;

namespace RecursiveAI.OneEcma.TypeScript.Tests;

/// <summary>Types that are large but have an end stay within the limits that stop those that have none.</summary>
public class LargeTypeTests
{
    private static CellResult Check(string source) =>
        new ReplEnvironment(new TypeUniverse()).CheckCell(source, cancellationToken: TestContext.Current.CancellationToken);

    [Fact]
    public void A_generated_api_over_many_models_checks()
    {
        const int models = 600;
        var source = new System.Text.StringBuilder("""
            interface Page<T> { items: T[]; next?: string }
            type DeepPartial<T> = { [K in keyof T]?: T[K] extends object ? DeepPartial<T[K]> : T[K] };
            type DeepReadonly<T> = T extends object ? { readonly [K in keyof T]: DeepReadonly<T[K]> } : T;
            type Api<T> = { get(id: string): Promise<DeepReadonly<T>>; list(): Promise<Page<T>>; patch(id: string, body: DeepPartial<T>): Promise<T> };

            """);
        for (var i = 0; i < models; i++)
        {
            source.AppendLine($"interface M{i} {{ id: string; n{i}: number; tags: string[]; meta: {{ by: string; extra: {{ a{i}: boolean }} }} }}");
            source.AppendLine($"declare const c{i}: Api<M{i}>;");
            source.AppendLine($"async function f{i}() {{ const x = await c{i}.get('a'); const n: number = x.n{i}; await c{i}.patch('a', {{ meta: {{ extra: {{ a{i}: true }} }} }}); return (await c{i}.list()).items.map(v => v.tags.length); }}");
        }

        var cell = Check(source.ToString());
        Assert.True(cell.Success, string.Join("\n", cell.Diagnostics.Take(5)));
    }

    [Fact]
    public void Wide_unions_of_literals_go_through_generic_types()
    {
        var icons = string.Join(" | ", Enumerable.Range(0, 3000).Select(i => $"'i{i}'"));
        var cell = Check($"type Icon = {icons};\n" + """
            type Names<T extends string> = `x-${T}`;
            type Handlers<T extends string> = { [K in T as `on-${K}`]: (v: K) => void };
            declare const h: Handlers<Icon>; h['on-i3']('i3');
            const b: Names<Icon> = 'x-i1';
            const c: Exclude<Icon, 'i0'> = 'i1';
            """);
        Assert.True(cell.Success, string.Join("\n", cell.Diagnostics.Take(5)));
    }

    // each argument holds the one before, so the names of the instances would double at every level
    [Fact]
    public void The_name_of_a_deeply_nested_instance_stays_short()
    {
        var cell = Check("type P<A, B> = { a: A; b: B; next?: P<A, B> };\n"
            + "type T0 = P<1, 2>;\n" + string.Join("\n", Enumerable.Range(1, 30).Select(i => $"type T{i} = P<T{i - 1}, T{i - 1}>;"))
            + "\ndeclare const v: T30; const s: string = v;");
        var message = Assert.Single(cell.Diagnostics, d => d.Code == "TS2322").Message;
        Assert.True(message.Length < 2_000, $"{message.Length} characters");
    }
}
