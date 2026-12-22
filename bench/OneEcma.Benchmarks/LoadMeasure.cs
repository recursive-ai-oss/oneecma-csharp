using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using RecursiveAI.OneEcma.Syntax;

namespace RecursiveAI.OneEcma.Benchmarks;

/// <summary>
/// What it costs to load large published bundles, per million source characters: lexing alone, parsing (with scope analysis and
/// early errors), compiling, a whole fresh-engine load, and the memory the loaded code holds on to.
/// </summary>
internal static class LoadMeasure
{
    // The options the engine parses with: it leaves function bodies out until their first call.
    private static readonly ParseOptions Engine = new() { LazyBodies = true };

    internal static void Run(string[] files, int rounds)
    {
        Console.WriteLine("file, Mchars | lex ms MB | parse ms MB | compile ms MB | parse+compile first-run ms | retained MB (all per Mchar; fastest of " + rounds + ")");
        foreach (string file in files)
        {
            string source = File.ReadAllText(file);
            double m = source.Length / 1e6;

            // The first run includes the JIT compiling the front end, which is what a fresh process pays.
            var clock = Stopwatch.StartNew();
            Load(source);
            double first = clock.Elapsed.TotalMilliseconds;

            long retained = Retained(source);

            (double lexMs, long lexB) = Best(rounds, () => { }, () => Lex(source));
            (double parseMs, long parseB) = Best(rounds, () => { }, () => JsParser.Parse(source, Engine));
            ParseResult? parsed = null;
            (double compileMs, long compileB) = Best(rounds, () => parsed = JsParser.Parse(source), () => Compiler.CompileScript(parsed!.Program, parsed.Source));
            parsed = null;

            string Ms(double v) => (v / m).ToString("F1", CultureInfo.InvariantCulture);
            string Mb(long v) => (v / 1e6 / m).ToString("F1", CultureInfo.InvariantCulture);
            Console.WriteLine($"{Path.GetFileName(file)}, {m.ToString("F2", CultureInfo.InvariantCulture)} | {Ms(lexMs)} {Mb(lexB)} | {Ms(parseMs)} {Mb(parseB)} | {Ms(compileMs)} {Mb(compileB)} | {Ms(first)} | {Mb(retained)}");
        }
    }

    // What two further loads add to one, so that what else the collector gets back along the way does not count. In a method of its
    // own, so that no earlier result is still referenced from the caller's frame.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Retained(string source)
    {
        var held = new FunctionCode[3];
        held[0] = Load(source);
        long before = GC.GetTotalMemory(true);
        held[1] = Load(source);
        held[2] = Load(source);
        long after = GC.GetTotalMemory(true);
        GC.KeepAlive(held);
        return (after - before) / 2;
    }

    internal static void Loop(string phase, string file, int rounds)
    {
        string source = File.ReadAllText(file);
        for (int i = 0; i < rounds; i++)
        {
            _ = phase == "lex" ? Lex(source) : JsParser.Parse(source, Engine).Program.End;
        }
    }

    private static FunctionCode Load(string source)
    {
        ParseResult pr = JsParser.Parse(source, Engine);
        if (pr.HasErrors)
        {
            throw new InvalidOperationException(pr.Diagnostics[0].Headline);
        }

        return Compiler.CompileScript(pr.Program, pr.Source);
    }

    private static (double Ms, long Bytes) Best(int rounds, Action setup, Func<object> work)
    {
        double best = double.MaxValue;
        long bytes = long.MaxValue;
        for (int i = 0; i < rounds; i++)
        {
            setup();
            GC.Collect();
            long b = GC.GetAllocatedBytesForCurrentThread();
            long t = Stopwatch.GetTimestamp();
            object r = work();
            best = Math.Min(best, Stopwatch.GetElapsedTime(t).TotalMilliseconds);
            bytes = Math.Min(bytes, GC.GetAllocatedBytesForCurrentThread() - b);
            GC.KeepAlive(r);
        }

        return (best, bytes);
    }

    // Lexing without a parser: a `/` after a name, literal or closer is division, anything else starts a regular expression.
    private static int Lex(string source)
    {
        var lex = new Lexer(source, false, static (_, _, _, _) => { });
        var braces = new Stack<bool>();
        TokenType previous = TokenType.EndOfInput;
        int count = 0;
        while (true)
        {
            Token t = lex.Next();
            if (t.Type == TokenType.EndOfInput)
            {
                return count;
            }

            if (t.Type is TokenType.Slash or TokenType.SlashAssign
                && previous is not (TokenType.Identifier or TokenType.Number or TokenType.String or TokenType.RParen or TokenType.RBracket or TokenType.RBrace or TokenType.This))
            {
                t = lex.RescanRegExp(t);
            }
            else if (t.Type == TokenType.RBrace && braces.TryPop(out bool template) && template)
            {
                t = lex.RescanTemplateContinuation(t);
            }

            if (t.Type == TokenType.LBrace)
            {
                braces.Push(false);
            }
            else if (t.Type == TokenType.Template && (t.Flags & TokenFlags.TemplateTail) == 0)
            {
                braces.Push(true);
            }

            previous = t.Type;
            count++;
        }
    }
}
