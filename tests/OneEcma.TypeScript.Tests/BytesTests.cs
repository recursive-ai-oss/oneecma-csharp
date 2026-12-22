namespace RecursiveAI.OneEcma.TypeScript.Tests;

public class BytesTests
{
    [Fact]
    public void Uint8Array_is_one_type_with_construction_views_and_ArrayBuffer()
    {
        var r = C.Cell("""
            const a = new Uint8Array(4);
            a[0] = 255;
            const b: Uint8Array = a.subarray(1, 3);
            const c = Uint8Array.from([1, 2, 3]);
            const d = new Uint8Array(new ArrayBuffer(8), 2, 4);
            const e = Uint8Array.of(7, 8);
            const n: number = a.length + b.byteLength + c[0] + d.byteOffset + e.indexOf(8);
            for (const v of c) { const x: number = v; }
            const bad: string = a;
            """);
        // Only the deliberate error: exactly one, on the string assignment.
        var errors = r.Diagnostics.ToList();
        Assert.Single(errors);
        Assert.Contains("Uint8Array", errors[0].ToString());
    }
}
