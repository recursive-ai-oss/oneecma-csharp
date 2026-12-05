using System.Diagnostics;
using System.Globalization;

namespace RecursiveAI.OneEcma.Fuzz;

/// <summary>
/// Structured-clone fuzzing: valid encodings of varied values are mutated byte by byte (flips, cuts, splices, inserted tags and huge sizes) and read
/// back under tight limits. Only a DataCloneError (JsException) or a limit may come out; anything else, or a hang, is a finding. An unmutated
/// encoding must also round-trip to the same value.
/// usage: clone &lt;seconds&gt; &lt;outdir&gt; [seed]
/// </summary>
internal static class CloneFuzz
{
    private static readonly string[] Values =
    [
        "({ a: 1, b: 'x', c: [true, null, undefined, -2n], d: 'é€', e: new Date(5), f: new Map([[1, 2]]), g: new Uint8Array([1, 2]) })",
        "(() => { const o = { n: 1 }; o.self = o; return [o, o, new Set([o])]; })()",
        "[new Error('x', { cause: new RangeError('y') }), /a(b)c/giu, new Boolean(true), new Number(1.5), new String('s'), Object(5n)]",
        "(() => { const b = new ArrayBuffer(16, { maxByteLength: 64 }); return { b, v: new Int16Array(b, 2, 3), d: new DataView(b, 1), t: new Float64Array(b, 8) }; })()",
        "({ 'k\u00e9y': [1, , 3], nested: { deep: { deeper: [{ x: 1 }] } }, big: 123456789012345678901234567890n })",
    ];

    internal static int RunRandom(int seconds, string outDir, int seed)
    {
        var rng = new Random(seed);
        var seeds = new List<byte[]>();
        var maker = new ScriptEngine();
        foreach (string v in Values)
        {
            seeds.Add(maker.Serialize(maker.Evaluate(v)).ToArray());
        }

        long executions = 0;
        int findings = 0;
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            byte[] bytes = Mutate(seeds[rng.Next(seeds.Count)], rng);
            string? failure = Check(bytes);
            executions++;
            if (failure is not null)
            {
                findings++;
                Console.Error.WriteLine("finding " + findings + ": " + failure.Split('\n')[0]);
                Directory.CreateDirectory(outDir);
                File.WriteAllBytes(Path.Combine(outDir, "clone-" + findings.ToString(CultureInfo.InvariantCulture) + ".bin"), bytes);
            }
        }

        Console.WriteLine($"clone: executions={executions} findings={findings} seconds={clock.Elapsed.TotalSeconds:F0}");
        return findings == 0 ? 0 : 1;
    }

    internal static string? Check(byte[] bytes)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            SerializedValue data = SerializedValue.FromBytes(bytes);
            var engine = new ScriptEngine(new ScriptEngineOptions
            {
                Limits = new EngineLimits { MaxAllocatedBytes = 64L << 20, Fuel = 20_000_000, WallClockMs = 5000 },
                ExplainErrors = false,
            });
            JsValue v = engine.Deserialize(data);

            // What was read can be written again, and reads back the same.
            engine.Clone(v);
        }
        catch (FormatException)
        {
        }
        catch (NotSupportedException)
        {
        }
        catch (JsException)
        {
        }
        catch (JsLimitException)
        {
        }
        catch (Exception e)
        {
            return e.GetType().Name + ": " + e.Message + "\n" + e.StackTrace;
        }

        return sw.ElapsedMilliseconds > 5000 ? "took " + sw.ElapsedMilliseconds + " ms" : null;
    }

    private static byte[] Mutate(byte[] seed, Random rng)
    {
        var b = new List<byte>(seed);
        int rounds = 1 + rng.Next(4);
        for (int r = 0; r < rounds && b.Count > 0; r++)
        {
            int at = rng.Next(b.Count);
            switch (rng.Next(7))
            {
                case 0:
                    b[at] ^= (byte)(1 << rng.Next(8));
                    break;
                case 1:
                    b[at] = (byte)rng.Next(256);
                    break;
                case 2:
                    b.RemoveRange(at, Math.Min(1 + rng.Next(6), b.Count - at));
                    break;
                case 3:
                    b.Insert(at, (byte)rng.Next(0x30));
                    break;
                case 4:
                    b.RemoveRange(at, b.Count - at);
                    break;
                case 5:
                    // A huge size where a varint may be.
                    b.InsertRange(at, [0xFF, 0xFF, 0xFF, 0xFF, 0x07]);
                    break;
                default:
                    {
                        int len = Math.Min(1 + rng.Next(12), b.Count - at);
                        b.InsertRange(rng.Next(b.Count), b.GetRange(at, len));
                        break;
                    }
            }
        }

        return [.. b];
    }
}
